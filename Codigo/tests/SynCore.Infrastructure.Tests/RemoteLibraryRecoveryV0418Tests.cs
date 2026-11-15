using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteLibraryRecoveryV0418Tests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "gsh-v0418-" + Guid.NewGuid().ToString("N"));

    [Fact] public async Task FileCatalogRoundTripPreservesCanonicalGameId()
    {
        var store = new FileRemoteLibraryCatalogStore(root);
        var game = Guid.NewGuid();
        await store.PublishAsync(Catalog(game, Guid.NewGuid()));
        Assert.Equal(game, (await store.ReadAsync())!.Games.Single().GameId);
    }

    [Fact] public async Task AntiUacRequirementTransfersWithoutWindowsRuleOrOldExecutable()
    {
        var drive=Path.Combine(root,"portable-anti-uac");
        var first=await Fixture.CreateAsync(root,drive);var gameId=Guid.NewGuid();
        await first.Games.UpsertAsync(new Game{Id=gameId,Name="Synthetic elevated game"});
        var oldExe=Path.Combine(root,"Launcher.exe");await File.WriteAllTextAsync(oldExe,"synthetic");
        await first.Installations.UpsertAsync(new GameInstallation{GameId=gameId,DeviceId=first.Paths.CurrentDeviceId,IsInstalled=true,ForceAntiUac=true,ExecutablePath=oldExe,AntiUacTaskName=@"\OldRule",AntiUacRuleSignature="old-signature"});
        await first.Library.SynchronizeAsync();
        var entry=Assert.Single((await first.Store.ReadAsync())!.Games);
        Assert.True(entry.AntiUacRequired);Assert.Null(entry.Arguments);
        var second=await Fixture.CreateAsync(root,drive);
        await second.Library.ImportAsync((await second.Store.ReadAsync())!);
        Assert.True((await second.Games.GetAsync(gameId))!.AntiUacRequired);
        Assert.Null(await second.Installations.GetAsync(gameId,second.Paths.CurrentDeviceId));
        var updated=(await second.Games.GetAsync(gameId))!;updated.AntiUacRequired=false;updated.AntiUacRequirementUpdatedUtc=DateTimeOffset.UtcNow.AddMinutes(1);await second.Games.UpsertAsync(updated);
        await second.Library.SynchronizeAsync();
        Assert.False(Assert.Single((await second.Store.ReadAsync())!.Games).AntiUacRequired);
    }

    [Fact] public async Task RepeatingSameCatalogOperationIsIdempotent()
    {
        var store = new FileRemoteLibraryCatalogStore(root);
        var catalog = Catalog(Guid.NewGuid(), Guid.NewGuid());
        await store.PublishAsync(catalog); var first = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        await store.PublishAsync(catalog); var second = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Assert.Equal(first, second);
    }

    [Fact] public async Task LegacySchemaZeroIsMigratedNonDestructively()
    {
        var store = new FileRemoteLibraryCatalogStore(root);
        var catalog = Catalog(Guid.NewGuid(), Guid.NewGuid()); catalog.SchemaVersion = 0;
        await store.PublishAsync(catalog);
        Assert.Equal(4, (await store.ReadAsync())!.SchemaVersion);
    }

    [Fact] public async Task DuplicateGameIdsInCatalogAreConsolidated()
    {
        var store = new FileRemoteLibraryCatalogStore(root);
        var catalog = Catalog(Guid.NewGuid(), Guid.NewGuid()); catalog.Games.Add(catalog.Games[0]);
        await store.PublishAsync(catalog);
        Assert.Single((await store.ReadAsync())!.Games);
    }

    [Fact] public async Task InvalidRemoteGameIdentityIsRejected()
    {
        var store = new FileRemoteLibraryCatalogStore(root);
        var catalog = Catalog(Guid.Empty, Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidDataException>(() => store.PublishAsync(catalog));
    }

    [Fact] public async Task CleanProfileImportsRemoteGamesAsNotInstalled()
    {
        var f = await Fixture.CreateAsync(root);
        var gameId = Guid.NewGuid();
        var result = await f.Library.ImportAsync(Catalog(gameId, Guid.NewGuid()));
        Assert.Equal(1, result.Imported);
        Assert.Equal(gameId, (await f.Games.GetAllAsync()).Single().Id);
        Assert.Null(await f.Installations.GetAsync(gameId, f.Paths.CurrentDeviceId));
    }

    [Fact] public async Task CleanProfileRecoversFiveGamesWithoutDuplicateIdentities()
    {
        var f=await Fixture.CreateAsync(root);
        var catalog=Catalog(Guid.NewGuid(),Guid.NewGuid());
        for(var i=1;i<5;i++)catalog.Games.Add(Catalog(Guid.NewGuid(),Guid.NewGuid()).Games.Single());
        var identities=catalog.Games.Select(game=>game.GameId).ToHashSet();
        await f.Library.ImportAsync(catalog);
        await f.Library.ImportAsync(catalog);
        var games=await f.Games.GetAllAsync();
        Assert.Equal(5,games.Count);
        Assert.True(identities.SetEquals(games.Select(game=>game.Id)));
        foreach(var game in games)Assert.Null(await f.Installations.GetAsync(game.Id,f.Paths.CurrentDeviceId));
    }

    [Fact] public void FirstRunCompletionRefreshesLocalLibraryAndActualDriveStatus()
    {
        var app=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/SynCore.App"));
        var wizard=File.ReadAllText(Path.Combine(app,"FirstRunWindow.xaml.cs"));
        var main=File.ReadAllText(Path.Combine(app,"MainWindow.xaml.cs"));
        var viewModel=File.ReadAllText(Path.Combine(app,"MainViewModel.cs"));
        Assert.Contains("await main.RefreshAfterFirstRunAsync();main.ShowLibraryAndActivate();",wizard);
        Assert.Contains("internal Task RefreshAfterFirstRunAsync()=>ViewModel.RefreshAfterFirstRunAsync();",main);
        Assert.Contains("internal async Task RefreshAfterFirstRunAsync(){await RefreshGoogleDriveStatusAsync();await RefreshLibraryAsync();}",viewModel);
    }

    [Fact] public async Task SecondImportDoesNotDuplicateGame()
    {
        var f = await Fixture.CreateAsync(root);
        var catalog = Catalog(Guid.NewGuid(), Guid.NewGuid());
        await f.Library.ImportAsync(catalog); await f.Library.ImportAsync(catalog);
        Assert.Equal(1, await f.Games.CountAsync());
    }

    [Fact] public async Task RemoteHintsNeverBecomeActiveLocalPaths()
    {
        var f = await Fixture.CreateAsync(root);
        var catalog = Catalog(Guid.NewGuid(), Guid.NewGuid());
        catalog.Games[0].LastKnownExecutablePathHint = @"D:\OldPc\Game.exe";
        await f.Library.ImportAsync(catalog);
        var imported = (await f.Games.GetAllAsync()).Single();
        Assert.Null(imported.ExecutablePath);
        Assert.False(imported.IsInstalled);
    }

    [Fact] public async Task VerifiedLocalConfigurationPublishesSuggestionsWithoutChangingIdentity()
    {
        var f=await Fixture.CreateAsync(root);var gameId=Guid.NewGuid();var saveSetId=Guid.NewGuid();
        await f.Games.UpsertAsync(new Game{Id=gameId,Name="Synthetic Game"});
        var executable=Path.Combine(root,"SyntheticGame.exe");Directory.CreateDirectory(root);await File.WriteAllTextAsync(executable,"synthetic");
        await f.Installations.UpsertAsync(new GameInstallation{GameId=gameId,DeviceId=f.Paths.CurrentDeviceId,IsInstalled=true,ExecutableExists=true,ExecutablePath=executable});
        var state=new CloudStateRepository(f.Database);
        var savePath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),"Studio","SyntheticGame");
        await state.UpsertSaveSetAsync(new GameSaveSet{Id=saveSetId,GameId=gameId,DeviceId=f.Paths.CurrentDeviceId,State=CloudEngineState.Synced,HasValidLocalCopy=true,Sources=[new(){SaveSetId=saveSetId,OriginalPath=savePath,Verified=true}]});
        await new SaveProfileRepository(f.Database).UpsertAsync(new SaveProfile{GameId=gameId,DeviceId=f.Paths.CurrentDeviceId,NormalizedPath=savePath,OriginalPathTemplate=savePath,LastPathConfirmedUtc=DateTimeOffset.UtcNow,UserConfirmed=true,SafetyLevel=PathSafetyLevel.Allowed});
        await f.Library.SynchronizeAsync();var published=Assert.Single((await f.Store.ReadAsync())!.Games);
        Assert.Equal(gameId,published.GameId);Assert.Equal(saveSetId,Assert.Single(published.SaveSets).SaveSetId);
        Assert.Equal(executable,published.LastKnownExecutablePathHint);
        Assert.Equal(savePath,published.LastKnownSavePathHint);
        Assert.Equal(@"%PUBLIC%\Documents\Studio\SyntheticGame",published.LastKnownSavePathPortable);
    }

    [Fact] public async Task RemotePortableHintSurvivesLibraryRecoveryWithoutBecomingLocalSelection()
    {
        var gameId=Guid.NewGuid();var catalog=Catalog(gameId,Guid.NewGuid());
        catalog.Games[0].LastKnownSavePathHint=@"C:\Users\Alice\AppData\Roaming\Studio\Game";
        catalog.Games[0].LastKnownSavePathPortable=@"%APPDATA%\Studio\Game";
        catalog.Games[0].LastKnownSavePathConfirmedUtc=DateTimeOffset.UtcNow;
        var recovered=await Fixture.CreateAsync(root);
        await recovered.Library.ImportAsync(catalog);
        var hint=(await recovered.Library.GetRemoteGameAsync(gameId))!;
        Assert.Equal(catalog.Games[0].LastKnownSavePathHint,hint.LastKnownSavePathHint);
        Assert.Equal(catalog.Games[0].LastKnownSavePathPortable,hint.LastKnownSavePathPortable);
        Assert.Null(await recovered.Installations.GetAsync(gameId,recovered.Paths.CurrentDeviceId));
        var other=new PortableSavePath.WindowsRoots(@"D:\Users\Bob\AppData\Roaming",@"D:\Users\Bob\AppData\Local",@"D:\Users\Bob\AppData\LocalLow",@"D:\Users\Bob\Documents",@"D:\Users\Bob",@"D:\Users\Public");
        Assert.Equal(@"D:\Users\Bob\AppData\Roaming\Studio\Game",PortableSavePath.Expand(hint.LastKnownSavePathPortable!,other));
    }

    [Fact] public async Task OlderLocalConfirmedPathDoesNotReplaceNewerRemotePath()
    {
        var f=await Fixture.CreateAsync(root);var gameId=Guid.NewGuid();var saveSetId=Guid.NewGuid();
        var remote=Catalog(gameId,Guid.NewGuid());remote.Games[0].LastKnownSavePathHint=@"C:\Users\Public\Documents\New";remote.Games[0].LastKnownSavePathPortable=@"%PUBLIC%\Documents\New";remote.Games[0].LastKnownSavePathConfirmedUtc=DateTimeOffset.UtcNow;
        await f.Store.PublishAsync(remote);await f.Games.UpsertAsync(new Game{Id=gameId,Name="Synthetic Game"});
        var oldPath=@"C:\Users\Alice\AppData\Roaming\Old";
        await new CloudStateRepository(f.Database).UpsertSaveSetAsync(new GameSaveSet{Id=saveSetId,GameId=gameId,DeviceId=f.Paths.CurrentDeviceId,State=CloudEngineState.Synced,HasValidLocalCopy=true,Sources=[new(){SaveSetId=saveSetId,OriginalPath=oldPath,Verified=true}]});
        await new SaveProfileRepository(f.Database).UpsertAsync(new SaveProfile{GameId=gameId,DeviceId=f.Paths.CurrentDeviceId,NormalizedPath=oldPath,LastPathConfirmedUtc=DateTimeOffset.UtcNow.AddDays(-3)});
        await f.Library.SynchronizeAsync();
        Assert.Equal(remote.Games[0].LastKnownSavePathHint,Assert.Single((await f.Store.ReadAsync())!.Games).LastKnownSavePathHint);
    }

    [Fact] public async Task ExistingLocalInstallationSurvivesCatalogRefresh()
    {
        var f = await Fixture.CreateAsync(root);
        var id = Guid.NewGuid(); await f.Games.UpsertAsync(new Game { Id = id, Name = "Local" });
        await f.Installations.UpsertAsync(new GameInstallation { GameId = id, DeviceId = f.Paths.CurrentDeviceId, IsInstalled = true, ExecutablePath = @"C:\Games\Local.exe" });
        await f.Library.ImportAsync(Catalog(id, Guid.NewGuid()));
        Assert.Equal(@"C:\Games\Local.exe", (await f.Installations.GetAsync(id, f.Paths.CurrentDeviceId))!.ExecutablePath);
    }

    [Fact] public async Task DifferentDevicesKeepIndependentInstallations()
    {
        var f = await Fixture.CreateAsync(root);
        var id = Guid.NewGuid(); await f.Games.UpsertAsync(new Game { Id = id, Name = "Juego" });
        var other = Guid.NewGuid();
        await f.Installations.UpsertAsync(new() { GameId = id, DeviceId = f.Paths.CurrentDeviceId, IsInstalled = true, ExecutablePath = @"C:\A\Game.exe" });
        await f.Installations.UpsertAsync(new() { GameId = id, DeviceId = other, IsInstalled = true, ExecutablePath = @"D:\B\Game.exe" });
        Assert.NotEqual((await f.Installations.GetAsync(id, f.Paths.CurrentDeviceId))!.ExecutablePath, (await f.Installations.GetAsync(id, other))!.ExecutablePath);
    }

    [Fact] public async Task MultipleSaveSetsRemainPortable()
    {
        var store = new FileRemoteLibraryCatalogStore(root);
        var catalog = Catalog(Guid.NewGuid(), Guid.NewGuid());
        catalog.Games[0].SaveSets.Add(new() { SaveSetId = Guid.NewGuid(), Name = "Perfil 2" });
        await store.PublishAsync(catalog);
        Assert.Equal(2, (await store.ReadAsync())!.Games[0].SaveSets.Count);
    }

    [Fact] public async Task FirstSynchronizationPublishesExistingLocalLibrary()
    {
        var f = await Fixture.CreateAsync(root);
        var id = Guid.NewGuid(); await f.Games.UpsertAsync(new Game { Id = id, Name = "Antes de reinstalar" });
        var result = await f.Library.SynchronizeAsync();
        Assert.True(result.Success);
        Assert.Equal(id, (await f.Store.ReadAsync())!.Games.Single().GameId);
    }

    [Fact] public async Task NewProfileSynchronizesExistingRemoteLibrary()
    {
        var remoteRoot = Path.Combine(root, "drive");
        var gameId = Guid.NewGuid(); var store = new FileRemoteLibraryCatalogStore(remoteRoot);
        await store.PublishAsync(Catalog(gameId, Guid.NewGuid()));
        var f = await Fixture.CreateAsync(root, remoteRoot);
        var result = await f.Library.SynchronizeAsync();
        Assert.Equal(1, result.Imported);
        Assert.Equal(gameId, (await f.Games.GetAllAsync()).Single().Id);
    }

    [Fact] public async Task CleanProfileDoesNotEraseRemoteHintsWhenRepublishing()
    {
        var remoteRoot = Path.Combine(root, "drive-hints");
        var gameId = Guid.NewGuid(); var store = new FileRemoteLibraryCatalogStore(remoteRoot); var catalog = Catalog(gameId, Guid.NewGuid());
        catalog.Games[0].LastKnownExecutablePathHint = @"E:\Games\SyntheticGame.exe";
        await store.PublishAsync(catalog);
        var f = await Fixture.CreateAsync(root, remoteRoot);
        await f.Library.SynchronizeAsync();
        Assert.Equal(@"E:\Games\SyntheticGame.exe", (await store.ReadAsync())!.Games.Single().LastKnownExecutablePathHint);
        Assert.Single((await store.ReadAsync())!.Games.Single().SaveSets);
    }

    [Fact] public async Task MissingSaveIsDetectedWithoutCreatingIt()
    {
        var f = await RecoveryFixture.CreateAsync(root);
        var save = Path.Combine(root, "missing-save");
        var inspection = await f.Service.InspectAsync(f.GameId, f.Executable, save);
        Assert.Equal(LocalSaveInspectionState.Missing, inspection.Save.State);
        Assert.False(Directory.Exists(save));
    }

    [Theory] [InlineData(2)] [InlineData(4)]
    public async Task PhysicalPcMissingParentFoldersAreCreatedOnlyAfterCloudVerification(int depth)
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var parent=Path.Combine(root,"new-computer-"+depth);for(var i=0;i<depth;i++)parent=Path.Combine(parent,"new-"+i);
        var save=Path.Combine(parent,"Saves");
        var inspection=await f.Service.InspectAsync(f.GameId,f.Executable,save);
        Assert.Equal(LocalSaveInspectionState.Missing,inspection.Save.State);Assert.False(Directory.Exists(Path.GetDirectoryName(parent)));
        var request=new ConfigureThisDeviceRequest(Guid.NewGuid(),f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true,inspection.RemoteCommitId,null,true);
        var result=await f.Service.ConfigureAsync(request);Assert.True(result.Success,result.Message);
        Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"slot.sav")));
        Assert.True((await f.Service.ConfigureAsync(request)).Success);Assert.Equal(1,f.Junction.PrepareCalls);
    }

    [Fact] public async Task PhysicalPcMissingParentRetryReusesItsRecoverableOperation()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var save=Path.Combine(root,"new-user","game","Saves");var operationId=Guid.NewGuid();
        var request=new ConfigureThisDeviceRequest(operationId,f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true);
        var journal=new RemoteRecoveryJournal(f.Paths);
        await journal.SaveAsync(new RecoveryOperation{OperationId=operationId,GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId,Choice=RemoteSaveChoice.Cloud,ExecutablePath=f.Executable,OriginalSavePath=save,Stage=RecoveryOperationStage.Recoverable,Error="Could not find a part of the path."});
        var result=await f.Service.ConfigureAsync(request);Assert.True(result.Success,result.Message);
        Assert.Equal(RecoveryOperationStage.Completed,(await journal.GetAsync(operationId))!.Stage);
        Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"slot.sav")));
    }

    [Fact] public async Task PhysicalPcParentFileIsPreservedWithoutCreatingTheSaveFolder()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);var parent=Path.Combine(root,"occupied-parent");
        await File.WriteAllTextAsync(parent,"unrelated-file");var save=Path.Combine(parent,"child","Saves");var before=await f.Remote.ReadStateAsync(f.GameId);
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true));
        Assert.False(result.Success);Assert.Equal("unrelated-file",await File.ReadAllTextAsync(parent));Assert.False(Directory.Exists(save));Assert.Equal(0,f.Junction.PrepareCalls);
        Assert.Equal(before!.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
    }

    [Fact] public async Task PhysicalPcParentJunctionNeverReceivesRestoredCloudFiles()
    {
        if(!OperatingSystem.IsWindows())return;
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true,realJunction:true);
        var linked=Path.Combine(root,"foreign-parent-link");var target=Directory.CreateDirectory(Path.Combine(root,"external-parent-target")).FullName;
        await File.WriteAllTextAsync(Path.Combine(target,"sentinel.txt"),"foreign-data");
        WindowsJunctionApi.Create(linked,target);
        try
        {
            var save=Path.Combine(linked,"uncreated-game","Saves");var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true));
            Assert.False(result.Success);Assert.Contains("padre",result.Message,StringComparison.OrdinalIgnoreCase);
            Assert.Equal("foreign-data",await File.ReadAllTextAsync(Path.Combine(target,"sentinel.txt")));Assert.Single(Directory.EnumerateFileSystemEntries(target));
        }
        finally{if(Directory.Exists(linked))Directory.Delete(linked);}
    }

    [Fact] public async Task RecoveredExecutableHintIsValidatedReadOnlyEvenWithoutNameMetadata()
    {
        var f=await RecoveryFixture.CreateAsync(root,mismatchedCatalog:true);var save=Path.Combine(root,"missing-readonly-save");var before=TreeFingerprint(root);var inspection=await f.Service.InspectAsync(f.GameId,f.Executable,save);Assert.Single(inspection.InstallationCandidates);Assert.Equal(f.Executable,inspection.SuggestedExecutable);Assert.Null(f.ExecutableInspector.LastGameId);Assert.False(Directory.Exists(save));Assert.Equal(0,f.Junction.PrepareCalls);Assert.Equal(before,TreeFingerprint(root));
    }

    [Fact] public async Task ExplicitExecutableSelectionDoesNotCompeteWithPreviousComputerHint()
    {
        var f=await RecoveryFixture.CreateAsync(root);
        var selected=Path.Combine(root,"new-computer","SyntheticGame.exe");Directory.CreateDirectory(Path.GetDirectoryName(selected)!);await File.WriteAllTextAsync(selected,"fixture");
        var save=Path.Combine(root,"new-computer","missing-save");
        var result=await f.Service.InspectAsync(f.GameId,selected,save);
        Assert.Single(result.InstallationCandidates);
        Assert.Equal(selected,result.InstallationCandidates[0].ExecutablePath);
        Assert.False(Directory.Exists(save));
        Assert.Equal(0,f.Junction.PrepareCalls);
    }

    [Fact] public async Task ConfirmedExecutableWithDifferentNameRestoresAndTracksItsOwnProcess()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true,mismatchedCatalog:true,withoutExecutableHint:true);
        var selected=Path.Combine(root,"new-computer","ActualLauncher.exe");Directory.CreateDirectory(Path.GetDirectoryName(selected)!);await File.WriteAllTextAsync(selected,"fixture");
        var save=Path.Combine(root,"new-computer","save-folder");
        var inspection=await f.Service.InspectAsync(f.GameId,selected,save);
        Assert.Single(inspection.InstallationCandidates);
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,selected,save,RemoteSaveChoice.Cloud,true,inspection.RemoteCommitId,null,true));
        Assert.True(result.Success,result.Message);
        var installation=(await f.Installations.GetAsync(f.GameId,f.Paths.CurrentDeviceId))!;
        Assert.Equal(selected,installation.LaunchPath);
        Assert.Equal(selected,installation.ResolvedExecutablePath);
        Assert.Equal("ActualLauncher",installation.MainProcessName);
    }

    [Fact] public async Task RecoveredAntiUacHintPreparesOnlyTheNewDevicesInstallation()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var game=(await f.Games.GetAsync(f.GameId))!;game.AntiUacRequired=true;await f.Games.UpsertAsync(game);
        var save=Path.Combine(root,"anti-uac-new-device-save");
        var inspection=await f.Service.InspectAsync(f.GameId,f.Executable,save);
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true,inspection.RemoteCommitId,null,true));
        Assert.True(result.Success,result.Message);
        var installed=(await f.Installations.GetAsync(f.GameId,f.Paths.CurrentDeviceId))!;
        Assert.True(installed.ForceAntiUac);
        Assert.Null(installed.AntiUacTaskName);
        Assert.Null(installed.AntiUacRuleSignature);
    }

    [Fact] public async Task ChangedRemoteCurrentStopsDeviceConfigurationBeforeChangingSaves()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var save=Path.Combine(root,"remote-changed-save");
        var inspection=await f.Service.InspectAsync(f.GameId,f.Executable,save);
        Assert.NotNull(inspection.RemoteCommitId);
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true,"different-current",null,true));
        Assert.False(result.Success);
        Assert.Contains("Current cambió",result.Message);
        Assert.False(Directory.Exists(save));
        Assert.Equal(0,f.Junction.PrepareCalls);
    }

    [Fact] public async Task ExistingRemoteSaveSetIdentityWinsOverDeterministicFallback()
    {
        var f=await RecoveryFixture.CreateAsync(root);
        var existing=Guid.NewGuid();
        var method=typeof(ConfigureThisDeviceService).GetMethod("ResolveSaveSetIdAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
        var resolved=await (Task<Guid>)method.Invoke(f.Service,[f.GameId,new RemoteCloudState{GameId=f.GameId,SaveSetId=existing},CancellationToken.None])!;
        Assert.Equal(existing,resolved);
    }

    [Fact] public async Task Imported_game_accepts_its_exact_verified_executable_binding_without_name_guessing()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true,mismatchedCatalog:true,withoutExecutableHint:true);var game=await f.Games.GetAsync(f.GameId)??throw new InvalidOperationException();game.IsStorageOnly=true;game.ExecutablePath=f.Executable;game.KnownExecutables=[Path.GetFullPath(f.Executable)];await f.Games.UpsertAsync(game);
        var save=Directory.CreateDirectory(Path.Combine(root,"empty-imported-destination")).FullName;Assert.Single((await f.Service.InspectAsync(f.GameId,f.Executable,save)).InstallationCandidates);var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true));
        Assert.True(result.Success,result.Message);Assert.True(f.Junction.PrepareCalls>0);Assert.True((await f.Installations.GetAsync(f.GameId,f.Paths.CurrentDeviceId))!.IsInstalled);Assert.Single(await f.Games.GetAllAsync());
    }

    [Fact] public async Task RecommendationMessagesDistinguishPendingRemoteAndDivergentContinuity()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);var missing=await f.Service.InspectAsync(f.GameId,f.Executable,Path.Combine(root,"missing-continuation"));Assert.Equal(ConfigureRecommendationKind.RemoteContinuation,missing.Recommendation);Assert.Contains("copia verificada disponible en Google Drive",missing.SaveDecisionExplanation);Assert.Contains("No se sustituirá automáticamente",missing.SaveDecisionExplanation);
        var local=Directory.CreateDirectory(Path.Combine(root,"divergent-save")).FullName;await File.WriteAllTextAsync(Path.Combine(local,"slot.sav"),"local");var divergent=await f.Service.InspectAsync(f.GameId,f.Executable,local);Assert.Equal(ConfigureRecommendationKind.Divergence,divergent.Recommendation);Assert.Contains("No se ha podido confirmar",divergent.SaveDecisionExplanation);Assert.Contains("No se elegirá ni sustituirá ninguna automáticamente",divergent.SaveDecisionExplanation);Assert.NotEqual(missing.SaveDecisionExplanation,divergent.SaveDecisionExplanation);
        var pendingState=(await f.CloudState.GetSaveSetAsync(f.GameId,f.Paths.CurrentDeviceId))!;pendingState.State=CloudEngineState.PackagePending;await f.CloudState.UpsertSaveSetAsync(pendingState);f.Junction.InspectAsManaged=true;var cache=Path.Combine(f.Paths.CloudGamesDirectory,f.GameId.ToString("N"),"Devices",f.Paths.CurrentDeviceId.ToString("N"),"ActiveSave");Directory.CreateDirectory(cache);await File.WriteAllTextAsync(Path.Combine(cache,"slot.sav"),"local");var pending=await f.Service.InspectAsync(f.GameId,f.Executable,local);Assert.Equal(ConfigureRecommendationKind.LocalChangesPending,pending.Recommendation);Assert.Contains("cambios locales pendientes",pending.SaveDecisionExplanation);Assert.Contains("flujo normal",pending.SaveDecisionExplanation);Assert.Contains("no realizará una subida nueva",pending.SaveDecisionExplanation);
    }

    [Fact] public async Task EmptySaveFolderIsDetected()
    {
        var f = await RecoveryFixture.CreateAsync(root);
        var save = Directory.CreateDirectory(Path.Combine(root, "empty-save")).FullName;
        Assert.Equal(LocalSaveInspectionState.Empty, (await f.Service.InspectAsync(f.GameId, f.Executable, save)).Save.State);
    }

    [Fact] public async Task HiddenSaveFileIsNotTreatedAsEmpty()
    {
        var f = await RecoveryFixture.CreateAsync(root);
        var save = Directory.CreateDirectory(Path.Combine(root, "hidden-save")).FullName;
        var file = Path.Combine(save, "slot.sav"); await File.WriteAllTextAsync(file, "progress"); File.SetAttributes(file, FileAttributes.Hidden);
        Assert.Equal(LocalSaveInspectionState.RealSave, (await f.Service.InspectAsync(f.GameId, f.Executable, save)).Save.State);
    }

    [Fact] public async Task InitialConfigurationOnlyIsReportedSeparately()
    {
        var f = await RecoveryFixture.CreateAsync(root);
        var save = Directory.CreateDirectory(Path.Combine(root, "initial-save")).FullName;
        await File.WriteAllTextAsync(Path.Combine(save, "settings.ini"), "firstRun=true");
        Assert.Equal(LocalSaveInspectionState.InitialConfigurationOnly, (await f.Service.InspectAsync(f.GameId, f.Executable, save)).Save.State);
    }

    [Fact] public async Task KeepBothActivatesVerifiedDriveAndPreservesLocalWithoutPublishingCurrent()
    {
        var f = await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var save = Directory.CreateDirectory(Path.Combine(root, "both-save")).FullName; await File.WriteAllTextAsync(Path.Combine(save, "slot.sav"), "local");
        var before=await f.Remote.ReadStateAsync(f.GameId);
        var operationId=Guid.NewGuid();var request=new ConfigureThisDeviceRequest(operationId,f.GameId,f.Executable,save,RemoteSaveChoice.KeepBoth,true);
        var result = await f.Service.ConfigureAsync(request);
        Assert.True(result.Success,result.Message);
        Assert.True(File.Exists(Path.Combine(result.RecoveryCopyPath!, "slot.sav")));
        Assert.Equal("local",await File.ReadAllTextAsync(Path.Combine(result.RecoveryCopyPath!,"slot.sav")));
        Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"slot.sav")));
        Assert.Equal(1, f.Junction.PrepareCalls);
        Assert.Equal(before!.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
        Assert.True((await f.Service.ConfigureAsync(request)).Success);
        Assert.Equal(1,f.Junction.PrepareCalls);
    }

    [Fact] public async Task RemoteRecoveryPersistsVerifiedCurrentAcrossRestart()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var save=Path.Combine(root,"verified-current-restart");
        var operation=Guid.NewGuid();
        var result=await f.Service.ConfigureAsync(new(operation,f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true));
        Assert.True(result.Success,result.Message);
        var remote=await f.Remote.ReadStateAsync(f.GameId);
        var set=await f.CloudState.GetSaveSetAsync(f.GameId,f.Paths.CurrentDeviceId);
        Assert.Equal(CloudEngineState.Synced,set!.State);
        Assert.Equal(LegacyMigrationState.ResilientActive,set.LegacyMigrationState);
        var package=await f.CloudState.GetPackageAsync(remote!.CurrentPackageId!);
        Assert.True(package!.Verified);
        Assert.Equal(remote.SaveSetId,package.SaveSetId);
        Assert.True(File.Exists(package.LocalPath));
        Assert.True((await f.NewService().ConfigureAsync(new(operation,f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true))).Success);
        Assert.True((await f.CloudState.GetPackageAsync(remote.CurrentPackageId!))!.Verified);
    }

    [Fact] public async Task KeepBothWithoutRemoteCurrentCannotClaimTwoRecoverableVersions()
    {
        var f=await RecoveryFixture.CreateAsync(root);var save=Directory.CreateDirectory(Path.Combine(root,"both-without-current")).FullName;
        await File.WriteAllTextAsync(Path.Combine(save,"slot.sav"),"local");
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,save,RemoteSaveChoice.KeepBoth,true));
        Assert.False(result.Success);Assert.Equal(0,f.Junction.PrepareCalls);
        Assert.Equal("local",await File.ReadAllTextAsync(Path.Combine(save,"slot.sav")));
    }

    [Fact] public async Task CancelDoesNotModifyLocalSave()
    {
        var f = await RecoveryFixture.CreateAsync(root);
        var save = Directory.CreateDirectory(Path.Combine(root, "cancel-save")).FullName; await File.WriteAllTextAsync(Path.Combine(save, "slot.sav"), "local");
        var result = await f.Service.ConfigureAsync(new(Guid.NewGuid(), f.GameId, f.Executable, save, RemoteSaveChoice.Cancel, false));
        Assert.False(result.Success); Assert.Equal("local", await File.ReadAllTextAsync(Path.Combine(save, "slot.sav")));
    }

    [Fact] public async Task CloudChoiceRestoresVerifiedPackageThenCreatesJunction()
    {
        var f = await RecoveryFixture.CreateAsync(root, withRemotePackage: true);
        var save = Path.Combine(root, "cloud-save");
        var result = await f.Service.ConfigureAsync(new(Guid.NewGuid(), f.GameId, f.Executable, save, RemoteSaveChoice.Cloud, true));
        Assert.True(result.Success, result.Message);
        Assert.Equal(1, f.Junction.PrepareCalls);
        Assert.Equal("remote-progress", await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!, "slot.sav")));
    }

    [Fact] public async Task SafeRemoteRecoveryRecreatesLocalProtectionWithoutChangingCurrentOrPrevious()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);var before=await f.Remote.ReadStateAsync(f.GameId);var save=Path.Combine(root,"lost-save-path");
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true));var after=await f.Remote.ReadStateAsync(f.GameId);
        Assert.True(result.Success,result.Message);Assert.Equal(1,f.Junction.PrepareCalls);Assert.Equal(before!.CurrentCommitId,after!.CurrentCommitId);Assert.Equal(before.CurrentPackageId,after.CurrentPackageId);Assert.Equal(before.PreviousCommitId,after.PreviousCommitId);Assert.Equal(before.PreviousPackageId,after.PreviousPackageId);
    }

    [Fact] public async Task EmptyFolderGetsPreventiveRecoverySnapshot()
    {
        var f = await RecoveryFixture.CreateAsync(root, withRemotePackage: true);
        var save = Directory.CreateDirectory(Path.Combine(root, "empty-protected")).FullName;
        var result = await f.Service.ConfigureAsync(new(Guid.NewGuid(), f.GameId, f.Executable, save, RemoteSaveChoice.Cloud, true));
        Assert.True(result.Success, result.Message);
        Assert.True(Directory.Exists(result.RecoveryCopyPath));
    }

    [Fact] public async Task LocalChoicePublishesNewCurrentAndRetainsPrevious()
    {
        var f = await RecoveryFixture.CreateAsync(root, withRemotePackage: true);
        var save = Directory.CreateDirectory(Path.Combine(root, "local-choice")).FullName; await File.WriteAllTextAsync(Path.Combine(save, "slot.sav"), "local-newer");
        var result = await f.Service.ConfigureAsync(new(Guid.NewGuid(), f.GameId, f.Executable, save, RemoteSaveChoice.Local, true));
        Assert.True(result.Success, result.Message);
        var state = await f.Remote.ReadStateAsync(f.GameId);
        Assert.NotNull(state!.PreviousCommitId);
        Assert.NotEqual(state.PreviousCommitId, state.CurrentCommitId);
    }

    [Fact] public async Task SameOperationIdDoesNotConfigureTwice()
    {
        var f = await RecoveryFixture.CreateAsync(root, withRemotePackage: true);
        var operation = Guid.NewGuid(); var save = Path.Combine(root, "repeat-save");
        var request = new ConfigureThisDeviceRequest(operation, f.GameId, f.Executable, save, RemoteSaveChoice.Cloud, true);
        Assert.True((await f.Service.ConfigureAsync(request)).Success);
        Assert.True((await f.Service.ConfigureAsync(request)).Success);
        Assert.Equal(1, f.Junction.PrepareCalls);
    }

    [Fact] public async Task JunctionFailureLeavesOperationRecoverable()
    {
        var f = await RecoveryFixture.CreateAsync(root, withRemotePackage: true); f.Junction.FailPrepare = true;
        var result = await f.Service.ConfigureAsync(new(Guid.NewGuid(), f.GameId, f.Executable, Path.Combine(root, "junction-fail"), RemoteSaveChoice.Cloud, true));
        Assert.False(result.Success);
        Assert.Equal(LocalGameConfigurationState.LocalConfigurationIncomplete, result.State);
    }

    [Fact] public async Task RetryAfterJunctionFailureUsesVerifiedCurrentAlreadyOnDisk()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var operationId=Guid.NewGuid();var source=Path.Combine(root,"cached-current-retry");
        f.Junction.FailPrepare=true;
        var request=new ConfigureThisDeviceRequest(operationId,f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true);
        var first=await f.Service.ConfigureAsync(request);
        Assert.False(first.Success);
        Assert.Equal(RecoveryOperationStage.Recoverable,(await new RemoteRecoveryJournal(f.Paths).GetAsync(operationId))!.Stage);
        var state=(await f.Remote.ReadStateAsync(f.GameId))!;
        string remotePackagePath;
        await using(var package=await f.Remote.OpenPackageAsync(f.GameId,state.CurrentPackageId!))
            remotePackagePath=((FileStream)package).Name;
        File.Delete(remotePackagePath);
        f.Junction.FailPrepare=false;
        var resumed=await f.Service.ConfigureAsync(request);
        Assert.True(resumed.Success,resumed.Message);
        Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"slot.sav")));
        Assert.Equal(RecoveryOperationStage.Completed,(await new RemoteRecoveryJournal(f.Paths).GetAsync(operationId))!.Stage);
        var recoveredSet=await f.CloudState.GetSaveSetAsync(f.GameId,f.Paths.CurrentDeviceId);
        Assert.Equal(LegacyMigrationState.ResilientActive,recoveredSet!.LegacyMigrationState);
        Assert.True((await f.CloudState.GetPackageAsync(state.CurrentPackageId!))!.Verified);
    }

    [Fact] public async Task VisibleLibraryBackgroundDoesNotLockRecoveredProfileOrConfiguration()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var first=Path.Combine(root,"first-background.jpg");
        var replacement=Path.Combine(root,"replacement-background.jpg");
        using(var bitmap=new System.Drawing.Bitmap(4,4))
        {
            using(var graphics=System.Drawing.Graphics.FromImage(bitmap))graphics.Clear(System.Drawing.Color.Blue);
            bitmap.Save(first,System.Drawing.Imaging.ImageFormat.Jpeg);
            using(var graphics=System.Drawing.Graphics.FromImage(bitmap))graphics.Clear(System.Drawing.Color.Green);
            bitmap.Save(replacement,System.Drawing.Imaging.ImageFormat.Jpeg);
        }
        var game=(await f.Games.GetAsync(f.GameId))!;
        game.BackgroundPath=first;
        await f.Library.SaveGameProfileAsync(game);
        var cached=Path.Combine(f.Paths.RemoteLibraryDirectory,"GameProfiles",f.GameId.ToString("N"),"background.jpg");
        WpfTestHost.Run(async () =>
        {
            var artwork=new System.Windows.Controls.Image();
            artwork.SetBinding(System.Windows.Controls.Image.SourceProperty,new System.Windows.Data.Binding(nameof(ArtworkPath.Path))
            {
                Source=new ArtworkPath(cached),Converter=new SynCore.App.FileImageSourceConverter()
            });
            var window=new System.Windows.Window{Content=artwork,Width=100,Height=100,ShowInTaskbar=false};
            window.Show();
            Assert.NotNull(artwork.Source);
            Assert.NotNull(new SynCore.App.FileImageSourceConverter().Convert(
                SynCore.App.Services.GameArtworkResolver.DefaultCover,typeof(System.Windows.Media.ImageSource),null!,
                System.Globalization.CultureInfo.InvariantCulture));
            using(File.Open(cached,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
            game.BackgroundPath=replacement;
            var originalHash=await RemoteGameProfileFiles.HashAsync(cached,CancellationToken.None);
            using(var denied=File.Open(cached,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var blocked=await Record.ExceptionAsync(()=>f.Library.SaveGameProfileAsync(game));
                Assert.True(blocked is IOException or UnauthorizedAccessException,blocked?.ToString());
            }
            Assert.Equal(originalHash,await RemoteGameProfileFiles.HashAsync(cached,CancellationToken.None));
            await f.Library.SaveGameProfileAsync(game);
            Assert.Equal(await RemoteGameProfileFiles.HashAsync(replacement,CancellationToken.None),
                await RemoteGameProfileFiles.HashAsync(cached,CancellationToken.None));
            var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,
                Path.Combine(root,"visible-artwork-save"),RemoteSaveChoice.Cloud,true));
            Assert.True(result.Success,result.Message);
            Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"slot.sav")));
        });
    }

    private sealed record ArtworkPath(string Path);

    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task FailedPhysicalJunctionVerificationResumesAfterRestartFromItsVerifiedCache()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var id=Guid.NewGuid().ToString("N");
        var testRoot=Path.Combine(@"C:\GameSyncHub_Test\Sync\LocalCache","recovery-"+id);
        var sourceRoot=Path.Combine(@"C:\GameSyncHub_Test\Junctions","recovery-"+id);
        var source=Path.Combine(sourceRoot,"Save");
        try
        {
            Directory.CreateDirectory(testRoot);Directory.CreateDirectory(sourceRoot);
            var f=await RecoveryFixture.CreateAsync(testRoot,withRemotePackage:true,realJunction:true);
            Assert.IsType<WindowsJunctionService>(f.JunctionService);
            Assert.True(f.Paths.IsIsolatedTestMode);
            var operationId=Guid.NewGuid();
            var request=new ConfigureThisDeviceRequest(operationId,f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true);
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","PersistentBusy");
            ConfigureThisDeviceResult first;
            try { first=await f.Service.ConfigureAsync(request); }
            finally { Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null); }
            Assert.False(first.Success,first.Message);
            var journal=new RemoteRecoveryJournal(f.Paths);
            var pending=Assert.IsType<RecoveryOperation>(await journal.GetAsync(operationId));
            Assert.Equal(RecoveryOperationStage.Recoverable,pending.Stage);
            Assert.Equal(f.GameId,pending.GameId);Assert.Equal(f.Paths.CurrentDeviceId,pending.DeviceId);
            Assert.Equal(source,pending.OriginalSavePath,StringComparer.OrdinalIgnoreCase);
            Assert.True(Directory.Exists(pending.ManagedSavePath));
            Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(pending.ManagedSavePath,"slot.sav")));
            Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(source,"slot.sav")));
            Assert.Equal(FileAttributes.None,File.GetAttributes(source)&FileAttributes.ReparsePoint);
            var remoteState=(await f.Remote.ReadStateAsync(f.GameId))!;
            string remotePackagePath;
            await using(var package=await f.Remote.OpenPackageAsync(f.GameId,remoteState.CurrentPackageId!))
                remotePackagePath=((FileStream)package).Name;
            File.Delete(remotePackagePath);
            var restarted=f.NewService();
            var result=await restarted.ConfigureAsync(request);
            Assert.True(result.Success,result.Message);
            Assert.Equal(pending.ManagedSavePath,(await journal.GetAsync(operationId))!.ManagedSavePath,StringComparer.OrdinalIgnoreCase);
            var profile=Assert.Single(await f.Profiles.GetByGameAsync(f.GameId));
            Assert.True((await f.JunctionService.VerifyAsync(profile.ActiveJunctionOperationId!.Value)).Success);
            Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(source,"slot.sav")));
            Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(profile.LocalCachePath!,"slot.sav")));
            Assert.Equal(RecoveryOperationStage.Completed,(await journal.GetAsync(operationId))!.Stage);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);
            try
            {
                if(Directory.Exists(source)&&(File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)
                {
                    var target=WindowsJunctionApi.Read(source).Target;
                    WindowsJunctionApi.DeleteExpected(source,target);
                }
                if(Directory.Exists(sourceRoot))Directory.Delete(sourceRoot,true);
                if(Directory.Exists(testRoot))Directory.Delete(testRoot,true);
            }
            catch { }
        }
    }

    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task RepeatedJunctionVerificationFailureResumesWithOriginalRecoveryAndVerifiedCache()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var id=Guid.NewGuid().ToString("N");
        var testRoot=Path.Combine(@"C:\GameSyncHub_Test\Sync\LocalCache","recovery-accumulated-"+id);
        var sourceRoot=Path.Combine(@"C:\GameSyncHub_Test\Junctions","recovery-accumulated-"+id);
        var source=Path.Combine(sourceRoot,"Save");
        try
        {
            Directory.CreateDirectory(testRoot);Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"local-progress");
            var f=await RecoveryFixture.CreateAsync(testRoot,withRemotePackage:true,realJunction:true);
            var state=(await f.Remote.ReadStateAsync(f.GameId))!;
            var commit=Assert.Single(await f.Remote.ListCommitsAsync(f.GameId));
            Assert.NotEqual(commit.DeviceId,f.Paths.CurrentDeviceId);
            var operationId=Guid.NewGuid();
            var request=new ConfigureThisDeviceRequest(operationId,f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true);
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","PersistentBusy");
            Assert.False((await f.Service.ConfigureAsync(request)).Success);
            Assert.False((await f.NewService().ConfigureAsync(request)).Success);
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);

            var journal=new RemoteRecoveryJournal(f.Paths);
            var pending=Assert.IsType<RecoveryOperation>(await journal.GetAsync(operationId));
            var work=Path.Combine(f.Paths.RecoveryDirectory,f.GameId.ToString("N"),operationId.ToString("N"));
            Assert.Equal(RecoveryOperationStage.Recoverable,pending.Stage);
            Assert.True(Directory.Exists(source));
            Assert.Equal(FileAttributes.None,File.GetAttributes(source)&FileAttributes.ReparsePoint);
            Assert.True(Directory.Exists(Path.Combine(work,"local-original")));
            Assert.False(Directory.Exists(Path.Combine(work,"source-before-cloud")));
            // Older builds could leave this displaced copy beside the restored source.
            await new StableSnapshotService().CreateAsync(Path.Combine(work,"local-original"),Path.Combine(work,"source-before-cloud"),2,TimeSpan.FromMilliseconds(10));
            Assert.True(Directory.Exists(Path.Combine(work,"source-before-cloud")));
            Assert.True(Directory.Exists(pending.ManagedSavePath));
            Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(pending.ManagedSavePath,"slot.sav")));
            Assert.Equal("local-progress",await File.ReadAllTextAsync(Path.Combine(work,"local-original","slot.sav")));
            await File.WriteAllTextAsync(Path.Combine(source,"new-local.sav"),"unique-after-rollback");

            string remotePackagePath;
            await using(var package=await f.Remote.OpenPackageAsync(f.GameId,state.CurrentPackageId!))
                remotePackagePath=((FileStream)package).Name;
            File.Delete(remotePackagePath);
            var resumed=await f.NewService().ConfigureAsync(request);
            Assert.True(resumed.Success,resumed.Message);
            Assert.Equal(state.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
            Assert.Equal(commit.DeviceId,Assert.Single(await f.Remote.ListCommitsAsync(f.GameId)).DeviceId);
            Assert.Equal(RecoveryOperationStage.Completed,(await journal.GetAsync(operationId))!.Stage);
            var profile=Assert.Single(await f.Profiles.GetByGameAsync(f.GameId),value=>value.DeviceId==f.Paths.CurrentDeviceId);
            Assert.True((await f.Installations.GetAsync(f.GameId,f.Paths.CurrentDeviceId))!.IsInstalled);
            Assert.Equal(pending.ManagedSavePath,profile.LocalCachePath,StringComparer.OrdinalIgnoreCase);
            Assert.Equal(pending.ManagedSavePath,WindowsJunctionApi.Read(source).Target,StringComparer.OrdinalIgnoreCase);
            Assert.True((await f.JunctionService.VerifyAsync(profile.ActiveJunctionOperationId!.Value)).Success);
            var snapshots=new StableSnapshotService();
            Assert.Equal(await snapshots.CalculateContentHashAsync(profile.LocalCachePath!),await snapshots.CalculateContentHashAsync(source));
            var validatedCurrent=await new SavePackageCodec().ValidateAsync(Path.Combine(work,state.CurrentPackageId+".gshpack"),f.GameId,state.SaveSetId);
            Assert.Equal(StableSnapshotService.CalculateManifestContentHash(validatedCurrent.Manifest),await snapshots.CalculateContentHashAsync(source));
            Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(source,"slot.sav")));
            Assert.Equal("local-progress",await File.ReadAllTextAsync(Path.Combine(work,"local-original","slot.sav")));
            var active=Assert.Single(await f.JunctionOperations.GetAllAsync(),value=>value.OperationId==profile.ActiveJunctionOperationId);
            Assert.Equal("unique-after-rollback",await File.ReadAllTextAsync(Path.Combine(active.BackupPath,"new-local.sav")));
            await f.Service.ReconcileCompletedRecoveriesAsync();
            Assert.True(File.Exists(Path.Combine(active.BackupPath,"new-local.sav")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);
            try
            {
                if(Directory.Exists(source)&&(File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)
                {
                    var target=WindowsJunctionApi.Read(source).Target;
                    WindowsJunctionApi.DeleteExpected(source,target);
                }
                if(Path.GetFullPath(sourceRoot).StartsWith(@"C:\GameSyncHub_Test\Junctions\",StringComparison.OrdinalIgnoreCase)&&Directory.Exists(sourceRoot))Directory.Delete(sourceRoot,true);
                if(Path.GetFullPath(testRoot).StartsWith(@"C:\GameSyncHub_Test\Sync\LocalCache\",StringComparison.OrdinalIgnoreCase)&&Directory.Exists(testRoot))Directory.Delete(testRoot,true);
            }
            catch { }
        }
    }

    [Fact] public async Task RecoverableJunctionFailureRetriesWithoutOverwritingOccupiedCache()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var operationId=Guid.NewGuid();var source=Directory.CreateDirectory(Path.Combine(root,"retry-local-save")).FullName;
        await File.WriteAllTextAsync(Path.Combine(source,"local-unique.sav"),"local-progress");
        var target=Path.Combine(f.Paths.CloudGamesDirectory,f.GameId.ToString("N"),"Devices",f.Paths.CurrentDeviceId.ToString("N"),"ActiveSave");
        Directory.CreateDirectory(target);await File.WriteAllTextAsync(Path.Combine(target,"preserved.sav"),"verified-copy-from-failed-attempt");
        var journal=new RemoteRecoveryJournal(f.Paths);
        await journal.SaveAsync(new RecoveryOperation{OperationId=operationId,GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId,
            Stage=RecoveryOperationStage.Recoverable,Choice=RemoteSaveChoice.Cloud,ExecutablePath=f.Executable,
            OriginalSavePath=source,ManagedSavePath=target,Error="Fase JunctionVerification: archivo temporalmente inaccesible"});
        await f.JunctionOperations.UpsertAsync(new JunctionOperation{GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId,
            SaveProfileId=new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"profile:{f.GameId:N}:{f.Paths.CurrentDeviceId:N}")).AsSpan(0,16)),
            SourcePath=source,TargetPath=target,State=JunctionOperationState.FailedRecoverable});
        var current=await f.Remote.ReadStateAsync(f.GameId);
        var result=await f.Service.ConfigureAsync(new(operationId,f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,current!.CurrentCommitId));
        Assert.False(result.Success);
        Assert.Contains("archivos distintos de Current",result.Message);
        Assert.Equal("verified-copy-from-failed-attempt",await File.ReadAllTextAsync(Path.Combine(target,"preserved.sav")));
        Assert.Equal(0,f.Junction.PrepareCalls);
        Assert.Equal(RecoveryOperationStage.Recoverable,(await journal.GetAsync(operationId))!.Stage);
        Assert.Equal(current.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
    }

    [Fact] public async Task ValidManagedJunctionRelinksWithoutMovingFiles()
    {
        var f = await RecoveryFixture.CreateAsync(root); f.Junction.InspectAsManaged = true; var cache=Path.Combine(f.Paths.CloudGamesDirectory,f.GameId.ToString("N"),"Devices",f.Paths.CurrentDeviceId.ToString("N"),"ActiveSave");Directory.CreateDirectory(cache);await File.WriteAllTextAsync(Path.Combine(cache,"slot.sav"),"local");
        var save = Directory.CreateDirectory(Path.Combine(root, "managed-link")).FullName;
        var result = await f.Service.ConfigureAsync(new(Guid.NewGuid(), f.GameId, f.Executable, save, RemoteSaveChoice.Cloud, true));
        Assert.True(result.Success, result.Message);
        Assert.Equal(0, f.Junction.PrepareCalls);
    }

    [Fact] public async Task PreviousProfileJunctionCanBeAdoptedWithoutChangingSaveFiles()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);var target=Path.Combine(root,"Previous","GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(target,"Logs"));await File.WriteAllTextAsync(Path.Combine(target,"configuracion.ini"),"config");await File.WriteAllTextAsync(Path.Combine(target,"partida-prueba.sav"),"progress");await File.WriteAllTextAsync(Path.Combine(target,"Logs","run.log"),"ignored");f.Junction.ExistingTarget=target;var save=Directory.CreateDirectory(Path.Combine(root,"previous-profile-link")).FullName;var before=TreeFingerprint(target);
        var inspection=await f.Service.InspectAsync(f.GameId,f.Executable,save);Assert.True(inspection.CanAdopt);Assert.False(inspection.CanRelink);Assert.False(inspection.RequiresConflictChoice);Assert.Equal("Usar esta partida y protegerla",inspection.PrimaryAction);Assert.Equal(ConfigureRecommendationKind.LocalProtectionWithRemoteCopy,inspection.Recommendation);Assert.Equal(save,inspection.Save.Path,StringComparer.OrdinalIgnoreCase);Assert.Contains("partida que ya existe en este PC",inspection.SaveDecisionExplanation);Assert.Contains("seguirá siendo la activa",inspection.SaveDecisionExplanation);Assert.Contains("copia remota verificada",inspection.SaveDecisionExplanation);Assert.Contains("No moveremos, borraremos ni sustituiremos",inspection.SaveDecisionExplanation);
        var operation=Guid.NewGuid();var result=await f.Service.ConfigureAsync(new(operation,f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true));Assert.True(result.Success,result.Message);Assert.Equal(before,TreeFingerprint(target));Assert.Equal(0,f.Junction.PrepareCalls);var installation=await f.Installations.GetAsync(f.GameId,f.Paths.CurrentDeviceId);Assert.True(installation!.IsInstalled);var profile=Assert.Single(await f.Profiles.GetByGameAsync(f.GameId));Assert.Equal(target,profile.JunctionTarget,StringComparer.OrdinalIgnoreCase);Assert.True((await f.Service.ConfigureAsync(new(operation,f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true))).Success);Assert.Single(await f.Games.GetAllAsync());
    }

    [Fact] public async Task PreviousProfileOwnershipMismatchOrMissingTargetIsBlocked()
    {
        var f=await RecoveryFixture.CreateAsync(root);var target=Path.Combine(root,"Previous","GameSyncHub","SaveCache",Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(target);await File.WriteAllTextAsync(Path.Combine(target,"slot.sav"),"x");f.Junction.ExistingTarget=target;var save=Directory.CreateDirectory(Path.Combine(root,"foreign-link")).FullName;var mismatch=await f.Service.InspectAsync(f.GameId,f.Executable,save);Assert.Equal(LocalSaveInspectionState.ForeignJunction,mismatch.Save.State);f.Junction.ExistingTarget=Path.Combine(root,"Previous","GameSyncHub","SaveCache",f.GameId.ToString("N"),"missing");var missing=await f.Service.InspectAsync(f.GameId,f.Executable,save);Assert.Equal(LocalSaveInspectionState.BrokenJunction,missing.Save.State);Assert.Contains("ya no existe",missing.Save.Message);Assert.False(missing.CanAdopt);
    }

    [Fact] public async Task RegisteredBrokenJunctionRestoresVerifiedCurrentAndKeepsOldLinkRecoverable()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"recorded-broken-link")).FullName;
        var target=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        var operation=new JunctionOperation{GameId=f.GameId,SaveProfileId=Guid.NewGuid(),DeviceId=Guid.NewGuid(),SourcePath=source,TargetPath=target,State=JunctionOperationState.Active,ReparseTag=WindowsJunctionService.MountPointReparseTag,LastVerificationUtc=DateTimeOffset.UtcNow};
        await f.JunctionOperations.UpsertAsync(operation);
        await f.Profiles.UpsertAsync(new SaveProfile{Id=operation.SaveProfileId,GameId=f.GameId,DeviceId=operation.DeviceId,NormalizedPath=source,JunctionTarget=target,ActiveJunctionOperationId=operation.OperationId,JunctionStatus="Active",SnapshotStatus="Verified",UserConfirmed=true,SafetyLevel=PathSafetyLevel.Allowed});
        f.Junction.ExistingTarget=target;
        await ConfirmActiveRouteAsync(f,source);
        var before=await f.Remote.ReadStateAsync(f.GameId);
        var inspection=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,inspection.Save.State);
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,before!.CurrentCommitId,null,true));
        Assert.True(result.Success,result.Message);
        Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"slot.sav")));
        var installation=await f.Installations.GetAsync(f.GameId,f.Paths.CurrentDeviceId);
        Assert.Equal(f.Executable,installation!.LaunchPath);
        Assert.Equal(f.Executable,installation.ResolvedExecutablePath);
        Assert.Equal("SyntheticGame",installation.MainProcessName);
        Assert.Equal(before.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
        Assert.True(Directory.Exists(Path.Combine(f.Paths.RecoveryDirectory,f.GameId.ToString("N"),result.OperationId.ToString("N"),"source-before-cloud")));
    }

    [Fact] public async Task CompletedCloudRepairClosesOnlyPreservedEarlierKeepBothConflict()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"later-save")).FullName;
        var oldTarget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        f.Junction.ExistingTarget=oldTarget;await ConfirmActiveRouteAsync(f,source);
        var state=(await f.Remote.ReadStateAsync(f.GameId))!;var previousId=Guid.NewGuid();
        var copy=Directory.CreateDirectory(Path.Combine(f.Paths.RecoveryDirectory,f.GameId.ToString("N"),previousId.ToString("N"),"local-original")).FullName;
        await File.WriteAllTextAsync(Path.Combine(copy,"unique.sav"),"older-local-version");
        await new RemoteRecoveryJournal(f.Paths).SaveAsync(new RecoveryOperation{OperationId=previousId,GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId,Stage=RecoveryOperationStage.ReviewRequired,Choice=RemoteSaveChoice.KeepBoth,RecoveryCopyPath=copy});
        var conflict=new CloudConflict{GameId=f.GameId,SaveSetId=state.SaveSetId,BaseCommitId=state.CurrentCommitId!,RemoteCommitId=state.CurrentCommitId!,LocalCommitId="local-"+previousId.ToString("N")};
        await f.CloudState.UpsertConflictAsync(conflict);
        var repair=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,state.CurrentCommitId));
        Assert.True(repair.Success,repair.Message);
        Assert.Equal([f.GameId],await f.Service.ReconcileCompletedRecoveriesAsync());
        Assert.Empty(await f.CloudState.GetOpenConflictsAsync(f.GameId));
        Assert.Equal("older-local-version",await File.ReadAllTextAsync(Path.Combine(copy,"unique.sav")));
        Assert.Equal(state.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
        var resolved=await f.CloudState.GetConflictAsync(conflict.ConflictId);Assert.NotNull(resolved);Assert.NotNull(resolved.ResolvedUtc);Assert.Null(resolved.DiscardedCommitId);
        Assert.Empty(await f.Service.ReconcileCompletedRecoveriesAsync());Assert.Empty(await f.CloudState.GetOpenConflictsAsync(f.GameId));
    }

    [Fact] public async Task MissingHistoricalCopyKeepsPreviousConflictOpenAfterCloudRepair()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"missing-history")).FullName;
        f.Junction.ExistingTarget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        await ConfirmActiveRouteAsync(f,source);var state=(await f.Remote.ReadStateAsync(f.GameId))!;var previousId=Guid.NewGuid();
        await new RemoteRecoveryJournal(f.Paths).SaveAsync(new RecoveryOperation{OperationId=previousId,GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId,Stage=RecoveryOperationStage.Completed,Choice=RemoteSaveChoice.KeepBoth,RecoveryCopyPath=Path.Combine(f.Paths.RecoveryDirectory,"missing")});
        await f.CloudState.UpsertConflictAsync(new CloudConflict{GameId=f.GameId,SaveSetId=state.SaveSetId,BaseCommitId=state.CurrentCommitId!,RemoteCommitId=state.CurrentCommitId!,LocalCommitId="local-"+previousId.ToString("N")});
        Assert.True((await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,state.CurrentCommitId))).Success);
        await f.Service.ReconcileCompletedRecoveriesAsync();Assert.Single(await f.CloudState.GetOpenConflictsAsync(f.GameId));
    }

    [Fact] public async Task BrokenJunctionWithOnlySameDeviceRecordCanUseVerifiedCurrent()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(root,"same-device-broken-link")).FullName;
        var target=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        var record=new JunctionOperation{GameId=f.GameId,SaveProfileId=Guid.NewGuid(),DeviceId=f.Paths.CurrentDeviceId,SourcePath=source,TargetPath=target,State=JunctionOperationState.Active,ReparseTag=WindowsJunctionService.MountPointReparseTag,LastVerificationUtc=DateTimeOffset.UtcNow};
        await f.JunctionOperations.UpsertAsync(record);
        await f.Profiles.UpsertAsync(new SaveProfile{Id=record.SaveProfileId,GameId=f.GameId,DeviceId=record.DeviceId,NormalizedPath=source,JunctionTarget=target,ActiveJunctionOperationId=record.OperationId,JunctionStatus="Active",SnapshotStatus="Verified",UserConfirmed=true,SafetyLevel=PathSafetyLevel.Allowed});
        f.Junction.ExistingTarget=target;
        var inspected=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,inspected.Save.State);
    }

    [Fact] public async Task CompletedManualRecoveryRouteProvesBrokenJunctionWithoutLocalProfile()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"route-broken-link")).FullName;
        var target=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        f.Junction.ExistingTarget=target;
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,(await f.Service.InspectAsync(f.GameId,f.Executable,source)).Save.State);
        var portable=PortableSavePath.TryNormalize(source);Assert.NotNull(portable);
        var current=(await f.Remote.ReadStateAsync(f.GameId))!;
        var payload=Directory.CreateDirectory(Path.Combine(root,"manual-route-payload")).FullName;await File.WriteAllTextAsync(Path.Combine(payload,"slot.sav"),"remote-progress");
        await f.Remote.PublishManualRecoveryAsync(new ManualRecoverySnapshot(f.GameId,current.SaveSetId,"Synthetic Game",payload,null,Path.GetFileName(source),PortableSavePath.TryNormalize(Path.GetDirectoryName(source))!,Path.GetDirectoryName(source)!,"Synthetic recovery",current.CurrentPackageId,null,PortablePath:portable));
        var inspected=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,inspected.Save.State);
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,current.CurrentCommitId,null,true));
        Assert.True(result.Success,result.Message);
        Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"slot.sav")));
        Assert.Equal(current.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
    }

    [Theory]
    [InlineData("Manual Phase 2.5")]
    [InlineData("RemoteLibraryRecovery")]
    public async Task LegacyUserConfirmedProfileRouteAndExactCacheChildRecoverBrokenJunction(string provenance)
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"legacy-game-save")).FullName;
        var catalog=(await f.Library.GetRemoteGameAsync(f.GameId))!;
        catalog.KnownSavePaths=[new(){PortablePath=PortableSavePath.TryNormalize(source)!,Source=provenance}];
        await f.Library.ImportAsync(new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[catalog]});
        f.Junction.ExistingTarget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"),Path.GetFileName(source));
        var inspection=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,inspection.Save.State);
        var current=(await f.Remote.ReadStateAsync(f.GameId))!;
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,current.CurrentCommitId,null,true));
        Assert.True(result.Success,result.Message);Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"slot.sav")));
        Assert.Equal(current.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
    }

    [Fact] public async Task ConfirmedSafeFolderDoesNotRequireHistoricalSuggestionButRejectsWrongCacheChild()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"legacy-ambiguous-save")).FullName;
        var catalog=(await f.Library.GetRemoteGameAsync(f.GameId))!;
        catalog.KnownSavePaths=[new(){PortablePath=PortableSavePath.TryNormalize(source)!,Source="Editada por el usuario"}];
        await f.Library.ImportAsync(new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[catalog]});
        var target=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"),Path.GetFileName(source));
        f.Junction.ExistingTarget=target;
        var suggested=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,suggested.Save.State);
        catalog.KnownSavePaths[0].Source="Manual Phase 2.5";
        await f.Library.ImportAsync(new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[catalog]});
        f.Junction.ExistingTarget=Path.Combine(Path.GetDirectoryName(target)!,"another-folder");
        var wrong=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.BrokenJunction,wrong.Save.State);Assert.Contains("destino del enlace",wrong.Save.Message);
        f.Junction.ExistingTarget=target;
        catalog.KnownSavePaths.Add(new(){PortablePath=PortableSavePath.TryNormalize(Path.Combine(Path.GetDirectoryName(source)!,"other-save"))!,Source="RemoteLibraryRecovery"});
        await f.Library.ImportAsync(new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[catalog]});
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,(await f.Service.InspectAsync(f.GameId,f.Executable,source)).Save.State);
        Assert.Equal(0,f.Junction.PrepareCalls);
    }

    [Fact] public async Task CompletedRecoverySchedulesBackupCleanupOnlyWithoutDependentWork()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"cleanup-recovery")).FullName;
        await ConfirmActiveRouteAsync(f,source);
        f.Junction.ExistingTarget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        var current=(await f.Remote.ReadStateAsync(f.GameId))!;
        var completed=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,current.CurrentCommitId));
        Assert.True(completed.Success,completed.Message);
        var profile=Assert.Single(await f.Profiles.GetByGameAsync(f.GameId));
        var junction=new JunctionOperation{OperationId=profile.ActiveJunctionOperationId!.Value,GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId,
            SaveProfileId=profile.Id,SourcePath=source,TargetPath=profile.JunctionTarget!,BackupPath=source+".gsh-backup-"+profile.ActiveJunctionOperationId.Value.ToString("N"),State=JunctionOperationState.Active};
        await f.JunctionOperations.UpsertAsync(junction);
        var pending=new RecoveryOperation{GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId,OriginalSavePath=source,Stage=RecoveryOperationStage.Recoverable};
        await new RemoteRecoveryJournal(f.Paths).SaveAsync(pending);
        await f.Service.ReconcileCompletedRecoveriesAsync();Assert.Equal(0,f.Junction.CleanupCalls);
        pending.Stage=RecoveryOperationStage.Completed;await new RemoteRecoveryJournal(f.Paths).SaveAsync(pending);
        await f.Service.ReconcileCompletedRecoveriesAsync();Assert.Equal(1,f.Junction.CleanupCalls);
        junction.BackupPath="";await f.JunctionOperations.UpsertAsync(junction);
        await f.Service.ReconcileCompletedRecoveriesAsync();Assert.Equal(1,f.Junction.CleanupCalls);
    }

    [Fact] public async Task ConfirmedCatalogRouteProvesBrokenJunctionWhileManualRecoveryIsPending()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"catalog-broken-link")).FullName;
        var target=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        f.Junction.ExistingTarget=target;
        var current=(await f.Remote.ReadStateAsync(f.GameId))!;
        Assert.Null(await f.Service.GetConfirmedManualRecoveryPathAsync(f.GameId));
        var catalog=await f.Library.GetRemoteGameAsync(f.GameId)??throw new InvalidOperationException();
        catalog.LastKnownSavePathPortable=PortableSavePath.TryNormalize(source);
        catalog.LastKnownSavePathHint=source;
        catalog.LastKnownSavePathConfirmedUtc=DateTimeOffset.UtcNow;
        await f.Library.ImportAsync(new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[catalog]});
        var inspected=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,inspected.Save.State);
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,current.CurrentCommitId,null,true));
        Assert.True(result.Success,result.Message);
        Assert.Equal(current.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
    }

    [Fact] public async Task MissingCurrentDeviceCacheRestoresVerifiedCurrentInsteadOfAdoptingBrokenLink()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(root,"missing-current-device-cache")).FullName;
        var target=Path.Combine(f.Paths.CloudGamesDirectory,f.GameId.ToString("N"),"Devices",f.Paths.CurrentDeviceId.ToString("N"),"ActiveSave");
        f.Junction.ExistingTarget=target;
        var inspected=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,inspected.Save.State);
        var current=(await f.Remote.ReadStateAsync(f.GameId))!;
        var operationId=Guid.NewGuid();
        var restored=await f.Service.ConfigureAsync(new(operationId,f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,current.CurrentCommitId));
        Assert.True(restored.Success,restored.Message);
        Assert.Equal("remote-progress",await File.ReadAllTextAsync(Path.Combine(target,"slot.sav")));
        Assert.Equal(1,f.Junction.PrepareCalls);
        var journal=(await new RemoteRecoveryJournal(f.Paths).GetAsync(operationId))!;
        Assert.Equal(RecoveryOperationStage.Completed,journal.Stage);
        Assert.Equal(current.CurrentPackageId,journal.RemotePackageId);
        Directory.Delete(target,true);
        var stale=await f.Service.ConfigureAsync(new(operationId,f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,current.CurrentCommitId));
        Assert.False(stale.Success);
        Assert.Contains("caché",stale.Message);
    }

    [Fact] public async Task ConfirmedRouteRejectsForeignTargetAndAlteredCurrent()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"negative-broken-link")).FullName;
        await ConfirmActiveRouteAsync(f,source);
        f.Junction.ExistingTarget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"));
        Assert.Equal(LocalSaveInspectionState.BrokenJunction,(await f.Service.InspectAsync(f.GameId,f.Executable,source)).Save.State);
        f.Junction.ExistingTarget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        var current=(await f.Remote.ReadStateAsync(f.GameId))!;
        current.CurrentCommitId=Guid.NewGuid().ToString("N");
        await f.Remote.WriteStateAsync(current);
        var inspected=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.BrokenJunction,inspected.Save.State);
        Assert.Contains("verificación",inspected.Save.Message);
    }

    [Fact] public async Task IncompleteCurrentPackageKeepsBrokenLinkBlocked()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"incomplete-current-link")).FullName;
        await ConfirmActiveRouteAsync(f,source);
        f.Junction.ExistingTarget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        var current=(await f.Remote.ReadStateAsync(f.GameId))!;
        var package=Directory.EnumerateFiles(root,current.CurrentPackageId+".gshpack",SearchOption.AllDirectories).Single();
        await File.WriteAllBytesAsync(package,[1,2,3]);
        var inspected=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.BrokenJunction,inspected.Save.State);
        Assert.Contains("verificación",inspected.Save.Message);
        Assert.Equal(0,f.Junction.PrepareCalls);
    }

    [Fact] public async Task BrokenJunctionWithAdjacentLocalCopyCannotSilentlyRestoreDrive()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(root,"broken-with-copy")).FullName;
        var backup=Directory.CreateDirectory(source+".gsh-backup-"+Guid.NewGuid().ToString("N")).FullName;
        await File.WriteAllTextAsync(Path.Combine(backup,"unique.sav"),"local-progress");
        f.Junction.ExistingTarget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),"missing");
        var result=await f.Service.InspectAsync(f.GameId,f.Executable,source);
        Assert.Equal(LocalSaveInspectionState.BrokenJunction,result.Save.State);
        Assert.Contains(backup,result.Save.Message);
        Assert.Equal("local-progress",await File.ReadAllTextAsync(Path.Combine(backup,"unique.sav")));
    }

    [Fact] public async Task PreservedBrokenLinkJournalResumesAfterSourceWasMoved()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"resumed-broken-link");
        await ConfirmActiveRouteAsync(f,source);
        var target=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        f.Junction.ExistingTarget=target;
        var id=Guid.NewGuid();
        var preserved=Directory.CreateDirectory(Path.Combine(f.Paths.RecoveryDirectory,f.GameId.ToString("N"),id.ToString("N"),"source-before-cloud")).FullName;
        var operation=new RecoveryOperation{OperationId=id,GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId,Choice=RemoteSaveChoice.Cloud,
            ExecutablePath=f.Executable,OriginalSavePath=source,ManagedSavePath=Path.Combine(f.Paths.CloudGamesDirectory,f.GameId.ToString("N"),"Devices",f.Paths.CurrentDeviceId.ToString("N"),"ActiveSave"),
            PreviousJunctionTarget=target,RecoveryCopyPath=preserved,Stage=RecoveryOperationStage.Recoverable};
        await new RemoteRecoveryJournal(f.Paths).SaveAsync(operation);
        Assert.Equal(LocalSaveInspectionState.RecoverableBrokenJunction,(await f.Service.InspectAsync(f.GameId,f.Executable,source)).Save.State);
        var current=(await f.Remote.ReadStateAsync(f.GameId))!;
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true,current.CurrentCommitId,null,true));
        Assert.True(result.Success,result.Message);
        Assert.Equal(id,result.OperationId);
        Assert.Equal(RecoveryOperationStage.Completed,(await new RemoteRecoveryJournal(f.Paths).GetAsync(id))!.Stage);
    }

    [Fact] public void BrokenNtfsJunctionCanBePreservedWithoutFollowingItsMissingTarget()
    {
        if(!OperatingSystem.IsWindows())return;
        var area=Path.Combine(root,"physical-broken-junction");Directory.CreateDirectory(area);
        var target=Directory.CreateDirectory(Path.Combine(area,"old-cache")).FullName;
        var source=Path.Combine(area,"game-save");var preserved=Path.Combine(area,"preserved-link");
        WindowsJunctionApi.Create(source,target);
        try
        {
            Directory.Delete(target);
            Assert.Equal(PathSafetyLevel.Allowed,new PathSafetyService().EvaluateRecoveryJunctionSource(source).Level);
            Directory.Move(source,preserved);
            Assert.Equal(target,WindowsJunctionApi.Read(preserved).Target,StringComparer.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(target));
            Directory.Move(preserved,source);
            Assert.Equal(target,WindowsJunctionApi.Read(source).Target,StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.CreateDirectory(target);
            if((File.GetAttributes(Directory.Exists(preserved)?preserved:source)&FileAttributes.ReparsePoint)!=0)
                WindowsJunctionApi.DeleteExpected(Directory.Exists(preserved)?preserved:source,target);
        }
    }

    [Fact] public void RecoveryPathSafetySkipsOnlyTheExistingLinkInspection()
    {
        var safety=new PathSafetyService();
        var source=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp","SyntheticGame",Guid.NewGuid().ToString("N"));
        Assert.Equal(PathSafetyLevel.Allowed,safety.EvaluateRecoveryJunctionSource(source).Level);
        Assert.Equal(PathSafetyLevel.Blocked,safety.EvaluateRecoveryJunctionSource(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)).Level);
    }

    [Fact] public async Task InterruptedRegisteredBrokenJunctionKeepsOldSourceForRetry()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);
        var source=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp",Path.GetFileName(root),"retry-broken-link")).FullName;
        var target=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub","SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));
        var record=new JunctionOperation{GameId=f.GameId,SaveProfileId=Guid.NewGuid(),DeviceId=Guid.NewGuid(),SourcePath=source,TargetPath=target,State=JunctionOperationState.Active,ReparseTag=WindowsJunctionService.MountPointReparseTag,LastVerificationUtc=DateTimeOffset.UtcNow};
        await f.JunctionOperations.UpsertAsync(record);
        await f.Profiles.UpsertAsync(new SaveProfile{Id=record.SaveProfileId,GameId=f.GameId,DeviceId=record.DeviceId,NormalizedPath=source,JunctionTarget=target,ActiveJunctionOperationId=record.OperationId,JunctionStatus="Active",SnapshotStatus="Verified",UserConfirmed=true,SafetyLevel=PathSafetyLevel.Allowed});
        f.Junction.ExistingTarget=target;f.Junction.FailPrepare=true;
        await ConfirmActiveRouteAsync(f,source);
        var before=(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId;
        var first=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true));
        Assert.False(first.Success);Assert.True(Directory.Exists(source));Assert.Equal(before,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
        f.Junction.FailPrepare=false;
        var second=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,source,RemoteSaveChoice.Cloud,true));
        Assert.True(second.Success,second.Message);Assert.Equal(before,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
    }

    [Fact] public async Task AdoptionRestoresPreviousProfileUsageMetadata()
    {
        var f=await RecoveryFixture.CreateAsync(root);var previousLocal=Path.Combine(root,"UsagePrevious");var oldPaths=new AppPaths(false,previousLocal,deviceIdOverride:Guid.NewGuid());oldPaths.EnsureDirectories();var oldDatabase=new SqliteDatabase(oldPaths);await oldDatabase.InitializeAsync();var played=DateTimeOffset.Parse("2026-07-28T21:15:00Z");await new GameRepository(oldDatabase).UpsertAsync(new Game{Id=f.GameId,Name="Synthetic Game",TrackedPlayTime=TimeSpan.FromHours(7),LastPlayedUtc=played});
        var target=Path.Combine(oldPaths.SaveCacheDirectory,f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(target);await File.WriteAllTextAsync(Path.Combine(target,"slot.sav"),"progress");f.Junction.ExistingTarget=target;var save=Directory.CreateDirectory(Path.Combine(root,"usage-previous-link")).FullName;
        var result=await f.Service.ConfigureAsync(new(Guid.NewGuid(),f.GameId,f.Executable,save,RemoteSaveChoice.Cloud,true));Assert.True(result.Success,result.Message);var restored=await f.Games.GetAsync(f.GameId);Assert.Equal(TimeSpan.FromHours(7),restored!.TrackedPlayTime+restored.ImportedPlayTime);Assert.Equal(played,restored.LastPlayedUtc);
    }

    [Fact] public async Task ActivePreviousProfileLockBlocksAdoptionButOpenStaleLockDoesNot()
    {
        var f=await RecoveryFixture.CreateAsync(root);var owner=Path.Combine(root,"Locked","GameSyncHub");var target=Path.Combine(owner,"SaveCache",f.GameId.ToString("N"),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(target);await File.WriteAllTextAsync(Path.Combine(target,"slot.sav"),"x");f.Junction.ExistingTarget=target;var save=Directory.CreateDirectory(Path.Combine(root,"locked-link")).FullName;var locks=Directory.CreateDirectory(Path.Combine(owner,"Locks")).FullName;var lockPath=Path.Combine(locks,"active.lock");await using(var held=new FileStream(lockPath,FileMode.Create,FileAccess.ReadWrite,FileShare.None)){var active=await f.Service.InspectAsync(f.GameId,f.Executable,save);Assert.Equal(LocalSaveInspectionState.PreviousProfileActive,active.Save.State);}var inactive=await f.Service.InspectAsync(f.GameId,f.Executable,save);Assert.True(inactive.CanAdopt);
    }

    [Fact] public async Task Imported_save_activation_normalizes_current_then_configures_the_existing_save_set()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);var game=await f.Games.GetAsync(f.GameId)??throw new InvalidOperationException();game.IsStorageOnly=true;await f.Games.UpsertAsync(game);
        var codec=new SavePackageCodec();var wrapped=Path.Combine(root,"wrapped-import");Directory.CreateDirectory(Path.Combine(wrapped,"MGSDelta","Saved","Config"));Directory.CreateDirectory(Path.Combine(wrapped,"MGSDelta","Saved","Logs"));Directory.CreateDirectory(Path.Combine(wrapped,"MGSDelta","Saved","SaveGames"));await File.WriteAllTextAsync(Path.Combine(wrapped,"MGSDelta","Saved","Config","settings.ini"),"normalizado");await File.WriteAllTextAsync(Path.Combine(wrapped,"MGSDelta","Saved","Logs","run.log"),"log");await File.WriteAllTextAsync(Path.Combine(wrapped,"MGSDelta","Saved","SaveGames","slot.sav"),"progreso");
        for(var i=0;i<53;i++)await File.WriteAllTextAsync(Path.Combine(wrapped,"MGSDelta","Saved","SaveGames",$"slot-{i:D2}.sav"),$"progress-{i}");var expectedHash=TreeFingerprint(Path.Combine(wrapped,"MGSDelta"));
        var initial=await codec.CreateAsync(wrapped,Path.Combine(root,"wrapped.gshpack"),f.GameId,CloudIdentity.SaveSetId(f.GameId),f.Paths.CurrentDeviceId,null,Guid.NewGuid());await f.Remote.PutPackageAsync(initial);await f.Remote.PutCommitAsync(new(){CommitId=initial.CommitId,PackageId=initial.PackageId,PackageHash=initial.PackageHash,ManifestHash=initial.ManifestHash,GameId=f.GameId,SaveSetId=initial.SaveSetId,DeviceId=f.Paths.CurrentDeviceId,OperationId=initial.OperationId,CreatedUtc=initial.CreatedUtc});await f.Remote.WriteStateAsync(new(){GameId=f.GameId,SaveSetId=initial.SaveSetId,CurrentCommitId=initial.CommitId,CurrentPackageId=initial.PackageId,OperationId=initial.OperationId,Sequence=2,UpdatedUtc=DateTimeOffset.UtcNow});
var imported=await f.CloudState.GetSaveSetAsync(f.GameId,f.Paths.CurrentDeviceId)??new GameSaveSet{Id=initial.SaveSetId,GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId};imported.LocalRoutePending=true;imported.CurrentCommitId=initial.CommitId;imported.CurrentPackageId=initial.PackageId;await f.CloudState.UpsertSaveSetAsync(imported);
        var database=new SqliteDatabase(f.Paths);await database.InitializeAsync();var engine=new ResilientCloudEngine(f.CloudState,new DurableCloudJournalStore(f.Paths),new StableSnapshotService(),codec,f.Remote,f.Paths,new AuditTrailService(f.Paths,database),games:f.Games);
        var activation=new OldSaveActivationService(f.Games,f.CloudState,f.Remote,engine,new DurableCloudJournalStore(f.Paths),codec,new StableSnapshotService(),f.Service,f.Junction,f.Paths);
        var preview=await activation.PreviewAsync(f.GameId);var save=Path.Combine(root,"real-MGSDelta");await activation.ConfigureAsync(new(f.GameId,preview.OperationId,"MGSDelta",f.Executable,save,true,false,true));
        var state=await f.Remote.ReadStateAsync(f.GameId);var set=await f.CloudState.GetSaveSetAsync(f.GameId,f.Paths.CurrentDeviceId);var configured=await f.Games.GetAsync(f.GameId);
        Assert.NotEqual(initial.CommitId,state!.CurrentCommitId);Assert.Equal(initial.PackageId,state.PreviousPackageId);Assert.False(set!.LocalRoutePending);Assert.False(configured!.IsStorageOnly);Assert.True(f.Junction.PrepareCalls>0);Assert.Equal(56,Directory.GetFiles(f.Junction.LastTarget!,"*",SearchOption.AllDirectories).Length);Assert.Equal(expectedHash,TreeFingerprint(f.Junction.LastTarget!));Assert.Equal("normalizado",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"Saved","Config","settings.ini")));Assert.Equal("progreso",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"Saved","SaveGames","slot.sav")));Assert.False(Directory.Exists(Path.Combine(f.Junction.LastTarget!,"MGSDelta")));
        var resumed=new OldSaveActivationService(f.Games,f.CloudState,f.Remote,engine,new DurableCloudJournalStore(f.Paths),codec,new StableSnapshotService(),f.Service,f.Junction,f.Paths);await resumed.ConfigureAsync(new(f.GameId,preview.OperationId,"MGSDelta",f.Executable,save,true,false,true));Assert.Equal(state.CurrentCommitId,(await f.Remote.ReadStateAsync(f.GameId))!.CurrentCommitId);
    }

    [Fact] public async Task Fresh_imported_game_is_published_to_the_catalog_before_activation()
    {
        var fixture=await Fixture.CreateAsync(root);var game=new Game{Id=Guid.NewGuid(),Name="MGSDelta",SortName="MGSDelta",IsStorageOnly=true};
        await fixture.Games.UpsertAsync(game);var cloud=new CloudStateRepository(fixture.Database);
        await cloud.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(game.Id),GameId=game.Id,DeviceId=fixture.Paths.CurrentDeviceId,LocalRoutePending=true,State=CloudEngineState.ProtectedLocally});
        Assert.Null(await fixture.Library.GetRemoteGameAsync(game.Id));
        await fixture.Library.SynchronizeAsync();
        var published=await fixture.Library.GetRemoteGameAsync(game.Id);
        Assert.NotNull(published);Assert.Equal(game.Id,published!.GameId);Assert.Contains(published.SaveSets,set=>set.SaveSetId==CloudIdentity.SaveSetId(game.Id));
    }

    [Fact] public async Task Published_legacy_child_activation_rebases_to_the_exclusive_game_root()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);var game=await f.Games.GetAsync(f.GameId)??throw new InvalidOperationException();game.IsStorageOnly=true;await f.Games.UpsertAsync(game);
        var codec=new SavePackageCodec();var wrapped=Path.Combine(root,"legacy-root");Directory.CreateDirectory(Path.Combine(wrapped,"MGSDelta","Saved","Config"));Directory.CreateDirectory(Path.Combine(wrapped,"MGSDelta","Saved","Logs"));Directory.CreateDirectory(Path.Combine(wrapped,"MGSDelta","Saved","SaveGames"));await File.WriteAllTextAsync(Path.Combine(wrapped,"MGSDelta","Saved","Config","settings.ini"),"x");await File.WriteAllTextAsync(Path.Combine(wrapped,"MGSDelta","Saved","Logs","run.log"),"x");await File.WriteAllTextAsync(Path.Combine(wrapped,"MGSDelta","Saved","SaveGames","slot.sav"),"progress");
        var initial=await codec.CreateAsync(wrapped,Path.Combine(root,"legacy-root.gshpack"),f.GameId,CloudIdentity.SaveSetId(f.GameId),f.Paths.CurrentDeviceId,null,Guid.NewGuid());await f.Remote.PutPackageAsync(initial);await f.Remote.PutCommitAsync(new(){CommitId=initial.CommitId,PackageId=initial.PackageId,PackageHash=initial.PackageHash,ManifestHash=initial.ManifestHash,GameId=f.GameId,SaveSetId=initial.SaveSetId,DeviceId=f.Paths.CurrentDeviceId,OperationId=initial.OperationId,CreatedUtc=initial.CreatedUtc});await f.Remote.WriteStateAsync(new(){GameId=f.GameId,SaveSetId=initial.SaveSetId,CurrentCommitId=initial.CommitId,CurrentPackageId=initial.PackageId,OperationId=initial.OperationId,Sequence=2,UpdatedUtc=DateTimeOffset.UtcNow});var imported=await f.CloudState.GetSaveSetAsync(f.GameId,f.Paths.CurrentDeviceId)??new GameSaveSet{Id=initial.SaveSetId,GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId};imported.LocalRoutePending=true;imported.CurrentCommitId=initial.CommitId;imported.CurrentPackageId=initial.PackageId;await f.CloudState.UpsertSaveSetAsync(imported);
        var operation=Guid.NewGuid();var activationRoot=Path.Combine(f.Paths.CloudGamesDirectory,f.GameId.ToString("N"),"ImportActivation");Directory.CreateDirectory(activationRoot);await File.WriteAllTextAsync(Path.Combine(activationRoot,"activation.json"),System.Text.Json.JsonSerializer.Serialize(new{GameId=f.GameId,OperationId=operation,SessionId=Guid.NewGuid(),SaveSetId=initial.SaveSetId,Stage="Published",BaseCommit=initial.CommitId,OriginalRoot=wrapped,Folder=".",Executable=f.Executable,SavePath=Path.Combine(root,"MGSDelta"),PublishedCommit=initial.CommitId}));
        var database=new SqliteDatabase(f.Paths);await database.InitializeAsync();var engine=new ResilientCloudEngine(f.CloudState,new DurableCloudJournalStore(f.Paths),new StableSnapshotService(),codec,f.Remote,f.Paths,new AuditTrailService(f.Paths,database),games:f.Games);var activation=new OldSaveActivationService(f.Games,f.CloudState,f.Remote,engine,new DurableCloudJournalStore(f.Paths),codec,new StableSnapshotService(),f.Service,f.Junction,f.Paths);
        var destination=Path.Combine(root,"MGSDelta");Directory.CreateDirectory(Path.Combine(destination,"Saved"));await activation.ConfigureAsync(new(f.GameId,operation,".",f.Executable,destination,true,true,true));
        Assert.Equal(destination,f.Junction.LastSource);var current=await f.Remote.ReadStateAsync(f.GameId);Assert.NotEqual(initial.CommitId,current!.CurrentCommitId);Assert.Equal("progress",await File.ReadAllTextAsync(Path.Combine(f.Junction.LastTarget!,"Saved","SaveGames","slot.sav")));Assert.False(Directory.Exists(Path.Combine(f.Junction.LastTarget!,"MGSDelta")));
    }

    [Fact] public async Task Root_migration_materializes_a_verified_legacy_child_before_relinking_the_exclusive_folder()
    {
        var f=await RecoveryFixture.CreateAsync(root,withRemotePackage:true);var game=await f.Games.GetAsync(f.GameId)??throw new InvalidOperationException();game.IsStorageOnly=true;await f.Games.UpsertAsync(game);
        var codec=new SavePackageCodec();var imported=Path.Combine(root,"migration-import");Directory.CreateDirectory(Path.Combine(imported,"MGSDelta","Saved","SaveGames"));await File.WriteAllTextAsync(Path.Combine(imported,"MGSDelta","Saved","SaveGames","slot.sav"),"progress");var initial=await codec.CreateAsync(imported,Path.Combine(root,"migration.gshpack"),f.GameId,CloudIdentity.SaveSetId(f.GameId),f.Paths.CurrentDeviceId,null,Guid.NewGuid());await f.Remote.PutPackageAsync(initial);await f.Remote.PutCommitAsync(new(){CommitId=initial.CommitId,PackageId=initial.PackageId,PackageHash=initial.PackageHash,ManifestHash=initial.ManifestHash,GameId=f.GameId,SaveSetId=initial.SaveSetId,DeviceId=f.Paths.CurrentDeviceId,OperationId=initial.OperationId,CreatedUtc=initial.CreatedUtc});await f.Remote.WriteStateAsync(new(){GameId=f.GameId,SaveSetId=initial.SaveSetId,CurrentCommitId=initial.CommitId,CurrentPackageId=initial.PackageId,OperationId=initial.OperationId,Sequence=2,UpdatedUtc=DateTimeOffset.UtcNow});var importedState=await f.CloudState.GetSaveSetAsync(f.GameId,f.Paths.CurrentDeviceId)??new GameSaveSet{Id=initial.SaveSetId,GameId=f.GameId,DeviceId=f.Paths.CurrentDeviceId};importedState.LocalRoutePending=true;importedState.CurrentCommitId=initial.CommitId;importedState.CurrentPackageId=initial.PackageId;await f.CloudState.UpsertSaveSetAsync(importedState);
        var destination=Path.Combine(root,"MGSDelta");var child=Path.Combine(destination,"Saved");Directory.CreateDirectory(child);var legacyId=Guid.NewGuid();await f.JunctionOperations.UpsertAsync(new JunctionOperation{OperationId=legacyId,GameId=f.GameId,SaveProfileId=Guid.NewGuid(),DeviceId=f.Paths.CurrentDeviceId,State=JunctionOperationState.Active,SourcePath=child,TargetPath=Path.Combine(f.Paths.CloudGamesDirectory,f.GameId.ToString("N"),"Devices",f.Paths.CurrentDeviceId.ToString("N"),"ActiveSave")});f.Junction.LegacySource=child;f.Junction.LegacyTarget=Path.Combine(f.Paths.CloudGamesDirectory,f.GameId.ToString("N"),"Devices",f.Paths.CurrentDeviceId.ToString("N"),"ActiveSave");
        var database=new SqliteDatabase(f.Paths);await database.InitializeAsync();var engine=new ResilientCloudEngine(f.CloudState,new DurableCloudJournalStore(f.Paths),new StableSnapshotService(),codec,f.Remote,f.Paths,new AuditTrailService(f.Paths,database),games:f.Games);var activation=new OldSaveActivationService(f.Games,f.CloudState,f.Remote,engine,new DurableCloudJournalStore(f.Paths),codec,new StableSnapshotService(),f.Service,f.Junction,f.Paths,f.JunctionOperations);
        var preview=await activation.PreviewAsync(f.GameId);await activation.ConfigureAsync(new(f.GameId,preview.OperationId,".",f.Executable,destination,true,false,true));
        Assert.Equal(1,f.Junction.UnlinkCalls);Assert.Equal(destination,f.Junction.LastSource);Assert.StartsWith(Path.Combine(f.Paths.CloudGamesDirectory,f.GameId.ToString("N"),"Devices",f.Paths.CurrentDeviceId.ToString("N"),"ActiveSave-root-"),f.Junction.LastTarget!,StringComparison.OrdinalIgnoreCase);
    }

    private static string TreeFingerprint(string path)=>string.Join("|",Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).Select(file=>Path.GetRelativePath(path,file)+":"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))));

    public void Dispose() { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }

    private static RemoteLibraryCatalog Catalog(Guid gameId, Guid operationId) => new()
    {
        OperationId = operationId,
        Games = [new() { GameId = gameId, Name = "Synthetic Game", KnownExecutables = ["SyntheticGame.exe"], LastKnownExecutablePathHint = @"C:\Old\SyntheticGame.exe", LastKnownSavePathHint = @"C:\Old\Saves", SaveSets = [new() { SaveSetId = CloudIdentity.SaveSetId(gameId), Name = "Partida principal" }] }]
    };

    private static async Task ConfirmActiveRouteAsync(RecoveryFixture f,string source)
    {
        var portable=PortableSavePath.TryNormalize(source)??throw new InvalidOperationException("La ruta sintética debe ser portable.");
        var catalog=await f.Library.GetRemoteGameAsync(f.GameId)??throw new InvalidOperationException();
        catalog.LastKnownSavePathPortable=portable;
        catalog.LastKnownSavePathHint=source;
        catalog.LastKnownSavePathConfirmedUtc=DateTimeOffset.UtcNow;
        await f.Library.ImportAsync(new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[catalog]});
    }

    private sealed record Fixture(AppPaths Paths, SqliteDatabase Database, GameRepository Games, GameInstallationRepository Installations, FileRemoteLibraryCatalogStore Store, RemoteLibraryService Library)
    {
        public static async Task<Fixture> CreateAsync(string root, string? drive = null,bool realJunction=false)
        {
            var dataRoot=Path.Combine(root,Guid.NewGuid().ToString("N"));
            var paths = realJunction?new AppPaths(false,deviceIdOverride:Guid.NewGuid(),explicitDataRoot:dataRoot):new AppPaths(false,dataRoot,deviceIdOverride:Guid.NewGuid()); paths.EnsureDirectories();
            var database = new SqliteDatabase(paths); await database.InitializeAsync();
            var games = new GameRepository(database); var installations = new GameInstallationRepository(database); var store = new FileRemoteLibraryCatalogStore(drive ?? Path.Combine(root, "drive"));
            return new(paths, database, games, installations, store, new RemoteLibraryService(store, games, installations, new CloudStateRepository(database), paths,profiles:new SaveProfileRepository(database)));
        }
    }

    private sealed record RecoveryFixture(Guid GameId,string Executable,ConfigureThisDeviceService Service,FakeJunction Junction,FileImmutableCloudStore Remote,AppPaths Paths,GameRepository Games,GameInstallationRepository Installations,SaveProfileRepository Profiles,FakeExecutableInspector ExecutableInspector,CloudStateRepository CloudState,JunctionOperationRepository JunctionOperations,RemoteLibraryService Library,IJunctionService JunctionService)
    {
        public ConfigureThisDeviceService NewService()=>new(Library,Games,Installations,Profiles,CloudState,Remote,ExecutableInspector,new PathSafetyService(),JunctionService,new StableSnapshotService(),new SavePackageCodec(),new RemoteRecoveryJournal(Paths),Paths,JunctionOperations);
        public static async Task<RecoveryFixture> CreateAsync(string root, bool withRemotePackage = false,bool mismatchedCatalog=false,bool withoutExecutableHint=false,bool realJunction=false)
        {
            var fixture = await Fixture.CreateAsync(root, Path.Combine(root, "recovery-drive-" + Guid.NewGuid().ToString("N")),realJunction);
            var gameId = Guid.NewGuid(); var executable = Path.Combine(root, "SyntheticGame.exe"); await File.WriteAllTextAsync(executable, "fake executable");
            var catalog = Catalog(gameId, Guid.NewGuid()); catalog.Games[0].LastKnownExecutablePathHint = withoutExecutableHint?null:executable;if(mismatchedCatalog){catalog.Games[0].Name="Juego sin coincidencia";catalog.Games[0].KnownExecutables=[];}
            await fixture.Library.ImportAsync(catalog);
            var codec = new SavePackageCodec(); var immutable = new FileImmutableCloudStore(Path.Combine(root, "packages-" + Guid.NewGuid().ToString("N")), codec);
            if (withRemotePackage)
            {
                var source = Directory.CreateDirectory(Path.Combine(root, "remote-source-" + Guid.NewGuid().ToString("N"))).FullName; await File.WriteAllTextAsync(Path.Combine(source, "slot.sav"), "remote-progress");
                var operation = Guid.NewGuid(); var record = await codec.CreateAsync(source, Path.Combine(root, operation + ".gshpack"), gameId, CloudIdentity.SaveSetId(gameId), Guid.NewGuid(), null, operation);
                await immutable.PutPackageAsync(record); await immutable.PutCommitAsync(new() { CommitId = record.CommitId, PackageId = record.PackageId, PackageHash = record.PackageHash, ManifestHash = record.ManifestHash, GameId = gameId, SaveSetId = record.SaveSetId, DeviceId = record.DeviceId, OperationId = operation, CreatedUtc = DateTimeOffset.UtcNow });
                await immutable.WriteStateAsync(new() { GameId = gameId, SaveSetId = record.SaveSetId, CurrentCommitId = record.CommitId, CurrentPackageId = record.PackageId, OperationId = operation, Sequence = 1, UpdatedUtc = DateTimeOffset.UtcNow });
            }
            var junctionOperations=new JunctionOperationRepository(fixture.Database);var junction=new FakeJunction();junction.OnUnlink=async id=>{var operation=await junctionOperations.GetAsync(id);if(operation is not null){operation.State=JunctionOperationState.Completed;await junctionOperations.UpsertAsync(operation);}};var profiles=new SaveProfileRepository(fixture.Database);var executableInspector=new FakeExecutableInspector();var cloudState=new CloudStateRepository(fixture.Database);
            IJunctionService junctionService=realJunction?new WindowsJunctionService(fixture.Paths,junctionOperations,new AuditTrailService(fixture.Paths,fixture.Database)):junction;
            var service = new ConfigureThisDeviceService(fixture.Library, fixture.Games, fixture.Installations, profiles, cloudState, immutable, executableInspector, new PathSafetyService(), junctionService, new StableSnapshotService(), codec, new RemoteRecoveryJournal(fixture.Paths), fixture.Paths,junctionOperations);
            return new(gameId,executable,service,junction,immutable,fixture.Paths,fixture.Games,fixture.Installations,profiles,executableInspector,cloudState,junctionOperations,fixture.Library,junctionService);
        }
    }

    private sealed class FakeExecutableInspector : IExecutableInspectionService
    {
        public Guid? LastGameId{get;private set;}
        public Task<ExecutableInspectionResult> InspectAsync(string path, Guid? gameId = null, CancellationToken ct = default)
        {
            LastGameId=gameId;var full = Path.GetFullPath(path); var exists = File.Exists(full);
            return Task.FromResult(new ExecutableInspectionResult(exists, full, "Synthetic Game", "Synthetic Game", null, null, "1", Path.GetDirectoryName(full), Path.GetFileNameWithoutExtension(full), null, false, !exists, exists ? [] : ["missing"]));
        }
    }

    private sealed class FakeJunction : IJunctionService
    {
        public int PrepareCalls; public int UnlinkCalls; public int CleanupCalls; public bool FailPrepare; public bool InspectAsManaged; public string? ExistingTarget;public string? LastTarget;public string? LastSource;public string? LegacySource;public string? LegacyTarget;public Func<Guid,Task>? OnUnlink;
        public Task<JunctionResult> InspectAsync(string path,string? expectedTarget=null,CancellationToken ct=default)=>Task.FromResult(InspectAsManaged?new JunctionResult(true,JunctionErrorCode.None,"managed",path,expectedTarget,WindowsJunctionService.MountPointReparseTag,true,Guid.NewGuid(),[]):LegacySource is not null&&string.Equals(path,LegacySource,StringComparison.OrdinalIgnoreCase)&&(expectedTarget is null||string.Equals(expectedTarget,LegacyTarget,StringComparison.OrdinalIgnoreCase))?new JunctionResult(true,JunctionErrorCode.None,"legacy",path,LegacyTarget,WindowsJunctionService.MountPointReparseTag,true,Guid.NewGuid(),[]):ExistingTarget is not null&&(expectedTarget is null||string.Equals(ExistingTarget,expectedTarget,StringComparison.OrdinalIgnoreCase))?new JunctionResult(true,JunctionErrorCode.None,"existing",path,ExistingTarget,WindowsJunctionService.MountPointReparseTag,true,Guid.NewGuid(),[]):new JunctionResult(false,JunctionErrorCode.NotExpectedJunction,"normal",path,expectedTarget,null,false,Guid.Empty,[]));
        public Task<JunctionResult> PrepareAsync(JunctionPreparationRequest request, CancellationToken ct = default)
        {
            PrepareCalls++; LastSource=request.SourcePath; LastTarget = request.TargetPath;
            if (FailPrepare) return Task.FromResult(new JunctionResult(false, JunctionErrorCode.Unexpected, "fault", request.SourcePath, request.TargetPath, null, false, Guid.NewGuid(), []));
            Directory.CreateDirectory(request.TargetPath);
            foreach (var file in Directory.EnumerateFiles(request.SourcePath, "*", SearchOption.AllDirectories)) { var target = Path.Combine(request.TargetPath, Path.GetRelativePath(request.SourcePath, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true); }
            InspectAsManaged=true;return Task.FromResult(new JunctionResult(true, JunctionErrorCode.None, "verified", request.SourcePath, request.TargetPath, WindowsJunctionService.MountPointReparseTag, true, Guid.NewGuid(), []));
        }
        public Task<OperationResult> AnalyzeAsync(string path, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<OperationResult> CreateAsync(string source, string target, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<OperationResult> ValidateAsync(string path, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<OperationResult> RepairAsync(string path, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<OperationResult> RemoveAsync(string path, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<OperationResult> RollbackAsync(string path, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<JunctionResult> VerifyAsync(Guid operationId, CancellationToken ct = default) => Task.FromResult(new JunctionResult(InspectAsManaged,JunctionErrorCode.None,"synthetic",LastSource,LastTarget,WindowsJunctionService.MountPointReparseTag,InspectAsManaged,operationId,[]));
        public Task<JunctionResult> CleanupRedundantBackupAsync(Guid operationId, CancellationToken ct = default){CleanupCalls++;return Task.FromResult(new JunctionResult(true,JunctionErrorCode.None,"synthetic cleanup",LastSource,LastTarget,WindowsJunctionService.MountPointReparseTag,true,operationId,[]));}
        public async Task<JunctionResult> UnlinkKeepingProgressAsync(Guid operationId, CancellationToken ct = default) { UnlinkCalls++; LegacySource=null;if(OnUnlink is not null)await OnUnlink(operationId);return new JunctionResult(true,JunctionErrorCode.None,"materialized",null,LegacyTarget,null,false,operationId,[]); }
        public Task<JunctionResult> UnlinkLegacyManagedAsync(Guid gameId,Guid saveProfileId,string sourcePath,string targetPath,CancellationToken ct=default) => throw new NotImplementedException();
        public Task<JunctionResult> ReprotectAfterUnlinkAsync(Guid operationId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<JunctionResult> RestorePreviousStateAsync(Guid operationId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<JunctionResult>> RecoverIncompleteAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<JunctionResult>>([]);
        public Task<JunctionResult> CheckLaunchSafetyAsync(Guid gameId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<JunctionResult>> CreatePostSessionSnapshotsAsync(Guid gameId, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
