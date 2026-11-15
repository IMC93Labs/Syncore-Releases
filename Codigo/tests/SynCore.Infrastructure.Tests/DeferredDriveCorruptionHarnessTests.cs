using System.Security.Cryptography;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeferredDriveCorruptionHarnessH1Tests
{
    [Theory]
    [InlineData("file")]
    [InlineData("probe")]
    [InlineData("game")]
    [InlineData("set")]
    [InlineData("marker")]
    [InlineData("root")]
    public async Task H1_invalid_barrier_never_mutates(string invalid)
    {
        var p=Guid.NewGuid();var g=Guid.NewGuid();var s=Guid.NewGuid();var api=new Fake();var props=new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",p.ToString("N")},{"GameId",g.ToString("N")},{"SaveSetId",s.ToString("N")}};
        if(invalid=="probe")props["ProbeId"]=Guid.NewGuid().ToString("N");if(invalid=="game")props["GameId"]=Guid.NewGuid().ToString("N");if(invalid=="set")props["SaveSetId"]=Guid.NewGuid().ToString("N");if(invalid=="marker")props.Remove("DeferredChaos");
        var item=new GoogleDriveItem("file","x","text/plain",[invalid=="root"?"other":"root"],props,false,1,null,"e",1);var h=new DeferredDriveCorruptionHarness(api,p,g,s,"root");
        if(invalid=="file") await Assert.ThrowsAsync<InvalidOperationException>(()=>h.CorruptContentAsync("file")); else Assert.Throws<InvalidOperationException>(()=>h.RegisterSyntheticObject(item,new byte[]{1}));
        Assert.Equal(0,api.Mutations);
    }
    [Fact]
    public async Task H1_authorized_object_reaches_fake()
    {
        var p=Guid.NewGuid();var g=Guid.NewGuid();var s=Guid.NewGuid();var item=new GoogleDriveItem("file","x","text/plain",["root"],new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",p.ToString("N")},{"GameId",g.ToString("N")},{"SaveSetId",s.ToString("N")}},false,1,null,"e",1);var api=new Fake(item);var h=new DeferredDriveCorruptionHarness(api,p,g,s,"root");h.RegisterSyntheticObject(item,new byte[]{1});await h.BackupObjectAsync("file");await h.CorruptContentAsync("file");Assert.Equal(1,api.Mutations);
    }
    private sealed class Fake : IGoogleDriveApi
    {
        private GoogleDriveItem? item; public int Mutations {get;private set;} public Fake(){}public Fake(GoogleDriveItem item)=>this.item=item;
        public Task<byte[]>DownloadAsync(string x,CancellationToken c=default)=>Task.FromResult(new byte[]{1});public Task<GoogleDriveItem?>GetAsync(string x,CancellationToken c=default)=>Task.FromResult(item);public Task<GoogleDriveItem>UpdateContentAsync(string x,ReadOnlyMemory<byte>b,string m,string?e,CancellationToken c=default){Mutations++;return Task.FromResult(item!);}public Task<GoogleDriveItem>UpdateMetadataAsync(string x,IReadOnlyDictionary<string,string>p,CancellationToken c=default){Mutations++;return Task.FromResult(item!);}public Task DeleteAsync(string x,CancellationToken c=default){Mutations++;return Task.CompletedTask;}public Task<GoogleDriveIdentity>GetIdentityAsync(CancellationToken c=default)=>throw new NotSupportedException();public Task<IReadOnlyList<GoogleDriveItem>>ListAsync(string?a,IReadOnlyDictionary<string,string>b,CancellationToken c=default)=>throw new NotSupportedException();public Task<GoogleDriveItem>CreateFolderAsync(string a,string b,IReadOnlyDictionary<string,string>c,CancellationToken d=default)=>throw new NotSupportedException();public Task<GoogleDriveItem>UploadAsync(GoogleDriveUploadRequest a,CancellationToken b=default)=>throw new NotSupportedException();public Task<GoogleDriveItem>MoveAsync(string a,string b,string c,IReadOnlyDictionary<string,string>d,CancellationToken e=default)=>throw new NotSupportedException();
    }
}

public sealed class DeferredDriveCorruptionHarnessH2Tests
{
    [Fact]
    public async Task H2_backup_preserves_bytes_hash_and_remote_identity()
    {
        var fixture=Fixture.Create();
        await fixture.Harness.BackupObjectAsync(fixture.Item.Id);
        var backup=fixture.Harness.Backup(fixture.Item.Id);
        Assert.Equal(fixture.Bytes,backup.Bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(fixture.Bytes)),backup.Sha256);
        Assert.Equal(fixture.Item.AppProperties,backup.Item.AppProperties);
        Assert.Equal(fixture.Item.Parents,backup.Item.Parents);
        Assert.Equal(fixture.Item.MimeType,backup.Item.MimeType);
        Assert.Equal(fixture.Item.ETag,backup.Item.ETag);
        Assert.Equal(fixture.Item.Version,backup.Item.Version);
        Assert.Equal(1,fixture.Api.ReadCount);
        Assert.Equal(0,fixture.Api.MutationCount);
    }

    [Fact]
    public async Task H2_mutation_is_denied_without_backup()
    {
        var fixture=Fixture.Create();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>fixture.Harness.CorruptContentAsync(fixture.Item.Id));
        Assert.Equal(0,fixture.Api.MutationCount);
        Assert.Equal(fixture.Bytes,fixture.Api.Content(fixture.Item.Id));
    }

    [Fact]
    public async Task H2_backup_read_failure_prevents_mutation()
    {
        var fixture=Fixture.Create(failDownload:true);
        await Assert.ThrowsAsync<IOException>(()=>fixture.Harness.BackupObjectAsync(fixture.Item.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>fixture.Harness.CorruptContentAsync(fixture.Item.Id));
        Assert.Equal(0,fixture.Api.MutationCount);
        Assert.Equal(fixture.Bytes,fixture.Api.Content(fixture.Item.Id));
    }

    [Fact]
    public async Task H2_repeated_backup_is_idempotent()
    {
        var fixture=Fixture.Create();
        await fixture.Harness.BackupObjectAsync(fixture.Item.Id);
        var first=fixture.Harness.Backup(fixture.Item.Id);
        await fixture.Harness.BackupObjectAsync(fixture.Item.Id);
        var second=fixture.Harness.Backup(fixture.Item.Id);
        Assert.Equal(first,second);
        Assert.Equal(1,fixture.Api.ReadCount);
        Assert.Equal(0,fixture.Api.MutationCount);
    }

    private sealed record Fixture(DeferredDriveCorruptionHarness Harness, FakeDriveApi Api, GoogleDriveItem Item, byte[] Bytes)
    {
        public static Fixture Create(bool failDownload=false)
        {
            var probe=Guid.NewGuid(); var game=Guid.NewGuid(); var set=Guid.NewGuid();
            var bytes=new byte[]{0,1,9,255,4};
            var item=new GoogleDriveItem("synthetic-file","save.bin","application/test",["synthetic-root"],new Dictionary<string,string>
            {
                ["DeferredChaos"]="true", ["ProbeId"]=probe.ToString("N"), ["GameId"]=game.ToString("N"), ["SaveSetId"]=set.ToString("N"), ["extra"]="value"
            },false,bytes.Length,null,"etag-7",7);
            var api=new FakeDriveApi(item,bytes){FailDownload=failDownload};
            var harness=new DeferredDriveCorruptionHarness(api,probe,game,set,"synthetic-root");
            harness.RegisterSyntheticObject(item,bytes);
            return new(harness,api,item,bytes);
        }
    }

    private sealed class FakeDriveApi : IGoogleDriveApi
    {
        private readonly Dictionary<string,(GoogleDriveItem Item,byte[] Bytes)> objects;
        public FakeDriveApi(GoogleDriveItem item, byte[] bytes)=>objects=new(){{item.Id,(item,bytes)}};
        public bool FailDownload { get; init; }
        public int ReadCount { get; private set; }
        public int WriteCount { get; private set; }
        public int PatchCount { get; private set; }
        public int DeleteCount { get; private set; }
        public int MutationCount=>WriteCount+PatchCount+DeleteCount;
        public byte[] Content(string id)=>objects[id].Bytes;
        public Task<byte[]> DownloadAsync(string fileId,CancellationToken ct=default)
        {
            ReadCount++; if(FailDownload) throw new IOException("synthetic read failure");
            return Task.FromResult(objects[fileId].Bytes.ToArray());
        }
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> content,string mime,string? etag,CancellationToken ct=default)
        {
            WriteCount++; var old=objects[id]; var item=old.Item with { MimeType=mime, Size=content.Length, Version=(old.Item.Version??0)+1 };
            objects[id]=(item,content.ToArray()); return Task.FromResult(item);
        }
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)
        {
            PatchCount++; var old=objects[id]; var item=old.Item with { AppProperties=properties, Version=(old.Item.Version??0)+1 };
            objects[id]=(item,old.Bytes); return Task.FromResult(item);
        }
        public Task DeleteAsync(string id,CancellationToken ct=default){DeleteCount++;objects.Remove(id);return Task.CompletedTask;}
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Task.FromResult(objects.TryGetValue(id,out var value)?value.Item:null);
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotSupportedException();
    }
}

public sealed class DeferredDriveCorruptionHarnessH3Tests
{
    [Fact]
    public async Task H3_content_corruption_is_detected_and_exactly_restored()
    {
        var fixture=Fixture.Create();
        var originalHash=Convert.ToHexString(SHA256.HashData(fixture.Bytes));
        await fixture.Harness.BackupObjectAsync(fixture.Item.Id);
        Assert.Equal(DeferredDriveCorruptionHarness.Phase.BackedUp,fixture.Harness.State);

        await fixture.Harness.CorruptContentAsync(fixture.Item.Id);
        var corrupted=fixture.Api.Content(fixture.Item.Id);
        Assert.NotEqual(fixture.Bytes,corrupted);
        Assert.NotEqual(originalHash,Convert.ToHexString(SHA256.HashData(corrupted)));
        Assert.Equal(1,fixture.Api.WriteCount);
        Assert.Equal(DeferredDriveCorruptionHarness.Phase.MutationApplied,fixture.Harness.State);
        Assert.False(await fixture.Harness.VerifyObjectAsync(fixture.Item.Id));

        await fixture.Harness.RestoreObjectAsync(fixture.Item.Id);
        Assert.Equal(fixture.Bytes,fixture.Api.Content(fixture.Item.Id));
        Assert.Equal(originalHash,Convert.ToHexString(SHA256.HashData(fixture.Api.Content(fixture.Item.Id))));
        Assert.True(await fixture.Harness.VerifyObjectAsync(fixture.Item.Id));
        Assert.Equal(DeferredDriveCorruptionHarness.Phase.Restored,fixture.Harness.State);
    }

    [Fact]
    public async Task H3_restore_failure_keeps_backup_and_can_recover()
    {
        var fixture=Fixture.Create();
        await fixture.Harness.BackupObjectAsync(fixture.Item.Id);
        await fixture.Harness.CorruptContentAsync(fixture.Item.Id);
        fixture.Api.FailNextWrite=true;

        await Assert.ThrowsAsync<IOException>(()=>fixture.Harness.RestoreObjectAsync(fixture.Item.Id));
        Assert.NotEqual(DeferredDriveCorruptionHarness.Phase.Restored,fixture.Harness.State);
        Assert.Equal(DeferredDriveCorruptionHarness.Phase.Restoring,fixture.Harness.State);
        Assert.Equal(fixture.Bytes,fixture.Harness.Backup(fixture.Item.Id).Bytes);
        Assert.False(await fixture.Harness.VerifyObjectAsync(fixture.Item.Id));

        await fixture.Harness.RestoreObjectAsync(fixture.Item.Id);
        Assert.Equal(fixture.Bytes,fixture.Api.Content(fixture.Item.Id));
        Assert.True(await fixture.Harness.VerifyObjectAsync(fixture.Item.Id));
        Assert.Equal(DeferredDriveCorruptionHarness.Phase.Restored,fixture.Harness.State);
    }

    [Fact]
    public async Task H3_repeated_restore_is_idempotent()
    {
        var fixture=Fixture.Create();
        await fixture.Harness.BackupObjectAsync(fixture.Item.Id);
        await fixture.Harness.CorruptContentAsync(fixture.Item.Id);
        await fixture.Harness.RestoreObjectAsync(fixture.Item.Id);
        await fixture.Harness.RestoreObjectAsync(fixture.Item.Id);
        Assert.Equal(fixture.Bytes,fixture.Api.Content(fixture.Item.Id));
        Assert.True(await fixture.Harness.VerifyObjectAsync(fixture.Item.Id));
        Assert.Equal(DeferredDriveCorruptionHarness.Phase.Restored,fixture.Harness.State);
    }

    [Fact]
    public async Task H3_different_size_corruption_is_detected()
    {
        var fixture=Fixture.Create();
        await fixture.Harness.BackupObjectAsync(fixture.Item.Id);
        await fixture.Harness.CorruptContentAsync(fixture.Item.Id,new byte[]{1,2,3,4,5,6,7,8,9});
        Assert.NotEqual(fixture.Bytes.Length,fixture.Api.Content(fixture.Item.Id).Length);
        Assert.False(await fixture.Harness.VerifyObjectAsync(fixture.Item.Id));
    }

    [Fact]
    public async Task H3_same_size_corruption_is_detected_by_content_and_hash()
    {
        var fixture=Fixture.Create();
        var originalHash=Convert.ToHexString(SHA256.HashData(fixture.Bytes));
        var sameSize=new byte[]{9,8,7,6,5};
        await fixture.Harness.BackupObjectAsync(fixture.Item.Id);
        await fixture.Harness.CorruptContentAsync(fixture.Item.Id,sameSize);
        var actual=fixture.Api.Content(fixture.Item.Id);
        Assert.Equal(fixture.Bytes.Length,actual.Length);
        Assert.NotEqual(originalHash,Convert.ToHexString(SHA256.HashData(actual)));
        Assert.False(await fixture.Harness.VerifyObjectAsync(fixture.Item.Id));
    }

    private sealed record Fixture(DeferredDriveCorruptionHarness Harness, FakeDriveApi Api, GoogleDriveItem Item, byte[] Bytes)
    {
        public static Fixture Create()
        {
            var probe=Guid.NewGuid(); var game=Guid.NewGuid(); var set=Guid.NewGuid();
            var bytes=new byte[]{0,1,9,255,4};
            var item=new GoogleDriveItem("synthetic-file","save.bin","application/test",["synthetic-root"],new Dictionary<string,string>
            {
                ["DeferredChaos"]="true", ["ProbeId"]=probe.ToString("N"), ["GameId"]=game.ToString("N"), ["SaveSetId"]=set.ToString("N")
            },false,bytes.Length,null,"etag-7",7);
            var api=new FakeDriveApi(item,bytes);
            var harness=new DeferredDriveCorruptionHarness(api,probe,game,set,"synthetic-root");
            harness.RegisterSyntheticObject(item,bytes);
            return new(harness,api,item,bytes);
        }
    }

    private sealed class FakeDriveApi : IGoogleDriveApi
    {
        private readonly Dictionary<string,byte[]> contents;
        public FakeDriveApi(GoogleDriveItem item,byte[] bytes){Item=item;contents=new(){{item.Id,bytes}};}
        public GoogleDriveItem Item { get; private set; }
        public int WriteCount { get; private set; }
        public bool FailNextWrite { get; set; }
        public byte[] Content(string id)=>contents[id].ToArray();
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>Task.FromResult(Content(id));
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> content,string mime,string? etag,CancellationToken ct=default)
        {
            WriteCount++;
            if(FailNextWrite){FailNextWrite=false;throw new IOException("synthetic write failure");}
            contents[id]=content.ToArray(); Item=Item with { MimeType=mime,Size=content.Length,Version=(Item.Version??0)+1 };
            return Task.FromResult(Item);
        }
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Task.FromResult<GoogleDriveItem?>(Item);
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task DeleteAsync(string id,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default){Item=Item with { AppProperties=properties };return Task.FromResult(Item);}
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotSupportedException();
    }
}

public sealed class DeferredDriveCorruptionHarnessH4Tests
{
    [Fact]
    public async Task H4_metadata_corruption_is_detected_and_exactly_restored()
    {
        var f=Fixture.Create(); await f.Harness.BackupObjectAsync(f.Item.Id);
        await f.Harness.CorruptMetadataAsync(f.Item.Id);
        Assert.NotEqual(f.Item.AppProperties,f.Api.Item.AppProperties);
        Assert.Equal(1,f.Api.PatchCount); Assert.Equal(DeferredDriveCorruptionHarness.Phase.MutationApplied,f.Harness.State);
        Assert.False(await f.Harness.VerifyObjectAsync(f.Item.Id));
        await f.Harness.RestoreObjectAsync(f.Item.Id);
        Assert.Equal(f.Item.AppProperties.OrderBy(x=>x.Key),f.Api.Item.AppProperties.OrderBy(x=>x.Key));
        Assert.Equal(f.Bytes,f.Api.Content(f.Item.Id)); Assert.Equal(f.Item.Parents,f.Api.Item.Parents); Assert.Equal(f.Item.MimeType,f.Api.Item.MimeType);
        Assert.True(await f.Harness.VerifyObjectAsync(f.Item.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task H4_extra_or_missing_metadata_is_detected(bool extra)
    {
        var f=Fixture.Create(); await f.Harness.BackupObjectAsync(f.Item.Id);
        f.Api.ReplaceProperties(extra ? new Dictionary<string,string>(f.Item.AppProperties){{"unexpected","x"}} : new Dictionary<string,string>{{"DeferredChaos","true"}});
        Assert.False(await f.Harness.VerifyObjectAsync(f.Item.Id));
    }

    [Fact]
    public async Task H4_authorized_delete_verifies_absence_and_is_idempotent()
    {
        var f=Fixture.Create(); await f.Harness.BackupObjectAsync(f.Item.Id);
        await f.Harness.DeleteSyntheticObjectAsync(f.Item.Id);
        Assert.Equal(1,f.Api.DeleteCount); Assert.Equal(DeferredDriveCorruptionHarness.Phase.MutationApplied,f.Harness.State);
        Assert.True(await f.Harness.VerifyAbsentAsync(f.Item.Id));
        await f.Harness.DeleteSyntheticObjectAsync(f.Item.Id);
        Assert.Equal(1,f.Api.DeleteCount); Assert.True(await f.Harness.VerifyAbsentAsync(f.Item.Id));
    }

    [Fact]
    public async Task H4_unauthorized_delete_has_no_mutations()
    {
        var f=Fixture.Create();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Harness.DeleteSyntheticObjectAsync("unregistered"));
        Assert.Equal(0,f.Api.DeleteCount); Assert.Equal(0,f.Api.WriteCount); Assert.Equal(0,f.Api.PatchCount);
    }

    [Fact]
    public async Task H4_restore_after_delete_restores_entire_snapshot()
    {
        var f=Fixture.Create(); await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.DeleteSyntheticObjectAsync(f.Item.Id);
        await f.Harness.RestoreObjectAsync(f.Item.Id);
        Assert.False(await f.Harness.VerifyAbsentAsync(f.Item.Id)); Assert.True(await f.Harness.VerifyObjectAsync(f.Item.Id));
        Assert.Equal(f.Bytes,f.Api.Content(f.Item.Id)); Assert.Equal(f.Item.AppProperties.OrderBy(x=>x.Key),f.Api.Item.AppProperties.OrderBy(x=>x.Key));
        Assert.Equal(f.Item.Parents,f.Api.Item.Parents); Assert.Equal(f.Item.MimeType,f.Api.Item.MimeType);
    }

    [Fact]
    public async Task H4_delete_failure_keeps_backup_and_reconcile_keeps_pending()
    {
        var f=Fixture.Create(); await f.Harness.BackupObjectAsync(f.Item.Id); f.Api.DeleteMode=DeleteMode.FailBeforeDelete;
        await Assert.ThrowsAsync<IOException>(()=>f.Harness.DeleteSyntheticObjectAsync(f.Item.Id));
        Assert.NotEqual(DeferredDriveCorruptionHarness.Phase.Completed,f.Harness.State); Assert.Equal(f.Bytes,f.Harness.Backup(f.Item.Id).Bytes);
        await f.Harness.ReconcileAsync(); Assert.False(await f.Harness.VerifyAbsentAsync(f.Item.Id));
    }

    [Fact]
    public async Task H4_response_lost_delete_reconciles_real_absence_and_can_restore()
    {
        var f=Fixture.Create(); await f.Harness.BackupObjectAsync(f.Item.Id); f.Api.DeleteMode=DeleteMode.DeleteThenFail;
        await Assert.ThrowsAsync<TimeoutException>(()=>f.Harness.DeleteSyntheticObjectAsync(f.Item.Id));
        await f.Harness.ReconcileAsync(); Assert.True(await f.Harness.VerifyAbsentAsync(f.Item.Id));
        Assert.Equal(DeferredDriveCorruptionHarness.Phase.Cleaning,f.Harness.State);
        await f.Harness.RestoreObjectAsync(f.Item.Id); Assert.True(await f.Harness.VerifyObjectAsync(f.Item.Id));
    }

    private sealed record Fixture(DeferredDriveCorruptionHarness Harness, FakeDriveApi Api, GoogleDriveItem Item, byte[] Bytes)
    {
        public static Fixture Create()
        {
            var probe=Guid.NewGuid(); var game=Guid.NewGuid(); var set=Guid.NewGuid(); var bytes=new byte[]{4,3,2,1};
            var item=new GoogleDriveItem("file","save.bin","application/test",["root"],new Dictionary<string,string>
            { ["DeferredChaos"]="true",["ProbeId"]=probe.ToString("N"),["GameId"]=game.ToString("N"),["SaveSetId"]=set.ToString("N"),["kind"]="save" },false,4,null,"etag",1);
            var api=new FakeDriveApi(item,bytes); var harness=new DeferredDriveCorruptionHarness(api,probe,game,set,"root"); harness.RegisterSyntheticObject(item,bytes); return new(harness,api,item,bytes);
        }
    }

    private enum DeleteMode { Normal, FailBeforeDelete, DeleteThenFail }
    private sealed class FakeDriveApi : IGoogleDriveApi, IDeferredDriveSyntheticRecoveryApi
    {
        private readonly Dictionary<string,byte[]> contents;
        public FakeDriveApi(GoogleDriveItem item,byte[] bytes){Item=item;contents=new(){{item.Id,bytes}};}
        public GoogleDriveItem Item { get; private set; }
        public int WriteCount { get; private set; } public int PatchCount { get; private set; } public int DeleteCount { get; private set; }
        public DeleteMode DeleteMode { get; set; }
        public byte[] Content(string id)=>contents[id].ToArray();
        public void ReplaceProperties(IReadOnlyDictionary<string,string> properties)=>Item=Item with { AppProperties=properties };
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>Task.FromResult(Content(id));
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Task.FromResult<GoogleDriveItem?>(contents.ContainsKey(id)?Item:null);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> bytes,string mime,string? etag,CancellationToken ct=default){WriteCount++;contents[id]=bytes.ToArray();Item=Item with { MimeType=mime,Size=bytes.Length };return Task.FromResult(Item);}
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default){PatchCount++;Item=Item with { AppProperties=properties };return Task.FromResult(Item);}
        public Task DeleteAsync(string id,CancellationToken ct=default){DeleteCount++;if(DeleteMode==DeleteMode.FailBeforeDelete)throw new IOException("delete failed");contents.Remove(id);if(DeleteMode==DeleteMode.DeleteThenFail)throw new TimeoutException("response lost");return Task.CompletedTask;}
        public Task<GoogleDriveItem> RestoreSyntheticAsync(GoogleDriveItem item,ReadOnlyMemory<byte> bytes,CancellationToken ct=default){Item=item;contents[item.Id]=bytes.ToArray();return Task.FromResult(Item);}
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>throw new NotSupportedException();
    }
}

public sealed class DeferredDriveCorruptionHarnessH5Tests
{
    [Fact]
    public async Task H5_persists_reloads_and_reconciles_without_shared_memory()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File);
        await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.CorruptContentAsync(f.Item.Id); await f.Harness.PersistAsync();
        var reloaded=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File);
        Assert.Equal(DeferredDriveCorruptionHarness.Phase.MutationApplied,reloaded.State); Assert.Equal(new[]{f.Item.Id},reloaded.PendingIds);
        Assert.Equal(f.Bytes,reloaded.Backup(f.Item.Id).Bytes);
        await reloaded.ReconcileAsync(); Assert.True(await reloaded.VerifyObjectAsync(f.Item.Id)); Assert.Equal(DeferredDriveCorruptionHarness.Phase.Restored,reloaded.State);
    }

    [Fact]
    public async Task H5_restart_from_each_phase_is_safe()
    {
        foreach(var phase in new[]{"prepared","backed","mutated","restoring","restored","cleaning"})
        {
            using var scope=new TempScope(); var f=Fixture.Create(scope.File); await PreparePhase(f,phase); await f.Harness.PersistAsync();
            var loaded=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File); await loaded.ReconcileAsync();
            Assert.NotEqual(DeferredDriveCorruptionHarness.Phase.Completed,loaded.State);
            if(phase is "mutated" or "restoring") Assert.True(await loaded.VerifyObjectAsync(f.Item.Id));
            if(phase!="prepared") Assert.NotNull(loaded.Backup(f.Item.Id));
        }
    }

    [Fact]
    public async Task H5_corrupt_journal_fails_conservatively_and_atomic_write_preserves_prior_file()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.PersistAsync();
        f.Harness.SimulatePersistFailureBeforeReplace=true;
        await Assert.ThrowsAsync<IOException>(()=>f.Harness.PersistAsync());
        var valid=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File); Assert.Equal(DeferredDriveCorruptionHarness.Phase.BackedUp,valid.State);
        await File.WriteAllTextAsync(scope.File,"{partial");
        await Assert.ThrowsAsync<InvalidDataException>(()=>DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File));
        Assert.Equal(0,f.Api.Mutations);
    }

    [Fact]
    public async Task H5_multiple_pending_ids_survive_reload_then_cleanup()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); var second=f.CreateSecond();
        await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.BackupObjectAsync(second.Id);
        await f.Harness.CorruptContentAsync(f.Item.Id); await f.Harness.CorruptContentAsync(second.Id); await f.Harness.PersistAsync();
        var loaded=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File);
        Assert.Equal(new[]{f.Item.Id,second.Id}.OrderBy(x=>x),loaded.PendingIds.OrderBy(x=>x));
        await loaded.ReconcileAsync(); await loaded.CleanupAsync(); Assert.Empty(loaded.PendingIds); Assert.Equal(DeferredDriveCorruptionHarness.Phase.Completed,loaded.State);
    }

    [Fact]
    public async Task H5_cleanup_after_restart_and_completed_are_idempotent()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.DeleteSyntheticObjectAsync(f.Item.Id); await f.Harness.PersistAsync();
        var loaded=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File); await loaded.CleanupAsync(); await loaded.CleanupAsync(); await loaded.PersistAsync();
        var completed=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File); await completed.ReconcileAsync();
        Assert.Equal(DeferredDriveCorruptionHarness.Phase.Completed,completed.State); Assert.Empty(completed.PendingIds);
    }

    [Fact]
    public async Task H5_probe_journals_are_isolated()
    {
        using var aScope=new TempScope(); using var bScope=new TempScope(); var a=Fixture.Create(aScope.File); var b=Fixture.Create(bScope.File);
        await a.Harness.BackupObjectAsync(a.Item.Id); await a.Harness.CorruptContentAsync(a.Item.Id); await a.Harness.PersistAsync();
        await b.Harness.BackupObjectAsync(b.Item.Id); await b.Harness.PersistAsync();
        var aReload=await DeferredDriveCorruptionHarness.LoadAsync(a.Api,aScope.File); var bReload=await DeferredDriveCorruptionHarness.LoadAsync(b.Api,bScope.File);
        Assert.Equal(new[]{a.Item.Id},aReload.PendingIds); Assert.Empty(bReload.PendingIds);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>bReload.RestoreObjectAsync(a.Item.Id));
    }

    private static async Task PreparePhase(Fixture f,string phase)
    {
        if(phase=="prepared") return;
        await f.Harness.BackupObjectAsync(f.Item.Id); if(phase=="backed") return;
        await f.Harness.CorruptContentAsync(f.Item.Id); if(phase=="mutated") return;
        if(phase=="restoring"){f.Api.FailNextPatch=true;await Assert.ThrowsAsync<IOException>(()=>f.Harness.RestoreObjectAsync(f.Item.Id));return;}
        await f.Harness.RestoreObjectAsync(f.Item.Id); if(phase=="restored") return;
        f.Api.DeleteMode=DeleteMode.FailBeforeDelete; await Assert.ThrowsAsync<IOException>(()=>f.Harness.DeleteSyntheticObjectAsync(f.Item.Id));
    }

    private sealed record Fixture(DeferredDriveCorruptionHarness Harness, FakeDriveApi Api, GoogleDriveItem Item, byte[] Bytes, Guid Probe, Guid Game, Guid Set, string Path)
    {
        public static Fixture Create(string path)
        {
            var probe=Guid.NewGuid(); var game=Guid.NewGuid(); var set=Guid.NewGuid(); var bytes=new byte[]{1,2,3,4};
            var item=ItemFor("first-"+probe.ToString("N"),probe,game,set); var api=new FakeDriveApi(item,bytes); var h=new DeferredDriveCorruptionHarness(api,probe,game,set,"root",path); h.RegisterSyntheticObject(item,bytes); return new(h,api,item,bytes,probe,game,set,path);
        }
        public GoogleDriveItem CreateSecond(){var item=ItemFor("second",Probe,Game,Set);Api.Add(item,new byte[]{5,6,7});Harness.RegisterSyntheticObject(item,new byte[]{5,6,7});return item;}
        private static GoogleDriveItem ItemFor(string id,Guid p,Guid g,Guid s)=>new(id,"save","application/test",["root"],new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",p.ToString("N")},{"GameId",g.ToString("N")},{"SaveSetId",s.ToString("N")}},false,4,null,"etag",1);
    }

    private enum DeleteMode { Normal, FailBeforeDelete }
    private sealed class FakeDriveApi : IGoogleDriveApi, IDeferredDriveSyntheticRecoveryApi
    {
        private readonly Dictionary<string,(GoogleDriveItem Item,byte[] Bytes)> objects=[];
        public FakeDriveApi(GoogleDriveItem item,byte[] bytes)=>Add(item,bytes);
        public int Mutations { get; private set; } public bool FailNextPatch { get; set; } public DeleteMode DeleteMode { get; set; }
        public void Add(GoogleDriveItem item,byte[] bytes)=>objects[item.Id]=(item,bytes);
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>Task.FromResult(objects[id].Bytes.ToArray());
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Task.FromResult(objects.TryGetValue(id,out var value)?value.Item:null);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> bytes,string mime,string? etag,CancellationToken ct=default){Mutations++;var old=objects[id];var item=old.Item with {MimeType=mime};objects[id]=(item,bytes.ToArray());return Task.FromResult(item);}
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> props,CancellationToken ct=default){Mutations++;if(FailNextPatch){FailNextPatch=false;throw new IOException("patch failed");}var old=objects[id];var item=old.Item with {AppProperties=props};objects[id]=(item,old.Bytes);return Task.FromResult(item);}
        public Task DeleteAsync(string id,CancellationToken ct=default){Mutations++;if(DeleteMode==DeleteMode.FailBeforeDelete)throw new IOException("delete failed");objects.Remove(id);return Task.CompletedTask;}
        public Task<GoogleDriveItem> RestoreSyntheticAsync(GoogleDriveItem item,ReadOnlyMemory<byte> bytes,CancellationToken ct=default){objects[item.Id]=(item,bytes.ToArray());return Task.FromResult(item);}
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>throw new NotSupportedException();
    }
    private sealed class TempScope : IDisposable
    {
        private readonly string directory=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"Syncore-H5-"+Guid.NewGuid().ToString("N"));
        public TempScope(){Directory.CreateDirectory(directory);} public string File=>System.IO.Path.Combine(directory,"journal.json");
        public void Dispose(){if(Directory.Exists(directory))Directory.Delete(directory,true);}
    }
}

public sealed class DeferredDriveCorruptionHarnessH6Tests
{
    [Fact]
    public async Task H6_read_and_preapply_write_failures_are_safe()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); f.Api.ReadFailure=true;
        await Assert.ThrowsAsync<IOException>(()=>f.Harness.BackupObjectAsync(f.Item.Id)); Assert.False(f.Harness.PendingIds.Any()); Assert.Equal(f.Bytes,f.Api.Content(f.Item.Id));
        f.Api.ReadFailure=false; await f.Harness.BackupObjectAsync(f.Item.Id); f.Api.ContentMode=Mode.FailBefore;
        await Assert.ThrowsAsync<IOException>(()=>f.Harness.CorruptContentAsync(f.Item.Id)); Assert.Equal(f.Bytes,f.Api.Content(f.Item.Id)); Assert.Equal(DeferredDriveCorruptionHarness.Phase.BackedUp,f.Harness.State);
    }

    [Fact]
    public async Task H6_response_lost_content_and_metadata_converge_after_reload()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.PersistAsync();
        f.Api.ContentMode=Mode.ApplyThenThrow; await Assert.ThrowsAsync<TimeoutException>(()=>f.Harness.CorruptContentAsync(f.Item.Id)); f.Api.ContentMode=Mode.Normal;
        var loaded=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File); await loaded.ReconcileAsync(); Assert.True(await loaded.VerifyObjectAsync(f.Item.Id));
        await loaded.PersistAsync(); f.Api.MetadataMode=Mode.ApplyThenThrow; await Assert.ThrowsAsync<TimeoutException>(()=>loaded.CorruptMetadataAsync(f.Item.Id)); f.Api.MetadataMode=Mode.Normal;
        var second=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File); await second.ReconcileAsync(); Assert.True(await second.VerifyObjectAsync(f.Item.Id));
    }

    [Fact]
    public async Task H6_preapply_metadata_and_delete_failures_do_not_invent_state()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); await f.Harness.BackupObjectAsync(f.Item.Id);
        f.Api.MetadataMode=Mode.FailBefore; await Assert.ThrowsAsync<IOException>(()=>f.Harness.CorruptMetadataAsync(f.Item.Id)); Assert.True(await f.Harness.VerifyObjectAsync(f.Item.Id));
        f.Api.DeleteMode=Mode.FailBefore; await Assert.ThrowsAsync<IOException>(()=>f.Harness.DeleteSyntheticObjectAsync(f.Item.Id)); Assert.False(await f.Harness.VerifyAbsentAsync(f.Item.Id));
    }

    [Fact]
    public async Task H6_response_lost_delete_is_recovered_after_restart()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.PersistAsync(); f.Api.DeleteMode=Mode.ApplyThenThrow;
        await Assert.ThrowsAsync<TimeoutException>(()=>f.Harness.DeleteSyntheticObjectAsync(f.Item.Id)); var loaded=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File); await loaded.ReconcileAsync();
        Assert.True(await loaded.VerifyAbsentAsync(f.Item.Id)); await loaded.RestoreObjectAsync(f.Item.Id); await loaded.CleanupAsync(); Assert.True(await loaded.VerifyObjectAsync(f.Item.Id)); Assert.Empty(loaded.PendingIds);
    }

    [Fact]
    public async Task H6_restore_failures_response_lost_and_bad_backend_are_verified()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.CorruptContentAsync(f.Item.Id);
        f.Api.ContentMode=Mode.FailBefore; await Assert.ThrowsAsync<IOException>(()=>f.Harness.RestoreObjectAsync(f.Item.Id)); Assert.Contains(f.Item.Id,f.Harness.PendingIds); Assert.NotEqual(DeferredDriveCorruptionHarness.Phase.Restored,f.Harness.State);
        f.Api.ContentMode=Mode.ApplyThenThrow; await Assert.ThrowsAsync<TimeoutException>(()=>f.Harness.RestoreObjectAsync(f.Item.Id)); f.Api.ContentMode=Mode.Normal; await f.Harness.ReconcileAsync(); Assert.True(await f.Harness.VerifyObjectAsync(f.Item.Id));
        await f.Harness.CorruptContentAsync(f.Item.Id); f.Api.ContentMode=Mode.ApplyWrong; await Assert.ThrowsAsync<InvalidDataException>(()=>f.Harness.RestoreObjectAsync(f.Item.Id)); Assert.Contains(f.Item.Id,f.Harness.PendingIds);
        f.Api.ContentMode=Mode.Normal; await f.Harness.ReconcileAsync(); Assert.True(await f.Harness.VerifyObjectAsync(f.Item.Id));
    }

    [Fact]
    public async Task H6_incomplete_metadata_retry_and_persistent_failure_keep_obligation()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.CorruptMetadataAsync(f.Item.Id);
        f.Api.MetadataMode=Mode.ApplyWrong; await Assert.ThrowsAsync<InvalidDataException>(()=>f.Harness.RestoreObjectAsync(f.Item.Id)); Assert.Contains(f.Item.Id,f.Harness.PendingIds);
        f.Api.MetadataMode=Mode.FailBefore; await f.Harness.ReconcileAsync(); await f.Harness.ReconcileAsync(); Assert.True(f.Harness.Attempts(f.Item.Id)>=2); Assert.NotNull(f.Harness.LastError(f.Item.Id));
        f.Api.MetadataMode=Mode.Normal; await f.Harness.ReconcileAsync(); Assert.True(await f.Harness.VerifyObjectAsync(f.Item.Id));
    }

    [Fact]
    public async Task H6_journal_failures_and_crashes_converge_conservatively()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); await f.Harness.BackupObjectAsync(f.Item.Id); await f.Harness.PersistAsync();
        f.Api.ContentMode=Mode.ApplyThenThrow; await Assert.ThrowsAsync<TimeoutException>(()=>f.Harness.CorruptContentAsync(f.Item.Id)); // crash API -> journal
        var afterCrash=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File); await afterCrash.ReconcileAsync(); Assert.True(await afterCrash.VerifyObjectAsync(f.Item.Id));
        afterCrash.SimulatePersistFailureBeforeReplace=true; await Assert.ThrowsAsync<IOException>(()=>afterCrash.PersistAsync());
        var lastValid=await DeferredDriveCorruptionHarness.LoadAsync(f.Api,scope.File); await lastValid.ReconcileAsync(); Assert.True(await lastValid.VerifyObjectAsync(f.Item.Id));
        await afterCrash.PersistAsync().ContinueWith(_=>Task.CompletedTask); // failure remains intentionally isolated from durable file
    }

    [Fact]
    public async Task H6_multi_object_partial_failure_cleanup_and_full_lifecycle()
    {
        using var scope=new TempScope(); var f=Fixture.Create(scope.File); var b=f.Add("b"); var c=f.Add("c");
        foreach(var id in new[]{f.Item.Id,b.Id,c.Id}) await f.Harness.BackupObjectAsync(id);
        foreach(var id in new[]{f.Item.Id,b.Id,c.Id}) await f.Harness.CorruptContentAsync(id);
        f.Api.FailContentOnceFor=b.Id; await f.Harness.ReconcileAsync(); Assert.Contains(b.Id,f.Harness.PendingIds); f.Api.FailContentOnceFor=null; await f.Harness.ReconcileAsync();
        Assert.All(new[]{f.Item.Id,b.Id,c.Id},id=>Assert.True(f.Api.IsOriginal(id)));
        f.Harness.SimulateCleanupFailure=true; await Assert.ThrowsAsync<IOException>(()=>f.Harness.CleanupAsync()); Assert.NotEqual(DeferredDriveCorruptionHarness.Phase.Completed,f.Harness.State);
        f.Harness.SimulateCleanupFailure=false; await f.Harness.CleanupAsync(); Assert.Empty(f.Harness.PendingIds); Assert.Equal(DeferredDriveCorruptionHarness.Phase.Completed,f.Harness.State);
    }

    private enum Mode { Normal, FailBefore, ApplyThenThrow, ApplyWrong }
    private sealed record Fixture(DeferredDriveCorruptionHarness Harness, FakeDrive Api, GoogleDriveItem Item, byte[] Bytes, Guid Probe, Guid Game, Guid Set)
    {
        public static Fixture Create(string path){var p=Guid.NewGuid();var g=Guid.NewGuid();var s=Guid.NewGuid();var item=ItemFor("a",p,g,s);var bytes=new byte[]{1,2,3,4};var api=new FakeDrive(item,bytes);var h=new DeferredDriveCorruptionHarness(api,p,g,s,"root",path);h.RegisterSyntheticObject(item,bytes);return new(h,api,item,bytes,p,g,s);}
        public GoogleDriveItem Add(string id){var item=ItemFor(id,Probe,Game,Set);Api.Add(item,new byte[]{1,2,3,4});Harness.RegisterSyntheticObject(item,new byte[]{1,2,3,4});return item;}
        private static GoogleDriveItem ItemFor(string id,Guid p,Guid g,Guid s)=>new(id,id,"application/test",["root"],new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",p.ToString("N")},{"GameId",g.ToString("N")},{"SaveSetId",s.ToString("N")}},false,4,null,"etag",1);
    }
    private sealed class FakeDrive : IGoogleDriveApi, IDeferredDriveSyntheticRecoveryApi
    {
        private readonly Dictionary<string,(GoogleDriveItem Item,byte[] Bytes,byte[] Original)> objects=[];
        public FakeDrive(GoogleDriveItem item,byte[] bytes)=>Add(item,bytes); public bool ReadFailure {get;set;} public Mode ContentMode {get;set;} public Mode MetadataMode {get;set;} public Mode DeleteMode {get;set;} public string? FailContentOnceFor {get;set;}
        public void Add(GoogleDriveItem item,byte[] bytes)=>objects[item.Id]=(item,bytes,bytes.ToArray()); public byte[] Content(string id)=>objects[id].Bytes.ToArray(); public bool IsOriginal(string id)=>objects[id].Bytes.SequenceEqual(objects[id].Original);
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default){if(ReadFailure)throw new IOException("read failed");return Task.FromResult(Content(id));}
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Task.FromResult(objects.TryGetValue(id,out var v)?v.Item:null);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> bytes,string mime,string? etag,CancellationToken ct=default)
        { var mode=FailContentOnceFor==id ? Mode.FailBefore : ContentMode; FailContentOnceFor=null; if(mode==Mode.FailBefore)throw new IOException("write failed");var old=objects[id];var actual=mode==Mode.ApplyWrong?new byte[]{99}:bytes.ToArray();var item=old.Item with {MimeType=mime};objects[id]=(item,actual,old.Original);if(mode==Mode.ApplyThenThrow)throw new TimeoutException("response lost");return Task.FromResult(item); }
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)
        { if(MetadataMode==Mode.FailBefore)throw new IOException("patch failed");var old=objects[id];var actual=MetadataMode==Mode.ApplyWrong?new Dictionary<string,string>{{"DeferredChaos","true"}}:props;var item=old.Item with {AppProperties=actual};objects[id]=(item,old.Bytes,old.Original);if(MetadataMode==Mode.ApplyThenThrow)throw new TimeoutException("response lost");return Task.FromResult(item); }
        public Task DeleteAsync(string id,CancellationToken ct=default){if(DeleteMode==Mode.FailBefore)throw new IOException("delete failed");objects.Remove(id);if(DeleteMode==Mode.ApplyThenThrow)throw new TimeoutException("response lost");return Task.CompletedTask;}
        public Task<GoogleDriveItem> RestoreSyntheticAsync(GoogleDriveItem item,ReadOnlyMemory<byte> bytes,CancellationToken ct=default){objects[item.Id]=(item,bytes.ToArray(),bytes.ToArray());return Task.FromResult(item);}
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>throw new NotSupportedException(); public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? a,IReadOnlyDictionary<string,string>b,CancellationToken c=default)=>throw new NotSupportedException(); public Task<GoogleDriveItem>CreateFolderAsync(string a,string b,IReadOnlyDictionary<string,string>c,CancellationToken d=default)=>throw new NotSupportedException(); public Task<GoogleDriveItem>UploadAsync(GoogleDriveUploadRequest a,CancellationToken b=default)=>throw new NotSupportedException(); public Task<GoogleDriveItem>MoveAsync(string a,string b,string c,IReadOnlyDictionary<string,string>d,CancellationToken e=default)=>throw new NotSupportedException();
    }
    private sealed class TempScope : IDisposable { private readonly string dir=Path.Combine(Path.GetTempPath(),"SynCore-H6-"+Guid.NewGuid().ToString("N")); public TempScope(){Directory.CreateDirectory(dir);}public string File=>Path.Combine(dir,"journal.json");public void Dispose(){if(Directory.Exists(dir))Directory.Delete(dir,true);} }
}

public sealed class DeferredDriveCorruptionHarnessDriveD1Tests
{
    [Fact]
    public async Task D1_real_drive_content_corruption_restore_and_cleanup()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DEFERRED_D1")!="1") return;
        var probe=Guid.NewGuid(); var game=Guid.NewGuid(); var set=Guid.NewGuid();
        var basePaths=new AppPaths(false); var credentials=new GoogleCredentialStore(basePaths); var credential=await credentials.LoadCredentialAsync()??throw new InvalidOperationException("Google Drive credentials are unavailable.");
        if(string.IsNullOrWhiteSpace(credential.RootFolderId)) throw new InvalidOperationException("Google Drive root is unavailable.");
        var directory=Path.Combine(Path.GetTempPath(),"SynCore-D1-"+probe.ToString("N")); Directory.CreateDirectory(directory);
        var journal=Path.Combine(directory,"journal.json"); var source=Path.Combine(directory,"original.bin"); var original=Enumerable.Range(0,257).Select(i=>(byte)((i*37+11)%256)).ToArray(); await File.WriteAllBytesAsync(source,original);
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(60)};
        var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official);
        var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,oauth),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(new AppPaths(false,Path.Combine(directory,"runtime"))));
        var props=new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",probe.ToString("N")},{"GameId",game.ToString("N")},{"SaveSetId",set.ToString("N")},{"SyntheticProbe","D1"}};
        GoogleDriveItem? root=null; GoogleDriveItem? file=null;
        try
        {
            root=await api.CreateFolderAsync(credential.RootFolderId!,"SYNCORE-DEFERRED-CHAOS-PROBE-"+probe.ToString("N"),props);
            Assert.Equal(root.Id,(await api.GetAsync(root.Id))?.Id);
            file=await api.UploadAsync(new GoogleDriveUploadRequest(Guid.NewGuid(),root.Id,"d1-original.bin",source,"application/octet-stream",props));
            var read=await api.GetAsync(file.Id)??throw new InvalidDataException("D1 object missing after upload"); var readBytes=await api.DownloadAsync(read.Id);
            Assert.Equal(original,readBytes); Assert.Equal(Convert.ToHexString(SHA256.HashData(original)),Convert.ToHexString(SHA256.HashData(readBytes))); Assert.Contains(root.Id,read.Parents); Assert.Equal(props.OrderBy(x=>x.Key),read.AppProperties.OrderBy(x=>x.Key));
            var harness=new DeferredDriveCorruptionHarness(api,probe,game,set,root.Id,journal); harness.RegisterSyntheticObject(read,original); await harness.BackupObjectAsync(read.Id); await harness.PersistAsync();
            Assert.Equal(original,harness.Backup(read.Id).Bytes);
            await harness.CorruptContentAsync(read.Id,new byte[]{200,201,202,203,204,205}); await harness.PersistAsync();
            var corrupt=await api.DownloadAsync(read.Id); Assert.NotEqual(Convert.ToHexString(SHA256.HashData(original)),Convert.ToHexString(SHA256.HashData(corrupt))); Assert.False(await harness.VerifyObjectAsync(read.Id)); Assert.Contains(read.Id,harness.PendingIds);
            await harness.RestoreObjectAsync(read.Id); var restored=await api.GetAsync(read.Id)??throw new InvalidDataException("D1 object missing after restore"); var restoredBytes=await api.DownloadAsync(read.Id);
            Assert.Equal(original,restoredBytes); Assert.Equal(Convert.ToHexString(SHA256.HashData(original)),Convert.ToHexString(SHA256.HashData(restoredBytes))); Assert.Equal(props.OrderBy(x=>x.Key),restored.AppProperties.OrderBy(x=>x.Key)); Assert.Contains(root.Id,restored.Parents); Assert.True(await harness.VerifyObjectAsync(read.Id));
            await harness.PersistAsync(); var reloaded=await DeferredDriveCorruptionHarness.LoadAsync(api,journal); await reloaded.ReconcileAsync(); Assert.True(await reloaded.VerifyObjectAsync(read.Id)); await reloaded.CleanupAsync(); Assert.Empty(reloaded.PendingIds);
        }
        finally
        {
            if(file is not null && await api.GetAsync(file.Id) is not null) await api.DeleteAsync(file.Id);
            if(root is not null && await api.GetAsync(root.Id) is not null) await api.DeleteAsync(root.Id);
            if(file is not null) Assert.Null(await api.GetAsync(file.Id));
            if(root is not null) Assert.Null(await api.GetAsync(root.Id));
            Directory.Delete(directory,true);
        }
    }
}
