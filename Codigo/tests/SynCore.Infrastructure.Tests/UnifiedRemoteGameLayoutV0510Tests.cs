using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class UnifiedRemoteGameLayoutV0510Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-layout-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Import_name_is_used_for_new_folder_but_existing_folder_keeps_its_name()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var id=Guid.NewGuid();
        var first=await GoogleDriveUnifiedLayout.GetGameAsync(drive,"games",id,"Confirmed Game",true,default);
        Assert.NotNull(first);Assert.Equal(GoogleDriveUnifiedLayout.SafeGameFolderName("Confirmed Game",id),first.Game.Name);
        var existing=await GoogleDriveUnifiedLayout.GetGameAsync(drive,"games",id,"Changed Later",true,default,existingFolderName:first.Game.Name);
        Assert.Equal(first.Game.Id,existing!.Game.Id);Assert.Equal(first.Game.Name,existing.Game.Name);
        Assert.Single(drive.Children("games"),x=>x.AppProperties.GetValueOrDefault("gshGame")==id.ToString("N"));
    }

    [Fact]
    public async Task ConcurrentGameFolderCreationCreatesOneLogicalSectionPerGame()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var paths=new AppPaths(false,Path.Combine(root,"sections"));paths.EnsureDirectories();var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),paths);var gameId=Guid.NewGuid();var source=Path.Combine(root,"sections-media");Directory.CreateDirectory(source);var icon=await Image(source,"icon.ico","ace");
        var profile=new RemoteGameProfile{GameId=gameId,Name="ACE COMBAT 7",Provider="Steam",ExternalId="502500",Icon=icon};
        await Task.WhenAll(Enumerable.Range(0,24).Select(_=>store.PublishProfileAsync(profile,source)));
        var game=Assert.Single(drive.Children("games"),value=>value.AppProperties.GetValueOrDefault("gshGame")==gameId.ToString("N"));
        var sections=drive.Children(game.Id);Assert.Single(sections,value=>value.Name=="Información"&&value.AppProperties.GetValueOrDefault("gshType")=="game-information");Assert.Single(sections,value=>value.Name=="Multimedia"&&value.AppProperties.GetValueOrDefault("gshType")=="game-media");Assert.Single(sections,value=>value.Name=="Partidas"&&value.AppProperties.GetValueOrDefault("gshType")=="game-saves");
    }

    [Fact]
    public async Task ConcurrentProfileAndSavePreparationShareCanonicalGameFolders()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var paths=new AppPaths(false,Path.Combine(root,"concurrent"));paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),paths);var provider=new GoogleDriveSyncProvider(drive,new Credentials(),new AuditTrailService(paths,db),paths);var gameId=Guid.NewGuid();var profileId=Guid.NewGuid();var source=Path.Combine(root,"concurrent-media");Directory.CreateDirectory(source);var icon=await Image(source,"icon.ico","ace");
        var profile=new RemoteGameProfile{GameId=gameId,Name="ACE COMBAT 7",Provider="Steam",ExternalId="502500",Icon=icon};var locator=GoogleDriveRemoteLocator.Create("account","root",profileId,gameId,"ACE COMBAT 7","Partida principal");

        await Task.WhenAll(Enumerable.Range(0,8).Select(index=>index%2==0?store.PublishProfileAsync(profile,source):provider.CheckCapabilitiesAsync(locator,true)));

        var game=Assert.Single(drive.Children("games"),value=>value.AppProperties.GetValueOrDefault("gshGame")==gameId.ToString("N"));
        var sections=drive.Children(game.Id);Assert.Single(sections,value=>value.AppProperties.GetValueOrDefault("gshType")=="game-information");Assert.Single(sections,value=>value.AppProperties.GetValueOrDefault("gshType")=="game-media");Assert.Single(sections,value=>value.AppProperties.GetValueOrDefault("gshType")=="game-saves");
    }

    [Fact]
    public async Task RepeatedRetriesAfterCreationReuseCanonicalFolders()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var paths=new AppPaths(false,Path.Combine(root,"retries"));paths.EnsureDirectories();var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),paths);var gameId=Guid.NewGuid();var source=Path.Combine(root,"retries-media");Directory.CreateDirectory(source);var icon=await Image(source,"icon.ico","retry");var profile=new RemoteGameProfile{GameId=gameId,Name="Juego nuevo sin saves",Icon=icon};
        for(var attempt=0;attempt<12;attempt++)await store.PublishProfileAsync(profile,source);
        var game=Assert.Single(drive.Children("games"),value=>value.AppProperties.GetValueOrDefault("gshGame")==gameId.ToString("N"));Assert.Equal(3,drive.Children(game.Id).Count(value=>value.AppProperties.GetValueOrDefault("gshGame")==gameId.ToString("N")));
    }

    [Fact]
    public async Task ExistingDuplicateSectionsUseOnlyNonEmptyCanonical()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var gameId=Guid.NewGuid();var game=await drive.CreateFolderAsync("games","ACE COMBAT 7 - "+gameId.ToString("N")[..8],new Dictionary<string,string>{{"gshType","game"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var empty=await drive.CreateFolderAsync(game.Id,"Multimedia",new Dictionary<string,string>{{"gshType","game-media"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var canonical=await drive.CreateFolderAsync(game.Id,"Multimedia",new Dictionary<string,string>{{"gshType","game-media"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var payload=Path.Combine(root,"payload.txt");Directory.CreateDirectory(root);await File.WriteAllTextAsync(payload,"contenido");
        await drive.UploadAsync(new(Guid.NewGuid(),canonical.Id,"cover.jpg",payload,"image/jpeg",new Dictionary<string,string>{{"gshType","game-profile-image"},{"gshGameId",gameId.ToString("N")},{"gshRole","cover"},{"gshSha256","fixture"}}));
        var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),new AppPaths(false,Path.Combine(root,"dedupe-nonempty")));var media=Path.Combine(root,"dedupe-media");Directory.CreateDirectory(media);var icon=await Image(media,"icon.ico","icon");
        await store.PublishProfileAsync(new RemoteGameProfile{GameId=gameId,Name="ACE COMBAT 7",Icon=icon},media);
        Assert.Contains(drive.Children(empty.Id),value=>value.Name=="icon.ico");
        Assert.DoesNotContain(drive.Children(game.Id),value=>value.Id==canonical.Id);
    }

    [Fact]
    public async Task ExistingDuplicateSectionsMoveSecondaryContentIntoExactFolder()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var gameId=Guid.NewGuid();var game=await drive.CreateFolderAsync("games","ACE COMBAT 7 - "+gameId.ToString("N")[..8],new Dictionary<string,string>{{"gshType","game"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var exact=await drive.CreateFolderAsync(game.Id,"Multimedia",new Dictionary<string,string>{{"gshType","game-media"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var secondary=await drive.CreateFolderAsync(game.Id,"Multimedia (1)",new Dictionary<string,string>{{"gshType","game-media"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var payload=Path.Combine(root,"payload-secondary.txt");Directory.CreateDirectory(root);await File.WriteAllTextAsync(payload,"contenido");
        await drive.UploadAsync(new(Guid.NewGuid(),secondary.Id,"cover.jpg",payload,"image/jpeg",new Dictionary<string,string>{{"gshType","game-profile-image"},{"gshGameId",gameId.ToString("N")},{"gshRole","cover"},{"gshSha256","fixture"}}));
        var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),new AppPaths(false,Path.Combine(root,"dedupe-secondary")));var media=Path.Combine(root,"dedupe-secondary-media");Directory.CreateDirectory(media);var icon=await Image(media,"icon.ico","icon");
        await store.PublishProfileAsync(new RemoteGameProfile{GameId=gameId,Name="ACE COMBAT 7",Icon=icon},media);
        Assert.Contains(drive.Children(exact.Id),value=>value.Name=="icon.ico");
        Assert.DoesNotContain(drive.Children(game.Id),value=>value.Id==secondary.Id);
        Assert.DoesNotContain(drive.Children(game.Id),value=>value.Name.Contains("(1)",StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExistingDuplicateSectionsWithTwoNonEmptyFoldersRequireRepair()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var gameId=Guid.NewGuid();var game=await drive.CreateFolderAsync("games","ACE COMBAT 7 - "+gameId.ToString("N")[..8],new Dictionary<string,string>{{"gshType","game"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var first=await drive.CreateFolderAsync(game.Id,"Multimedia",new Dictionary<string,string>{{"gshType","game-media"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var second=await drive.CreateFolderAsync(game.Id,"Multimedia",new Dictionary<string,string>{{"gshType","game-media"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var payload=Path.Combine(root,"payload2.txt");Directory.CreateDirectory(root);await File.WriteAllTextAsync(payload,"contenido");
        await drive.UploadAsync(new(Guid.NewGuid(),first.Id,"a.jpg",payload,"image/jpeg",new Dictionary<string,string>{{"gshType","fixture"}}));await drive.UploadAsync(new(Guid.NewGuid(),second.Id,"b.jpg",payload,"image/jpeg",new Dictionary<string,string>{{"gshType","fixture"}}));
        var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),new AppPaths(false,Path.Combine(root,"dedupe-conflict")));var media=Path.Combine(root,"dedupe-conflict-media");Directory.CreateDirectory(media);var icon=await Image(media,"icon.ico","icon");
        var ex=await Assert.ThrowsAsync<InvalidDataException>(()=>store.PublishProfileAsync(new RemoteGameProfile{GameId=gameId,Name="ACE COMBAT 7",Icon=icon},media));
        Assert.Contains("Conflicto remoto",ex.Message);
    }

    [Fact]
    public async Task ExistingDuplicateSectionsAllEmptyChooseSingleCanonicalWithoutCreatingMore()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var gameId=Guid.NewGuid();var game=await drive.CreateFolderAsync("games","ACE COMBAT 7 - "+gameId.ToString("N")[..8],new Dictionary<string,string>{{"gshType","game"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        await drive.CreateFolderAsync(game.Id,"Multimedia",new Dictionary<string,string>{{"gshType","game-media"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        await drive.CreateFolderAsync(game.Id,"Multimedia",new Dictionary<string,string>{{"gshType","game-media"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}});
        var before=drive.Children(game.Id).Count(value=>value.AppProperties.GetValueOrDefault("gshType")=="game-media");
        var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),new AppPaths(false,Path.Combine(root,"dedupe-empty")));var media=Path.Combine(root,"dedupe-empty-media");Directory.CreateDirectory(media);var icon=await Image(media,"icon.ico","icon");
        await store.PublishProfileAsync(new RemoteGameProfile{GameId=gameId,Name="ACE COMBAT 7",Icon=icon},media);
        Assert.Equal(before,drive.Children(game.Id).Count(value=>value.AppProperties.GetValueOrDefault("gshType")=="game-media"));
    }

    [Fact]
    public async Task ManagedProfileFilesKeepTheirIdentityWhenChangedAndAreNoOpsWhenUnchanged()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var paths=new AppPaths(false,Path.Combine(root,"stable-files"));paths.EnsureDirectories();var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),paths);var gameId=Guid.NewGuid();var source=Path.Combine(root,"stable-files-media");Directory.CreateDirectory(source);
        var firstIcon=await Image(source,"icon.ico","first");var first=new RemoteGameProfile{GameId=gameId,Name="Juego estable",Description="Primera",Icon=firstIcon};await store.PublishProfileAsync(first,source);
        var game=Assert.Single(drive.Children("games"),item=>item.AppProperties.GetValueOrDefault("gshGame")==gameId.ToString("N"));var media=Assert.Single(drive.Children(game.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="game-media");var information=Assert.Single(drive.Children(game.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="game-information");var iconId=Assert.Single(drive.Children(media.Id),item=>item.AppProperties.GetValueOrDefault("gshRole")=="icon").Id;var metadataId=Assert.Single(drive.Children(information.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="game-profile-metadata").Id;
        var secondIcon=await Image(source,"icon.ico","second");var second=new RemoteGameProfile{GameId=gameId,Name="Juego estable",Description="Segunda",Icon=secondIcon};await store.PublishProfileAsync(second,source);
        Assert.Equal(media.Id,Assert.Single(drive.Children(game.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="game-media").Id);Assert.Equal(iconId,Assert.Single(drive.Children(media.Id),item=>item.AppProperties.GetValueOrDefault("gshRole")=="icon").Id);Assert.Equal(metadataId,Assert.Single(drive.Children(information.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="game-profile-metadata").Id);
        var writes=drive.ManagedWriteCount;await store.PublishProfileAsync(second,source);Assert.Equal(writes,drive.ManagedWriteCount);
    }

    [Fact]
    public async Task DuplicateManagedProfileFileIsCleanedOnlyWhenItsContentIsIdentical()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var paths=new AppPaths(false,Path.Combine(root,"stable-duplicates"));paths.EnsureDirectories();var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),paths);var gameId=Guid.NewGuid();var source=Path.Combine(root,"stable-duplicates-media");Directory.CreateDirectory(source);var icon=await Image(source,"icon.ico","same");var profile=new RemoteGameProfile{GameId=gameId,Name="Juego estable",Icon=icon};await store.PublishProfileAsync(profile,source);
        var game=Assert.Single(drive.Children("games"),item=>item.AppProperties.GetValueOrDefault("gshGame")==gameId.ToString("N"));var media=Assert.Single(drive.Children(game.Id),item=>item.AppProperties.GetValueOrDefault("gshType")=="game-media");await drive.UploadAsync(new(Guid.NewGuid(),media.Id,"icon-copy.ico",Path.Combine(source,"icon.ico"),"application/octet-stream",new Dictionary<string,string>{{"gshType","game-profile-image"},{"gshGameId",gameId.ToString("N")},{"gshRole","icon"},{"gshSha256",icon.Sha256}}));
        await store.PublishProfileAsync(profile,source);Assert.Single(drive.Children(media.Id),item=>item.AppProperties.GetValueOrDefault("gshRole")=="icon");
    }

    [Fact]
    public async Task ProfileCatalogRecoveryAndDeletionUseOneReadableGameFolder()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var paths=new AppPaths(false,root);paths.EnsureDirectories();var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),paths);var gameId=Guid.NewGuid();var source=Path.Combine(root,"media");Directory.CreateDirectory(source);
        var icon=await Image(source,"icon.ico","icon");var cover=await Image(source,"cover.jpg","cover");var background=await Image(source,"background.jpg","background");var profile=new RemoteGameProfile{GameId=gameId,Name="Juego / con \\ símbolos : "+new string('X',140),Description="Ficha final",Icon=icon,Cover=cover,Background=background};

        await store.PublishProfileAsync(profile,source);await store.PublishAsync(new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[new(){GameId=gameId,Name=profile.Name}]});
        var rootChildren=drive.Children("root");Assert.Equal(2,rootChildren.Count);Assert.Contains(rootChildren,value=>value.Id=="games");var system=Assert.Single(rootChildren,value=>value.AppProperties.GetValueOrDefault("gshType")=="system");Assert.Equal("Sistema - no tocar",system.Name);Assert.DoesNotContain(rootChildren,value=>value.Name=="Fichas de juegos"||value.Name=="library-catalog.json");Assert.Single(drive.Children(system.Id),value=>value.Name=="library-catalog.json");
        var game=Assert.Single(drive.Children("games"));Assert.Equal(gameId.ToString("N"),game.AppProperties.GetValueOrDefault("gshGame"));Assert.EndsWith(" - "+gameId.ToString("N")[..8],game.Name);Assert.DoesNotContain('/',game.Name);Assert.True(game.Name.Length<=100);
        var sections=drive.Children(game.Id);var information=Assert.Single(sections,value=>value.Name=="Información");var multimedia=Assert.Single(sections,value=>value.Name=="Multimedia");var saves=Assert.Single(sections,value=>value.Name=="Partidas");Assert.Single(drive.Children(information.Id),value=>value.Name=="metadata.json");Assert.Equal(["background.jpg","cover.jpg","icon.ico"],drive.Children(multimedia.Id).Select(value=>value.Name).Order().ToArray());Assert.Empty(drive.Children(saves.Id));

        var recovered=await store.ReadProfileAsync(gameId,Path.Combine(root,"recovered"));Assert.NotNull(recovered);Assert.Equal(profile.Name,recovered!.Name);Assert.Equal("Ficha final",recovered.Description);Assert.True(File.Exists(Path.Combine(root,"recovered","cover.jpg")));
        for(var cycle=0;cycle<5;cycle++){await store.PublishProfileAsync(profile,source);await store.PublishAsync(new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[new(){GameId=gameId,Name=profile.Name}]});}
        Assert.Single(drive.Children("games"));Assert.Single(drive.Children(information.Id),value=>value.Name=="metadata.json");Assert.Equal(3,drive.Children(multimedia.Id).Count);

        var deletion=new GoogleDriveRemoteGameDeletionService(drive,new Credentials());var result=await deletion.DeleteAsync(gameId);Assert.True(result.Success,result.Message);Assert.Empty(drive.Children("games"));var catalog=await store.ReadAsync();Assert.NotNull(catalog);Assert.Empty(catalog!.Games);Assert.Equal(2,drive.Children("root").Count);
    }

    [Fact]
    public async Task EmptyPcRecoversPortableLibraryStateAndReinstallationReusesIdentity()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var pc1=new AppPaths(false,Path.Combine(root,"pc1"),deviceIdOverride:Guid.NewGuid());pc1.EnsureDirectories();var publisher=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),pc1);var media=Path.Combine(root,"pc1-media");Directory.CreateDirectory(media);
        var first=Guid.NewGuid();var second=Guid.NewGuid();var removed=Guid.NewGuid();
        async Task Publish(Guid id,string name,string external){var icon=await Image(media,$"icon-{id:N}.ico","icon-"+id);var cover=await Image(media,$"cover-{id:N}.jpg","cover-"+id);var background=await Image(media,$"background-{id:N}.jpg","background-"+id);await publisher.PublishProfileAsync(new RemoteGameProfile{GameId=id,Name=name,Description="Descripción "+name,Developer="Estudio",Provider="Steam",ExternalId=external,Icon=icon,Cover=cover,Background=background},media);}
        await Publish(first,"Juego Alfa","1001");await Publish(second,"Juego Beta","1002");var firstSet=CloudIdentity.SaveSetId(first);var catalog=new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[new(){GameId=first,Name="Juego Alfa",SaveSets=[new(){SaveSetId=firstSet,CurrentCommitId="commit-b",CurrentPackageId="package-b",PreviousCommitId="commit-a",PreviousPackageId="package-a",CurrentAvailable=true,PreviousAvailable=true}]},new(){GameId=second,Name="Juego Beta"},new(){GameId=removed,Name="Juego retirado",IsRemovedFromLibrary=true}]};await publisher.PublishAsync(catalog);

        var pc2=new AppPaths(false,Path.Combine(root,"pc2"),deviceIdOverride:Guid.NewGuid());pc2.EnsureDirectories();var db=new SqliteDatabase(pc2);await db.InitializeAsync();var games=new GameRepository(db);var installations=new GameInstallationRepository(db);var cloud=new CloudStateRepository(db);var service=new RemoteLibraryService(new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),pc2),games,installations,cloud,pc2,new AuditTrailService(pc2,db));
        var recovered=await service.SynchronizeAsync();Assert.Equal(2,recovered.Imported);Assert.Equal("Se han recuperado 2 juegos de Google Drive",recovered.Message);var values=await games.GetAllAsync();Assert.Equal(3,values.Count);Assert.Contains(values,value=>value.Id==removed&&value.IsRemovedFromLibrary);var alpha=Assert.Single(values,value=>value.Id==first);Assert.Equal("Steam",alpha.MetadataProviderId);Assert.Equal("1001",alpha.MetadataExternalId);Assert.Equal("Descripción Juego Alfa",alpha.Description);Assert.True(File.Exists(alpha.IconPath));Assert.True(File.Exists(alpha.CoverPath));Assert.True(File.Exists(alpha.BackgroundPath));Assert.DoesNotContain(Path.GetFullPath(pc1.Root),Path.GetFullPath(alpha.IconPath!),StringComparison.OrdinalIgnoreCase);Assert.Null(alpha.ExecutablePath);Assert.Null(alpha.ShortcutPath);Assert.Null(alpha.WorkingDirectory);Assert.Empty(await installations.GetAllAsync());
        var state=Assert.IsType<GameSaveSet>(await cloud.GetSaveSetAsync(first,pc2.CurrentDeviceId));Assert.Equal("commit-b",state.CurrentCommitId);Assert.Equal("package-b",state.CurrentPackageId);Assert.Equal("package-a",state.PreviousPackageId);Assert.Null(state.BaseCommitId);Assert.False(state.HasValidLocalCopy);Assert.Empty(state.Sources);

        var downloadsAfterRecovery=drive.DownloadCalls;var reopened=new RemoteLibraryService(new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),pc2),games,installations,cloud,pc2,new AuditTrailService(pc2,db));var again=await reopened.SynchronizeAsync();Assert.Equal(0,again.Imported);Assert.Equal(downloadsAfterRecovery,drive.DownloadCalls);Assert.Equal(3,(await games.GetAllAsync()).Count);
        var executable=Path.Combine(root,"JuegoAlfa.exe");await File.WriteAllTextAsync(executable,"synthetic");var library=new LibraryService(games,installations,new CategoryRepository(db),new SaveProfileRepository(db),new PathSafetyService(),new AuditTrailService(pc2,db),db,pc2);var linked=await library.SaveAsync(new Game{Name="Juego Alfa",MetadataProviderId="Steam",MetadataExternalId="1001"},new GameInstallation{IsInstalled=true,LaunchPath=executable,ExecutablePath=executable,ResolvedExecutablePath=executable});Assert.Equal(first,linked.Id);Assert.Equal(3,(await games.GetAllAsync()).Count);Assert.True((await installations.GetAsync(first,pc2.CurrentDeviceId))!.IsInstalled);
    }

    [Fact]
    public async Task EmptyPcAutomaticallyRebuildsMissingCatalogFromFinalGameProfile()
    {
        var drive=new MemoryDrive();drive.InitializeLegacyEmpty();var sourcePaths=new AppPaths(false,Path.Combine(root,"source"));sourcePaths.EnsureDirectories();var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),sourcePaths);var gameId=Guid.NewGuid();var media=Path.Combine(root,"profile-only");Directory.CreateDirectory(media);var icon=await Image(media,"icon.ico","profile-only");await store.PublishProfileAsync(new RemoteGameProfile{GameId=gameId,Name="Juego sin partidas",Provider="Steam",ExternalId="2001",Icon=icon},media);drive.RemoveCatalog();
        var targetPaths=new AppPaths(false,Path.Combine(root,"target"),deviceIdOverride:Guid.NewGuid());targetPaths.EnsureDirectories();var db=new SqliteDatabase(targetPaths);await db.InitializeAsync();var games=new GameRepository(db);var service=new RemoteLibraryService(new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),targetPaths),games,new GameInstallationRepository(db),new CloudStateRepository(db),targetPaths);
        var result=await service.SynchronizeAsync();Assert.Equal(1,result.Imported);Assert.False(result.RequiresRecoveryConfirmation);Assert.Equal("Se ha recuperado 1 juego de Google Drive",result.Message);var recovered=Assert.Single(await games.GetAllAsync());Assert.Equal(gameId,recovered.Id);Assert.Equal("2001",recovered.MetadataExternalId);Assert.True(File.Exists(recovered.IconPath));
    }

    private static async Task<RemoteGameProfileImage> Image(string directory,string name,string content){var path=Path.Combine(directory,name);await File.WriteAllTextAsync(path,content);return new(){FileName=name,Sha256=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))) };}
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}

    private sealed class Credentials:IGoogleCredentialStore
    {public Task<GoogleCredentialRecord?> LoadCredentialAsync(CancellationToken ct=default)=>Task.FromResult<GoogleCredentialRecord?>(new(){AccountId="account",RootFolderId="root"});public Task SaveCredentialAsync(GoogleCredentialRecord value,CancellationToken ct=default)=>Task.CompletedTask;public Task DeleteCredentialAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task<GoogleOAuthClientConfiguration?> LoadClientConfigurationAsync(CancellationToken ct=default)=>Task.FromResult<GoogleOAuthClientConfiguration?>(null);public Task SaveClientConfigurationAsync(GoogleOAuthClientConfiguration value,CancellationToken ct=default)=>Task.CompletedTask;public Task DeleteClientConfigurationAsync(CancellationToken ct=default)=>Task.CompletedTask;}

    [Fact]
    public async Task CatalogPublicationFromStaleDeviceKeepsConfirmedDeletion()
    {
        var drive=new MemoryDrive();
        drive.InitializeLegacyEmpty();
        var paths=new AppPaths(false,Path.Combine(root,"deleted-marker"));
        var store=new GoogleDriveRemoteLibraryCatalogStore(drive,new Credentials(),paths);
        var deleted=Guid.NewGuid();
        var other=Guid.NewGuid();
        var when=DateTimeOffset.UtcNow;
        await store.PublishAsync(new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),DeletedGames=new(){[deleted]=when}});

        await store.PublishAsync(new RemoteLibraryCatalog
        {
            OperationId=Guid.NewGuid(),
            Games=[new(){GameId=deleted,Name="Copia antigua"},new(){GameId=other,Name="Juego nuevo"}]
        });

        var current=Assert.IsType<RemoteLibraryCatalog>(await store.ReadAsync());
        Assert.Equal(other,Assert.Single(current.Games).GameId);
        Assert.Equal(when,current.DeletedGames![deleted]);
    }

    private sealed class MemoryDrive:IGoogleDriveApi
    {
        private const string Folder="application/vnd.google-apps.folder";private readonly Dictionary<string,GoogleDriveItem> items=[];private readonly Dictionary<string,byte[]> content=[];private readonly object sync=new();private long sequence;
        public int DownloadCalls{get;private set;}public int ManagedWriteCount{get;private set;}
        public void InitializeLegacyEmpty(){var account=GoogleDriveRemoteLocator.AccountNamespace("account");Add(Item("root","Game Sync Hub Server",Folder,[],new(){{"gshType","root"},{"gshApp","game-sync-hub"},{"gshAccount",account}}));Add(Item("games","Juegos",Folder,["root"],new(){{"gshType","games"}}));Add(Item("system","Sistema - no modificar",Folder,["root"],new(){{"gshType","system"}}));Add(Item("profiles","Fichas de juegos",Folder,["root"],new(){{"gshType","game-profiles"}}));Add(Item("catalog","library-catalog.json","application/json",["root"],new(){{"gshType","library-catalog"},{"gshCatalog","canonical"}}),JsonSerializer.SerializeToUtf8Bytes(new RemoteLibraryCatalog{OperationId=Guid.NewGuid()}));}
        public void RemoveCatalog(){lock(sync){items.Remove("catalog");content.Remove("catalog");}}
        public IReadOnlyList<GoogleDriveItem> Children(string parent){lock(sync)return items.Values.Where(value=>value.Parents.Contains(parent)).OrderBy(value=>value.Name,StringComparer.Ordinal).ToArray();}
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>Task.FromResult(new GoogleDriveIdentity("account","Test"));public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default){lock(sync)return Task.FromResult(items.GetValueOrDefault(id));}
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> props,CancellationToken ct=default){lock(sync)return Task.FromResult<IReadOnlyList<GoogleDriveItem>>(items.Values.Where(value=>(parent is null||value.Parents.Contains(parent))&&props.All(pair=>value.AppProperties.GetValueOrDefault(pair.Key)==pair.Value)).ToArray());}
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default){lock(sync){DownloadCalls++;return Task.FromResult(content[id]);}}
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default){lock(sync){var item=Item("folder-"+(++sequence),name,Folder,[parent],new(props));Add(item);return Task.FromResult(item);}}
        public async Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default){var bytes=await File.ReadAllBytesAsync(request.LocalPath,ct);lock(sync){ManagedWriteCount++;var item=Item("file-"+(++sequence),request.Name,request.MimeType,[request.ParentId],new(request.AppProperties),bytes);Add(item,bytes);return item;}}
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> bytes,string mime,string? etag,CancellationToken ct=default){lock(sync){ManagedWriteCount++;content[id]=bytes.ToArray();var item=items[id] with{Size=bytes.Length,ETag="etag-"+(++sequence),Version=(items[id].Version??0)+1};items[id]=item;return Task.FromResult(item);}}
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> props,CancellationToken ct=default){lock(sync){ManagedWriteCount++;var item=items[id] with{AppProperties=new Dictionary<string,string>(props),Version=(items[id].Version??0)+1};items[id]=item;return Task.FromResult(item);}}
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default){lock(sync){ManagedWriteCount++;var item=items[id] with{Name=name,Parents=[parent],AppProperties=new Dictionary<string,string>(props),Version=(items[id].Version??0)+1};items[id]=item;return Task.FromResult(item);}}
        public Task DeleteAsync(string id,CancellationToken ct=default){lock(sync){var remove=new HashSet<string>{id};bool changed;do{changed=false;foreach(var child in items.Values.Where(value=>value.Parents.Any(remove.Contains)).ToArray())changed|=remove.Add(child.Id);}while(changed);foreach(var value in remove){items.Remove(value);content.Remove(value);}return Task.CompletedTask;}}
        private void Add(GoogleDriveItem item,byte[]? bytes=null){items[item.Id]=item;if(bytes is not null)content[item.Id]=bytes;}private static GoogleDriveItem Item(string id,string name,string mime,IReadOnlyList<string> parents,Dictionary<string,string> props)=>new(id,name,mime,parents,props,false,null,null,"etag",1);private static GoogleDriveItem Item(string id,string name,string mime,IReadOnlyList<string> parents,Dictionary<string,string> props,byte[] bytes)=>new(id,name,mime,parents,props,false,bytes.Length,null,"etag",1);
    }
}
