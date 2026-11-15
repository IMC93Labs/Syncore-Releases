using System.Security.Cryptography;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FinalSafetyChaosValidationV0517Tests:IDisposable
{
    // Keep chaos fixtures isolated and writable on every supported test runner.
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHub_Test","FinalSafetyChaos","run-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task TwentyMultiGameCyclesPreserveHashesRejectCorruptionAndNeverUseTimestamps()
    {
        var codec=new SavePackageCodec();
        for(var cycle=0;cycle<20;cycle++)
        {
            var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var device1=Guid.NewGuid();var device2=Guid.NewGuid();
            var pc1=Directory.CreateDirectory(Path.Combine(root,$"cycle-{cycle}","pc1")).FullName;
            var pc2=Directory.CreateDirectory(Path.Combine(root,$"cycle-{cycle}","pc2")).FullName;
            var file1=Path.Combine(pc1,"slot.sav");var file2=Path.Combine(pc2,"slot.sav");
            await File.WriteAllTextAsync(file1,$"A-{cycle}");await File.WriteAllTextAsync(file2,$"A-{cycle}");
            File.SetLastWriteTimeUtc(file1,DateTime.UtcNow.AddYears(20));File.SetLastWriteTimeUtc(file2,DateTime.UtcNow.AddYears(-20));
            var a=await codec.CreateAsync(pc1,Path.Combine(root,$"cycle-{cycle}","A.gshpack"),game,set,device1,null,Guid.NewGuid(),createdUtc:DateTimeOffset.UtcNow.AddYears(20));
            await File.WriteAllTextAsync(file1,$"B-{cycle}");await File.WriteAllTextAsync(file2,$"C-{cycle}");
            var b=await codec.CreateAsync(pc1,Path.Combine(root,$"cycle-{cycle}","B.gshpack"),game,set,device1,a.CommitId,Guid.NewGuid(),createdUtc:DateTimeOffset.UtcNow.AddYears(-20));
            var c=await codec.CreateAsync(pc2,Path.Combine(root,$"cycle-{cycle}","C.gshpack"),game,set,device2,a.CommitId,Guid.NewGuid(),createdUtc:DateTimeOffset.UtcNow.AddYears(20));
            var hashes=new[]{Hash(a.LocalPath),Hash(b.LocalPath),Hash(c.LocalPath)};
            var branches=RemoteGraphResult.Build([Commit(a,null),Commit(b,a.CommitId),Commit(c,a.CommitId)]);Assert.True(branches.HasConflict);Assert.Null(branches.Current);Assert.Equal(new[]{b.CommitId,c.CommitId}.Order(StringComparer.Ordinal),branches.Tips.Select(value=>value.CommitId).Order(StringComparer.Ordinal));
            var corrupt=Path.Combine(root,$"cycle-{cycle}","truncated.gshpack");var bytes=await File.ReadAllBytesAsync(b.LocalPath);await File.WriteAllBytesAsync(corrupt,bytes[..(bytes.Length/2)]);await Assert.ThrowsAnyAsync<InvalidDataException>(()=>codec.ValidateAsync(corrupt,game,set));
            Assert.Equal(hashes,new[]{Hash(a.LocalPath),Hash(b.LocalPath),Hash(c.LocalPath)});
            var forward=RemoteGraphResult.Build([Commit(a,null),Commit(b,a.CommitId),Commit(c,b.CommitId,Guid.NewGuid().ToString("N"))]);Assert.False(forward.HasConflict);Assert.Equal(b.CommitId,forward.Current!.ParentCommitId);
            Assert.NotEqual(Path.GetFullPath(pc1),Path.GetFullPath(pc2),StringComparer.OrdinalIgnoreCase);
        }
    }

    [Fact]
    [Trait("Category","RealGoogleDrive")]
    public async Task OptionalRealDriveProbeStaysInsideCanonicalRootAndLeavesNoResidue()
    {
        if(Environment.GetEnvironmentVariable("GSH_V0517_REAL_CHAOS")!="1")return;
        Assert.Equal("1",Environment.GetEnvironmentVariable("GSH_V0517_REAL_CHAOS_APPROVED"));Assert.Equal("1",Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE"));
        var paths=new AppPaths(false);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var audit=new AuditTrailService(paths,db);using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(100)};var endpoints=GoogleApiEndpoints.Official;var credentials=new GoogleCredentialStore(paths);var credential=await credentials.LoadCredentialAsync()??throw new InvalidOperationException("Falta la credencial aislada de Drive.");Assert.False(string.IsNullOrWhiteSpace(credential.RootFolderId));var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),endpoints,TimeSpan.FromMinutes(5));var tokens=new GoogleAccessTokenProvider(credentials,oauth,audit);var api=new GoogleDriveApiClient(http,tokens,endpoints,new GoogleUploadSessionStore(paths));
        var marker=new Dictionary<string,string>{{"gshType","final-safety-chaos"},{"gshApp","game-sync-hub"},{"IsSyntheticProbe","true"}};foreach(var stale in await api.ListAsync(credential.RootFolderId,marker))await api.DeleteAsync(stale.Id);
        GoogleDriveItem? container=null;try
        {
            container=await api.CreateFolderAsync(credential.RootFolderId,"_TEST_FinalSafetyChaos_v0517",marker);var payload=Enumerable.Range(0,786432).Select(value=>(byte)(value*31+17)).ToArray();var local=Path.Combine(root,"real-drive-payload.bin");Directory.CreateDirectory(root);await File.WriteAllBytesAsync(local,payload);var item=await api.UploadAsync(new(Guid.NewGuid(),container.Id,"Current.gshpack",local,"application/octet-stream",marker));var downloaded=await api.DownloadAsync(item.Id);Assert.Equal(SHA256.HashData(payload),SHA256.HashData(downloaded));
            var state=await api.UploadAsync(new(Guid.NewGuid(),container.Id,"state-incomplete.json",local,"application/json",marker));Assert.NotNull(await api.GetAsync(state.Id));Assert.Single(await api.ListAsync(credential.RootFolderId,marker));
        }
        finally{if(container is not null)await api.DeleteAsync(container.Id);}
        Assert.Empty(await api.ListAsync(credential.RootFolderId,marker));
    }

    private static RemoteCommit Commit(SavePackageRecord value,string? parent,string? commitId=null)=>new(){CommitId=commitId??value.CommitId,ParentCommitId=parent,PackageId=value.PackageId,PackageHash=value.PackageHash,ManifestHash=value.ManifestHash,GameId=value.GameId,SaveSetId=value.SaveSetId,DeviceId=value.DeviceId,OperationId=value.OperationId,CreatedUtc=value.CreatedUtc};
    private static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
}
