using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class SaveHealthFileSystem:ISaveHealthFileSystem
{
    public bool DirectoryExists(string path)=>Directory.Exists(path);
    public SavePathEntryKind GetEntryKind(string path)
    {
        try
        {
            var attributes=File.GetAttributes(path);
            if((attributes&FileAttributes.ReparsePoint)!=0)return SavePathEntryKind.ReparsePoint;
            return (attributes&FileAttributes.Directory)!=0?SavePathEntryKind.Directory:SavePathEntryKind.Other;
        }
        catch(FileNotFoundException){return SavePathEntryKind.Missing;}
        catch(DirectoryNotFoundException){return SavePathEntryKind.Missing;}
        catch{return SavePathEntryKind.Inaccessible;}
    }
    public string? GetReparseTarget(string path){try{var value=WindowsJunctionApi.Read(path);return value.Tag==WindowsJunctionService.MountPointReparseTag?value.Target:null;}catch{return null;}}
}

public sealed class SafeJunctionRepairPlatform:ISafeJunctionRepairPlatform
{
    public Task<SafeSaveRepairResult> RecreateAsync(string savePath,string saveCachePath,SaveHealthRepairKind kind,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var source=Normalize(savePath);var target=Normalize(saveCachePath);if(!Directory.Exists(target))return Result(false,"No se encuentra el SaveCache; no se modificó nada.");
            if(kind==SaveHealthRepairKind.MissingJunction&&!EnsureMissingParents(source))return Result(false,"No se pudieron reconstruir de forma segura las carpetas padre de la partida.");
            if(kind!=SaveHealthRepairKind.MissingJunction&&!Directory.Exists(Path.GetDirectoryName(source)!))return Result(false,"La carpeta contenedora de la partida no existe; no se modificó nada.");
            var exists=EntryExists(source);
            if(kind==SaveHealthRepairKind.MissingJunction&&exists)return Result(false,"La ruta de partidas ya existe; no se modificó nada.");
            if(kind==SaveHealthRepairKind.BrokenJunction)
            {
                if(!exists||(File.GetAttributes(source)&FileAttributes.ReparsePoint)==0)return Result(false,"La ruta ya no es el junction roto esperado; no se modificó nada.");var info=WindowsJunctionApi.Read(source);if(info.Tag!=WindowsJunctionService.MountPointReparseTag||!Same(info.Target,target))return Result(false,"El destino del junction no coincide inequívocamente con el SaveCache; no se modificó nada.");WindowsJunctionApi.DeleteExpected(source,target);
            }
            WindowsJunctionApi.Create(source,target);var verified=WindowsJunctionApi.Read(source);if(verified.Tag!=WindowsJunctionService.MountPointReparseTag||!Same(verified.Target,target))return Result(false,"El junction no pudo verificarse después de recrearlo.");return Result(true,"Junction recreado y verificado sin modificar el contenido del SaveCache.");
        }
        catch(Exception ex){return Result(false,"La reparación se detuvo de forma segura: "+ex.Message);}
    }
    private static bool EnsureMissingParents(string source)
    {
        var parent=Path.GetDirectoryName(source);if(string.IsNullOrWhiteSpace(parent))return false;
        var missing=new Stack<string>();
        while(!string.IsNullOrWhiteSpace(parent)&&!Directory.Exists(parent)){if(File.Exists(parent))return false;missing.Push(parent);var next=Path.GetDirectoryName(parent);if(string.Equals(next,parent,StringComparison.OrdinalIgnoreCase))break;parent=next;}
        if(string.IsNullOrWhiteSpace(parent)||!Directory.Exists(parent))return false;
        foreach(var path in missing)
        {
            var attributes=File.GetAttributes(parent);
            if((attributes&FileAttributes.ReparsePoint)!=0)return false;
            Directory.CreateDirectory(path);parent=path;
        }
        return true;
    }
    private static Task<SafeSaveRepairResult> Result(bool success,string message)=>Task.FromResult(new SafeSaveRepairResult(success,message));private static bool EntryExists(string path){try{_=File.GetAttributes(path);return true;}catch{return false;}}private static string Normalize(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));private static bool Same(string left,string right)=>Normalize(left).Equals(Normalize(right),StringComparison.OrdinalIgnoreCase);
}
