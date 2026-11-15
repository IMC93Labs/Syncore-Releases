using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SynCore.Core;

namespace SynCore.Infrastructure;

internal static class ManualRecoveryMaterializer
{
    public static async Task<string> CreateAsync(ManualRecoverySnapshot snapshot,string stagingRoot,CancellationToken ct)
    {
        if(Directory.Exists(stagingRoot))Directory.Delete(stagingRoot,true);Directory.CreateDirectory(stagingRoot);
        var relative=RecoveryRelativePath(snapshot.PortableParent,snapshot.SaveFolderName);
        var current=await ResolvePayloadRootAsync(snapshot.CurrentSource,snapshot.VerifiedPayloadRoot,snapshot.SaveFolderName,ct);
        await CopyVerifiedAsync(current,Path.Combine(stagingRoot,relative),ct);
        if(!string.IsNullOrWhiteSpace(snapshot.PreviousSource))await CopyVerifiedAsync(await ResolvePayloadRootAsync(snapshot.PreviousSource,null,snapshot.SaveFolderName,ct),Path.Combine(stagingRoot,"Anterior",relative),ct);
        await CreateDocumentsAsync(stagingRoot,snapshot.Readme,snapshot.PortableParent,ct);
        await ManualRecoveryRouteManifest.WriteAsync(snapshot,stagingRoot,ct);
        return stagingRoot;
    }

    internal static async Task CreateDocumentsAsync(string root,string readme,string portableParent,CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root,"LEEME - Recuperación manual.txt"),readme,new UTF8Encoding(false),ct);
        CreatePortableShortcut(Path.Combine(root,"Abrir ubicación de restauración.lnk"),portableParent);
    }

    private static async Task CopyVerifiedAsync(string source,string target,CancellationToken ct)
    {
        if(!Directory.Exists(source))throw new DirectoryNotFoundException(source);Directory.CreateDirectory(target);
        foreach(var directory in Directory.EnumerateDirectories(source,"*",SearchOption.AllDirectories)){ct.ThrowIfCancellationRequested();Directory.CreateDirectory(Path.Combine(target,Path.GetRelativePath(source,directory)));}
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)){ct.ThrowIfCancellationRequested();var destination=Path.Combine(target,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(destination)!);await using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);await input.CopyToAsync(output,ct);await output.FlushAsync(ct);}
        var left=await HashTreeAsync(source,ct);var right=await HashTreeAsync(target,ct);if(!CryptographicOperations.FixedTimeEquals(left,right))throw new InvalidDataException("La copia de recuperación manual no superó la verificación SHA-256.");
    }

    // Old packages can contain a wrapper copied from the former parent SavePath.  A wrapper is
    // removed only when its payload is byte-identical to the verified current protected root; a
    // same-named folder alone is never enough to alter the recovery hierarchy.
    private static async Task<string> ResolvePayloadRootAsync(string extracted,string? verifiedRoot,string saveFolderName,CancellationToken ct)
    {
        extracted=Path.TrimEndingDirectorySeparator(Path.GetFullPath(extracted));
        if(string.IsNullOrWhiteSpace(verifiedRoot)||!Directory.Exists(verifiedRoot))return extracted;
        verifiedRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(verifiedRoot));
        if(await SameTreeAsync(extracted,verifiedRoot,ct))return extracted;
        var candidates=new List<string>();
        foreach(var directory in Directory.EnumerateDirectories(extracted,"*",SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if(!Path.GetFileName(directory).Equals(saveFolderName,StringComparison.OrdinalIgnoreCase))continue;
            if(await SameTreeAsync(directory,verifiedRoot,ct))candidates.Add(directory);
        }
        return candidates.Count==1?candidates[0]:extracted;
    }

    private static async Task<bool> SameTreeAsync(string left,string right,CancellationToken ct)
    {
        var leftHash=await HashTreeAsync(left,ct);var rightHash=await HashTreeAsync(right,ct);
        return CryptographicOperations.FixedTimeEquals(leftHash,rightHash);
    }

    internal static async Task<byte[]> HashTreeAsync(string root,CancellationToken ct)
    {
        using var aggregate=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).OrderBy(value=>Path.GetRelativePath(root,value),StringComparer.Ordinal)){ct.ThrowIfCancellationRequested();var relative=Path.GetRelativePath(root,file).Replace('\\','/');aggregate.AppendData(Encoding.UTF8.GetBytes(relative+"\n"));await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);var hash=await SHA256.HashDataAsync(stream,ct);aggregate.AppendData(hash);}return aggregate.GetHashAndReset();
    }

    private static void CreatePortableShortcut(string path,string portableParent)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("El acceso directo de recuperación requiere Windows.");var argument=ManualRecoveryDestination.ShortcutArguments(portableParent);
        var shellType=Type.GetTypeFromProgID("WScript.Shell",true)!;object? shell=null;object? shortcut=null;try{shell=Activator.CreateInstance(shellType);shortcut=shellType.InvokeMember("CreateShortcut",System.Reflection.BindingFlags.InvokeMethod,null,shell,[path]);var type=shortcut!.GetType();type.InvokeMember("TargetPath",System.Reflection.BindingFlags.SetProperty,null,shortcut,["%ComSpec%"]);type.InvokeMember("Arguments",System.Reflection.BindingFlags.SetProperty,null,shortcut,[argument]);type.InvokeMember("WindowStyle",System.Reflection.BindingFlags.SetProperty,null,shortcut,[7]);type.InvokeMember("Description",System.Reflection.BindingFlags.SetProperty,null,shortcut,["Abrir la ubicación donde restaurar la partida"]);type.InvokeMember("Save",System.Reflection.BindingFlags.InvokeMethod,null,shortcut,null);}catch(System.Reflection.TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}finally{if(shortcut is not null&&Marshal.IsComObject(shortcut))Marshal.FinalReleaseComObject(shortcut);if(shell is not null&&Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);}
    }
    internal static string RecoveryRelativePath(string portableParent,string saveFolderName)
    {
        var roots=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){{"%LOCALAPPDATA%","LocalAppData"},{"%APPDATA%","Roaming"},{"%LOCALLOW%","LocalLow"},{"%DOCUMENTS%","Documents"},{"%USERPROFILE%","UserProfile"},{"%PUBLIC%","Public"}};
        foreach(var pair in roots)
        {
            if(!portableParent.StartsWith(pair.Key+"\\",StringComparison.OrdinalIgnoreCase))continue;
            var suffix=portableParent[pair.Key.Length..].TrimStart('\\');
            if(string.IsNullOrWhiteSpace(suffix))break;
            return Path.Combine(pair.Value,Path.Combine(suffix.Split('\\',StringSplitOptions.RemoveEmptyEntries)),saveFolderName);
        }
        if(Path.IsPathFullyQualified(portableParent))
        {
            var full=Path.GetFullPath(portableParent);var root=Path.GetPathRoot(full)!;
            var prefix=root.StartsWith("\\\\",StringComparison.Ordinal)?"Network":"Drive_"+root[0];
            var parts=full[root.Length..].Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            return Path.Combine(new[]{prefix}.Concat(parts.Where(part=>part.Length>0)).Append(saveFolderName).ToArray());
        }
        return saveFolderName;
    }
}

internal static class ManualRecoveryDestination
{
    internal sealed record Roots(string Roaming,string Local,string LocalLow,string Documents,string UserProfile,string Public);

    public static string Resolve(string path)
    {
        var value=path.Trim();
        if(value.Equals("%PUBLIC%",StringComparison.OrdinalIgnoreCase)||value.StartsWith("%PUBLIC%\\",StringComparison.OrdinalIgnoreCase))return ExpandParent(value);
        if(PortableSavePath.IsSafe(value))return Path.TrimEndingDirectorySeparator(PortableSavePath.Expand(value));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(value)));
    }

    public static string ShortcutArguments(string portableParent)
    {
        if(portableParent.Contains('"')||!Path.IsPathFullyQualified(portableParent)&&!portableParent.StartsWith('%'))throw new InvalidDataException("Destino de restauración inválido.");
        return "/d /c start \"\" explorer.exe \""+portableParent+"\"";
    }

    public static string Normalize(string path,Roots? roots=null)
    {
        var full=Resolve(path);
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        roots??=new(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),local,
            Path.Combine(Path.GetDirectoryName(local)??local,"LocalLow"),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("PUBLIC")??Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments))??"");
        static string? Map(string value,string root,string token)
        {
            if(string.IsNullOrWhiteSpace(root))return null;
            root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if(value.Equals(root,StringComparison.OrdinalIgnoreCase))return token;
            return value.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)?token+value[root.Length..]:null;
        }
        var portable=Map(full,roots.Public,"%PUBLIC%")
            ??Map(full,roots.LocalLow,"%LOCALLOW%")
            ??Map(full,roots.Roaming,"%APPDATA%")
            ??Map(full,roots.Local,"%LOCALAPPDATA%")
            ??Map(full,Path.Combine(roots.UserProfile,"Documents"),@"%USERPROFILE%\Documents")
            ??Map(full,roots.Documents,"%DOCUMENTS%")
            ??Map(full,roots.UserProfile,"%USERPROFILE%");
        if(portable is not null)return portable;
        if(!Path.IsPathFullyQualified(full)||full.StartsWith("\\\\",StringComparison.Ordinal))throw new InvalidDataException("La ruta de partidas no tiene un destino local válido.");
        return full;
    }

    public static string ExpandParent(string parent)
    {
        if(parent.Equals("%PUBLIC%",StringComparison.OrdinalIgnoreCase)||parent.StartsWith("%PUBLIC%\\",StringComparison.OrdinalIgnoreCase))
        {
            var root=Environment.GetEnvironmentVariable("PUBLIC")??Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments));
            if(string.IsNullOrWhiteSpace(root))throw new InvalidDataException("No se puede resolver la carpeta pública de restauración.");
            return Path.GetFullPath(root+parent["%PUBLIC%".Length..]);
        }
        if(Path.IsPathFullyQualified(parent))return Path.GetFullPath(parent);
        throw new InvalidDataException("El destino de recuperación no es compatible.");
    }
}
