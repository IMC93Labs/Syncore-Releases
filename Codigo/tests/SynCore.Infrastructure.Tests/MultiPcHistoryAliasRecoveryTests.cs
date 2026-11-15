using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class MultiPcHistoryAliasRecoveryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-multi-pc-alias-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoredAliasRepairsExactPackageCachedUnderOriginalCommitWithoutChangingHeads(bool lostResponse)
    {
        var f=await Create();var file=f.Inner.Items.Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="package");
        var original=await f.Inner.DownloadAsync(file.Id);var damaged=original.ToArray();damaged[damaged.Length/2]^=0x5a;
        await f.Inner.UpdateContentAsync(file.Id,damaged,file.MimeType,null);f.Proxy.LoseCommitOrPackageResponse=lostResponse;
        var result=await f.Audit().RunAsync(f.Game);
        Assert.True(result.State==HistoryAuditStage.Completed,result.Error);Assert.True(result.Repaired);Assert.Equal(original,await f.Inner.DownloadAsync(file.Id));
        Assert.Equal(1,f.Proxy.Writes.GetValueOrDefault(file.Id));await AssertHeadsAndSource(f);
        Assert.Equal(HistoryAuditStage.Completed,(await f.Audit().RunAsync(f.Game)).State);Assert.Equal(1,f.Proxy.Writes.GetValueOrDefault(file.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoredAliasCommitMetadataRepairsFromItsExactContentPackageAfterRestart(bool lostResponse)
    {
        var f=await Create();var file=f.Inner.Items.Single(value=>value.AppProperties.GetValueOrDefault("gshCommit")==f.Alias.CommitId);
        var original=await f.Inner.DownloadAsync(file.Id);await f.Inner.UpdateContentAsync(file.Id,"{"u8.ToArray(),file.MimeType,null);
        f.Proxy.LoseCommitOrPackageResponse=lostResponse;
        var result=await f.Audit().RunAsync(f.Game);
        Assert.True(result.State==HistoryAuditStage.Completed,result.Error);Assert.True(result.Repaired);Assert.Equal(original,await f.Inner.DownloadAsync(file.Id));
        Assert.Equal(1,f.Proxy.Writes.GetValueOrDefault(file.Id));await AssertHeadsAndSource(f);
        Assert.Equal(HistoryAuditStage.Completed,(await f.Audit().RunAsync(f.Game)).State);Assert.Equal(1,f.Proxy.Writes.GetValueOrDefault(file.Id));
    }

    [Fact]
    public async Task AliasCommitWithForeignCachedPackageNeverRewritesCorruptRemoteCommit()
    {
        var f=await Create();var file=f.Inner.Items.Single(value=>value.AppProperties.GetValueOrDefault("gshCommit")==f.Alias.CommitId);
        var damaged="{"u8.ToArray();await f.Inner.UpdateContentAsync(file.Id,damaged,file.MimeType,null);
        f.Package.GameId=Guid.NewGuid();await f.Repository.UpsertPackageAsync(f.Package);
        var result=await f.Audit().RunAsync(f.Game);
        Assert.Equal(HistoryAuditStage.Pending,result.State);Assert.Equal(0,f.Proxy.Writes.GetValueOrDefault(file.Id));Assert.Equal(damaged,await f.Inner.DownloadAsync(file.Id));
        Assert.Equal("seed",await File.ReadAllTextAsync(f.ActiveSave));Assert.Equal(f.Alias.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
    }

    private static async Task AssertHeadsAndSource(Fixture f)
    {
        var state=(await f.Store.ReadStateAsync(f.Game))!;Assert.Equal(f.Alias.CommitId,state.CurrentCommitId);Assert.Equal(f.Original.CommitId,state.PreviousCommitId);
        Assert.Equal(f.Package.PackageId,state.CurrentPackageId);Assert.Equal(f.Package.PackageId,state.PreviousPackageId);Assert.Equal(f.Alias.CommitId,state.HistoryAuditedThrough);
        Assert.Equal(f.Original.CommitId,(await f.Repository.GetPackageAsync(f.Package.PackageId))!.CommitId);Assert.Equal("seed",await File.ReadAllTextAsync(f.ActiveSave));
        Assert.Equal(2,(await f.Store.ListCommitsAsync(f.Game)).Count);
    }

    private async Task<Fixture> Create()
    {
        var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);
        var active=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;var activeSave=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(activeSave,"seed");
        var codec=new SavePackageCodec();var package=await codec.CreateAsync(active,Path.Combine(root,"exact.gshpack"),game,set,paths.CurrentDeviceId,null,Guid.NewGuid());
        var original=new RemoteCommit{GameId=game,SaveSetId=set,DeviceId=paths.CurrentDeviceId,CommitId=package.CommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,OperationId=package.OperationId};
        var alias=new RemoteCommit{GameId=game,SaveSetId=set,DeviceId=Guid.NewGuid(),CommitId=Guid.NewGuid().ToString("N"),ContentCommitId=original.CommitId,ParentCommitId=original.CommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,OperationId=Guid.NewGuid()};
        await repository.UpsertPackageAsync(package);await repository.UpsertCommitAsync(original);await repository.UpsertCommitAsync(alias);
        var api=DispatchProxy.Create<IGoogleDriveApi,StrongAliasApi>();var proxy=(StrongAliasApi)(object)api;var inner=proxy.Inner;
        var store=new GoogleDriveImmutableCloudStore(api,null!,codec,paths);var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
        ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],new object[]{"data","state","commits","recovery","saves"})!;
        await store.PutPackageAsync(package);await store.PutCommitAsync(original);await store.PutCommitAsync(alias);
        var state=new RemoteCloudState{GameId=game,SaveSetId=set,CurrentCommitId=alias.CommitId,CurrentPackageId=package.PackageId,PreviousCommitId=original.CommitId,PreviousPackageId=package.PackageId,Sequence=2,HistoryAuditState=HistoryAuditStage.Pending};
        var stateFile=Path.Combine(root,"state.json");await File.WriteAllTextAsync(stateFile,JsonSerializer.Serialize(state));
        await inner.UploadAsync(new(Guid.NewGuid(),"state","state.json",stateFile,"application/json",new Dictionary<string,string>{{"gshType","cloud-state"},{"gshGame",game.ToString("N")},{"gshSaveSet",set.ToString("N")},{"gshSchema","12"}}));
        return new(game,paths,repository,store,inner,proxy,package,original,alias,activeSave);
    }

    private sealed record Fixture(Guid Game,AppPaths Paths,CloudStateRepository Repository,GoogleDriveImmutableCloudStore Store,FakeGoogleDriveApi Inner,StrongAliasApi Proxy,SavePackageRecord Package,RemoteCommit Original,RemoteCommit Alias,string ActiveSave)
    {
        public DeferredHistoryAuditService Audit()=>new(Store,Repository,Path.Combine(Paths.CloudJournalDirectory,"alias-audit"));
    }

    public class StrongAliasApi:DispatchProxy,IGoogleDriveCasApi
    {
        internal FakeGoogleDriveApi Inner{get;}=new();public bool LoseCommitOrPackageResponse;public Dictionary<string,int> Writes{get;}=[];
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            try{return method!.Invoke(Inner,args);}catch(TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
        }
        public async Task<string> ReadETagAsync(string id,CancellationToken ct)=>(await Inner.GetAsync(id,ct))?.ETag??throw new FileNotFoundException();
        public async Task WriteConditionalAsync(string id,byte[] bytes,IReadOnlyDictionary<string,string> properties,string etag,CancellationToken ct)
        {
            var before=(await Inner.GetAsync(id,ct))!;await Inner.UpdateContentAsync(id,bytes,before.MimeType,etag,ct);await Inner.UpdateMetadataAsync(id,properties,ct);
            Writes[id]=Writes.GetValueOrDefault(id)+1;
            if(LoseCommitOrPackageResponse&&properties.GetValueOrDefault("gshType") is "commit" or "package")
            {LoseCommitOrPackageResponse=false;throw new HttpRequestException("Synthetic lost repair response.");}
        }
        public Task<GoogleDriveItem> EnsureStateSlotAsync(string folder,IReadOnlyDictionary<string,string> properties,CancellationToken ct)=>throw new NotSupportedException();
    }
}
