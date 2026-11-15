using System.Net;
using System.Security.Cryptography;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CloudPackageStrongInspectionTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-strong-inspect-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}

    [Fact] public async Task List_has_no_strong_etag_but_package_inspection_gets_one()
    {
        var f=await Fixture.Create(root);var listed=Assert.Single(await f.Api.ListAsync(f.DataId,new Dictionary<string,string>{{"gshType","package"},{"gshPackage",f.Package.PackageId}}));Assert.Null(listed.ETag);var inspected=await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId);Assert.Equal("E1",inspected!.ETag);Assert.True(f.Api.GetCount>0);Assert.True(f.Api.ReadEtagCount>=2);
    }
    [Fact] public async Task Revision_probe_uses_strong_identity_without_downloading_content()
    {
        var f=await Fixture.Create(root);var revision=await f.Store.ReadPackageRevisionAsync(f.Game,f.Package.PackageId);
        Assert.Equal("file-N",revision!.FileId);Assert.Equal("E1",revision.ETag);Assert.Equal(f.Package.PackageHash,revision.Metadata["gshSha256"]);
        Assert.Equal(0,f.Api.DownloadCount);Assert.True(f.Api.ReadEtagCount>=2);
        f.Api.Corrupt();Assert.Equal("E2",(await f.Store.ReadPackageRevisionAsync(f.Game,f.Package.PackageId))!.ETag);
        Assert.Equal(0,f.Api.DownloadCount);
    }

    [Fact] public async Task Missing_strong_revision_fails_safe_without_write()
    {
        var f=await Fixture.Create(root);f.Api.StrongRevisionAvailable=false;await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.InspectPackageAsync(f.Game,f.Package.PackageId));Assert.Equal(0,f.Api.WriteCount);
    }

    [Fact] public async Task Inspect_E1_then_conditional_repair_preserves_file_id()
    {
        var f=await Fixture.Create(root);f.Api.Corrupt();var before=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;var result=await f.Store.RepairCorruptPackageAsync(f.Target(before),f.Package);Assert.Equal(CloudPackageRepairStatus.Repaired,result.Status);Assert.Equal(before.FileId,result.Observation!.FileId);Assert.Equal(1,f.Api.WriteCount);Assert.Equal(f.Package.PackageHash,result.Observation.Sha256);
    }

    [Fact] public async Task Stale_E1_after_different_E2_never_overwrites()
    {
        var f=await Fixture.Create(root);f.Api.Corrupt();var before=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;f.Api.ExternalReplace([7,7,7]);var winner=f.Api.Bytes.ToArray();var result=await f.Store.RepairCorruptPackageAsync(f.Target(before),f.Package);Assert.Equal(CloudPackageRepairStatus.StaleTarget,result.Status);Assert.Equal(winner,f.Api.Bytes);Assert.Equal(0,f.Api.WriteCount);
    }

    [Fact] public async Task Two_repairers_preserve_winner_and_loser_converges()
    {
        var f=await Fixture.Create(root);f.Api.Corrupt();var first=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;var second=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;Assert.Equal(CloudPackageRepairStatus.Repaired,(await f.Store.RepairCorruptPackageAsync(f.Target(first),f.Package)).Status);var loser=await f.Store.RepairCorruptPackageAsync(f.Target(second),f.Package);Assert.Equal(CloudPackageRepairStatus.AlreadyHealthy,loser.Status);Assert.Equal(1,f.Api.WriteCount);Assert.Equal(f.Package.PackageHash,loser.Observation!.Sha256);
    }

    [Fact] public async Task Already_healthy_uses_strong_inspection_and_never_writes()
    {
        var f=await Fixture.Create(root);var before=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;var result=await f.Store.RepairCorruptPackageAsync(f.Target(before),f.Package);Assert.Equal(CloudPackageRepairStatus.AlreadyHealthy,result.Status);Assert.Equal(0,f.Api.WriteCount);
    }

    private sealed class Fixture
    {
        public required Guid Game;public required Guid Set;public required SavePackageRecord Package;public required StrongApi Api;public required GoogleDriveImmutableCloudStore Store;public string DataId=>Api.DataId;
        public static async Task<Fixture>Create(string root){var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")),deviceIdOverride:Guid.NewGuid());var source=Path.Combine(paths.TempDirectory,"source");Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"exact-N");var codec=new SavePackageCodec();var op=Guid.NewGuid();var package=await codec.CreateAsync(source,Path.Combine(paths.CloudPackageDirectory,op.ToString("N")+".gshpack"),game,set,paths.CurrentDeviceId,null,op);var api=new StrongApi(game,set,package,await File.ReadAllBytesAsync(package.LocalPath));var credentials=new MemoryCredentialStore();await credentials.SaveCredentialAsync(new(){AccountId="test",ClientId="test",RefreshToken="test",RootFolderId=api.RootId});return new(){Game=game,Set=set,Package=package,Api=api,Store=new(api,credentials,codec,paths)};}
        public CloudPackageRepairTarget Target(CloudPackageObservation observed)=>new(Game,Set,Package.PackageId,Package.CommitId,null,Package.PackageHash,Package.Size,observed.FileId,observed.ETag,observed.Sha256);
    }

    private sealed class StrongApi:IGoogleDriveApi,IGoogleDriveCasApi
    {
        public readonly string RootId="root",GamesId="games",SystemId="system",GameId="game",InfoId="info",MediaId="media",SavesId="saves",DataId="data",StateId="state",ConflictsId="conflicts",CommitsId="commits",RecoveryId="recovery";private readonly Guid game,set;private readonly SavePackageRecord package;private string etag="E1";public byte[] Bytes;public bool StrongRevisionAvailable=true;public int GetCount,ReadEtagCount,WriteCount,DownloadCount;
        public StrongApi(Guid game,Guid set,SavePackageRecord package,byte[] bytes){this.game=game;this.set=set;this.package=package;Bytes=bytes;}
        private Dictionary<string,string> Props()=>new(){{"gshType","package"},{"gshGame",game.ToString("N")},{"gshSaveSet",set.ToString("N")},{"gshSchema","12"},{"gshPackage",package.PackageId},{"gshOperation",package.OperationId.ToString("N")},{"gshTransferOperation",package.OperationId.ToString("D")},{"gshSha256",package.PackageHash}};
        private GoogleDriveItem Item(string? strong)=>new("file-N",package.PackageId+".gshpack","application/octet-stream",[DataId],Props(),false,Bytes.Length,null,strong,Version());private long Version()=>int.Parse(etag[1..]);
        public void Corrupt(){Bytes=Bytes.Select((x,i)=>i==Bytes.Length/2?(byte)(x^0x5A):x).ToArray();etag="E2";}public void ExternalReplace(byte[] bytes){Bytes=bytes;etag="E"+(Version()+1);}
        public Task<GoogleDriveItem?>GetAsync(string id,CancellationToken ct=default){GetCount++;return Task.FromResult<GoogleDriveItem?>(id=="file-N"?Item(StrongRevisionAvailable?etag:null):null);}
        public Task<IReadOnlyList<GoogleDriveItem>>ListAsync(string? parent,IReadOnlyDictionary<string,string> query,CancellationToken ct=default){var type=query.GetValueOrDefault("gshType");IReadOnlyList<GoogleDriveItem> value=(parent,type) switch{("root","games")=>[Folder(GamesId,RootId,"games")],("root","system")=>[Folder(SystemId,RootId,"system")],("games",_)=>[Folder(GameId,GamesId,"game")],("game","game-information")=>[Folder(InfoId,GameId,"game-information")],("game","game-media")=>[Folder(MediaId,GameId,"game-media")],("game","game-saves")=>[Folder(SavesId,GameId,"game-saves")],("saves","data")=>[Folder(DataId,SavesId,"data")],("saves","state")=>[Folder(StateId,SavesId,"state")],("saves","conflicts")=>[Folder(ConflictsId,SavesId,"conflicts")],("state","commits")=>[Folder(CommitsId,StateId,"commits")],("conflicts","recovery")=>[Folder(RecoveryId,ConflictsId,"recovery")],("data","package")=>[Item(null)],_=>[]};return Task.FromResult(value);}
        private GoogleDriveItem Folder(string id,string parent,string type){var props=new Dictionary<string,string>{{"gshType",type}};if(type is not "games" and not "system")props["gshGame"]=game.ToString("N");return new(id,id,"application/vnd.google-apps.folder",[parent],props,false,null,null,null,1);}
        public Task<byte[]>DownloadAsync(string id,CancellationToken ct=default){DownloadCount++;return Task.FromResult(Bytes.ToArray());}public Task<string>ReadETagAsync(string id,CancellationToken ct){ReadEtagCount++;if(!StrongRevisionAvailable)throw new InvalidDataException("strong revision unavailable");return Task.FromResult(etag);}
        public Task WriteConditionalAsync(string id,byte[] content,IReadOnlyDictionary<string,string> properties,string expected,CancellationToken ct){if(expected!=etag)throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"stale",HttpStatusCode.PreconditionFailed);Bytes=content.ToArray();etag="E"+(Version()+1);WriteCount++;return Task.CompletedTask;}
        public Task<GoogleDriveItem>EnsureStateSlotAsync(string a,IReadOnlyDictionary<string,string>b,CancellationToken c)=>throw new NotSupportedException();public Task<GoogleDriveIdentity>GetIdentityAsync(CancellationToken ct=default)=>throw new NotSupportedException();public Task<GoogleDriveItem>CreateFolderAsync(string a,string b,IReadOnlyDictionary<string,string>c,CancellationToken d=default)=>throw new NotSupportedException();public Task<GoogleDriveItem>UploadAsync(GoogleDriveUploadRequest a,CancellationToken b=default)=>throw new NotSupportedException();public Task DeleteAsync(string a,CancellationToken b=default)=>throw new NotSupportedException();public Task<GoogleDriveItem>UpdateContentAsync(string a,ReadOnlyMemory<byte>b,string c,string?d,CancellationToken e=default)=>throw new NotSupportedException();public Task<GoogleDriveItem>UpdateMetadataAsync(string a,IReadOnlyDictionary<string,string>b,CancellationToken c=default)=>throw new NotSupportedException();public Task<GoogleDriveItem>MoveAsync(string a,string b,string c,IReadOnlyDictionary<string,string>d,CancellationToken e=default)=>throw new NotSupportedException();
    }
}
