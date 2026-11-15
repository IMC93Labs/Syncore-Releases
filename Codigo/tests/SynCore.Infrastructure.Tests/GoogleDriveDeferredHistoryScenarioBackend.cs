using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Infrastructure;

namespace SynCore.Infrastructure.Tests;

internal sealed class GoogleDriveDeferredHistoryScenarioBackend : IDeferredHistoryScenarioBackend
{
    private readonly IGoogleDriveApi api; private readonly string root; private readonly Dictionary<string,string> props; private string? stateId;
    private sealed record CommitBody(string Id,string? Parent,string PackageId,string PackageHash,long PackageSize);
    private GoogleDriveDeferredHistoryScenarioBackend(IGoogleDriveApi api,string root,Dictionary<string,string> props){this.api=api;this.root=root;this.props=props;}
    public static async Task<GoogleDriveDeferredHistoryScenarioBackend> CreateAsync(IGoogleDriveApi api,string parent,Guid probe,Guid game,Guid set,string local,CancellationToken ct=default)
    {
        var p=new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",probe.ToString("N")},{"GameId",game.ToString("N")},{"SaveSetId",set.ToString("N")}};var root=await api.CreateFolderAsync(parent,"SYNCORE-DEFERRED-HISTORY-PROBE-"+probe.ToString("N"),p,ct);var x=new GoogleDriveDeferredHistoryScenarioBackend(api,root.Id,p);Directory.CreateDirectory(local);string? parentId=null;
        foreach(var id in new[]{"N-2","N-1","N","N+1"}){var bytes=System.Text.Encoding.UTF8.GetBytes("deferred-history-"+id);var path=Path.Combine(local,id+".bin");await File.WriteAllBytesAsync(path,bytes,ct);var pkg=await api.UploadAsync(new(Guid.NewGuid(),root.Id,"package-"+id,path,"application/octet-stream",new Dictionary<string,string>(p){{"Type","package"},{"RevisionId",id}}),ct);var body=new CommitBody(id,parentId,pkg.Id,Convert.ToHexString(SHA256.HashData(bytes)),bytes.Length);var commitPath=Path.Combine(local,id+".json");await File.WriteAllBytesAsync(commitPath,JsonSerializer.SerializeToUtf8Bytes(body),ct);await api.UploadAsync(new(Guid.NewGuid(),root.Id,"commit-"+id,commitPath,"application/json",new Dictionary<string,string>(p){{"Type","commit"},{"RevisionId",id}}),ct);parentId=id;}
        var state=new DeferredRemoteState("N+1","N",null,true,DeferredAuditResult.Pending);var statePath=Path.Combine(local,"state.json");await File.WriteAllBytesAsync(statePath,JsonSerializer.SerializeToUtf8Bytes(state),ct);x.stateId=(await api.UploadAsync(new(Guid.NewGuid(),root.Id,"state",statePath,"application/json",new Dictionary<string,string>(p){{"Type","state"}}),ct)).Id;return x;
    }
    public static async Task<GoogleDriveDeferredHistoryScenarioBackend> DiscoverAsync(IGoogleDriveApi api,string parent,Guid probe,Guid game,Guid set,CancellationToken ct=default){var p=new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",probe.ToString("N")},{"GameId",game.ToString("N")},{"SaveSetId",set.ToString("N")}};var root=(await api.ListAsync(parent,p,ct)).Single(x=>x.MimeType=="application/vnd.google-apps.folder");var x=new GoogleDriveDeferredHistoryScenarioBackend(api,root.Id,p);x.stateId=(await x.Children(ct)).Single(x=>x.AppProperties.GetValueOrDefault("Type")=="state").Id;return x;}
    private async Task<IReadOnlyList<GoogleDriveItem>> Children(CancellationToken ct)=>await api.ListAsync(root,new Dictionary<string,string>(),ct);
    public async Task<IReadOnlyList<DeferredRevision>> RevisionsAsync(CancellationToken ct=default){var items=(await Children(ct)).Where(x=>x.AppProperties.GetValueOrDefault("Type")=="commit").ToArray();var list=new List<DeferredRevision>();foreach(var i in items){try{var b=JsonSerializer.Deserialize<CommitBody>(await api.DownloadAsync(i.Id,ct))!;list.Add(new(b.Id,b.Parent,i.Id,b.PackageId,b.PackageHash,b.PackageSize,i.AppProperties));}catch(JsonException){var id=i.AppProperties.GetValueOrDefault("RevisionId")??"CORRUPT-"+i.Id;list.Add(new(id,"__corrupt__",i.Id,"",String.Empty,-1,i.AppProperties));}}return list.OrderBy(x=>x.Id).ToArray();}
    public async Task<DeferredRevision?> CommitAsync(string id,CancellationToken ct=default)=> (await RevisionsAsync(ct)).SingleOrDefault(x=>x.CommitId==id);
    public async Task<byte[]?> PackageAsync(string id,CancellationToken ct=default){try{var item=await api.GetAsync(id,ct);return item is null||item.Trashed?null:await api.DownloadAsync(id,ct);}catch{return null;}}
    public async Task<DeferredRemoteState> StateAsync(CancellationToken ct=default)=>JsonSerializer.Deserialize<DeferredRemoteState>(await api.DownloadAsync(stateId!,ct))!;
    public async Task WriteStateAsync(DeferredRemoteState state,CancellationToken ct=default)=>await api.UpdateContentAsync(stateId!,JsonSerializer.SerializeToUtf8Bytes(state),"application/json",null,ct);
    public async Task<PreCasState> ReadPreCasStateAsync(CancellationToken ct=default){var value=await StateAsync(ct);return new(value.Current,value.Previous,0);}
    public async Task<PreCasParent?> ReadPreCasParentAsync(string revision,CancellationToken ct=default)
    {
        var item=(await Children(ct)).SingleOrDefault(x=>x.AppProperties.GetValueOrDefault("Type")=="commit"&&x.AppProperties.GetValueOrDefault("RevisionId")==revision);
        if(item is null)return null;
        try{var body=JsonSerializer.Deserialize<CommitBody>(await api.DownloadAsync(item.Id,ct))!;return new(body.Id,body.Parent,body.PackageId,body.PackageHash,body.PackageSize,item.AppProperties);}
        catch(JsonException){return null;}
    }
    public async Task<string> CommitFileIdAsync(string revision,CancellationToken ct=default)=>(await Children(ct)).Single(x=>x.AppProperties.GetValueOrDefault("Type")=="commit"&&x.AppProperties.GetValueOrDefault("RevisionId")==revision).Id;
    public async Task CleanupAsync(CancellationToken ct=default){foreach(var item in await Children(ct))if(item.AppProperties.GetValueOrDefault("ProbeId")==props["ProbeId"])await api.DeleteAsync(item.Id,ct);if((await api.GetAsync(root,ct)) is { } folder&&folder.AppProperties.GetValueOrDefault("ProbeId")==props["ProbeId"])await api.DeleteAsync(root,ct);}
    public string RootId=>root;
    public string StateId=>stateId!;
    public IReadOnlyDictionary<string,string> Properties=>props;
}
