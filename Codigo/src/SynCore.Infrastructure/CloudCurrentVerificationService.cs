using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record CloudCurrentVerificationResult(Guid GameId,string GameName,bool Verified,string Message);

public sealed class CloudCurrentVerificationService(
    ICloudStateRepository repository,IImmutableCloudStore remote,SavePackageCodec packages,
    IGameRepository games,AppPaths paths)
{
    public async Task<IReadOnlyList<CloudCurrentVerificationResult>> VerifyPendingAsync(CancellationToken ct=default)
    {
        var results=new List<CloudCurrentVerificationResult>();
        foreach(var set in (await repository.GetSaveSetsAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId&&value.State==CloudEngineState.Synced&&value.RemoteProtocolVersion==RemoteProtocolVersion.ResilientPackageV2&&value.ResilientActivationVerified&&!string.IsNullOrWhiteSpace(value.CurrentCommitId)&&!string.IsNullOrWhiteSpace(value.CurrentPackageId)))
        {
            var game=await games.GetAsync(set.GameId,ct);
            if(game is null||game.IsRemovedFromLibrary)continue;
            try
            {
                var existing=await repository.GetPackageAsync(set.CurrentPackageId!,ct);
                if(existing is {Verified:true}&&existing.GameId==set.GameId&&existing.SaveSetId==set.Id&&File.Exists(existing.LocalPath))
                {
                    var cached=await TryValidateAsync(existing.LocalPath,set,ct);
                    if(cached is not null&&cached.Manifest.PackageId==set.CurrentPackageId&&cached.PackageHash.Equals(existing.PackageHash,StringComparison.OrdinalIgnoreCase)&&cached.Manifest.ManifestHash.Equals(existing.ManifestHash,StringComparison.OrdinalIgnoreCase))continue;
                    existing.Verified=false;await repository.UpsertPackageAsync(existing,ct);
                }
                results.Add(await VerifyAsync(set,game.Name,ct));
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception error){results.Add(new(set.GameId,game.Name,false,error.Message));}
        }
        return results;
    }

    private async Task<CloudCurrentVerificationResult> VerifyAsync(GameSaveSet set,string gameName,CancellationToken ct)
    {
        var current=await remote.ReadStateAsync(set.GameId,ct);
        if(current is null)return Failed("No existe estado remoto; revisar la copia en Google Drive.");
        if(current.GameId!=set.GameId||current.SaveSetId!=set.Id||current.CurrentCommitId!=set.CurrentCommitId||current.CurrentPackageId!=set.CurrentPackageId)
            return Failed("El Current remoto no coincide con el estado local; revisar antes de sincronizar.");
        var commit=(await remote.ListCommitsAsync(set.GameId,ct)).SingleOrDefault(value=>value.CommitId==set.CurrentCommitId);
        if(commit is null)return Failed("Falta el commit remoto del paquete Current.");
        if(commit.GameId!=set.GameId||commit.SaveSetId!=set.Id||commit.PackageId!=set.CurrentPackageId||string.IsNullOrWhiteSpace(commit.PackageHash)||string.IsNullOrWhiteSpace(commit.ManifestHash))
            return Failed("La identidad del commit remoto no coincide con el juego y paquete local.");

        Directory.CreateDirectory(paths.CloudPackageDirectory);
        var destination=Path.Combine(paths.CloudPackageDirectory,set.CurrentPackageId!+".gshpack");
        if(Path.GetFileName(destination)!=set.CurrentPackageId+".gshpack")return Failed("Identificador de paquete no válido.");
        var temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            var validation=await TryValidateAsync(destination,set,ct);
            var source=destination;
            if(validation is null||!Matches(validation))
            {
                await using(var input=await remote.OpenPackageAsync(set.GameId,set.CurrentPackageId!,ct))
                await using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough))
                {await input.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);}
                source=temporary;
                validation=await packages.ValidateAsync(temporary,set.GameId,set.Id,ct);
            }
            if(!Matches(validation))
                return Failed("La integridad o identidad del paquete no coincide con el commit remoto.");
            var latest=await repository.GetSaveSetAsync(set.GameId,paths.CurrentDeviceId,ct);
            if(latest is null||latest.Id!=set.Id||latest.CurrentCommitId!=set.CurrentCommitId||latest.CurrentPackageId!=set.CurrentPackageId||latest.State!=CloudEngineState.Synced)
                return Failed("El estado local cambió durante la comprobación; volver a verificar.");
            var confirmed=await remote.ReadStateAsync(set.GameId,ct);
            if(confirmed is null||confirmed.GameId!=set.GameId||confirmed.SaveSetId!=set.Id||confirmed.CurrentCommitId!=set.CurrentCommitId||confirmed.CurrentPackageId!=set.CurrentPackageId)
                return Failed("El Current remoto cambió durante la comprobación; volver a verificar.");
            if(source==temporary)
            {
                try{File.Move(temporary,destination);}
                catch(IOException)when(File.Exists(destination))
                {
                    var winner=await TryValidateAsync(destination,set,ct);
                    if(winner is null||!Matches(winner))
                        File.Replace(temporary,destination,destination+".rejected-"+Guid.NewGuid().ToString("N"),true);
                }
            }
            await repository.UpsertCommitAsync(commit,ct);
            await repository.UpsertPackageAsync(new SavePackageRecord{PackageId=validation.Manifest.PackageId,SaveSetId=set.Id,GameId=set.GameId,DeviceId=validation.Manifest.DeviceId,OperationId=validation.Manifest.OperationId,CommitId=set.CurrentCommitId!,LocalPath=destination,PackageHash=validation.PackageHash,ManifestHash=validation.Manifest.ManifestHash,Size=validation.PackageSize,Verified=true,CreatedUtc=validation.Manifest.CreatedUtc},ct);
            return new(set.GameId,gameName,true,"Paquete Current remoto y local verificados.");
            bool Matches(SavePackageValidation value)=>value.Manifest.CommitId==(commit.ContentCommitId??commit.CommitId)&&value.Manifest.PackageId==set.CurrentPackageId&&value.PackageHash.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase)&&value.Manifest.ManifestHash.Equals(commit.ManifestHash,StringComparison.OrdinalIgnoreCase);
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
        CloudCurrentVerificationResult Failed(string message)=>new(set.GameId,gameName,false,message);
    }

    private async Task<SavePackageValidation?> TryValidateAsync(string path,GameSaveSet set,CancellationToken ct)
    {
        try{return await packages.ValidateAsync(path,set.GameId,set.Id,ct);}
        catch(Exception error)when(error is InvalidDataException or System.Text.Json.JsonException or FileNotFoundException or DirectoryNotFoundException){return null;}
    }
}
