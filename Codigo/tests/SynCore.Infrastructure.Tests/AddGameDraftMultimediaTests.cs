using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AddGameDraftMultimediaTests
{
    [Fact]
    public async Task DraftWithCandidatesExposesAlternatives()
    {
        using var context=new Context(Rankings("cover-a","cover-b"));
        await context.Session.RefreshAsync(new GameMetadata(),null);
        Assert.Equal(2,context.Session.Rankings[VisualAssetLogicalType.Cover].Count);
    }

    [Fact]
    public async Task SelectionBeforeCreationRemainsOnDraftForPersistence()
    {
        using var context=new Context(Rankings("cover-a"));var selected=Path.Combine(context.Root,"chosen.png");
        await context.Session.ApplyAsync([new(VisualAssetLogicalType.Cover,LocalSourcePath:selected)]);
        Assert.Equal(selected,context.Game.CoverPath);Assert.Contains(nameof(Game.CoverPath),context.Game.UserEditedMetadataFields);
    }

    [Fact]
    public void CancelRemovesOnlyDraftResidue()
    {
        using var context=new Context(Rankings("cover-a"));var directory=Path.Combine(context.Paths.LibraryAssetsDirectory,context.Game.Id.ToString("N"));Directory.CreateDirectory(directory);File.WriteAllText(Path.Combine(directory,"draft.tmp"),"draft");
        context.Session.Cleanup();
        Assert.True(context.Selector.CleanupCalled);Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void ExistingGameRankingsRemainAvailable()
    {
        using var context=new Context(Rankings("existing"));
        Assert.Single(context.Session.Rankings[VisualAssetLogicalType.Cover]);Assert.Equal("existing",context.Session.Rankings[VisualAssetLogicalType.Cover][0].Candidate.ProviderAssetId);
    }

    [Fact]
    public async Task NoRealCandidatesProducesValidEmptyState()
    {
        using var context=new Context(new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>());
        await context.Session.RefreshAsync(null,null);
        Assert.Empty(context.Session.Rankings);
    }

    private static IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> Rankings(params string[] ids)
        =>new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>{{VisualAssetLogicalType.Cover,ids.Select(id=>new RankedVisualCandidate(new(VisualAssetLogicalType.Cover,"fake",id,"cover",null,null,600,900,"image/png",false,0,[]),1,"test")).ToArray()}};

    private sealed class Context:IDisposable
    {
        internal Context(IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings)
        {
            Root=Path.Combine(Path.GetTempPath(),"gsh-add-draft-"+Guid.NewGuid().ToString("N"));Paths=new(false,Root);Paths.EnsureDirectories();Game=new(){Name="Draft"};Selector=new(rankings);Session=new(Game,new Refresh(rankings),Selector,new Assets(),Paths);
        }
        internal string Root{get;}internal AppPaths Paths{get;}internal Game Game{get;}internal Selector Selector{get;}internal AddGameDraftMultimediaSession Session{get;}
        public void Dispose(){try{Directory.Delete(Root,true);}catch{}}
    }

    private sealed class Refresh(IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings):IGameMultimediaRefreshService
    {
        public Task<GameMultimediaRefreshResult> RefreshAsync(Game game,GameMetadata? steamMetadata=null,string? executableIcon=null,CancellationToken ct=default)=>Task.FromResult(new GameMultimediaRefreshResult(false,true,rankings.Sum(value=>value.Value.Count),rankings));
    }
    private sealed class Assets:ILibraryAssetService{public Task<string> CopyAsync(Guid gameId,string sourcePath,string kind,CancellationToken ct=default)=>Task.FromResult(sourcePath);}
    private sealed class Selector(IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings):IUnifiedVisualAssetSelector
    {
        internal bool CleanupCalled{get;private set;}
        public IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> GetRankings(Guid gameId)=>rankings;
        public AutomaticVisualAssetSelection? GetAppliedSelection(Guid gameId,VisualAssetLogicalType type)=>null;
        public Task<UnifiedVisualSelectionResult> SelectAndApplyAsync(Game game,GameMetadata? steam,SteamGridDbCandidateSet? steamGridDb,TheGamesDbCandidateSet? theGamesDb,string? executableIcon,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<AutomaticVisualAssetSelection?> PrepareCandidateAsync(Guid gameId,VisualAssetLogicalType target,RankedVisualCandidate candidate,CancellationToken ct=default)=>Task.FromResult<AutomaticVisualAssetSelection?>(null);
        public Task ApplyPreparedManualAsync(Game game,VisualAssetLogicalType target,AutomaticVisualAssetSelection selection,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<bool> RestoreAutomaticAsync(Game game,VisualAssetLogicalType target,CancellationToken ct=default)=>Task.FromResult(false);
        public void CleanupUncommitted(Guid gameId)=>CleanupCalled=true;
    }
}
