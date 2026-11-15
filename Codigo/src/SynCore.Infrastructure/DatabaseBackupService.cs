using System.Security.Cryptography;

namespace SynCore.Infrastructure;

public interface IDatabaseBackupService
{
    string CreateVerifiedCopy(string sourcePath,string destinationDirectory);
}

public sealed class DatabaseBackupService : IDatabaseBackupService
{
    public string CreateVerifiedCopy(string sourcePath,string destinationDirectory)
    {
        if(!File.Exists(sourcePath))throw new FileNotFoundException("No existe la base que debe respaldarse.",sourcePath);
        Directory.CreateDirectory(destinationDirectory);
        var stamp=DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
        var destination=Path.Combine(destinationDirectory,$"gamesynchub_pre_v0.3.0_{stamp}.db");
        for(var suffix=1;File.Exists(destination);suffix++)destination=Path.Combine(destinationDirectory,$"gamesynchub_pre_v0.3.0_{stamp}_{suffix}.db");
        File.Copy(sourcePath,destination,false);
        if(!File.Exists(destination)||new FileInfo(destination).Length!=new FileInfo(sourcePath).Length||!SHA256.HashData(File.ReadAllBytes(sourcePath)).AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(destination))))
        {
            if(File.Exists(destination))File.Delete(destination);
            throw new IOException("La copia preventiva de la base no pudo verificarse.");
        }
        return destination;
    }
}

public sealed record SaveProfileConsolidation(Guid? GameId,Guid? DeviceId,string PortablePath,int Removed,Guid CorrelationId);
