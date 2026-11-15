using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

internal static class ManualRecoveryRouteManifest
{
    internal const string FileName="SYNCORE - Ruta de recuperación.json";
    private const string PropertyName="gshRecoveryPath";
    private sealed record Manifest(int Schema,Guid GameId,Guid SaveSetId,string? CurrentPackageId,string? PreviousPackageId,string PortablePath);

    internal static string Reference(string? path)
    {
        path??="";
        return Encoding.UTF8.GetByteCount(PropertyName)+Encoding.UTF8.GetByteCount(path)<=124
            ?path:"sha256:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    }
    internal static bool IsReference(string? value)=>value?.StartsWith("sha256:",StringComparison.Ordinal)==true;

    internal static Task WriteAsync(ManualRecoverySnapshot snapshot,string root,CancellationToken ct)
    {
        if(!IsReference(Reference(snapshot.PortablePath)))return Task.CompletedTask;
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new Manifest(1,snapshot.GameId,snapshot.SaveSetId,snapshot.CurrentPackageId,snapshot.PreviousPackageId,snapshot.PortablePath!));
        return File.WriteAllBytesAsync(Path.Combine(root,FileName),bytes,ct);
    }

    internal static string? Read(byte[] bytes,GoogleDriveItem root)
    {
        try
        {
            var manifest=JsonSerializer.Deserialize<Manifest>(bytes);
            if(manifest is null||manifest.Schema!=1||manifest.PortablePath is null
                ||manifest.GameId.ToString("N")!=root.AppProperties.GetValueOrDefault("gshGame")
                ||manifest.SaveSetId.ToString("N")!=root.AppProperties.GetValueOrDefault("gshSaveSet")
                ||(manifest.CurrentPackageId??"")!=root.AppProperties.GetValueOrDefault("gshCurrentPackage")
                ||(manifest.PreviousPackageId??"")!=root.AppProperties.GetValueOrDefault("gshPreviousPackage")
                ||Reference(manifest.PortablePath)!=root.AppProperties.GetValueOrDefault(PropertyName))return null;
            return manifest.PortablePath;
        }
        catch(JsonException){return null;}
    }
}
