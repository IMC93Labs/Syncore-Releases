using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App.Services;

internal sealed class AddGameDraftMultimediaSession(
    Game game,
    IGameMultimediaRefreshService refresh,
    IUnifiedVisualAssetSelector selector,
    ILibraryAssetService assets,
    AppPaths paths)
{
    private IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings=new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>();
    internal bool HasLoaded { get; private set; }
    internal IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> Rankings=>HasLoaded?rankings:selector.GetRankings(game.Id);

    internal async Task<GameMultimediaRefreshResult> RefreshAsync(GameMetadata? metadata,string? executableIcon,CancellationToken ct=default)
    {
        var result=await refresh.RefreshAsync(game,metadata,executableIcon,ct);rankings=result.Rankings;HasLoaded=true;return result;
    }

    internal Task ApplyAsync(IEnumerable<VisualAssetPickerChange> changes,CancellationToken ct=default)
        =>GameMultimediaSelectionService.ApplyAsync(game,changes,selector,assets,ct);

    internal void Cleanup()=>GameMultimediaSelectionService.CleanupDraft(game.Id,paths,selector);
}
