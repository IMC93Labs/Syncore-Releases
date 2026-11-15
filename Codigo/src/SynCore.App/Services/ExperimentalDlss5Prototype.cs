using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SynCore.App.Services;

internal sealed record ExperimentalDlss5Status(string Text,bool Available=false,bool Active=false);

// Private test deployment only. No NVIDIA, RHI, ReShade or shader binaries are bundled.
internal sealed class ExperimentalDlss5Prototype
{
    internal static readonly ExperimentalDlss5Prototype Shared=new();
    private readonly SemaphoreSlim gate=new(1,1);
    private readonly HttpClient http=new(){Timeout=TimeSpan.FromMinutes(5)};
    private readonly string cache;
    private readonly string approvalFile;
    private readonly Dictionary<string,string> backups=new(StringComparer.OrdinalIgnoreCase);
    private volatile ExperimentalDlss5Status status=new("No preparado");
    private int? processId;private DateTimeOffset? processStart;private string? activeRoot;
    private (int?,DateTimeOffset?) observed;
    private volatile bool requested;private DateTimeOffset confirmedAt;
    internal ExperimentalDlss5Prototype(string? cacheRoot=null,string? marker=null){cache=cacheRoot??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore","ExperimentalDlss5");approvalFile=marker??Path.Combine(AppContext.BaseDirectory,"experimental-dlss5.json");http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 SynCore-Private-DLSS5-Test/1.0");}
    internal bool Enabled=>File.Exists(approvalFile);
    internal bool SupportsExecutable(string executable)=>TestExecutable(executable) is not null;
    private string? TestExecutable(string executable)
    {
        if(ApprovedExecutable(executable) is not null)return executable;
        if(Path.GetFileName(executable)!="Launcher.exe")return null;
        var game=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!,"RDR2.exe");
        return File.Exists(game)&&ApprovedExecutable(game) is not null?game:null;
    }
    private string? ApprovedExecutable(string executable)
    {
        if(!Enabled)return null;
        using var approval=JsonDocument.Parse(File.ReadAllText(approvalFile));
        var name=Path.GetFileName(executable);
        if(name=="Yet Another Zombie Survivors.exe"&&approval.RootElement.TryGetProperty("ApprovedExecutableSha256",out var legacy))return legacy.GetString();
        if(name!="RDR2.exe")return null;
        return approval.RootElement.TryGetProperty("ApprovedRdr2Sha256",out var rdr2)?rdr2.GetString():null;
    }
    private static string GraphicsApi(string executable)
    {
        if(Path.GetFileName(executable)!="RDR2.exe")return "D3D11";
        var settings=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Rockstar Games","Red Dead Redemption 2","Settings","system.xml");
        var api=System.Xml.Linq.XDocument.Load(settings).Descendants("API").Single().Value;
        return api switch{"kSettingAPI_Vulkan"=>"Vulkan","kSettingAPI_DX12"=>"D3D12",_=>throw new IOException("La API de RDR2 no se ha identificado.")};
    }
    internal IReadOnlyDictionary<string,string>? LaunchEnvironment(string executable)
    {
        if(!SupportsExecutable(executable))return null;
        var root=Path.GetDirectoryName(Path.GetFullPath(executable))!;
        if(!backups.ContainsKey(root))return null;
        using var metadata=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,".syncore-dlss5.json")));
        if(metadata.RootElement.GetProperty("Api").GetString()!="Vulkan")return null;
        return new Dictionary<string,string>{{"VK_LAYER_PATH",Path.Combine(root,".syncore-vulkan")},{"VK_INSTANCE_LAYERS","VK_LAYER_reshade;VK_LAYER_feed_vk"}};
    }
    private static string Hash(string p)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant();
    private static string Safe(string s)=>Regex.Replace(s,"[^a-zA-Z0-9._-]","_");
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    private sealed class NoNeuralRouteException:Exception;
    private sealed record Combo(string Key,string Runtime,string Consumer,string Nr,string Sr,string Addon,string Feeder,string ReShade,string Adapter,Dictionary<string,string> Hashes);
    internal ExperimentalDlss5Status Capture(int? pid,DateTimeOffset? started)=>pid==processId&&started==processStart?status:new("No preparado");

    internal async Task PrepareAsync(string executable)
    {
        executable=TestExecutable(executable)??executable;
        var approved=ApprovedExecutable(executable);if(approved is null)return;
        await gate.WaitAsync();
        try
        {
            if(Hash(executable)!=approved)throw new InvalidOperationException("Esta instalación no está validada para la prueba DLSS 5.");
            var root=Path.GetDirectoryName(Path.GetFullPath(executable))!;
            var api=GraphicsApi(executable);
            if(Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)).Any(p=>{using(p){return !p.HasExited;}}))throw new InvalidOperationException("Cierra el juego antes de preparar DLSS 5.");
            Directory.CreateDirectory(cache);
            await RecoverAsync(root);
            if(new[]{"dxgi.dll","ReShade64.dll","ReShade.ini","nvngx_dlssnr.dll","renodx-dlss5.addon64","ReShade.log","dlss5-feed.log","RenoDX-DLSS5-crash.log"}.Any(n=>File.Exists(Path.Combine(root,n)))||Directory.Exists(Path.Combine(root,".syncore-vulkan"))||Directory.GetFiles(root,"ReShade.ini.renodx-dlss5-pre-*").Length>0)throw new InvalidOperationException("Ya hay una modificación gráfica: se conserva sin sobrescribirla.");
            status=new("Preparando");
            var combo=await ResolveComboAsync(Hash(executable),api);
            var bundle=Path.Combine(cache,"payload-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(bundle);
            var payload=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            void Add(string relative,string source){var dest=Path.Combine(bundle,relative);Directory.CreateDirectory(Path.GetDirectoryName(dest)!);File.Copy(source,dest);payload.Add(relative,dest);}
            Add(api=="Vulkan"?"ReShade64.dll":"dxgi.dll",combo.ReShade);Add("nvngx_dlss.dll",combo.Sr);Add("nvngx_dlssnr.dll",combo.Nr);Add("renodx-dlss5.addon64",combo.Addon);
            if(api=="Vulkan")
            {
                using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(combo.ReShade)!,"ReShade64.json")));
                var values=JsonSerializer.Deserialize<Dictionary<string,object>>(manifest.RootElement.GetProperty("layer").GetRawText())!;
                values["library_path"]="..\\ReShade64.dll";
                var json=Path.Combine(bundle,"ReShade64.json");File.WriteAllText(json,JsonSerializer.Serialize(new{file_format_version="1.0.0",layer=values}));
                Add(@".syncore-vulkan\ReShade64.json",json);
                Add(@".syncore-vulkan\VkLayer_feed_vk.json",Path.Combine(combo.Feeder,"layer-x64","VkLayer_feed_vk.json"));
                Add(@".syncore-vulkan\VkLayer_feed_vk.dll",Path.Combine(combo.Feeder,"layer-x64","VkLayer_feed_vk.dll"));
            }
            Add("dlss5-feed.addon64",Find(combo.Feeder,"dlss5-feed.addon64"));Add(@"reshade-shaders\Shaders\DLSS5_Feed.fx",Find(combo.Feeder,"DLSS5_Feed.fx"));
            var lumenite=await SourceZipAsync("umar-afzaal/LumeniteFX","mainline");
            foreach(var f in Directory.GetFiles(lumenite,"*",SearchOption.AllDirectories))
            {
                var rel=Path.GetRelativePath(lumenite,f);var parts=rel.Split(Path.DirectorySeparatorChar);
                if(parts.Length>2&&(parts[1]=="Textures"||parts[1]=="Shaders"&&(parts[2]=="lumenite_Kernel.fx"||parts[2]=="include")))Add(Path.Combine("reshade-shaders",Path.Combine(parts.Skip(1).ToArray())),f);
            }
            var headers=await SourceZipAsync("crosire/reshade-shaders","slim");
            foreach(var name in new[]{"ReShade.fxh","ReShadeUI.fxh","DrawText.fxh"})Add(Path.Combine("reshade-shaders","Shaders",name),Find(headers,name));
            void Text(string name,string text){var p=Path.Combine(bundle,name);File.WriteAllText(p,text);payload.Add(name,p);}
            // enabled keeps runtime registration alive; mode=0 is the upstream inert path (no NGX).
            Text("dlss5-feed.cfg","enabled=1\nmode=0\nhdr=-1\ndepth_inverted=-1\nflags=-1\ncreate_delay=60\nwarmup_rebuild=180\nwork_resolution=100\nlog_frames=3\nasync_home=1\n");
            var captureRoot=Path.Combine(cache,"captures",api+"-"+Guid.NewGuid().ToString("N"));
            var capture=Path.GetFileName(executable)=="RDR2.exe"?$"[INPUT]\nKeyScreenshot=121,0,0,0\n[SCREENSHOT]\nSavePath={captureRoot}\nFileFormat=1\nSaveBeforeShot=1\nSaveOverlayShot=0\nClearAlpha=1\n":"";
            Text("ReShade.ini","[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\nTextureSearchPaths=.\\reshade-shaders\\Textures\nPresetPath=.\\ReShadePreset.ini\nPreprocessorDefinitions=DLSS5_MV_PROVIDER=3\n[ADDON]\nAddonPath=.\\\n[DEPTH]\nDepthCopyBeforeClears=1\n[RenoDX.DLSS5]\nEnableHooks=2\nNeuralUplift=1\nNRStyle=0\nNREnableUpscaling=1\nNRIntensity=1\n[OVERLAY]\nTutorialProgress=4\n"+capture);
            Text("ReShadePreset.ini","Techniques=Lumenite_Kernel@lumenite_Kernel.fx,DLSS5_Feed@DLSS5_Feed.fx\nTechniqueSorting=Lumenite_Kernel@lumenite_Kernel.fx,DLSS5_Feed@DLSS5_Feed.fx\n");
            Text(".syncore-dlss5.json",JsonSerializer.Serialize(new{Prototype=true,Executable=Path.GetFileName(executable),ExecutableHash=Hash(executable),Api=api,PreparationId=Guid.NewGuid(),CaptureRoot=captureRoot,combo.Key,combo.Runtime,combo.Consumer,SyntheticAdapter=combo.Adapter,Pair=Hash(combo.Nr)+":"+Hash(combo.Addon)},JsonOptions));
            var backup=Backup(root);
            var mapPath=Path.Combine(bundle,"payload.json");File.WriteAllText(mapPath,JsonSerializer.Serialize(payload,JsonOptions));
            try{await Task.Run(()=>ExperimentalGameFileTransaction.Prepare(root,backup,payload,true));}
            catch{if(File.Exists(Path.Combine(backup,"manifest.json"))){File.Copy(mapPath,Path.Combine(backup,"payload.json"),true);await RecoverAsync(root);}throw;}
            File.Copy(mapPath,Path.Combine(backup,"payload.json"));backups[root]=backup;status=new("Preparado",true);
        }
        catch(NoNeuralRouteException){status=new("No disponible");}
        catch{status=new("Error al preparar DLSS 5");throw;}
        finally{gate.Release();}
    }

    internal void Observe(int? pid,DateTimeOffset? started)
    {
        if(!Enabled||pid is null||started is null||observed==(pid,started))return;
        observed=(pid,started);_ = Task.Run(()=>BindAsync(pid.Value,started.Value));
    }
    private async Task BindAsync(int pid,DateTimeOffset started)
    {
        try
        {
            using var p=Process.GetProcessById(pid);var root=Path.GetDirectoryName(ProcessPath(p))!;
            if(!File.Exists(Path.Combine(root,".syncore-dlss5.json"))||!Directory.Exists(Backup(root)))return;
            processId=pid;processStart=started;activeRoot=root;requested=false;status=new("Preparando");
            _=WatchAsync(pid,started,root);
            await SetEnabledAsync(pid,started,false);
        }
        catch(Exception ex)when(ex is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException or IOException){status=new("Error al confirmar el estado: "+ex.Message);}
    }
    private static string ProcessPath(Process process)
    {
        try{return process.MainModule!.FileName;}catch(System.ComponentModel.Win32Exception)
        {
            var handle=OpenProcess(0x1000,false,process.Id);if(handle==IntPtr.Zero)throw;
            try{var path=new System.Text.StringBuilder(32768);uint size=(uint)path.Capacity;if(!QueryFullProcessImageName(handle,0,path,ref size))throw new System.ComponentModel.Win32Exception();return path.ToString();}finally{CloseHandle(handle);}
        }
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]private static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]private static extern bool QueryFullProcessImageName(IntPtr process,uint flags,System.Text.StringBuilder path,ref uint size);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
    private async Task WatchAsync(int pid,DateTimeOffset started,string root)
    {
        try
        {
            var preparation=PreparationIdentity(root);
            using var p=Process.GetProcessById(pid);if(Math.Abs((p.StartTime.ToUniversalTime()-started.UtcDateTime).TotalSeconds)>1)return;
            var log=ConsumerLog(root);long offset=0,lastCount=0;var lastEvidence=DateTimeOffset.UtcNow;
            while(!p.HasExited)
            {
                var currentLog=ConsumerLog(root);if(currentLog!=log){log=currentLog;offset=0;}
                var fresh=ReadShared(log,offset);offset=File.Exists(log)?new FileInfo(log).Length:0;var count=NrCount(fresh);
                if(count>lastCount){lastCount=count;lastEvidence=DateTimeOffset.UtcNow;}
                if(requested&&status.Active&&(DateTimeOffset.UtcNow-(lastEvidence>confirmedAt?lastEvidence:confirmedAt)>TimeSpan.FromSeconds(45)||Regex.IsMatch(fresh,@"NR-VERDICT[^\r\n]* state=(?:FAILED|ERROR|BLOCKED)")))
                {
                    status=new("Preparando");try{await SetEnabledAsync(pid,started,false);status=new("Error: procesamiento interrumpido",true);}catch{status=new("Error: estado no confirmado");}
                }
                await Task.Delay(1000);
            }
            await gate.WaitAsync();try
            {
                // A rapid relaunch can prepare this root while the old monitor waits.
                if(processId!=pid||processStart!=started||!OwnsPreparation(root,preparation))return;
                requested=false;status=new("Restaurando");await RecoverAsync(root);status=new("No preparado");
            }finally{gate.Release();}
        }
        catch(Exception ex){status=new("Error al restaurar DLSS 5: "+ex.Message);}
    }
    private static string? PreparationIdentity(string root){var file=Path.Combine(root,".syncore-dlss5.json");if(!File.Exists(file))return null;using var data=JsonDocument.Parse(File.ReadAllText(file));return data.RootElement.TryGetProperty("PreparationId",out var id)?id.GetString():data.RootElement.GetProperty("ExecutableHash").GetString();}
    internal static bool OwnsPreparation(string root,string? expected)=>expected is not null&&PreparationIdentity(root)==expected;
    internal async Task SetEnabledAsync(int pid,DateTimeOffset started,bool enabled)
    {
        await gate.WaitAsync();
        try
        {
            if(pid!=processId||started!=processStart||activeRoot is null)throw new InvalidOperationException("No hay un juego preparado confirmado.");
            if(enabled==requested&&status.Text==(enabled?"Activo":"Desactivado"))return;
            using var process=Process.GetProcessById(pid);if(process.HasExited||Math.Abs((process.StartTime.ToUniversalTime()-started.UtcDateTime).TotalSeconds)>1)throw new InvalidOperationException("La sesión ha cambiado.");
            var root=activeRoot;var feed=Path.Combine(root,"dlss5-feed.log");var consumer=ConsumerLog(root);var cfg=Path.Combine(root,"dlss5-feed.cfg");
            var content=await File.ReadAllTextAsync(cfg);var acknowledged=Regex.Matches(ReadShared(feed,0),@"config: enabled=1 mode=(\d+)").LastOrDefault();
            if(!enabled&&Regex.IsMatch(content,@"(?m)^mode=0\r?$")&&acknowledged?.Groups[1].Value=="0"){requested=false;status=new("Desactivado",true);return;}
            var feedOffset=File.Exists(feed)?new FileInfo(feed).Length:0;var nrOffset=File.Exists(consumer)?new FileInfo(consumer).Length:0;
            var baseline=NrCount(ReadShared(consumer,0));
            requested=enabled;status=new(enabled?"Activando":"Desactivando");
            await File.WriteAllTextAsync(cfg,Regex.Replace(content,@"(?m)^mode=\d+",enabled?"mode=2":"mode=0"));
            var wait=Stopwatch.StartNew();
            while(wait.Elapsed<TimeSpan.FromSeconds(45))
            {
                if(process.HasExited)throw new InvalidOperationException("El juego se ha cerrado.");
                var freshFeed=ReadShared(feed,feedOffset);var freshNr=ReadShared(consumer,nrOffset);
                if(!enabled&&freshFeed.Contains("config: enabled=1 mode=0")){status=new("Desactivado",true);return;}
                if(enabled&&freshFeed.Contains("config: enabled=1 mode=2")&&FreshNeuralEvidence(freshNr,baseline)){confirmedAt=DateTimeOffset.UtcNow;status=new("Activo",true,true);return;}
                await Task.Delay(100);
            }
            // Fail closed: installed files and a historical ENGAGED line are not activation.
            requested=false;await File.WriteAllTextAsync(cfg,Regex.Replace(await File.ReadAllTextAsync(cfg),@"(?m)^mode=\d+","mode=0"));
            if(enabled)await RejectCurrentPairAsync(root);
            status=new("Error: no se confirmó procesamiento neural");throw new InvalidOperationException(status.Text);
        }
        catch{if(status.Text is "Activando" or "Desactivando")status=new("Error al cambiar DLSS 5",true);throw;}
        finally{gate.Release();}
    }
    internal static long NrCount(string text)=>Regex.Matches(text,@"(?:inline feature 18 evaluation succeeded \(count=|NR-VERDICT[^\r\n]*? evals=)(\d+)").Select(m=>long.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Max();
    internal static bool FreshNeuralEvidence(string text,long baseline)=>Regex.Matches(text,@"NR-VERDICT[^\r\n]* state=ENGAGED[^\r\n]* evals=(\d+)[^\r\n]* submitted=(\d+)").Any(m=>long.Parse(m.Groups[1].Value)>baseline&&long.Parse(m.Groups[2].Value)>baseline);
    private static string ReadShared(string path,long offset){if(!File.Exists(path))return "";using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);f.Position=Math.Min(offset,f.Length);using var r=new StreamReader(f);return r.ReadToEnd();}
    internal static string ConsumerLog(string root)
    {
        var metadata=Path.Combine(root,".syncore-dlss5.json");if(!File.Exists(metadata))return Path.Combine(root,"ReShade.log");
        using var data=JsonDocument.Parse(File.ReadAllText(metadata));if(!data.RootElement.TryGetProperty("Executable",out var executable))return Path.Combine(root,"ReShade.log");
        var expected=Path.Combine(root,executable.GetString()!);
        foreach(var file in Directory.GetFiles(root,"ReShade.log*").Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^ReShade\.log\d*$")))
        {
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var reader=new StreamReader(stream);
            if(reader.ReadLine()?.Contains("into '"+expected+"'",StringComparison.OrdinalIgnoreCase)==true)return file;
        }
        return Path.Combine(root,"ReShade.log");
    }
    private string Backup(string root)=>Path.Combine(cache,"preparations",Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant()))));
    internal async Task RecoverPendingAsync()
    {
        if(!Enabled||!Directory.Exists(Path.Combine(cache,"preparations")))return;
        await gate.WaitAsync();try
        {
            foreach(var backup in Directory.GetDirectories(Path.Combine(cache,"preparations")).Where(p=>!Path.GetFileName(p).Contains("-restored-")))
            {
                var manifestFile=Path.Combine(backup,"manifest.json");if(!File.Exists(manifestFile))continue;
                var manifest=JsonSerializer.Deserialize<ExperimentalGameManifest>(await File.ReadAllTextAsync(manifestFile))!;
                var executable=new[]{"Yet Another Zombie Survivors.exe","RDR2.exe"}.Select(n=>Path.Combine(manifest.Root,n)).FirstOrDefault(p=>File.Exists(p)&&ApprovedExecutable(p) is {} hash&&Hash(p)==hash);
                if(Backup(manifest.Root)!=backup||executable is null)throw new IOException("La recuperación no pertenece al juego validado.");
                var active=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)).Any(p=>{using(p){try{return !p.HasExited&&Path.GetDirectoryName(p.MainModule!.FileName)!.Equals(manifest.Root,StringComparison.OrdinalIgnoreCase);}catch{return true;}}});
                if(!active)await RecoverAsync(manifest.Root);
            }
        }finally{gate.Release();}
    }
    private static string Inside(string root,string relative){if(Path.IsPathRooted(relative))throw new IOException("Ruta absoluta no permitida.");var target=Path.GetFullPath(Path.Combine(root,relative));var prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;if(!target.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new IOException("Ruta fuera de la preparación.");for(string? node=target;node is not null&&(node.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||node.Equals(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase));node=Path.GetDirectoryName(node))if((File.Exists(node)||Directory.Exists(node))&&(File.GetAttributes(node)&FileAttributes.ReparsePoint)!=0)throw new IOException("Se conserva el enlace sin modificarlo.");return target;}
    private async Task RecoverAsync(string root)
    {
        var backup=Backup(root);if(!File.Exists(Path.Combine(backup,"manifest.json")))return;
        var manifest=JsonSerializer.Deserialize<ExperimentalGameManifest>(await File.ReadAllTextAsync(Path.Combine(backup,"manifest.json")))!;
        if(!Path.GetFullPath(manifest.Root).Equals(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase))throw new IOException("La preparación pertenece a otra carpeta.");
        var mapFile=Path.Combine(backup,"payload.json");var map=File.Exists(mapFile)?JsonSerializer.Deserialize<Dictionary<string,string>>(await File.ReadAllTextAsync(mapFile))!:[];
        foreach(var file in manifest.Files)
        {
            var target=Inside(root,file.RelativePath);
            if(!File.Exists(target)||Hash(target).Equals(file.PreparedHash,StringComparison.OrdinalIgnoreCase))continue;
            if(file.OriginalHash is not null||!new[]{"ReShade.ini","ReShadePreset.ini","dlss5-feed.cfg"}.Contains(file.RelativePath)||!map.TryGetValue(file.RelativePath,out var source)||!Path.GetFullPath(source).StartsWith(Path.GetFullPath(cache)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!Hash(source).Equals(file.PreparedHash,StringComparison.OrdinalIgnoreCase))throw new IOException("Se conservan cambios desconocidos: "+file.RelativePath);
            File.Copy(target,Path.Combine(backup,Safe(file.RelativePath)+".runtime-evidence"),true);File.Copy(source,target,true);
        }
        await Task.Run(()=>ExperimentalGameFileTransaction.Restore(backup));
        if(manifest.Files.Any(f=>f.RelativePath.StartsWith(".syncore-vulkan\\",StringComparison.Ordinal)))
        {
            var layers=Inside(root,".syncore-vulkan");
            if(Directory.Exists(layers)&&!Directory.EnumerateFileSystemEntries(layers).Any())Directory.Delete(layers);
        }
        foreach(var p in Directory.GetFiles(root).Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^ReShade\.log\d*$")||Path.GetFileName(p) is "dlss5-feed.log" or "RenoDX-DLSS5-crash.log"||Path.GetFileName(p).StartsWith("ReShade.ini.renodx-dlss5-pre-",StringComparison.Ordinal)))
        {File.Move(p,Path.Combine(backup,Safe(Path.GetFileName(p))+".runtime-evidence"),true);}
        Directory.Move(backup,backup+"-restored-"+Guid.NewGuid().ToString("N"));backups.Remove(root);
    }

    private async Task<Combo> ResolveComboAsync(string executableHash,string api="D3D11")
    {
        string hardware="";using(var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))if(key is not null)foreach(var name in key.GetSubKeyNames().Where(n=>Regex.IsMatch(n,@"^\d{4}$")).Order())using(var gpu=key.OpenSubKey(name))hardware+=$"{gpu?.GetValue("MatchingDeviceId")}|{gpu?.GetValue("DriverVersion")};";
        var keyHash=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Environment.MachineName+hardware+executableHash+api+"-x64")));
        var comboFile=Path.Combine(cache,"combo-"+keyHash+".json");
        var rejected=await RejectedPairsAsync(keyHash);
        if(File.Exists(comboFile)){var cached=JsonSerializer.Deserialize<Combo>(await File.ReadAllTextAsync(comboFile))!;if(cached.Hashes is not null&&cached.Hashes.All(f=>File.Exists(f.Key)&&Hash(f.Key)==f.Value)&&!rejected.Contains(Hash(cached.Nr)+":"+Hash(cached.Addon)))return cached;}
        var manifest=JsonDocument.Parse(await http.GetStringAsync("https://raw.githubusercontent.com/RankFTW/RHI/main/dlss_manifest.json"));
        var releases=JsonDocument.Parse(await http.GetStringAsync("https://api.github.com/repos/RankFTW/rhi-repo/releases?per_page=100"));
        var feederRelease=JsonDocument.Parse(await http.GetStringAsync("https://api.github.com/repos/jlrouzies-fr/DLSS5-Feeder/releases/tags/v1.18.0-beta.1"));
        var feeder=await AssetAsync(feederRelease.RootElement.GetProperty("assets").EnumerateArray().First(a=>a.GetProperty("name").GetString()!.EndsWith(".zip")));
        var sr=await RhiAssetAsync(manifest.RootElement.GetProperty("dlss")[0].GetProperty("url").GetString()!,releases.RootElement);
        var rsFile=Path.Combine(cache,"ReShade_Setup_6.8.0_Addon.exe");await DownloadAsync("https://reshade.me/downloads/ReShade_Setup_6.8.0_Addon.exe",rsFile,"afe4c8f13048306307983b8b3d41d5bf00a86820440b0e57dea10950e1176445");var rs=Extract(rsFile);
        var consumers=releases.RootElement.EnumerateArray().Where(r=>r.GetProperty("tag_name").GetString()!.StartsWith("renodx-dlss5-",StringComparison.Ordinal)).OrderByDescending(r=>SortVersion(r.GetProperty("tag_name").GetString()!)).ToArray();
        foreach(var runtime in manifest.RootElement.GetProperty("dlssnr").EnumerateArray())
        {
            var nr=await RhiAssetAsync(runtime.GetProperty("url").GetString()!,releases.RootElement);
            foreach(var release in consumers)
            {
                var addon=await AssetAsync(release.GetProperty("assets").EnumerateArray().First(a=>a.GetProperty("name").GetString()!.EndsWith(".zip")));
                if(rejected.Contains(Hash(Find(nr,"nvngx_dlssnr.dll"))+":"+Hash(Find(addon,"renodx-dlss5.addon64"))))continue;
                var probe=Path.Combine(cache,"probe-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(probe);
                foreach(var pair in new[]{(Find(feeder,"dlss5-feed-host64.exe"),"dlss5-feed-host64.exe"),(Find(rs,"ReShade64.dll"),"dxgi.dll"),(Find(nr,"nvngx_dlssnr.dll"),"nvngx_dlssnr.dll"),(Find(sr,"nvngx_dlss.dll"),"nvngx_dlss.dll"),(Find(addon,"renodx-dlss5.addon64"),"renodx-dlss5.addon64")})File.Copy(pair.Item1,Path.Combine(probe,pair.Item2));
                File.WriteAllText(Path.Combine(probe,"ReShade.ini"),"[RenoDX.DLSS5]\nEnableHooks=2\nNeuralUplift=1\nNRStyle=0\n");
                using var p=Process.Start(new ProcessStartInfo(Path.Combine(probe,"dlss5-feed-host64.exe"),"--test --hide"){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=probe})!;
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));try{await p.WaitForExitAsync(timeout.Token);}catch(OperationCanceledException){p.Kill();await p.WaitForExitAsync();continue;}
                var evidence=ReadShared(Path.Combine(probe,"ReShade.log"),0);
                if(!evidence.Contains("feature 18 created")||!evidence.Contains("inline feature 18 evaluation succeeded"))continue;
                var hostLog=ReadShared(Path.Combine(probe,"dlss5-feed-host.log"),0);var adapter=Regex.Match(hostLog,@"device adapter: ([^\r\n]+)").Groups[1].Value;
                var integrity=new[]{Find(nr,"nvngx_dlssnr.dll"),Find(sr,"nvngx_dlss.dll"),Find(addon,"renodx-dlss5.addon64"),Find(rs,"ReShade64.dll"),Find(feeder,"dlss5-feed.addon64"),Find(feeder,"DLSS5_Feed.fx")}.ToDictionary(p=>p,Hash);
                var combo=new Combo(keyHash,runtime.GetProperty("version").GetString()!,release.GetProperty("tag_name").GetString()!,Find(nr,"nvngx_dlssnr.dll"),Find(sr,"nvngx_dlss.dll"),Find(addon,"renodx-dlss5.addon64"),feeder,Find(rs,"ReShade64.dll"),adapter,integrity);
                await File.WriteAllTextAsync(comboFile,JsonSerializer.Serialize(combo,JsonOptions));return combo;
            }
        }
        throw new NoNeuralRouteException();
    }
    private static string SortVersion(string version)=>string.Join('.',Regex.Matches(version,@"\d+").Select(m=>m.Value.PadLeft(10,'0')));
    private async Task<HashSet<string>> RejectedPairsAsync(string key){var file=Path.Combine(cache,"rejected-"+key+".json");return File.Exists(file)?JsonSerializer.Deserialize<HashSet<string>>(await File.ReadAllTextAsync(file))!:[];}
    private async Task RejectCurrentPairAsync(string root)
    {
        using var metadata=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root,".syncore-dlss5.json")));var key=metadata.RootElement.GetProperty("Key").GetString()!;var pair=metadata.RootElement.GetProperty("Pair").GetString()!;
        if(!Regex.IsMatch(key,"^[A-F0-9]{64}$")||!Regex.IsMatch(pair,"^[a-f0-9]{64}:[a-f0-9]{64}$"))throw new IOException("Registro de compatibilidad inválido.");
        var rejected=await RejectedPairsAsync(key);rejected.Add(pair);await File.WriteAllTextAsync(Path.Combine(cache,"rejected-"+key+".json"),JsonSerializer.Serialize(rejected,JsonOptions));
    }
    private async Task<string> RhiAssetAsync(string url,JsonElement releases)
    {
        if(!url.StartsWith("https://github.com/RankFTW/rhi-repo/releases/download/",StringComparison.Ordinal))throw new IOException("Fuente de runtime no validada.");
        return await AssetAsync(releases.EnumerateArray().SelectMany(r=>r.GetProperty("assets").EnumerateArray()).First(a=>a.GetProperty("browser_download_url").GetString()==url));
    }
    private async Task<string> AssetAsync(JsonElement asset)
    {
        var digest=asset.TryGetProperty("digest",out var d)?d.GetString():null;if(digest is null||!digest.StartsWith("sha256:"))throw new IOException("El componente no publica un SHA-256 verificable.");
        var file=Path.Combine(cache,Safe(asset.GetProperty("name").GetString()!));await DownloadAsync(asset.GetProperty("browser_download_url").GetString()!,file,digest[7..]);return Extract(file);
    }
    private async Task<string> SourceZipAsync(string repo,string branch)
    {
        var commit=JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{repo}/commits/{branch}"));var sha=commit.RootElement.GetProperty("sha").GetString()!;
        var file=Path.Combine(cache,Safe(repo)+"-"+sha+".zip");await DownloadAsync($"https://codeload.github.com/{repo}/zip/{sha}",file,null);return Extract(file);
    }
    private async Task DownloadAsync(string url,string file,string? expected)
    {
        var ledger=file+".source.json";
        if(File.Exists(file))
        {
            var actual=Hash(file);
            if(expected is not null&&actual.Equals(expected,StringComparison.OrdinalIgnoreCase)){await File.WriteAllTextAsync(ledger,JsonSerializer.Serialize(new{url,sha256=actual,upstreamSha256=expected,verifiedUtc=DateTimeOffset.UtcNow},JsonOptions));return;}
            if(expected is null&&File.Exists(ledger)){using var recorded=JsonDocument.Parse(await File.ReadAllTextAsync(ledger));if(recorded.RootElement.GetProperty("url").GetString()==url&&recorded.RootElement.GetProperty("sha256").GetString()==actual)return;}
        }
        using var request=new HttpRequestMessage(HttpMethod.Get,url);request.Headers.Referrer=new("https://reshade.me/");
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead);response.EnsureSuccessStatusCode();var temp=file+".download";
        await using(var output=File.Create(temp))await response.Content.CopyToAsync(output);
        var digest=Hash(temp);if(expected is not null&&!digest.Equals(expected,StringComparison.OrdinalIgnoreCase))throw new IOException("El hash descargado no coincide con upstream.");File.Move(temp,file,true);
        await File.WriteAllTextAsync(ledger,JsonSerializer.Serialize(new{url,sha256=digest,upstreamSha256=expected,verifiedUtc=DateTimeOffset.UtcNow},JsonOptions));
    }
    private static string Extract(string file)
    {
        var folder=file+"-files-"+Guid.NewGuid().ToString("N");Directory.CreateDirectory(folder);
        using var stream=new MemoryStream(ZipPayload(File.ReadAllBytes(file)));using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        foreach(var e in zip.Entries){if(string.IsNullOrEmpty(e.Name))continue;var dest=Path.GetFullPath(Path.Combine(folder,e.FullName.Replace('\\',Path.DirectorySeparatorChar)));if(!dest.StartsWith(Path.GetFullPath(folder)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Ruta de paquete inválida.");Directory.CreateDirectory(Path.GetDirectoryName(dest)!);e.ExtractToFile(dest);}
        return folder;
    }
    internal static byte[] ZipPayload(byte[] bytes)
    {
        // ReShade's official installer appends a regular ZIP to its PE executable.
        for(var end=bytes.Length-22;end>=Math.Max(0,bytes.Length-65557);end--)
        {
            if(BitConverter.ToUInt32(bytes,end)!=0x06054b50||end+22+BitConverter.ToUInt16(bytes,end+20)>bytes.Length)continue;
            var start=(long)end-BitConverter.ToUInt32(bytes,end+12)-BitConverter.ToUInt32(bytes,end+16);
            if(start<0||start>int.MaxValue)throw new InvalidDataException("ZIP fuera del paquete.");
            return bytes[(int)start..(end+22+BitConverter.ToUInt16(bytes,end+20))];
        }
        throw new InvalidDataException("El paquete no contiene un ZIP válido.");
    }
    private static string Find(string folder,string name)=>Directory.GetFiles(folder,name,SearchOption.AllDirectories).Single();
}
