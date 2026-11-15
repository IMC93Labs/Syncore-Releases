using Microsoft.Data.Sqlite;
using System.Xml.Linq;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class OldSaveActivationPhase2Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-import-phase2-",Guid.NewGuid().ToString("N"));

    [Fact] public async Task Verified_backup_exposes_only_safe_subfolders_and_preserves_its_wrapped_structure()
    {
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var repository=new CloudStateRepository(db);
        var game=new Game{Name="Juego importado",IsStorageOnly=true};await games.UpsertAsync(game);
        var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(root,"remote"),codec);
        var backup=Path.Combine(root,"backup");Directory.CreateDirectory(Path.Combine(backup,"Copias","AppData","Roaming","Goldberg"));
        await File.WriteAllTextAsync(Path.Combine(backup,"Copias","AppData","Roaming","Goldberg","slot.sav"),"progreso");
        var operation=Guid.NewGuid();var package=await codec.CreateAsync(backup,Path.Combine(root,"initial.gshpack"),game.Id,CloudIdentity.SaveSetId(game.Id),paths.CurrentDeviceId,null,operation);
        await remote.PutPackageAsync(package);await remote.PutCommitAsync(new(){CommitId=package.CommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=game.Id,SaveSetId=package.SaveSetId,DeviceId=package.DeviceId,OperationId=operation,CreatedUtc=package.CreatedUtc});
        await remote.WriteStateAsync(new(){GameId=game.Id,SaveSetId=package.SaveSetId,CurrentCommitId=package.CommitId,CurrentPackageId=package.PackageId,OperationId=operation,Sequence=1,UpdatedUtc=DateTimeOffset.UtcNow});
        await repository.UpsertSaveSetAsync(new(){Id=package.SaveSetId,GameId=game.Id,DeviceId=paths.CurrentDeviceId,LocalRoutePending=true,CurrentCommitId=package.CommitId,CurrentPackageId=package.PackageId});
        var service=new OldSaveActivationService(games,repository,remote,null!,new DurableCloudJournalStore(paths),codec,new StableSnapshotService(),null!,null!,paths);

        var preview=await service.PreviewAsync(game.Id);
        Assert.Contains("Copias/AppData/Roaming/Goldberg",preview.Folders);
        Assert.Equal("Raíz de la copia importada",OldSaveActivationService.DisplayFolder("."));Assert.Equal("Goldberg",OldSaveActivationService.DisplayFolder("Copias/AppData/Roaming/Goldberg"));
        var selected=OldSaveActivationService.SelectFolder(preview.OriginalRoot,"Copias/AppData/Roaming/Goldberg");
        Assert.Equal("progreso",await File.ReadAllTextAsync(Path.Combine(selected,"slot.sav")));
        Assert.Throws<InvalidDataException>(()=>OldSaveActivationService.SelectFolder(preview.OriginalRoot,"../../Windows"));
        var description=await service.DescribeAsync(preview,"Copias/AppData/Roaming/Goldberg",Path.Combine(root,"real-save"));
        Assert.Contains("1 archivo(s) en la raíz",description);Assert.Contains("1 archivos verificados",description);Assert.True(Directory.Exists(Path.Combine(backup,"Copias","AppData","Roaming","Goldberg")));
    }

    [Fact] public void Activation_uses_the_existing_safe_configuration_and_current_guard()
    {
        var root=Path.Combine(SourceRoot,"SynCore.Infrastructure");
        var activation=File.ReadAllText(Path.Combine(root,"OldSaveActivationService.cs"));
        var configure=File.ReadAllText(Path.Combine(root,"ConfigureThisDeviceService.cs"));
        Assert.Contains("engine.CompleteSessionAsync",activation);
        Assert.Contains("remote.ReadStateAsync",activation);
        Assert.Contains("junctions.InspectAsync",activation);
        Assert.Contains("ExpectedRemoteCommitId",configure);
        Assert.Contains("Current cambió desde la confirmación",configure);
    }

    [Fact] public void Activation_uses_the_highest_confirmed_exclusive_game_folder()
    {
        var imported=Path.Combine(root,"imported");var destination=Path.Combine(root,"MGSDelta");Directory.CreateDirectory(Path.Combine(imported,"Saved","Config"));Directory.CreateDirectory(Path.Combine(imported,"Saved","Logs"));Directory.CreateDirectory(Path.Combine(imported,"Saved","SaveGames"));Directory.CreateDirectory(Path.Combine(destination,"Saved"));
        Assert.Equal(".",OldSaveActivationService.ResolveJunctionRelativePath(imported,destination));
        var wrapped=Path.Combine(root,"wrapped");Directory.CreateDirectory(Path.Combine(wrapped,"MGSDelta","Saved"));Assert.Equal("MGSDelta",OldSaveActivationService.ResolveJunctionRelativePath(wrapped,destination));
        Assert.Equal("MGSDelta",OldSaveActivationService.ResolveJunctionRelativePath(wrapped,Path.Combine(root,"RenamedDestination")));
        Assert.Equal(".",OldSaveActivationService.ResolveJunctionRelativePath(imported,Path.Combine(root,"missing-destination")));
        var legitimate=Path.Combine(root,"legitimate");Directory.CreateDirectory(Path.Combine(legitimate,"Saved","SaveGames"));Assert.Equal(".",OldSaveActivationService.ResolveJunctionRelativePath(legitimate,Path.Combine(root,"OtherName")));
    }

    [Fact] public async Task Completed_import_with_obsolete_wrapper_is_offered_for_safe_resume()
    {
        var game=Guid.NewGuid();var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var original=Path.Combine(root,"original");var destination=Path.Combine(root,"RenamedGame");Directory.CreateDirectory(Path.Combine(original,"MGSDelta","Saved","Config"));Directory.CreateDirectory(destination);
        var activation=Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ImportActivation");Directory.CreateDirectory(activation);var file=Path.Combine(activation,"activation.json");
        await File.WriteAllTextAsync(file,System.Text.Json.JsonSerializer.Serialize(new{GameId=game,OperationId=Guid.NewGuid(),SaveSetId=CloudIdentity.SaveSetId(game),Stage="Completed",OriginalRoot=original,Folder=".",SavePath=destination,JunctionRelativePath=".",JunctionDestinationRelativePath="."}));
        var service=new OldSaveActivationService(null!,null!,null!,null!,null!,null!,null!,null!,null!,paths);
        Assert.True(service.RequiresRootCorrection(game));
        await File.WriteAllTextAsync(file,System.Text.Json.JsonSerializer.Serialize(new{GameId=game,OperationId=Guid.NewGuid(),SaveSetId=CloudIdentity.SaveSetId(game),Stage="Completed",OriginalRoot=original,Folder=".",SavePath=destination,JunctionRelativePath="MGSDelta",JunctionDestinationRelativePath="."}));
        Assert.False(service.RequiresRootCorrection(game));
    }

    [Fact] public async Task Shared_goldberg_backup_selects_only_the_game_folder_and_preserves_sibling_settings()
    {
        var imported=Path.Combine(root,"Goldberg SteamEmu Saves");var game=Path.Combine(imported,"2163330");var settings=Path.Combine(imported,"settings");var destination=Path.Combine(root,"Roaming","Goldberg SteamEmu Saves","2163330");
        Directory.CreateDirectory(Path.Combine(game,"remote"));Directory.CreateDirectory(settings);Directory.CreateDirectory(destination);
        for(var index=0;index<32;index++)await File.WriteAllTextAsync(Path.Combine(game,"remote",$"save-{index}.bin"),$"save-{index}");
        for(var index=0;index<4;index++)await File.WriteAllTextAsync(Path.Combine(settings,$"setting-{index}.txt"),$"setting-{index}");
        var selected=OldSaveActivationService.SelectFolder(imported,"2163330");var plan=OldSaveActivationService.ResolveJunctionPath(selected,destination);
        Assert.Equal(".",plan.SourceRelativePath);Assert.Equal(".",plan.DestinationRelativePath);
        Assert.Equal(32,Directory.GetFiles(selected,"*",SearchOption.AllDirectories).Length);Assert.Equal(4,Directory.GetFiles(settings,"*",SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.GetFiles(selected,"setting-*",SearchOption.AllDirectories));
    }

    [Fact] public async Task Path_validation_failure_keeps_the_same_activation_journal_retriable()
    {
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var repository=new CloudStateRepository(db);
        var game=new Game{Name="Yet Another Zombie Survivors",IsStorageOnly=true};await games.UpsertAsync(game);var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(root,"remote"),codec);
        var backup=Path.Combine(root,"backup","Goldberg SteamEmu Saves");Directory.CreateDirectory(Path.Combine(backup,"2163330","remote"));Directory.CreateDirectory(Path.Combine(backup,"settings"));await File.WriteAllTextAsync(Path.Combine(backup,"2163330","remote","save.es3"),"progress");await File.WriteAllTextAsync(Path.Combine(backup,"settings","language.txt"),"es");
        var operation=Guid.NewGuid();var package=await codec.CreateAsync(backup,Path.Combine(root,"initial.gshpack"),game.Id,CloudIdentity.SaveSetId(game.Id),paths.CurrentDeviceId,null,operation);await remote.PutPackageAsync(package);await remote.PutCommitAsync(new(){CommitId=package.CommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=game.Id,SaveSetId=package.SaveSetId,DeviceId=package.DeviceId,OperationId=operation,CreatedUtc=package.CreatedUtc});await remote.WriteStateAsync(new(){GameId=game.Id,SaveSetId=package.SaveSetId,CurrentCommitId=package.CommitId,CurrentPackageId=package.PackageId,OperationId=operation,Sequence=1,UpdatedUtc=DateTimeOffset.UtcNow});await repository.UpsertSaveSetAsync(new(){Id=package.SaveSetId,GameId=game.Id,DeviceId=paths.CurrentDeviceId,LocalRoutePending=true,CurrentCommitId=package.CommitId,CurrentPackageId=package.PackageId});
        var service=new OldSaveActivationService(games,repository,remote,null!,new DurableCloudJournalStore(paths),codec,new StableSnapshotService(),null!,null!,paths);var first=await service.PreviewAsync(game.Id);
        await Assert.ThrowsAsync<InvalidDataException>(()=>service.ConfigureAsync(new(game.Id,first.OperationId,"2163330","game.exe",paths.Root,true,true,true)));
        var resumed=await service.PreviewAsync(game.Id);Assert.Equal(first.OperationId,resumed.OperationId);Assert.Contains("2163330",resumed.Folders);Assert.False(resumed.Started);
        var journal=await File.ReadAllTextAsync(Path.Combine(paths.CloudGamesDirectory,game.Id.ToString("N"),"ImportActivation","activation.json"));Assert.Contains("ValidatingPaths",journal);Assert.Contains("InvalidDataException",journal);
    }

    [Fact] public void Activation_launcher_selection_precedes_the_modern_wizard_and_keeps_the_imported_identity()
    {
        var app=Path.Combine(SourceRoot,"SynCore.App");
        var flow=File.ReadAllText(Path.Combine(app,"OldSaveImportUi.cs"));var wizard=File.ReadAllText(Path.Combine(app,"AddGameWizardWindow.xaml.cs"));var view=File.ReadAllText(Path.Combine(app,"AddGameWizardWindow.xaml"));
        Assert.Contains("Seleccionar EXE/LNK",flow);Assert.Contains("No está instalado todavía",flow);Assert.Contains("LauncherFileDialogFactory.CreateAddGameDialog",flow);
        Assert.Contains("installation.IsInstalled=false",flow);
        Assert.Contains("ViewModel.InspectManualAsync(launcherPath)",flow);Assert.Contains("ViewModel.CreateDraft(candidate)",flow);Assert.Contains("new AddGameWizardWindow(game,installation,candidate,metadataProviders",flow);
        Assert.Contains("new ImportedSaveActivationContext",flow);Assert.DoesNotContain("new OldSaveActivationWindow",flow);
        Assert.Contains("ImportedSaveActivationPanel",view);Assert.Contains("ESTO ES LO QUE VAS A PROTEGER",view);Assert.Contains("RUTA DONDE EL JUEGO BUSCA SUS PARTIDAS",wizard);Assert.Contains("Cambiar carpeta de la copia",view);Assert.Contains("ImportedBackupFolderText",view);Assert.DoesNotContain("ImportedBackupFolderBox",view);Assert.DoesNotContain("ImportedPreserveLocalBox",view);Assert.DoesNotContain("ImportedConfirmBox",view);Assert.Contains("CompleteImportedActivationAsync",wizard);Assert.Contains("await importedActivation.Service.PreviewAsync",wizard);Assert.DoesNotContain("Task.Run(()=>importedActivation.Service.PreviewAsync",wizard);Assert.DoesNotContain("OldSaveActivationService.ProposeFolder(preview,destination)",wizard);Assert.Contains("Dispatcher.InvokeAsync",wizard);Assert.Contains("ImportedPreviewFailed=",wizard);Assert.Contains("ChooseImportedBackupFolder_Click",wizard);Assert.Contains("CancelImportedPreviewWork",wizard);Assert.DoesNotContain("ImportedBackupFolder_Changed",wizard);Assert.Contains("SavePathBox.Text,true,true,true",wizard);
        Assert.Contains("SavePathBox_TextChanged",wizard);Assert.Contains("HasValidImportedSavePath",wizard);Assert.Contains("Selecciona una carpeta válida para las partidas.",wizard);Assert.Contains("if(page==2&&importedActivation is not null&&!HasValidImportedSavePath())",wizard);Assert.Contains("if(importedActivation is not null){Close();return;}DialogResult=true",wizard);
        Assert.Contains("installation.GameId=game.Id",flow);Assert.Contains("QueueImportedActivationAsync",flow);Assert.Contains("StageImportedActivationAsync",flow);Assert.Contains("EnsureImportedActivationCatalogAsync",flow);Assert.Contains("await Task.Run(()=>oldSaveActivation!.ConfigureAsync(request))",flow);Assert.True(flow.IndexOf("EnsureImportedActivationCatalogAsync",StringComparison.Ordinal)<flow.IndexOf("oldSaveActivation!.ConfigureAsync",StringComparison.Ordinal));Assert.Contains("game.IsStorageOnly=false",flow);
        Assert.DoesNotContain("await ViewModel.SaveGameAsync(game,installation);await ViewModel.RefreshAsync();",flow[..flow.IndexOf("private Task QueueImportedActivationAsync",StringComparison.Ordinal)]);Assert.DoesNotContain("Game.IsStorageOnly=false",wizard);
        Assert.DoesNotContain("AssociateSaveAsync",flow);Assert.DoesNotContain("PrepareJunctionAsync",flow);
    }

    [Fact] public void Imported_step_four_uses_matching_cards_and_requires_a_verified_nonempty_selection()
    {
        var app=Path.Combine(SourceRoot,"SynCore.App");var view=File.ReadAllText(Path.Combine(app,"AddGameWizardWindow.xaml"));var code=File.ReadAllText(Path.Combine(app,"AddGameWizardWindow.xaml.cs"));var xml=XDocument.Parse(view);XNamespace ns="http://schemas.microsoft.com/winfx/2006/xaml/presentation";XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var top=Assert.Single(xml.Descendants(ns+"StackPanel"),element=>(string?)element.Attribute(x+"Name")=="ImportedSaveActivationPanel");var upper=Assert.Single(top.Elements(ns+"Border"));var lower=Assert.Single(xml.Descendants(ns+"Border"),element=>(string?)element.Attribute(x+"Name")=="SaveDestinationCard");Assert.Equal((string?)upper.Attribute("Style"),(string?)lower.Attribute("Style"));
        Assert.Contains("SE UTILIZARÁ EN",view);Assert.Contains("ImportedBackupProtectedCount",view);Assert.Contains("ImportedBackupExcludedCount",view);Assert.Contains("SearchOption.AllDirectories).Count()",code);Assert.Contains("importedProtectedFileCount==0",code);Assert.Contains("OldSaveActivationService.SelectFolder(importedPreview.OriginalRoot,importedFolder)",code);Assert.Contains("NextButton.IsEnabled=valid",code);
    }

    [Fact] public void Imported_step_four_requires_explicit_folder_choice_and_shows_its_real_relative_path()
    {
        var app=Path.Combine(SourceRoot,"SynCore.App");var view=File.ReadAllText(Path.Combine(app,"AddGameWizardWindow.xaml"));var code=File.ReadAllText(Path.Combine(app,"AddGameWizardWindow.xaml.cs"));
        Assert.DoesNotContain("Ruta de partidas detectada",view);Assert.DoesNotContain("SaveSuggestionBox",view);
        Assert.Contains("importedFolder=preview.SelectedFolder",code);Assert.Contains("if(preview.SelectedFolder is not null)await RefreshImportedPreviewAsync()",code);
        Assert.Contains("InitialDirectory=importedPreview.OriginalRoot",code);Assert.Contains("RootFolder=Environment.SpecialFolder.MyComputer",code);
        Assert.Contains("folder==\".\"?rootName",code);Assert.Contains("rootName}\\\\{folder.Replace",code);Assert.Contains("LegacyImport.intent.json",code);
        Assert.Contains("var verifiedLine=Environment.NewLine",code);Assert.Contains("result.description[..^verifiedLine.Length]",code);
        foreach(var token in new[]{"%USERPROFILE%\\AppData","%APPDATA%","%LOCALAPPDATA%","%LOCALLOW%","%DOCUMENTS%"})Assert.Contains(token,view);
    }

    [Fact] public void Imported_description_marshals_thread_pool_continuations_before_accessing_wpf_controls()
    {
        var app=Path.Combine(SourceRoot,"SynCore.App");var wizard=File.ReadAllText(Path.Combine(app,"AddGameWizardWindow.xaml.cs"));
        var start=wizard.IndexOf("private async Task RefreshImportedPreviewAsync()",StringComparison.Ordinal);Assert.True(start>=0);var end=wizard.IndexOf("private async Task<bool> CompleteImportedActivationAsync()",start,StringComparison.Ordinal);Assert.True(end>start);var method=wizard[start..end];
        var marshal=method.IndexOf("if(!Dispatcher.CheckAccess())",StringComparison.Ordinal);var controlRead=method.IndexOf("SavePathBox.Text",StringComparison.Ordinal);
        Assert.True(marshal>=0&&marshal<controlRead);Assert.Contains("Dispatcher.InvokeAsync(()=>RefreshImportedPreviewAsync()).Task.Unwrap()",method);Assert.Contains("Task.Run(async ()=>",method);Assert.Contains("importedActivation.Service.DescribeAsync(preview,folder,destination,token)",method);Assert.Contains("if(token.IsCancellationRequested||request!=importedDescriptionGeneration)return",method);
        Assert.Contains("CancelImportedPreviewWork();",wizard);
    }

    private static string SourceRoot
    {
        get
        {
            for(var current=new DirectoryInfo(AppContext.BaseDirectory);current is not null;current=current.Parent)
            {
                var source=Path.Combine(current.FullName,"Codigo","src");if(Directory.Exists(source))return source;
            }
            throw new DirectoryNotFoundException("No se encontró Codigo/src para las comprobaciones de flujo WPF.");
        }
    }

    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
}
