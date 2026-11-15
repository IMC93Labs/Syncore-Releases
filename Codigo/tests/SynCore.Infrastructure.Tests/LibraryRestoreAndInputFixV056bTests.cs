using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LibraryRestoreAndInputFixV056bTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056b-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ActiveGameRemainsDuplicateWhileRemovedAndLegacyArchivedAreRestorable()
    {
        var context=await CreateAsync("states");var activeExe=CopyExecutable("states","active.exe");var active=new Game{Name="Activo",ExecutablePath=activeExe};await context.Library.SaveAsync(active,new GameInstallation{ExecutablePath=activeExe,IsInstalled=true});var activeCandidate=await context.Discovery.InspectManualAsync(activeExe);Assert.Equal(active.Id,activeCandidate.DuplicateGameId);Assert.True(activeCandidate.IsExecutableDuplicate);Assert.False((await context.Games.GetAsync(active.Id))!.IsRemovedFromLibrary);
        await context.Library.RemoveFromLibraryAsync(active.Id);var removedCandidate=await context.Discovery.InspectManualAsync(activeExe);Assert.Equal(active.Id,removedCandidate.DuplicateGameId);Assert.True((await context.Games.GetAsync(active.Id))!.IsRemovedFromLibrary);
        var archivedExe=CopyExecutable("states","legacy-archived.exe");var archived=new Game{Name="Legacy",ExecutablePath=archivedExe,IsArchived=true,ArchivedUtc=DateTimeOffset.UtcNow.AddDays(-1)};await context.Games.UpsertAsync(archived);await context.Installations.UpsertAsync(new GameInstallation{GameId=archived.Id,DeviceId=context.Paths.CurrentDeviceId,ExecutablePath=archivedExe,IsInstalled=true});var archivedCandidate=await context.Discovery.InspectManualAsync(archivedExe);Assert.Equal(archived.Id,archivedCandidate.DuplicateGameId);Assert.True((await context.Games.GetAsync(archived.Id))!.IsRemovedFromLibrary);
        var main=AppFile("MainWindow.xaml.cs");Assert.Contains("Juego ya añadido",main);Assert.Contains("Juego encontrado",main);Assert.Contains("Este juego ya estuvo en tu biblioteca y conserva datos anteriores. Puedes restaurarlo sin crear una ficha duplicada.",main);Assert.Contains("Restaurar juego",main);
    }

    [Fact]
    public async Task OfflineTombstoneRestoreReusesGameIdHistoryAndOnlyUpdatesCurrentDevicePath()
    {
        var context=await CreateAsync("restore");var oldPath=Path.Combine(root,"otro-pc","old.exe");var game=new Game{Name="Restaurable",ExecutablePath=oldPath,TrackedPlayTime=TimeSpan.FromHours(9),Description="Datos anteriores",MetadataProviderId="steam-public",MetadataExternalId="42"};await context.Games.UpsertAsync(game);await context.Library.RemoveFromLibraryAsync(game.Id);Assert.True((await context.Games.GetAsync(game.Id))!.LibraryStateSyncPending);
        var currentExe=CopyExecutable("restore","current.exe");var incoming=new Game{Id=game.Id,Name="Restaurable",ExecutablePath=currentExe,MetadataProviderId="steam-public",MetadataExternalId="42"};var restored=await context.Library.SaveAsync(incoming,new GameInstallation{GameId=game.Id,ExecutablePath=currentExe,IsInstalled=true});
        Assert.Equal(game.Id,restored.Id);Assert.False(restored.IsRemovedFromLibrary);Assert.Equal(TimeSpan.FromHours(9),restored.TrackedPlayTime);Assert.Equal("Datos anteriores",restored.Description);Assert.Equal(oldPath,restored.ExecutablePath);Assert.Equal(currentExe,(await context.Installations.GetAsync(game.Id,context.Paths.CurrentDeviceId))!.ExecutablePath);Assert.Single(await context.Games.GetAllAsync());
    }

    [Fact]
    public void ResidualInputIsBlockedBrieflyAndNormalLoadedMediaClickThenWorks()
    {
        long now=1000;var guard=new TransientActivationGuard(()=>now);guard.Arm(TimeSpan.FromMilliseconds(450));Assert.True(guard.IsBlocked);Assert.False(guard.CanActivate(true));now=1450;Assert.False(guard.IsBlocked);Assert.True(guard.CanActivate(true));Assert.False(guard.CanActivate(false));
        var wizard=AppFile("AddGameWizardWindow.xaml.cs");Assert.Contains("PreviewMouseDown+=IgnoreResidualMouseInput",wizard);Assert.Contains("PreviewMouseUp+=IgnoreResidualMouseInput",wizard);Assert.Contains("SearchBox.Focus()",wizard);Assert.Contains("CanActivate(source is not null||draftMultimedia is not null)",wizard);
    }

    [Fact]
    public async Task DisconnectedDriveDisablesRemoteChoiceAndLateConnectionLossTouchesNothing()
    {
        var dialog=AppFile("ThemedDialogWindow.xaml.cs");var xaml=AppFile("ThemedDialogWindow.xaml");var vm=AppFile("MainViewModel.cs");Assert.Contains("optionEnabled=true",dialog);Assert.Contains("OptionCheckBox.IsEnabled=optionEnabled",dialog);Assert.Contains("IsChecked=\"False\"",xaml);Assert.Contains("optionEnabled:CanDeleteRemoteGameData",vm);Assert.Contains("Conecta Google Drive para eliminar también los datos remotos.",vm);Assert.True(vm.IndexOf("TestConnectionAsync",vm.IndexOf("¿Eliminar también los datos",StringComparison.Ordinal),StringComparison.Ordinal)<vm.IndexOf("remoteGameDeletion.DeleteAsync",StringComparison.Ordinal));
        var api=new UntouchedDriveApi();var service=new GoogleDriveRemoteGameDeletionService(api,new EmptyCredentialStore(),new AccountFake(new(GoogleDriveConnectionState.Offline,"Sin conexión.",CanOpenRoot:false)));var result=await service.DeleteAsync(Guid.NewGuid());Assert.False(result.Success);Assert.Equal(0,api.Calls);
    }

    private async Task<Context> CreateAsync(string name)
    {
        var paths=new AppPaths(false,Path.Combine(root,name,"local"));var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var audit=new AuditTrailService(paths,database);var library=new LibraryService(games,installations,new CategoryRepository(database),new SaveProfileRepository(database),new PathSafetyService(),audit,database,paths);var discovery=new GameDiscoveryService(new ExecutableInspectionService(paths),new WindowsShortcutInspectionService(),games,installations,audit,paths);return new(paths,games,installations,library,discovery);
    }
    private string CopyExecutable(string folder,string name){var path=Path.Combine(root,folder,name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.Copy(Environment.ProcessPath!,path,true);return path;}
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    private sealed record Context(AppPaths Paths,GameRepository Games,GameInstallationRepository Installations,LibraryService Library,GameDiscoveryService Discovery);

    private sealed class AccountFake(GoogleDriveAccountStatus status):IGoogleDriveAccountService
    {
        public Task<GoogleDriveAccountStatus> TestConnectionAsync(CancellationToken ct=default)=>Task.FromResult(status);public Task<GoogleDriveAccountStatus> GetStatusAsync(CancellationToken ct=default)=>Task.FromResult(status);public Task<GoogleOAuthImportResult> ImportDesktopConfigurationAsync(string path,CancellationToken ct=default)=>throw new NotImplementedException();public Task<GoogleDriveAccountStatus> ConnectAsync(CancellationToken ct=default)=>throw new NotImplementedException();public Task DisconnectAsync(CancellationToken ct=default)=>throw new NotImplementedException();public Task<GoogleDriveAccountStatus> RevokeAsync(CancellationToken ct=default)=>throw new NotImplementedException();public Task ForgetConfigurationAsync(CancellationToken ct=default)=>throw new NotImplementedException();public Task<string> GetProfileRemoteLocatorAsync(Guid id,CancellationToken ct=default)=>throw new NotImplementedException();public Task<string> GetProfileRemoteLocatorAsync(Guid profileId,Guid gameId,string gameName,string profileName,CancellationToken ct=default)=>throw new NotImplementedException();public Uri? GetVerifiedRootBrowserUri()=>null;
    }
    private sealed class EmptyCredentialStore:IGoogleCredentialStore
    {
        public Task<GoogleCredentialRecord?> LoadCredentialAsync(CancellationToken ct=default)=>Task.FromResult<GoogleCredentialRecord?>(null);public Task SaveCredentialAsync(GoogleCredentialRecord value,CancellationToken ct=default)=>Task.CompletedTask;public Task DeleteCredentialAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task<GoogleOAuthClientConfiguration?> LoadClientConfigurationAsync(CancellationToken ct=default)=>Task.FromResult<GoogleOAuthClientConfiguration?>(null);public Task SaveClientConfigurationAsync(GoogleOAuthClientConfiguration value,CancellationToken ct=default)=>Task.CompletedTask;public Task DeleteClientConfigurationAsync(CancellationToken ct=default)=>Task.CompletedTask;
    }
    private sealed class UntouchedDriveApi:IGoogleDriveApi
    {
        public int Calls;private T Touch<T>(){Calls++;throw new InvalidOperationException("Drive no debía tocarse.");}private Task<T> TaskTouch<T>()=>Task.FromResult(Touch<T>());public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>TaskTouch<GoogleDriveIdentity>();public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>TaskTouch<GoogleDriveItem?>();public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>TaskTouch<IReadOnlyList<GoogleDriveItem>>();public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>TaskTouch<GoogleDriveItem>();public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>TaskTouch<GoogleDriveItem>();public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>TaskTouch<byte[]>();public Task DeleteAsync(string id,CancellationToken ct=default)=>TaskTouch<object>();public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> content,string mime,string? etag,CancellationToken ct=default)=>TaskTouch<GoogleDriveItem>();public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>TaskTouch<GoogleDriveItem>();public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>TaskTouch<GoogleDriveItem>();
    }
}
