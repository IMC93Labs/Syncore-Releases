using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class CloudPackageAutoRepairBackend(ICloudStateRepository repository,ICloudPackageRepairStore store):IRecoverableCorruptionRepairBackend,ICloudRepairAuthorizationEpoch,IRecoverableCorruptionSourceEvidence
{
    public Task<string> GetRepairAuthorizationEpochAsync(CancellationToken ct=default)=>store is ICloudRepairAuthorizationEpoch authorization?authorization.GetRepairAuthorizationEpochAsync(ct):Task.FromResult(string.Empty);
    public async Task<bool> IsTargetHealthyAsync(AutoRepairRequest request,CancellationToken ct=default)
    {
        var target=request.PackageTarget;if(target is null)return false;var actual=await store.InspectPackageAsync(target.GameId,target.PackageId,ct);return actual is not null&&actual.Size==target.ExpectedSize&&actual.Sha256==target.ExpectedSha256&&actual.Metadata.GetValueOrDefault("gshPackage")==target.PackageId&&actual.Metadata.GetValueOrDefault("gshGame")==target.GameId.ToString("N")&&actual.Metadata.GetValueOrDefault("gshSaveSet")==target.SaveSetId.ToString("N")&&actual.Metadata.GetValueOrDefault("gshSha256")==target.ExpectedSha256;
    }

    public async Task RepairFromSourceAsync(AutoRepairRequest request,AutoRepairSource source,CancellationToken ct=default)
    {
        var target=request.PackageTarget??throw new InvalidDataException("Falta la identidad física del package a reparar.");var package=await repository.GetPackageAsync(source.SourceId,ct)??throw new InvalidDataException("La fuente durable ya no existe.");if(package.LocalPath!=source.LocalPath||package.PackageHash!=source.ContentHash)throw new InvalidDataException("La fuente durable cambió desde la detección.");var result=await store.RepairCorruptPackageAsync(target,package,ct);if(result.Status is CloudPackageRepairStatus.StaleTarget or CloudPackageRepairStatus.Missing)throw new InvalidDataException("El target cambió o desapareció; no se sobrescribió.");
    }

    public async Task<IReadOnlyList<AutoRepairSource>> RefreshSourceEvidenceAsync(AutoRepairRequest request,CancellationToken ct=default)
    {
        var target=request.PackageTarget;if(target is null)return request.Sources;
        var package=await repository.GetPackageAsync(target.PackageId,ct);
        if(package is not{Verified:true}||package.GameId!=target.GameId||package.SaveSetId!=target.SaveSetId||package.PackageId!=target.PackageId
            ||package.Size!=target.ExpectedSize||!package.PackageHash.Equals(target.ExpectedSha256,StringComparison.OrdinalIgnoreCase)||!File.Exists(package.LocalPath))return request.Sources;
        var commit=await repository.GetCommitAsync(target.RevisionId,ct);var contentRevision=target.RevisionId;var alias=commit?.ContentCommitId is not null;
        if(alias)
        {
            if(string.IsNullOrWhiteSpace(commit!.ContentCommitId)||commit.CommitId!=target.RevisionId||commit.ParentCommitId!=target.ParentRevisionId||commit.GameId!=target.GameId||commit.SaveSetId!=target.SaveSetId
                ||commit.PackageId!=target.PackageId||!commit.PackageHash.Equals(target.ExpectedSha256,StringComparison.OrdinalIgnoreCase)||!commit.ManifestHash.Equals(package.ManifestHash,StringComparison.OrdinalIgnoreCase))return request.Sources;
            contentRevision=commit.ContentCommitId;
        }
        if(package.CommitId!=contentRevision)return request.Sources;
        var validation=await new SavePackageCodec().ValidateAsync(package.LocalPath,target.GameId,target.SaveSetId,ct);var manifest=validation.Manifest;
        // Alias parents describe the logical chain. The exact package SHA binds
        // the original physical manifest, whose parent can legitimately differ.
        if(validation.PackageSize!=target.ExpectedSize||!validation.PackageHash.Equals(target.ExpectedSha256,StringComparison.OrdinalIgnoreCase)
            ||manifest.PackageId!=target.PackageId||manifest.CommitId!=contentRevision||!alias&&manifest.ParentCommitId!=target.ParentRevisionId||manifest.ManifestHash!=package.ManifestHash)return request.Sources;
        var source=new AutoRepairSource(package.PackageId,request.Target,package.PackageHash,true,true,package.LocalPath);
        return request.Sources.Where(value=>value.SourceId!=source.SourceId||value.LocalPath!=source.LocalPath).Append(source).ToArray();
    }

    public Task<bool> ReauditAsync(AutoRepairRequest request,CancellationToken ct=default)=>Task.FromResult(true);
}
