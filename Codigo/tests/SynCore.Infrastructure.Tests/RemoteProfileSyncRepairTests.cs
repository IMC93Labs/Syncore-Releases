using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteProfileSyncRepairTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-profile-repair-"+Guid.NewGuid().ToString("N"));
    private string Drive=>Path.Combine(root,"drive");

    [Fact]
    public async Task ArtworkWithoutAProfileIsUploadedAndReachesTheOtherPc()
    {
        var first=await Device.CreateAsync(Path.Combine(root,"first"),Drive);
        var game=new Game{Name="Sin ficha"};
        await first.Games.UpsertAsync(game);await first.Remote.SynchronizeAsync();
        var second=await Device.CreateAsync(Path.Combine(root,"second"),Drive);await second.Remote.SynchronizeAsync();
        Assert.Null((await second.Games.GetAsync(game.Id))!.CoverPath);

        // The images exist on the first PC, but no profile was ever saved for the card.
        game.CoverPath=Media("cover.jpg",1,2,3);await first.Games.UpsertAsync(game);
        await first.Remote.SynchronizeAsync();
        await second.Remote.SynchronizeAsync();

        var received=(await second.Games.GetAsync(game.Id))!.CoverPath;
        Assert.NotNull(received);Assert.Equal(new byte[]{1,2,3},await File.ReadAllBytesAsync(received));
    }

    [Fact]
    public async Task APcWithoutItsProfileCacheNeverReplacesTheProfileAlreadyInDrive()
    {
        var first=await Device.CreateAsync(Path.Combine(root,"first"),Drive);
        var game=new Game{Name="Con ficha",CoverPath=Media("original.jpg",1,1,1)};
        await first.Games.UpsertAsync(game);await first.Remote.SaveGameProfileAsync(game);await first.Remote.SynchronizeAsync();

        Directory.Delete(first.ProfileDirectory(game.Id),true);
        game.CoverPath=Media("other.jpg",9,9,9);game.UserEditedMetadataFields.Add(nameof(Game.CoverPath));await first.Games.UpsertAsync(game);
        await first.Remote.SynchronizeAsync();

        Assert.Equal(new byte[]{1,1,1},await File.ReadAllBytesAsync(Path.Combine(DriveProfile(game.Id),"cover.jpg")));
    }

    [Fact]
    public async Task ADamagedRemoteProfileDoesNotStopTheOtherGames()
    {
        var first=await Device.CreateAsync(Path.Combine(root,"first"),Drive);
        var damaged=new Game{Id=Guid.Parse("00000000-0000-0000-0000-000000000001"),Name="A dañada",CoverPath=Media("a.jpg",1)};
        var healthy=new Game{Id=Guid.Parse("00000000-0000-0000-0000-000000000002"),Name="B correcta",CoverPath=Media("b.jpg",2)};
        foreach(var game in new[]{damaged,healthy}){await first.Games.UpsertAsync(game);await first.Remote.SaveGameProfileAsync(game);}
        await first.Remote.SynchronizeAsync();
        await File.WriteAllTextAsync(Path.Combine(DriveProfile(damaged.Id),"metadata.json"),"{ broken");

        var second=await Device.CreateAsync(Path.Combine(root,"second"),Drive);
        var result=await second.Remote.SynchronizeAsync();

        Assert.True(result.Success);
        Assert.NotNull(await second.Games.GetAsync(damaged.Id));
        Assert.True(File.Exists((await second.Games.GetAsync(healthy.Id))!.CoverPath));
    }

    [Fact]
    public async Task AFailedUploadStaysPendingKeepsTheLocalImageAndLetsTheOthersUpload()
    {
        var first=await Device.CreateAsync(Path.Combine(root,"first"),Drive);
        var broken=new Game{Id=Guid.Parse("00000000-0000-0000-0000-000000000001"),Name="A",CoverPath=Media("a.jpg",1)};
        var other=new Game{Id=Guid.Parse("00000000-0000-0000-0000-000000000002"),Name="B",CoverPath=Media("b.jpg",2)};
        foreach(var game in new[]{broken,other}){await first.Games.UpsertAsync(game);await first.Remote.SaveGameProfileAsync(game);}
        await first.Remote.SynchronizeAsync();

        broken.CoverPath=Media("a-new.jpg",7);await first.Games.UpsertAsync(broken);await first.Remote.SaveGameProfileAsync(broken);
        other.CoverPath=Media("b-new.jpg",8);await first.Games.UpsertAsync(other);await first.Remote.SaveGameProfileAsync(other);
        // The cached image no longer matches its recorded hash, so this card cannot be uploaded.
        await File.WriteAllBytesAsync(Path.Combine(first.ProfileDirectory(broken.Id),"cover.jpg"),[6]);

        await first.Remote.SynchronizeAsync();

        Assert.True(File.Exists(Path.Combine(first.ProfileDirectory(broken.Id),"pending-upload")));
        Assert.False(File.Exists(Path.Combine(first.ProfileDirectory(other.Id),"pending-upload")));
        Assert.Equal(new byte[]{8},await File.ReadAllBytesAsync(Path.Combine(DriveProfile(other.Id),"cover.jpg")));
        // The older Drive copy was not downloaded over the pending one.
        Assert.Equal(new byte[]{6},await File.ReadAllBytesAsync(Path.Combine(first.ProfileDirectory(broken.Id),"cover.jpg")));
        Assert.Equal(broken.CoverPath,(await first.Games.GetAsync(broken.Id))!.CoverPath);
    }

    private string DriveProfile(Guid id)=>Path.Combine(Drive,"Library","GameProfiles",id.ToString("N"));
    private string Media(string name,params byte[] bytes){var directory=Path.Combine(root,"media");Directory.CreateDirectory(directory);var path=Path.Combine(directory,name);File.WriteAllBytes(path,bytes);return path;}
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch(IOException){}}

    private sealed record Device(AppPaths Paths,GameRepository Games,RemoteLibraryService Remote)
    {
        public string ProfileDirectory(Guid id)=>Path.Combine(Paths.RemoteLibraryDirectory,"GameProfiles",id.ToString("N"));
        public static async Task<Device> CreateAsync(string local,string drive)
        {
            var paths=new AppPaths(false,local,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
            var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);
            return new(paths,games,new RemoteLibraryService(new FileRemoteLibraryCatalogStore(drive),games,new GameInstallationRepository(db),new CloudStateRepository(db),paths));
        }
    }
}
