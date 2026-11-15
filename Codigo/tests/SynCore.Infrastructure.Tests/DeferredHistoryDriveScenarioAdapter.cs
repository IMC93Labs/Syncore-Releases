using System.Security.Cryptography;

namespace SynCore.Infrastructure.Tests;

internal enum DeferredAuditResult { Pending, Completed, CorruptCommit, CorruptPackage, MissingObject, InvalidMetadata }
public enum HistoryWatermarkValidation { Valid, Missing, Unreadable, AheadOfCurrent, RevisionNotFound, ChainMismatch }
internal sealed record DeferredRevision(string Id,string? Parent,string CommitId,string PackageId,string PackageHash,long PackageSize,IReadOnlyDictionary<string,string> Properties);
internal sealed record DeferredRemoteState(string Current,string Previous,string? HistoryAuditedThrough,bool AuditPending,DeferredAuditResult LastAudit);
internal interface IDeferredHistoryScenarioBackend
{
    Task<IReadOnlyList<DeferredRevision>> RevisionsAsync(CancellationToken ct=default); Task<DeferredRevision?> CommitAsync(string id,CancellationToken ct=default); Task<byte[]?> PackageAsync(string id,CancellationToken ct=default); Task<DeferredRemoteState> StateAsync(CancellationToken ct=default); Task WriteStateAsync(DeferredRemoteState state,CancellationToken ct=default);
}

internal sealed class DeferredHistoryDriveScenarioAdapter(IDeferredHistoryScenarioBackend backend,Guid probe,Guid game,Guid set,Func<DeferredRevision,CancellationToken,Task>? beforePackageRead=null)
{
    public async Task<DeferredRemoteState> ReadStateAsync()=>await backend.StateAsync();
    public async Task<DeferredAuditResult> RunDeferredHistoryAuditAsync(CancellationToken ct=default)
    {
        var state=await backend.StateAsync(ct); var revisions=await backend.RevisionsAsync(ct); var index=revisions.ToDictionary(x=>x.Id);
        foreach(var revision in revisions)
        {
            var commit=await backend.CommitAsync(revision.CommitId,ct);
            if(commit is null) return await Fail(DeferredAuditResult.MissingObject,state,ct);
            if(commit.Id!=revision.Id||commit.Parent!=revision.Parent) return await Fail(DeferredAuditResult.CorruptCommit,state,ct);
            if(!Valid(commit.Properties)) return await Fail(DeferredAuditResult.InvalidMetadata,state,ct);
            if(commit.Parent is not null && !index.ContainsKey(commit.Parent)) return await Fail(DeferredAuditResult.CorruptCommit,state,ct);
            if(beforePackageRead is not null)await beforePackageRead(commit,ct);var package=await backend.PackageAsync(commit.PackageId,ct);
            if(package is null) return await Fail(DeferredAuditResult.MissingObject,state,ct);
            if(package.Length!=commit.PackageSize||Convert.ToHexString(SHA256.HashData(package))!=commit.PackageHash) return await Fail(DeferredAuditResult.CorruptPackage,state,ct);
        }
        await backend.WriteStateAsync(state with { HistoryAuditedThrough=state.Current,AuditPending=false,LastAudit=DeferredAuditResult.Completed },ct); return DeferredAuditResult.Completed;
    }
    public async Task<bool> CanRunGcAsync()=>!(await backend.StateAsync()).AuditPending&&(await backend.StateAsync()).LastAudit==DeferredAuditResult.Completed;
    public async Task<HistoryWatermarkValidation> ValidateHistoryWatermarkAsync(string? raw=null,CancellationToken ct=default)
    {
        var state=await backend.StateAsync(ct);
        async Task<HistoryWatermarkValidation> Invalid(HistoryWatermarkValidation result){await backend.WriteStateAsync(state with{AuditPending=true,LastAudit=DeferredAuditResult.Pending},ct);return result;}
        var watermark=raw??state.HistoryAuditedThrough;
        if(string.IsNullOrWhiteSpace(watermark))return await Invalid(HistoryWatermarkValidation.Missing);
        if(!System.Text.RegularExpressions.Regex.IsMatch(watermark,"^[A-Za-z0-9+\\-]+$"))return await Invalid(HistoryWatermarkValidation.Unreadable);
        var revisions=(await backend.RevisionsAsync(ct)).ToDictionary(x=>x.Id);
        if(!revisions.ContainsKey(watermark))return await Invalid(Sequence(watermark)>Sequence(state.Current)?HistoryWatermarkValidation.AheadOfCurrent:HistoryWatermarkValidation.RevisionNotFound);
        var seen=new HashSet<string>();for(var id=state.Current;revisions.TryGetValue(id,out var revision)&&seen.Add(id);id=revision.Parent??"")if(id==watermark)return HistoryWatermarkValidation.Valid;
        return await Invalid(HistoryWatermarkValidation.ChainMismatch);
    }
    private static int Sequence(string value)=>value.StartsWith("N",StringComparison.Ordinal)&&int.TryParse(value.AsSpan(1),out var sequence)?sequence:int.MinValue;
    private bool Valid(IReadOnlyDictionary<string,string> p)=>p.GetValueOrDefault("DeferredChaos")=="true"&&p.GetValueOrDefault("ProbeId")==probe.ToString("N")&&p.GetValueOrDefault("GameId")==game.ToString("N")&&p.GetValueOrDefault("SaveSetId")==set.ToString("N");
    private async Task<DeferredAuditResult> Fail(DeferredAuditResult result,DeferredRemoteState state,CancellationToken ct){await backend.WriteStateAsync(state with {AuditPending=true,LastAudit=result},ct);return result;}
}

internal sealed class FakeDeferredHistoryScenario : IDeferredHistoryScenarioBackend
{
    private readonly Dictionary<string,DeferredRevision> commits=[]; private readonly Dictionary<string,byte[]> packages=[]; private readonly List<DeferredRevision> revisions=[]; private DeferredRemoteState state=null!;
    public Guid Probe {get;}=Guid.NewGuid(); public Guid Game {get;}=Guid.NewGuid(); public Guid SaveSet {get;}=Guid.NewGuid();
    public static FakeDeferredHistoryScenario Create(){var x=new FakeDeferredHistoryScenario();string? parent=null;foreach(var id in new[]{"N-2","N-1","N","N+1"}){var bytes=System.Text.Encoding.UTF8.GetBytes("package-"+id);var props=x.Props();var r=new DeferredRevision(id,parent,"commit-"+id,"package-"+id,Convert.ToHexString(SHA256.HashData(bytes)),bytes.Length,props);x.revisions.Add(r);x.commits[r.CommitId]=r;x.packages[r.PackageId]=bytes;parent=id;}x.state=new("N+1","N",null,true,DeferredAuditResult.Pending);return x;}
    public DeferredRevision Historical=>revisions[0]; public void CorruptCommit(){var r=Historical;commits[r.CommitId]=r with { Parent="wrong"};} public void BreakChain(){var r=revisions[1];revisions[1]=r with{Parent="detached"};commits[r.CommitId]=revisions[1];} public void CorruptPackage(){var r=Historical;packages[r.PackageId]=new byte[]{1,2,3};} public void CorruptPackageSameSize(){var r=Historical;var bytes=packages[r.PackageId].ToArray();bytes[0]^=0xFF;packages[r.PackageId]=bytes;} public void RemovePackage(){packages.Remove(Historical.PackageId);} public void InvalidMetadata(){var r=Historical;commits[r.CommitId]=r with { Properties=new Dictionary<string,string>{{"DeferredChaos","true"}}};}
    public void MutateHistoricalHash(){var r=Historical;commits[r.CommitId]=r with{PackageHash=new string('0',64)};} public void MutateHistoricalSize(){var r=Historical;commits[r.CommitId]=r with{PackageSize=r.PackageSize+1};} public void MutateHistoricalParent(){var r=Historical;commits[r.CommitId]=r with{Parent="wrong"};} public void MutateHistoricalGame()=>MutateProperty("GameId"); public void MutateHistoricalSaveSet()=>MutateProperty("SaveSetId"); public void MutateHistoricalRevision(){var r=Historical;commits[r.CommitId]=r with{Id="wrong-revision"};} private void MutateProperty(string key){var r=Historical;var changed=new Dictionary<string,string>(r.Properties){[key]=Guid.NewGuid().ToString("N")};commits[r.CommitId]=r with{Properties=changed};}
    public void Repair(){var r=Historical;var bytes=System.Text.Encoding.UTF8.GetBytes("package-"+r.Id);commits[r.CommitId]=r;packages[r.PackageId]=bytes;}
    public Task<IReadOnlyList<DeferredRevision>> RevisionsAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<DeferredRevision>>(revisions); public Task<DeferredRevision?> CommitAsync(string id,CancellationToken ct=default)=>Task.FromResult(commits.GetValueOrDefault(id)); public Task<byte[]?> PackageAsync(string id,CancellationToken ct=default)=>Task.FromResult(packages.TryGetValue(id,out var b)?b:null); public Task<DeferredRemoteState> StateAsync(CancellationToken ct=default)=>Task.FromResult(state); public Task WriteStateAsync(DeferredRemoteState value,CancellationToken ct=default){state=value;return Task.CompletedTask;}
    private Dictionary<string,string> Props()=>new(){{"DeferredChaos","true"},{"ProbeId",Probe.ToString("N")},{"GameId",Game.ToString("N")},{"SaveSetId",SaveSet.ToString("N")}};
}
