using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
#pragma warning disable CA1416

namespace SynCore.Infrastructure.Tests;

public sealed class UnifiedMultimediaPickerV1014Rc15Tests
{
    [Fact]
    public async Task RemoteCoverBackgroundAndLogoCanBeAppliedBeforeGameIsPersistedAndTypesNeverMix()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var selector=Selector(paths);var game=new Game{Name="Nuevo"};var cover=Image(root.Path,"cover.png",600,900,true);var background=Image(root.Path,"background.jpg",1920,1080,false);var logo=Image(root.Path,"logo.png",900,300,true);var changes=new List<VisualAssetPickerChange>();
        foreach(var value in new[]{(VisualAssetLogicalType.Cover,cover,600,900),(VisualAssetLogicalType.FullscreenBackground,background,1920,1080),(VisualAssetLogicalType.Logo,logo,900,300)}){var candidate=new UnifiedVisualCandidate(value.Item1,"fixture",value.Item1.ToString(),value.Item1.ToString(),null,value.Item2,value.Item3,value.Item4,Path.GetExtension(value.Item2)==".png"?"image/png":"image/jpeg",null,0,[]);var ranked=Assert.Single(UnifiedVisualAssetScorer.Rank(value.Item1,[candidate]));var prepared=Assert.IsType<AutomaticVisualAssetSelection>(await selector.PrepareCandidateAsync(game.Id,value.Item1,ranked));changes.Add(new(value.Item1,RemoteSelection:prepared));}
        await GameMultimediaSelectionService.ApplyAsync(game,changes,selector,new LibraryAssetService(paths));
        Assert.Equal(cover,game.CoverPath);Assert.Equal(background,game.BackgroundPath);Assert.Equal(logo,game.LogoPath);Assert.Contains(nameof(Game.CoverPath),game.UserEditedMetadataFields);Assert.Contains(nameof(Game.BackgroundPath),game.UserEditedMetadataFields);Assert.Contains(nameof(Game.LogoPath),game.UserEditedMetadataFields);
    }

    [Fact]
    public async Task AcceptedCoverAndBackgroundReplaceTheirPreviewSourcesImmediatelyAndIndependently()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var selector=Selector(paths);var oldCover=Image(root.Path,"old-cover.png",600,900,true);var oldBackground=Image(root.Path,"old-background.jpg",1920,1080,false);var newCover=Image(root.Path,"new-cover.png",600,900,true);var newBackground=Image(root.Path,"new-background.jpg",1920,1080,false);var game=new Game{Name="Cambio",CoverPath=oldCover,BackgroundPath=oldBackground};
        var coverCandidate=new UnifiedVisualCandidate(VisualAssetLogicalType.Cover,"fixture","cover","cover",null,newCover,600,900,"image/png",null,0,[]);var backgroundCandidate=new UnifiedVisualCandidate(VisualAssetLogicalType.FullscreenBackground,"fixture","background","background",null,newBackground,1920,1080,"image/jpeg",null,0,[]);var cover=await selector.PrepareCandidateAsync(game.Id,VisualAssetLogicalType.Cover,Assert.Single(UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.Cover,[coverCandidate])));var background=await selector.PrepareCandidateAsync(game.Id,VisualAssetLogicalType.FullscreenBackground,Assert.Single(UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.FullscreenBackground,[backgroundCandidate])));
        await GameMultimediaSelectionService.ApplyAsync(game,[new(VisualAssetLogicalType.Cover,RemoteSelection:cover),new(VisualAssetLogicalType.FullscreenBackground,RemoteSelection:background)],selector,new LibraryAssetService(paths));
        Assert.NotEqual(oldCover,game.CoverPath);Assert.NotEqual(oldBackground,game.BackgroundPath);Assert.True(File.Exists(game.CoverPath!));Assert.True(File.Exists(game.BackgroundPath!));Assert.Contains(nameof(Game.CoverPath),game.UserEditedMetadataFields);Assert.Contains(nameof(Game.BackgroundPath),game.UserEditedMetadataFields);
    }

    [Fact]
    public void WizardAppliesAcceptedMediaToTheGameBeforeRefreshingBothPreviews()
    {
        var wizard=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","AddGameWizardWindow.xaml.cs"));
        Assert.Contains("var changes=picker.Changes.ToArray()",wizard);Assert.Contains("await draftMultimedia.ApplyAsync(changes)",wizard);Assert.Contains("LoadPreview();",wizard);Assert.Contains("if(CandidateList.SelectedItem is GameCandidate selectedCandidate)ShowCandidate",wizard);Assert.Contains("?Game.CoverPath:metadata?.CoverPath",wizard);Assert.Contains("?Game.FullscreenBackgroundPath??Game.BackgroundPath:metadata?.BackgroundPath",wizard);Assert.Contains("VisualPreviewImageCache.LoadAsync(source,ct)",wizard);Assert.Contains("request==artworkGeneration",wizard);
    }

    [Fact]
    public async Task UploadFromComputerIsValidatedCopiedWithoutReencodingAndMarkedManual()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var selector=Selector(paths);var source=Image(root.Path,"transparent-logo.png",800,240,true);Assert.True(GameMultimediaSelectionService.TryValidateLocal(source,VisualAssetLogicalType.Logo,out var info,out var warning));Assert.True(info!.HasAlpha);Assert.Null(warning);var game=new Game{Name="Local"};
        await GameMultimediaSelectionService.ApplyAsync(game,[new(VisualAssetLogicalType.Logo,LocalSourcePath:source)],selector,new LibraryAssetService(paths));
        Assert.NotEqual(source,game.LogoPath);Assert.Equal(SHA256.HashData(File.ReadAllBytes(source)),SHA256.HashData(File.ReadAllBytes(game.LogoPath!)));Assert.Contains(nameof(Game.LogoPath),game.UserEditedMetadataFields);
    }

    [Fact]
    public void CancelledAddCleansOnlyDraftSelectionsAndControlledAssets()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var catalog=new AutomaticVisualSelectionCatalog(paths);var selector=new UnifiedVisualAssetSelector(new HttpClient(),paths,catalog,NullLogger<UnifiedVisualAssetSelector>.Instance);var id=Guid.NewGuid();var gameDirectory=Path.Combine(paths.LibraryAssetsDirectory,id.ToString("N"));Directory.CreateDirectory(gameDirectory);File.WriteAllText(Path.Combine(gameDirectory,"cover.png"),"draft");var selectedDirectory=Path.Combine(paths.LibraryAssetsDirectory,"SelectedVisuals");Directory.CreateDirectory(selectedDirectory);File.WriteAllText(Path.Combine(selectedDirectory,$"{id:N}-cover-draft.png"),"draft");catalog.SetRankings(id,new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>{{VisualAssetLogicalType.Cover,[]}});
        GameMultimediaSelectionService.CleanupDraft(id,paths,selector);
        Assert.False(Directory.Exists(gameDirectory));Assert.Empty(Directory.EnumerateFiles(selectedDirectory,$"{id:N}-*"));Assert.Empty(selector.GetRankings(id));
    }

    [Fact]
    public void AddAndEditOpenTheSameFourTypeSelectorAndOnlyItOffersLocalUpload()
    {
        var root=FindCodigo();var picker=File.ReadAllText(Path.Combine(root,"src","SynCore.App","VisualCandidatePickerWindow.xaml"));var add=File.ReadAllText(Path.Combine(root,"src","SynCore.App","AddGameWizardWindow.xaml.cs"));var editor=File.ReadAllText(Path.Combine(root,"src","SynCore.App","GameEditorWindow.xaml.cs"));
        Assert.Contains("Subir desde mi equipo",picker);Assert.Contains("Tag=\"Cover\"",picker);Assert.Contains("Tag=\"FullscreenBackground\"",picker);Assert.Contains("Tag=\"Logo\"",picker);Assert.Contains("Tag=\"Icon\"",picker);Assert.Contains("new VisualCandidatePickerWindow(Game",add);Assert.Contains("new VisualCandidatePickerWindow(model.Game",editor);Assert.Contains("FinishDraftMultimedia",add);Assert.DoesNotContain("case\"cover\"",editor,StringComparison.Ordinal);Assert.DoesNotContain("case\"background\"",editor,StringComparison.Ordinal);Assert.DoesNotContain("case\"logo\"",editor,StringComparison.Ordinal);
    }

    [Fact]
    public void OpeningTheUnifiedPickerAutomaticallyRefreshesCandidatesOnlyOnce()
    {
        var root=FindCodigo();var picker=File.ReadAllText(Path.Combine(root,"src","SynCore.App","VisualCandidatePickerWindow.xaml.cs"));
        Assert.Contains("Loaded+=Window_Loaded",picker);Assert.Contains("Loaded-=Window_Loaded",picker);Assert.Contains("await RefreshRankingsAsync()",picker);Assert.Contains("if(multimediaRefresh is null||searchInProgress)return",picker);Assert.Contains("multimediaRefresh.RefreshAsync(game,ct:token)",picker);
    }

    private static UnifiedVisualAssetSelector Selector(AppPaths paths)=>new(new HttpClient(),paths,new AutomaticVisualSelectionCatalog(paths),NullLogger<UnifiedVisualAssetSelector>.Instance);
    private static AppPaths Paths(string root){var paths=new AppPaths(false,root);paths.EnsureDirectories();return paths;}
    private static string Image(string root,string name,int width,int height,bool alpha){var path=Path.Combine(root,name);using var bitmap=new Bitmap(width,height,alpha?PixelFormat.Format32bppArgb:PixelFormat.Format24bppRgb);using(var graphics=Graphics.FromImage(bitmap))graphics.Clear(alpha?Color.FromArgb(120,30,80,160):Color.DarkBlue);bitmap.Save(path,Path.GetExtension(path).Equals(".png",StringComparison.OrdinalIgnoreCase)?ImageFormat.Png:ImageFormat.Jpeg);return path;}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
    private sealed class TemporaryDirectory:IDisposable{public TemporaryDirectory(){Path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gsh-multimedia-rc15-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path);}public string Path{get;}public void Dispose(){try{Directory.Delete(Path,true);}catch{}}}
}
