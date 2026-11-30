using SynCore.Core;
using SynCore.Infrastructure;
namespace SynCore.App.Services;
// Presentation adapter only: every operation is forwarded to the existing library workflow.
internal interface IConsoleAddGameLibrary
{
    IReadOnlyList<LibraryGameItem> LibraryGames {get;}
    Task<GameCandidate> InspectManualAsync(string path);
    (Game Game,GameInstallation Installation) CreateDraft(GameCandidate candidate);
    Task<Game?> FindGameByExternalIdentityAsync(string provider,string id);
    Task<Game?> GetMatchedGameAsync(Guid id);
    Task<Game?> FindRestorableGameAsync(Game game);
    Task<bool> IsInstalledOnThisDeviceAsync(Guid id);
    Task RestoreGameAsync(Game game,GameInstallation installation);
    Task LinkRecoveredGameAsync(Game game,GameInstallation installation);
    Task SaveGameAsync(Game game,GameInstallation installation);
    Task RefreshAsync();
    Task<SaveProfileAssociationResult> AssociateSaveAsync(Guid id,string path,bool confirm);
    Task<JunctionResult> PrepareJunctionAsync(SaveProfile profile);
    Task<RememberedGameSetup?> FindRememberedSetupAsync(Game game)=>Task.FromResult<RememberedGameSetup?>(null);
}
internal sealed class ConsoleAddGameLibrary(MainViewModel source):IConsoleAddGameLibrary
{
    public IReadOnlyList<LibraryGameItem> LibraryGames=>source.LibraryGames.ToArray();
    public Task<GameCandidate> InspectManualAsync(string path)=>source.InspectManualAsync(path);
    public Task<RememberedGameSetup?> FindRememberedSetupAsync(Game game)=>source.FindRememberedSetupAsync(game.Name,game.MetadataProviderId,game.MetadataExternalId);
    public (Game Game,GameInstallation Installation) CreateDraft(GameCandidate candidate)=>source.CreateDraft(candidate);
    public Task<Game?> FindGameByExternalIdentityAsync(string provider,string id)=>source.FindGameByExternalIdentityAsync(provider,id);
    public Task<Game?> GetMatchedGameAsync(Guid id)=>source.GetMatchedGameAsync(id);
    public Task<Game?> FindRestorableGameAsync(Game game)=>source.FindRestorableGameAsync(game);
    public Task<bool> IsInstalledOnThisDeviceAsync(Guid id)=>source.IsInstalledOnThisDeviceAsync(id);
    public Task RestoreGameAsync(Game game,GameInstallation installation)=>source.RestoreGameAsync(game,installation);
    public Task LinkRecoveredGameAsync(Game game,GameInstallation installation)=>source.LinkRecoveredGameAsync(game,installation);
    public Task SaveGameAsync(Game game,GameInstallation installation)=>source.SaveGameAsync(game,installation);
    public Task RefreshAsync()=>source.RefreshAsync();
    public Task<SaveProfileAssociationResult> AssociateSaveAsync(Guid id,string path,bool confirm)=>source.AssociateSaveAsync(id,path,confirm);
    public Task<JunctionResult> PrepareJunctionAsync(SaveProfile profile)=>source.PrepareJunctionAsync(profile);
}
