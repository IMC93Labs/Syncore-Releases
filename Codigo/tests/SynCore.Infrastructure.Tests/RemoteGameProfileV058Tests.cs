using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteGameProfileV058Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v058-"+Guid.NewGuid().ToString("N"));
    [Fact] public async Task FinalProfileAndThreeImagesRoundTripWithoutLocalPathsOrSavePackages()
    {
        var drive=Path.Combine(root,"FakeDrive");var source=await Context.CreateAsync(Path.Combine(root,"source"),drive);var media=CreateMedia("source-media");var id=Guid.NewGuid();var game=ProfileGame(id,media);await source.Games.UpsertAsync(game);await source.Remote.SaveGameProfileAsync(game);var package=Path.Combine(drive,"Juegos",id.ToString("N"),"Current","save.gshpack");Directory.CreateDirectory(Path.GetDirectoryName(package)!);await File.WriteAllTextAsync(package,"unchanged");var packageBytes=await File.ReadAllBytesAsync(package);await source.Remote.SynchronizeAsync();var metadata=Path.Combine(drive,"Library","GameProfiles",id.ToString("N"),"metadata.json");var json=await File.ReadAllTextAsync(metadata);Assert.DoesNotContain("LaunchPath",json);Assert.DoesNotContain("ResolvedExecutablePath",json);Assert.DoesNotContain("SavePath",json);Assert.DoesNotContain("WorkingDirectory",json);Assert.DoesNotContain(media,json);Assert.Equal(3,Directory.EnumerateFiles(Path.GetDirectoryName(metadata)!).Count(path=>Path.GetFileName(path)!="metadata.json"));Assert.Equal(packageBytes,await File.ReadAllBytesAsync(package));var target=await Context.CreateAsync(Path.Combine(root,"target"),drive);var result=await target.Remote.SynchronizeAsync();var restored=Assert.Single(await target.Games.GetAllAsync());Assert.Equal(id,restored.Id);Assert.Equal(game.Description,restored.Description);Assert.Equal("steam-public",restored.MetadataProviderId);Assert.Equal("958400",restored.MetadataExternalId);Assert.True(File.Exists(restored.IconPath));Assert.True(File.Exists(restored.CoverPath));Assert.True(File.Exists(restored.BackgroundPath));Assert.Null(restored.ExecutablePath);Assert.Null(restored.WorkingDirectory);Assert.Equal(1,result.Imported);
    }
    [Fact] public async Task ManualEditsWinAndOfflineProfileUploadsOnNextSynchronization()
    {
        var drive=Path.Combine(root,"offline-drive");var context=await Context.CreateAsync(Path.Combine(root,"offline"),drive);var media=CreateMedia("offline-media");var game=ProfileGame(Guid.NewGuid(),media);game.Name="Título manual";game.UserEditedMetadataFields.Add(nameof(Game.Name));await context.Games.UpsertAsync(game);await context.Remote.SaveGameProfileAsync(game);Assert.False(File.Exists(Path.Combine(drive,"Library","GameProfiles",game.Id.ToString("N"),"metadata.json")));await context.Remote.SynchronizeAsync();Assert.True(File.Exists(Path.Combine(drive,"Library","GameProfiles",game.Id.ToString("N"),"metadata.json")));var incoming=new Game{Id=game.Id,Name="Nombre local protegido",UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.Name)}};Assert.True(await context.Remote.RestoreGameProfileAsync(incoming));Assert.Equal("Nombre local protegido",incoming.Name);
    }
    [Fact] public async Task MissingEditedImageFromPreviousComputerIsRestoredFromRemoteProfile()
    {
        var drive=Path.Combine(root,"image-drive");var source=await Context.CreateAsync(Path.Combine(root,"image-source"),drive);
        var media=CreateMedia("image-media");var game=ProfileGame(Guid.NewGuid(),media);
        game.UserEditedMetadataFields.UnionWith([nameof(Game.IconPath),nameof(Game.CoverPath),nameof(Game.BackgroundPath)]);
        await source.Games.UpsertAsync(game);await source.Remote.SaveGameProfileAsync(game);await source.Remote.SynchronizeAsync();
        var target=await Context.CreateAsync(Path.Combine(root,"image-target"),drive);
        var recovered=new Game{Id=game.Id,Name=game.Name,IconPath=@"Z:\OldPC\icon.png",CoverPath=@"Z:\OldPC\cover.jpg",
            BackgroundPath=@"Z:\OldPC\hero.jpg",UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase)
            {nameof(Game.IconPath),nameof(Game.CoverPath),nameof(Game.BackgroundPath)}};
        Assert.True(await target.Remote.RestoreGameProfileAsync(recovered));
        Assert.True(File.Exists(recovered.IconPath));Assert.True(File.Exists(recovered.CoverPath));Assert.True(File.Exists(recovered.BackgroundPath));
        Assert.Equal(game.Id,recovered.Id);
    }
    [Fact] public async Task TombstoneBlocksAutomaticImportButExplicitRestoreKeepsProfile()
    {
        var drive=Path.Combine(root,"tombstone-drive");var source=await Context.CreateAsync(Path.Combine(root,"tombstone-source"),drive);var game=ProfileGame(Guid.NewGuid(),CreateMedia("tombstone-media"));await source.Games.UpsertAsync(game);await source.Remote.SaveGameProfileAsync(game);await source.Remote.SynchronizeAsync();var catalog=(await source.Store.ReadAsync())!;catalog.Games.Single().IsRemovedFromLibrary=true;catalog.Games.Single().LibraryStateUpdatedUtc=DateTimeOffset.UtcNow;await source.Store.PublishAsync(catalog);var clean=await Context.CreateAsync(Path.Combine(root,"tombstone-clean"),drive);await clean.Remote.SynchronizeAsync();var remembered=Assert.Single(await clean.Games.GetAllAsync());Assert.True(remembered.IsRemovedFromLibrary);Assert.False(remembered.IsInstalled);var restored=new Game{Id=game.Id,Name="Restaurado"};Assert.True(await clean.Remote.RestoreGameProfileAsync(restored));Assert.Equal(game.Description,restored.Description);Assert.Equal(game.Id,restored.Id);
    }
    [Fact] public async Task LegacyCatalogWithoutProfileStillRecoversAsBefore()
    {
        var drive=Path.Combine(root,"legacy-drive");var store=new FileRemoteLibraryCatalogStore(drive);var id=Guid.NewGuid();await store.PublishAsync(new(){OperationId=Guid.NewGuid(),Games=[new(){GameId=id,Name="Juego legacy",Description="Catálogo anterior"}]});var clean=await Context.CreateAsync(Path.Combine(root,"legacy-clean"),drive);await clean.Remote.SynchronizeAsync();var game=Assert.Single(await clean.Games.GetAllAsync());Assert.Equal(id,game.Id);Assert.Equal("Catálogo anterior",game.Description);Assert.Null(game.CoverPath);
    }
    private Game ProfileGame(Guid id,string media)=>new(){Id=id,Name="Project CARS 3",SortName="Project CARS 3",Description="Descripción definitiva",Developer="Slightly Mad Studios",Publisher="Bandai Namco",ReleaseDate=new DateTimeOffset(2020,8,28,0,0,0,TimeSpan.Zero),Platforms=["Windows"],Genres=["Carreras"],MetadataProviderId="steam-public",MetadataExternalId="958400",IconPath=Path.Combine(media,"icon.png"),CoverPath=Path.Combine(media,"cover.jpg"),BackgroundPath=Path.Combine(media,"hero.jpg"),ExecutablePath=@"C:\Games\PCARS3\pCARS3.exe",WorkingDirectory=@"C:\Games\PCARS3",UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.Description)}};
    private string CreateMedia(string name){var path=Path.Combine(root,name);Directory.CreateDirectory(path);File.WriteAllBytes(Path.Combine(path,"icon.png"),[1,2,3]);File.WriteAllBytes(Path.Combine(path,"cover.jpg"),[4,5,6]);File.WriteAllBytes(Path.Combine(path,"hero.jpg"),[7,8,9]);return path;}
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    private sealed record Context(AppPaths Paths,GameRepository Games,FileRemoteLibraryCatalogStore Store,RemoteLibraryService Remote){public static async Task<Context> CreateAsync(string local,string drive){var paths=new AppPaths(false,local,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var store=new FileRemoteLibraryCatalogStore(drive);return new(paths,games,store,new RemoteLibraryService(store,games,new GameInstallationRepository(db),new CloudStateRepository(db),paths));}}
}
