using System.IO;
using System.Text.Json;
using System.Runtime.CompilerServices;

namespace SynCore.App.Services;

internal sealed record ConsoleFileEntry(string Path,string Name,bool Directory,string Kind,long? Bytes=null)
{
    public string Glyph=>Directory?"\uE8B7":"\uE7C3";
    public string Detail=>Directory?Kind:Bytes is {} size?$"{Kind} · {size:N0} bytes":Kind;
}
internal sealed class ConsoleBrowserPreferences
{
    public string? LastLocation {get;set;}
    public List<string> Favorites {get;set;}=[];
    public List<string> Recent {get;set;}=[];
    public bool Grid {get;set;}=true;
    public bool Descending {get;set;}
}
// Enumeration is nonrecursive and cancellable. No execution, mutation or shell extension is used.
internal sealed class ConsoleFileBrowser
{
    private readonly string settings;
    private readonly SemaphoreSlim writes=new(1,1);
    internal ConsoleBrowserPreferences Preferences {get;private set;}=new();
    internal string? PersistenceError {get;private set;}
    internal ConsoleFileBrowser(string config)=>settings=System.IO.Path.Combine(config,"console-file-browser.json");
    internal async Task LoadAsync()
    {
        foreach(var p in new[]{settings,settings+".bak"})
        {
            try
            {
                if(!File.Exists(p))continue;
                var value=JsonSerializer.Deserialize<ConsoleBrowserPreferences>(await File.ReadAllTextAsync(p));
                if(value is null)continue;
                value.Favorites=(value.Favorites??[]).Where(System.IO.Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                value.Recent=(value.Recent??[]).Where(System.IO.Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
                Preferences=value;return;
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){PersistenceError="No se pudieron cargar las ubicaciones guardadas.";}
        }
    }
    internal async Task RememberAsync(string path)
    {
        Preferences.LastLocation=path;
        Preferences.Recent.RemoveAll(p=>string.Equals(p,path,StringComparison.OrdinalIgnoreCase));Preferences.Recent.Insert(0,path);
        if(Preferences.Recent.Count>20)Preferences.Recent.RemoveRange(20,Preferences.Recent.Count-20);
        await SaveAsync();
    }
    internal async Task ToggleFavoriteAsync(string path)
    {
        if(Preferences.Favorites.RemoveAll(p=>string.Equals(p,path,StringComparison.OrdinalIgnoreCase))==0)Preferences.Favorites.Add(path);
        await SaveAsync();
    }
    internal async Task SaveAsync()
    {
        await writes.WaitAsync();try
        {
            var json=JsonSerializer.Serialize(Preferences);await Task.Run(()=>
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(settings)!);
                File.WriteAllText(settings+".tmp",json);
                if(File.Exists(settings))File.Replace(settings+".tmp",settings,settings+".bak");else File.Move(settings+".tmp",settings);
            });PersistenceError=null;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){PersistenceError="No se pudieron guardar las ubicaciones; puedes seguir explorando.";}
        finally{writes.Release();}
    }
    internal static bool Compatible(string path)=>new[]{".exe",".lnk",".bat",".cmd"}.Contains(System.IO.Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
    // Installers, uninstallers, crash reporters and runtime setups that sit next to games.
    // Deliberately narrow: words such as "launcher" or "update" can name the file that starts a game.
    private static readonly string[] HelperTokens=["uninstall","unitycrashhandler","crashhandler","crashreport","crashpad","vcredist","vc_redist","redistributable","dxsetup","dxwebsetup","prereqsetup","ue4prereq","dotnetfx","oalinst"];
    internal static bool IsHelperProgram(string path)
    {
        var name=System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        return name is "setup" or "installer"||name.StartsWith("unins",StringComparison.Ordinal)||name.StartsWith("setup_",StringComparison.Ordinal)||name.StartsWith("setup-",StringComparison.Ordinal)
            ||HelperTokens.Any(token=>name.Contains(token,StringComparison.Ordinal));
    }
    internal static async IAsyncEnumerable<IReadOnlyList<ConsoleFileEntry>> EnumerateAsync(string path,bool foldersOnly,[EnumeratorCancellation]CancellationToken ct=default)
    {
        // A bounded channel prevents a fast disk from flooding the dispatcher.
        var channel=System.Threading.Channels.Channel.CreateBounded<IReadOnlyList<ConsoleFileEntry>>(2);
        var producer=Task.Run(async()=>
        {
            try
            {
                var batch=new List<ConsoleFileEntry>(128);
                foreach(var entry in System.IO.Directory.EnumerateFileSystemEntries(path))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var attributes=File.GetAttributes(entry);var directory=(attributes&FileAttributes.Directory)!=0;
                        if(!directory&&(foldersOnly||!Compatible(entry)))continue;
                        long? bytes=null;if(!directory)try{bytes=new FileInfo(entry).Length;}catch(IOException){}catch(UnauthorizedAccessException){}
                        batch.Add(new(entry,System.IO.Path.GetFileName(entry),directory,directory?"Carpeta":System.IO.Path.GetExtension(entry).TrimStart('.').ToUpperInvariant(),bytes));
                    }
                    catch(Exception e)when(e is IOException or UnauthorizedAccessException){continue;}
                    if(batch.Count<128)continue;
                    await channel.Writer.WriteAsync(batch.ToArray(),ct);batch.Clear();
                }
                if(batch.Count>0)await channel.Writer.WriteAsync(batch.ToArray(),ct);
                channel.Writer.TryComplete();
            }
            catch(Exception e){channel.Writer.TryComplete(e);}
        },CancellationToken.None);
        try{await foreach(var batch in channel.Reader.ReadAllAsync(ct))yield return batch;}
        finally{if(ct.IsCancellationRequested)channel.Writer.TryComplete();if(producer.IsCompleted)await producer;}
    }
    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id,uint flags,nint token,out nint path);
    private static string Downloads()
    {
        var id=new Guid("374DE290-123F-4565-9164-39C4925E467B");nint path=0;
        try{return SHGetKnownFolderPath(in id,0,0,out path)==0?System.Runtime.InteropServices.Marshal.PtrToStringUni(path)??"":"";}
        finally{if(path!=0)System.Runtime.InteropServices.Marshal.FreeCoTaskMem(path);}
    }
    internal static IReadOnlyList<ConsoleFileEntry> Locations(int section,ConsoleBrowserPreferences preferences)
    {
        var entries=new List<ConsoleFileEntry>();
        if(section==0)
        {
            foreach(var drive in DriveInfo.GetDrives())
            {
                var label=drive.Name;try{if(drive.IsReady)label+=$"  {drive.VolumeLabel}";}catch(IOException){}catch(UnauthorizedAccessException){}
                entries.Add(new(drive.Name,label,true,"Unidad"));
            }
            foreach(var (path,name) in new[]{(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"Escritorio"),(Downloads(),"Descargas"),(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Documentos")})
                if(!string.IsNullOrWhiteSpace(path))entries.Add(new(path,name,true,"Acceso rápido"));
        }
        else foreach(var path in section==1?preferences.Favorites:preferences.Recent)entries.Add(new(path,System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path)) is {Length:>0} name?name:path,true,section==1?"Favorito":"Reciente"));
        return entries;
    }
}
