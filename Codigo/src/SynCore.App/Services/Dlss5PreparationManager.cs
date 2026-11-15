using System.IO;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace SynCore.App.Services;

internal sealed record Dlss5Preparation(Dlss5GameCapabilities Game,string Driver,string RecipeId,string Fingerprint,
    Dictionary<string,string> Payload,bool RestorePending=false,string Arguments="");
internal sealed class Dlss5PreparationManager(string cache)
{
    internal string DirectoryFor(string executable)
    {
        Dlss5Paths.RejectLinks(cache);Dlss5Paths.RejectLinks(executable);
        var path=Path.Combine(cache,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(executable).ToUpperInvariant()))));
        Dlss5Paths.RejectLinks(path);return path;
    }
    internal Dlss5Preparation? Read(string executable)
    {
        var file=Path.Combine(DirectoryFor(executable),"preparation.json");
        var state=File.Exists(file)?JsonSerializer.Deserialize<Dlss5Preparation>(File.ReadAllText(file)):null;
        if(state is not null&&!string.Equals(Path.GetFullPath(state.Game.Executable),Path.GetFullPath(executable),StringComparison.OrdinalIgnoreCase))throw new IOException("Identidad de preparación distinta");
        return state;
    }
    internal static string Fingerprint(Dlss5GameCapabilities game,Dlss5Gpu gpu,Dlss5Recipe recipe)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join("|",game.Executable,game.ExecutableHash,game.Api,game.ComponentsFingerprint,gpu.Driver,gpu.Architecture,recipe.Id,
            string.Join(";",recipe.Components.Select(c=>c.Project+":"+c.Version+":"+c.Sha256))))));
    internal bool Reusable(string executable,Dlss5Gpu gpu,Dlss5Recipe recipe)
    {
        var state=Read(executable);if(state is null||state.RestorePending||state.Fingerprint!=Fingerprint(state.Game with{ExecutableHash=Dlss5GameAnalyzer.Hash(executable)},gpu,recipe))return false;
        var manifest=Manifest(executable);
        if(Dlss5GameAnalyzer.HasProtection(manifest.Root))return false;
        if(Dlss5GameAnalyzer.ComponentFingerprint(manifest.Root,state.Payload.Keys)!=state.Game.ComponentsFingerprint)return false;
        return manifest.Files.All(f=>File.Exists(Path.Combine(manifest.Root,f.RelativePath))&&Dlss5GameAnalyzer.Hash(Path.Combine(manifest.Root,f.RelativePath))==f.PreparedHash);
    }
    internal void Prepare(Dlss5GameCapabilities game,Dlss5Gpu gpu,Dlss5Recipe recipe,IReadOnlyDictionary<string,string> supplied,string? arguments=null)
    {
        var directory=DirectoryFor(game.Executable);if(Directory.Exists(directory))throw new IOException("Preparación anterior pendiente");
        if(Dlss5GameAnalyzer.Hash(game.Executable)!=game.ExecutableHash)throw new IOException("El juego cambió durante el análisis");
        var stage=directory+"-stage";Dlss5Paths.RejectLinks(stage);Directory.CreateDirectory(stage);
        try
        {
            var payload=new Dictionary<string,string>(supplied,StringComparer.OrdinalIgnoreCase);
            void Text(string path,string content){var source=Path.Combine(stage,path);File.WriteAllText(source,content,new UTF8Encoding(false));payload.Add(path,source);}
            Text("dlss5-feed.cfg","enabled=1\nmode=0\nhdr=-1\ndepth_inverted=-1\nflags=-1\ncreate_delay=60\nwarmup_rebuild=180\nlog_frames=3\nwork_resolution=100\nasync_home=1\n");
            Text("ReShade.ini","[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\nTextureSearchPaths=.\\reshade-shaders\\Textures\\**\nPresetPath=.\\ReShadePreset.ini\nPreprocessorDefinitions=DLSS5_MV_PROVIDER="+recipe.Provider+"\n[ADDON]\nAddonPath=.\\\n[RenoDX.DLSS5]\nEnableHooks=1\nNeuralUplift=1\nNREnableUpscaling=0\n[OVERLAY]\nTutorialProgress=4\n[INPUT]\nKeyOverlay=0,0,0,0\n");
            Text("ReShadePreset.ini","Techniques="+recipe.ProviderTechnique+",DLSS5_Feed@DLSS5_Feed.fx\nTechniqueSorting="+recipe.ProviderTechnique+",DLSS5_Feed@DLSS5_Feed.fx\n");
            // Do not replace a pre-existing user's ReShade configuration in this first adapter.
            var root=Path.GetDirectoryName(game.Executable)!;
            if(new[]{"ReShade.ini","ReShadePreset.ini","dlss5-feed.cfg","dxgi.dll","d3d11.dll","d3d12.dll"}.Any(f=>File.Exists(Path.Combine(root,f))))throw new IOException("Modificación previa sin compatibilidad revisada");
            var ownedGame=game with{ComponentsFingerprint=Dlss5GameAnalyzer.ComponentFingerprint(root,payload.Keys)};
            var state=new Dlss5Preparation(ownedGame,gpu.Driver!,recipe.Id,Fingerprint(ownedGame,gpu,recipe),payload,Arguments:arguments??"");
            File.WriteAllText(Path.Combine(stage,"preparation-plan.json"),JsonSerializer.Serialize(state));
            try{ExperimentalGameFileTransaction.Prepare(root,directory,payload,true);File.WriteAllText(Path.Combine(directory,"preparation.json"),JsonSerializer.Serialize(state));}
            catch{if(File.Exists(Path.Combine(directory,"manifest.json")))Restore(game.Executable);
                else if(System.IO.Directory.Exists(directory))System.IO.Directory.Move(directory,directory+"-restored-"+Guid.NewGuid().ToString("N"));throw;}
        }
        finally
        {
            // Stage sources are kept while their transaction exists, including interrupted recovery.
            if(!Directory.Exists(directory)&&Directory.Exists(stage))System.IO.Directory.Move(stage,stage+"-restored-"+Guid.NewGuid().ToString("N"));
        }
    }
    internal void WriteMode(string executable,bool enabled)
    {
        var state=Read(executable)??throw new IOException("Preparación ausente");var manifest=Manifest(executable);
        var entry=manifest.Files.Single(f=>f.RelativePath=="dlss5-feed.cfg");var target=Path.Combine(manifest.Root,entry.RelativePath);
        if(Dlss5GameAnalyzer.Hash(target)!=entry.PreparedHash)throw new IOException("La configuración cambió fuera de SYNCORE");
        var text=File.ReadAllText(target);var previous=enabled?"mode=0":"mode=2";var next=enabled?"mode=2":"mode=0";
        if(!text.Contains(previous+"\n",StringComparison.Ordinal))return;
        var updated=text.Replace(previous+"\n",next+"\n",StringComparison.Ordinal);var partial=target+".syncore-partial";
        try
        {
            File.WriteAllText(partial,updated,new UTF8Encoding(false));var digest=Dlss5GameAnalyzer.Hash(partial);
            // Durable authorization for an interrupted rename, before changing the file.
            File.WriteAllText(Path.Combine(DirectoryFor(executable),"config-intent.json"),JsonSerializer.Serialize(new{Previous=entry.PreparedHash,Next=digest,Content=updated}));
            File.Move(partial,target,true);
            SaveManifest(executable,manifest with{Files=manifest.Files.Select(f=>f.RelativePath==entry.RelativePath?f with{PreparedHash=digest}:f).ToArray()});
            File.Delete(Path.Combine(DirectoryFor(executable),"config-intent.json"));
        }
        finally{if(File.Exists(partial))File.Delete(partial);}
    }
    internal void MarkRestore(string executable)
    {var state=Read(executable);if(state is not null)File.WriteAllText(Path.Combine(DirectoryFor(executable),"preparation.json"),JsonSerializer.Serialize(state with{RestorePending=true}));}
    internal void Restore(string executable)
    {
        var directory=DirectoryFor(executable);if(!Directory.Exists(directory))return;RepairOwnIntent(executable);
        Manifest(executable);ExperimentalGameFileTransaction.Restore(directory);System.IO.Directory.Move(directory,directory+"-restored-"+Guid.NewGuid().ToString("N"));
    }
    internal void RepairOwnIntent(string executable)
    {
        var intent=Path.Combine(DirectoryFor(executable),"config-intent.json");if(!File.Exists(intent))return;
        using var data=JsonDocument.Parse(File.ReadAllText(intent));var previous=data.RootElement.GetProperty("Previous").GetString();var next=data.RootElement.GetProperty("Next").GetString();
        var manifest=Manifest(executable);var path=Path.Combine(manifest.Root,"dlss5-feed.cfg");var actual=Dlss5GameAnalyzer.Hash(path);
        if(actual!=previous&&actual!=next)throw new IOException("Cambio desconocido durante recuperación de configuración");
        SaveManifest(executable,manifest with{Files=manifest.Files.Select(f=>f.RelativePath=="dlss5-feed.cfg"?f with{PreparedHash=actual}:f).ToArray()});File.Delete(intent);
    }
    private ExperimentalGameManifest Manifest(string executable)
    {
        var manifest=JsonSerializer.Deserialize<ExperimentalGameManifest>(File.ReadAllText(Path.Combine(DirectoryFor(executable),"manifest.json")))??throw new IOException("Registro inválido");
        if(!string.Equals(Path.GetFullPath(manifest.Root),Path.GetDirectoryName(Path.GetFullPath(executable)),StringComparison.OrdinalIgnoreCase))throw new IOException("Raíz de preparación distinta");
        return manifest;
    }
    private void SaveManifest(string executable,ExperimentalGameManifest manifest)
    {var path=Path.Combine(DirectoryFor(executable),"manifest.json");var partial=path+".partial";File.WriteAllText(partial,JsonSerializer.Serialize(manifest));File.Move(partial,path,true);}
    internal IEnumerable<Dlss5Preparation> Pending()=>System.IO.Directory.Exists(cache)?System.IO.Directory.EnumerateDirectories(cache).Where(d=>!Path.GetFileName(d).Contains("-restored-")&&File.Exists(Path.Combine(d,"preparation.json"))).Select(d=>JsonSerializer.Deserialize<Dlss5Preparation>(File.ReadAllText(Path.Combine(d,"preparation.json")))!).ToArray():[];
    internal void RecoverInterrupted()
    {
        if(!System.IO.Directory.Exists(cache))return;
        foreach(var stage in System.IO.Directory.EnumerateDirectories(cache,"*-stage"))
        {
            var plan=Path.Combine(stage,"preparation-plan.json");if(!File.Exists(plan))continue;
            var state=JsonSerializer.Deserialize<Dlss5Preparation>(File.ReadAllText(plan))??throw new IOException("Plan de recuperación inválido");
            if(stage!=DirectoryFor(state.Game.Executable)+"-stage")throw new IOException("Identidad de recuperación distinta");
            var directory=DirectoryFor(state.Game.Executable);if(!System.IO.Directory.Exists(directory)||File.Exists(Path.Combine(directory,"preparation.json")))continue;
            if(HasProcess(state.Game.Executable))continue;
            if(File.Exists(Path.Combine(directory,"manifest.json")))Restore(state.Game.Executable);
            else System.IO.Directory.Move(directory,directory+"-restored-"+Guid.NewGuid().ToString("N"));
        }
    }
    internal static bool HasProcess(string executable)=>System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)).Any(p=>{using(p){try{return !p.HasExited&&string.Equals(p.MainModule?.FileName,executable,StringComparison.OrdinalIgnoreCase);}catch{return true;}}});
}
