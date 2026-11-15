using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Infrastructure;

namespace SynCore.Infrastructure.Tests;

internal enum ImmediateParentValidation { Valid, MissingParent, CorruptParent, InvalidRevisionOrChain, InvalidPackage }
internal sealed record PreCasState(string Current,string Previous,long Sequence);
internal sealed record PreCasParent(string Revision,string? Parent,string PackageId,string PackageHash,long PackageSize,IReadOnlyDictionary<string,string> Properties);
internal interface IDeferredImmediateParentSource
{
    Task<PreCasState> ReadStateAsync(string stateId,CancellationToken ct);
    Task<PreCasParent?> ReadParentAsync(string revision,CancellationToken ct);
    Task<byte[]?> ReadPackageAsync(string packageId,CancellationToken ct);
    bool PreparedRevisionExists(string revision);
}
internal sealed record ImmediateParentPublishResult(ImmediateParentValidation Validation,bool Published);

internal sealed class DeferredImmediateParentCasGuard(IDeferredImmediateParentSource source,IGoogleDriveCasApi cas,IReadOnlyDictionary<string,string> requiredProperties)
{
    public async Task<ImmediateParentPublishResult> PublishAsync(string stateId,string expectedCurrent,string preparedRevision,byte[] candidate,IReadOnlyDictionary<string,string> stateProperties,Func<CancellationToken,Task>? beforeValidation=null,CancellationToken ct=default)
    {
        if(!source.PreparedRevisionExists(preparedRevision))throw new InvalidOperationException("prepared revision missing");
        var state=await source.ReadStateAsync(stateId,ct);var etag=await cas.ReadETagAsync(stateId,ct);
        if(beforeValidation is not null)await beforeValidation(ct);
        var validation=await ValidateAsync(state,expectedCurrent,ct);if(validation!=ImmediateParentValidation.Valid)return new(validation,false);
        await cas.WriteConditionalAsync(stateId,candidate,stateProperties,etag,ct);return new(validation,true);
    }
    private async Task<ImmediateParentValidation> ValidateAsync(PreCasState state,string expected,CancellationToken ct)
    {
        if(state.Current!=expected)return ImmediateParentValidation.InvalidRevisionOrChain;
        var parent=await source.ReadParentAsync(expected,ct);if(parent is null)return ImmediateParentValidation.MissingParent;
        if(parent.Revision!=expected||parent.Parent!=state.Previous)return ImmediateParentValidation.InvalidRevisionOrChain;
        if(requiredProperties.Any(x=>parent.Properties.GetValueOrDefault(x.Key)!=x.Value))return ImmediateParentValidation.CorruptParent;
        var package=await source.ReadPackageAsync(parent.PackageId,ct);if(package is null||package.LongLength!=parent.PackageSize||Convert.ToHexString(SHA256.HashData(package))!=parent.PackageHash)return ImmediateParentValidation.InvalidPackage;
        return ImmediateParentValidation.Valid;
    }
}
