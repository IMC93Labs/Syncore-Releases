using System.Security.Cryptography;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ManualRecoveryT3InterruptionTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-T3-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task M0_M4_restart_lost_response_and_idempotence_keep_current_valid()
    {
        var paths=new AppPaths(false,Path.Combine(root,"app"));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var game=Guid.NewGuid();var set=Guid.NewGuid();var n=Save("N","N");var next=Save("N1","N+1");var a=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);var first=Snapshot(game,set,n,"pkg-n",null,"commit-n");await a.PublishManualRecoveryAsync(first);var saves=Saves(api,game);var current=Current(api,saves.Id);var currentId=current.Id;

        Assert.Equal("pkg-n",current.AppProperties["gshCurrentPackage"]); // M0
        var candidate=Snapshot(game,set,next,"pkg-n1","pkg-n","commit-n1");var prepared=Assert.IsType<ManualRecoveryPreparation>(await a.PrepareManualRecoveryAsync(candidate));
        Assert.Equal(currentId,Current(api,saves.Id).Id);Assert.Equal("pkg-n",Current(api,saves.Id).AppProperties["gshCurrentPackage"]); // M1: partial is invisible

        var b=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);Assert.False(await b.IsManualRecoveryCurrentAsync(game,"pkg-n1","pkg-n",candidate.PortablePath));
        await b.PromoteManualRecoveryAsync(candidate,prepared); // M2/M3: a fresh context completes the durable stage
        current=Current(api,saves.Id);Assert.Equal(currentId,current.Id);Assert.Equal("pkg-n1",current.AppProperties["gshCurrentPackage"]);Assert.Equal("pkg-n",current.AppProperties["gshPreviousPackage"]);Assert.True(await b.IsManualRecoveryCurrentAsync(game,"pkg-n1","pkg-n",candidate.PortablePath));

        await a.PromoteManualRecoveryAsync(candidate,prepared); // lost response/retry
        await new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths).PublishManualRecoveryAsync(candidate); // restart/idempotence/M4
        Assert.Single(Children(api,saves.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.DoesNotContain(Children(api,saves.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");Assert.Equal("N+1",await DriveText(api,Current(api,saves.Id).Id,"Save/slot.sav"));
    }

    private ManualRecoverySnapshot Snapshot(Guid game,Guid set,string source,string current,string? previous,string commit)=>new(game,set,"Synthetic T3",source,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"README",current,previous,null,@"%APPDATA%\Save",source,commit,Hash(source));
    private string Save(string name,string value){var path=Path.Combine(root,name);Directory.CreateDirectory(path);File.WriteAllText(Path.Combine(path,"slot.sav"),value);return path;}
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
    private static GoogleDriveItem Saves(FakeGoogleDriveApi api,Guid game){var folder=api.Items.Single(value=>value.AppProperties.GetValueOrDefault("gshGame")==game.ToString("N")&&value.AppProperties.GetValueOrDefault("gshType")=="game");return Children(api,folder.Id).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="game-saves");}
    private static GoogleDriveItem Current(FakeGoogleDriveApi api,string saves)=>Children(api,saves).Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
    private static IReadOnlyList<GoogleDriveItem> Children(FakeGoogleDriveApi api,string parent)=>api.Items.Where(value=>value.Parents.Contains(parent)).ToArray();
    private static async Task<string> DriveText(FakeGoogleDriveApi api,string root,string relative){var current=root;var parts=relative.Split('/');foreach(var part in parts){var item=Children(api,current).Single(value=>value.Name==part);if(part==parts[^1])return System.Text.Encoding.UTF8.GetString(await api.DownloadAsync(item.Id));current=item.Id;}throw new InvalidOperationException();}
}
