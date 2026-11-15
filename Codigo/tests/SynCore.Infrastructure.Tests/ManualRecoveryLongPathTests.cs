using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ManualRecoveryLongPathTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-route",Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(109,false)]
    [InlineData(110,true)]
    public void PropertyLimitCountsKeyAndValueUtf8Bytes(int length,bool hashed)
    {
        var path=new string('a',length);var reference=ManualRecoveryRouteManifest.Reference(path);
        Assert.Equal(hashed,ManualRecoveryRouteManifest.IsReference(reference));
        Assert.True(Encoding.UTF8.GetByteCount("gshRecoveryPath"+reference)<=124);
        Assert.NotEqual(ManualRecoveryRouteManifest.Reference(path),ManualRecoveryRouteManifest.Reference(path+"b"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LongRoutesPreserveExactNamesHashesAndRestartWithoutDuplicates(bool unicode)
    {
        var f=await Fixture();var parent=unicode?"%APPDATA%\\"+new string('界',48):"%APPDATA%\\"+new string('x',100);
        var snapshot=f.Snapshot with{PortableParent=parent,PortablePath=parent+"\\Save"};
        f.Api.FailNextMove();await Assert.ThrowsAsync<HttpRequestException>(()=>f.Store.PublishManualRecoveryAsync(snapshot));
        var store=new GoogleDriveImmutableCloudStore(f.Api,f.Credentials,new SavePackageCodec(),f.Paths);
        await store.PublishManualRecoveryAsync(snapshot);
        Assert.True(await store.IsManualRecoveryCurrentAsync(snapshot.GameId,"pkg-a",null,snapshot.PortablePath));
        Assert.Equal(snapshot.PortablePath,await store.ReadManualRecoveryPortablePathAsync(snapshot.GameId,snapshot.SaveSetId,"pkg-a"));
        var manual=f.Api.Items.Single(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        var manifest=f.Api.Items.Single(i=>i.Parents.Contains(manual.Id)&&i.Name==ManualRecoveryRouteManifest.FileName);
        var bytes=await f.Api.DownloadAsync(manifest.Id);
        Assert.Equal(snapshot.PortablePath,ManualRecoveryRouteManifest.Read(bytes,manual));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)),manifest.AppProperties["gshSha256"]);
        var payload=f.Api.Items.Single(i=>i.Name=="slot.sav");Assert.Equal("verified-save",Encoding.UTF8.GetString(await f.Api.DownloadAsync(payload.Id)));
        Assert.Contains(f.Api.Items,i=>i.Name==parent.Split('\\')[^1]);
        var sameNamedSave=f.Api.Items.Single(i=>i.Name==ManualRecoveryRouteManifest.FileName&&i.Parents.Contains(f.Api.Items.Single(v=>v.Name=="Save").Id));
        Assert.Equal("original-game-file",Encoding.UTF8.GetString(await f.Api.DownloadAsync(sameNamedSave.Id)));
        Assert.All(f.Api.Items.SelectMany(i=>i.AppProperties),p=>Assert.True(Encoding.UTF8.GetByteCount(p.Key+p.Value)<=124,p.Key));
        var count=f.Api.Items.Count;var uploads=f.Api.UploadRequests.Count;
        await store.PublishManualRecoveryAsync(snapshot);await store.PublishManualRecoveryAsync(snapshot);
        Assert.Equal(count,f.Api.Items.Count);Assert.Equal(uploads,f.Api.UploadRequests.Count);
        Assert.DoesNotContain(f.Api.Items,i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
    }

    [Fact]
    public async Task LegacyShortRouteAndLongRouteCanBeRepathedBothWays()
    {
        var f=await Fixture();await f.Store.PublishManualRecoveryAsync(f.Snapshot);
        Assert.Equal(f.Snapshot.PortablePath,await f.Store.ReadManualRecoveryPortablePathAsync(f.Snapshot.GameId,f.Snapshot.SaveSetId,"pkg-a"));
        var longParent="%APPDATA%\\"+new string('界',48);var route=new ManualRecoveryRoute(f.Snapshot.GameId,f.Snapshot.SaveSetId,"Ficticio","Save",longParent,"unused","readme","pkg-a",null,longParent+"\\Save");
        Assert.True(await f.Store.TryRepathManualRecoveryAsync(route));
        Assert.Equal(route.PortablePath,await f.Store.ReadManualRecoveryPortablePathAsync(route.GameId,route.SaveSetId,"pkg-a"));
        Assert.True(await f.Store.TryRepathManualRecoveryAsync(route with{PortableParent="%APPDATA%\\Other",PortablePath="%APPDATA%\\Other\\Save"}));
        Assert.Equal("%APPDATA%\\Other\\Save",await f.Store.ReadManualRecoveryPortablePathAsync(route.GameId,route.SaveSetId,"pkg-a"));
        var manual=f.Api.Items.Single(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        Assert.DoesNotContain(f.Api.Items,i=>i.Parents.Contains(manual.Id)&&i.Name==ManualRecoveryRouteManifest.FileName);
        Assert.Equal("verified-save",Encoding.UTF8.GetString(await f.Api.DownloadAsync(f.Api.Items.Single(i=>i.Name=="slot.sav").Id)));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("identity")]
    public async Task InvalidManifestCannotAttestSuccessAndIsRebuiltFromVerifiedSource(string fault)
    {
        var f=await Fixture();var parent="%APPDATA%\\"+new string('界',48);var snapshot=f.Snapshot with{PortableParent=parent,PortablePath=parent+"\\Save"};
        await f.Store.PublishManualRecoveryAsync(snapshot);var manual=f.Api.Items.Single(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        var manifest=f.Api.Items.Single(i=>i.Parents.Contains(manual.Id)&&i.Name==ManualRecoveryRouteManifest.FileName);
        if(fault=="missing")await f.Api.DeleteAsync(manifest.Id);
        else
        {
            var bytes=await f.Api.DownloadAsync(manifest.Id);
            if(fault=="identity")bytes=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(snapshot.GameId.ToString(),Guid.NewGuid().ToString()));
            else bytes[0]^=1;
            await f.Api.UpdateContentAsync(manifest.Id,bytes,manifest.MimeType,null);
            if(fault=="identity")await f.Api.UpdateMetadataAsync(manifest.Id,new Dictionary<string,string>(manifest.AppProperties){["gshSha256"]=Convert.ToHexString(SHA256.HashData(bytes))});
        }
        Assert.Null(await f.Store.ReadManualRecoveryPortablePathAsync(snapshot.GameId,snapshot.SaveSetId,"pkg-a"));
        Assert.False(await f.Store.IsManualRecoveryCurrentAsync(snapshot.GameId,"pkg-a",null,snapshot.PortablePath));
        await new GoogleDriveImmutableCloudStore(f.Api,f.Credentials,new SavePackageCodec(),f.Paths).PublishManualRecoveryAsync(snapshot);
        Assert.True(await f.Store.IsManualRecoveryCurrentAsync(snapshot.GameId,"pkg-a",null,snapshot.PortablePath));
        Assert.Equal(snapshot.PortablePath,await f.Store.ReadManualRecoveryPortablePathAsync(snapshot.GameId,snapshot.SaveSetId,"pkg-a"));
    }

    [Fact]
    public async Task InterruptedLongRouteRefreshResumesAndPreservesPreviousContent()
    {
        var f=await Fixture();var parent="%APPDATA%\\"+new string('界',48);var first=f.Snapshot with{PortableParent=parent,PortablePath=parent+"\\Save"};
        await f.Store.PublishManualRecoveryAsync(first);
        var source=Directory.CreateDirectory(Path.Combine(root,"next")).FullName;await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"next-save");
        var next=first with{CurrentSource=source,PreviousSource=first.CurrentSource,CurrentPackageId="pkg-b",PreviousPackageId="pkg-a"};
        var prepared=Assert.IsType<ManualRecoveryPreparation>(await f.Store.PrepareManualRecoveryAsync(next));f.Api.FailMutationNumber=2;
        await Assert.ThrowsAsync<HttpRequestException>(()=>f.Store.PromoteManualRecoveryAsync(next,prepared));
        var restarted=new GoogleDriveImmutableCloudStore(f.Api,f.Credentials,new SavePackageCodec(),f.Paths);
        Assert.False(await restarted.IsManualRecoveryCurrentAsync(next.GameId,"pkg-b","pkg-a",next.PortablePath));
        await restarted.PublishManualRecoveryAsync(next);await restarted.PromoteManualRecoveryAsync(next,prepared);
        Assert.True(await restarted.IsManualRecoveryCurrentAsync(next.GameId,"pkg-b","pkg-a",next.PortablePath));
        var slots=f.Api.Items.Where(i=>i.Name=="slot.sav").ToArray();Assert.Equal(2,slots.Length);
        var contents=new List<string>();foreach(var slot in slots)contents.Add(Encoding.UTF8.GetString(await f.Api.DownloadAsync(slot.Id)));
        Assert.Contains("next-save",contents);Assert.Contains("verified-save",contents);
        Assert.Single(f.Api.Items,i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        Assert.DoesNotContain(f.Api.Items,i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
    }

    [Fact]
    public async Task LegacyUnboundedRouteIsReadableAndMigratesWithoutLosingContent()
    {
        var f=await Fixture();var parent="%APPDATA%\\"+new string('界',48);var snapshot=f.Snapshot with{PortableParent=parent,PortablePath=parent+"\\Save"};
        await f.Store.PublishManualRecoveryAsync(snapshot);var manual=f.Api.Items.Single(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        // Emulate old metadata already present remotely; new writes remain strictly bounded.
        f.Api.EnforcePropertyLimits=false;
        await f.Api.UpdateMetadataAsync(manual.Id,new Dictionary<string,string>(manual.AppProperties){["gshRecoveryPath"]=snapshot.PortablePath!});
        await f.Api.DeleteAsync(f.Api.Items.Single(i=>i.Parents.Contains(manual.Id)&&i.Name==ManualRecoveryRouteManifest.FileName).Id);
        f.Api.EnforcePropertyLimits=true;
        Assert.Equal(snapshot.PortablePath,await f.Store.ReadManualRecoveryPortablePathAsync(snapshot.GameId,snapshot.SaveSetId,"pkg-a"));
        await f.Store.PublishManualRecoveryAsync(snapshot);
        Assert.True(await f.Store.IsManualRecoveryCurrentAsync(snapshot.GameId,"pkg-a",null,snapshot.PortablePath));
        Assert.Equal(manual.Id,f.Api.Items.Single(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery").Id);
        Assert.Equal("verified-save",Encoding.UTF8.GetString(await f.Api.DownloadAsync(f.Api.Items.Single(i=>i.Name=="slot.sav").Id)));
    }

    private async Task<(FakeGoogleDriveApi Api,MemoryCredentialStore Credentials,AppPaths Paths,GoogleDriveImmutableCloudStore Store,ManualRecoverySnapshot Snapshot)> Fixture()
    {
        var paths=new AppPaths(false,Path.Combine(root,"profile"));var api=new FakeGoogleDriveApi{EnforcePropertyLimits=true};var credentials=new MemoryCredentialStore();
        var driveRoot=await api.CreateFolderAsync("root","fake-root",new Dictionary<string,string>{{"gshType","root"}});
        await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});
        var source=Directory.CreateDirectory(Path.Combine(root,"save")).FullName;await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"verified-save");
        await File.WriteAllTextAsync(Path.Combine(source,ManualRecoveryRouteManifest.FileName),"original-game-file");
        var snapshot=new ManualRecoverySnapshot(Guid.NewGuid(),Guid.NewGuid(),"Ficticio",source,null,"Save","%APPDATA%\\Studio","unused","readme","pkg-a",PortablePath:"%APPDATA%\\Studio\\Save");
        return(api,credentials,paths,new(api,credentials,new SavePackageCodec(),paths),snapshot);
    }
}
