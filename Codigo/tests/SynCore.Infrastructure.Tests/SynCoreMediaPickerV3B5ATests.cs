using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreMediaPickerV3B5ATests
{
    [Fact] public void MediaTypesUseLargePurposeBuiltArtworkGeometry()
    {
        var cover=Choice(VisualAssetLogicalType.Cover,600,900);var background=Choice(VisualAssetLogicalType.FullscreenBackground,1920,1080);var logo=Choice(VisualAssetLogicalType.Logo,1200,400);var icon=Choice(VisualAssetLogicalType.Icon,256,256);
        Assert.Equal((210d,326d,280d),(cover.CardWidth,cover.CardHeight,cover.ArtworkHeight));
        Assert.Equal((330d,232d,186d),(background.CardWidth,background.CardHeight,background.ArtworkHeight));
        Assert.Equal((310d,194d,148d),(logo.CardWidth,logo.CardHeight,logo.ArtworkHeight));
        Assert.Equal((230d,230d,184d),(icon.CardWidth,icon.CardHeight,icon.ArtworkHeight));Assert.True(cover.CardHeight>cover.CardWidth);Assert.True(background.CardWidth>background.CardHeight);Assert.True(logo.CardWidth>logo.CardHeight);Assert.Equal(icon.CardWidth,icon.CardHeight);
    }

    [Fact] public void PickerPreservesSearchSelectionApplyCancelAndEditorContracts()
    {
        var root=AppRoot();var view=File.ReadAllText(Path.Combine(root,"VisualCandidatePickerWindow.xaml"));var code=File.ReadAllText(Path.Combine(root,"VisualCandidatePickerWindow.xaml.cs"));var add=File.ReadAllText(Path.Combine(root,"AddGameWizardWindow.xaml.cs"));var edit=File.ReadAllText(Path.Combine(root,"GameEditorWindow.xaml.cs"));
        foreach(var value in new[]{"Tag=\"Cover\"","Tag=\"FullscreenBackground\"","Tag=\"Logo\"","SearchNewImages_Click","CandidateList_SelectionChanged","CandidateList_PreviewKeyDown","Apply_Click","IsCancel=\"True\"","EmptyResults","MediaTransparencyBrush","SynCore.MediaPickerItem"})Assert.Contains(value,view);
        foreach(var value in new[]{"multimediaRefresh.RefreshAsync(game,ct:token)","PrepareCandidateAsync","changes[selectedType]","DialogResult=true","public IReadOnlyCollection<VisualAssetPickerChange> Changes"})Assert.Contains(value,code);
        Assert.Contains("new VisualCandidatePickerWindow(Game",add);Assert.Contains("FinishDraftMultimedia",add);Assert.Contains("new VisualCandidatePickerWindow(model.Game",edit);Assert.Contains("GameMultimediaSelectionService.ApplyAsync",edit);
    }

    [Fact] public void EmptyPickerRendersOnStaAndClosingDoesNotPersistOrDuplicateDraft()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var game=new Game{Id=Guid.NewGuid(),Name="Picker sintético"};var before=(game.CoverPath,game.BackgroundPath,game.LogoPath);
        var window=new VisualCandidatePickerWindow(game,VisualAssetLogicalType.Cover,new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>(),new StubSelector(),null,new StubTheme());window.Show();window.UpdateLayout();
        Assert.NotNull(window.FindName("CandidateList"));Assert.True(((Border)window.FindName("EmptyResults")).IsVisible);Assert.Empty(window.Changes);window.Close();Assert.Equal(before,(game.CoverPath,game.BackgroundPath,game.LogoPath));Assert.Empty(window.Changes);
    });

    private static VisualCandidateChoice Choice(VisualAssetLogicalType type,int width,int height){var candidate=new UnifiedVisualCandidate(type,"fixture",type.ToString(),"fixture",null,null,width,height,"image/png",type==VisualAssetLogicalType.Logo,1,[]);return new VisualCandidateChoice(new VisualCandidateDisplayEntry(new RankedVisualCandidate(candidate,1,"fixture"),null,false),Guid.NewGuid(),type);}
    private static string AppRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
    private sealed class StubTheme:IWindowThemeService{public void Attach(Window window){}}
    private sealed class StubSelector:IUnifiedVisualAssetSelector
    {
        public Task<UnifiedVisualSelectionResult> SelectAndApplyAsync(Game game,GameMetadata? steam,SteamGridDbCandidateSet? steamGridDb,TheGamesDbCandidateSet? theGamesDb,string? executableIcon,CancellationToken ct=default)=>throw new NotSupportedException();
        public IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> GetRankings(Guid gameId)=>new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>();
        public AutomaticVisualAssetSelection? GetAppliedSelection(Guid gameId,VisualAssetLogicalType type)=>null;
        public Task<AutomaticVisualAssetSelection?> PrepareCandidateAsync(Guid gameId,VisualAssetLogicalType target,RankedVisualCandidate candidate,CancellationToken ct=default)=>Task.FromResult<AutomaticVisualAssetSelection?>(null);
        public Task ApplyPreparedManualAsync(Game game,VisualAssetLogicalType target,AutomaticVisualAssetSelection selection,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<bool> RestoreAutomaticAsync(Game game,VisualAssetLogicalType target,CancellationToken ct=default)=>Task.FromResult(false);
        public void CleanupUncommitted(Guid gameId){}
    }
}
