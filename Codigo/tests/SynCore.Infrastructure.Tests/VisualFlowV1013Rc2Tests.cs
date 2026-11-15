using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class VisualFlowV1013Rc2Tests
{
    [Fact]
    public void MainWindowIsShownBeforeSecondaryLibraryAndSaveHealthWork()
    {
        var root=FindCodigo();var viewModel=Read(root,"MainViewModel.cs");var window=Read(root,"MainWindow.xaml.cs");var coordinator=Read(root,"MainWindowCoordinator.cs");
        Assert.Contains("initialPresentationReady=InitializeAfterFirstFrameAsync()",viewModel);Assert.Contains("WaitUntilInitialPresentationReadyAsync",viewModel);Assert.Contains("PrepareInitialPresentationAsync",window);
        Assert.DoesNotContain("window.PrepareInitialPresentationAsync()",coordinator);Assert.Contains("await firstFrame.Task",viewModel);Assert.Contains("ViewModel.NotifyFirstFrame()",window);
    }

    [Fact]
    public void UpdaterUsesOneStableActionSlotInAboutBeforeAndAfterDetection()
    {
        var xaml=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","MainWindow.xaml"));
        Assert.Equal(1,xaml.Split("Content=\"{Binding UpdateButtonText}\"").Length-1);Assert.Contains("AboutUpdateCard",xaml);Assert.DoesNotContain("UpdateSettingsCard",xaml);Assert.DoesNotContain("Content=\"Buscar\" Command=\"{Binding CheckUpdatesCommand}\"",xaml);Assert.DoesNotContain("Content=\"Actualizar\" Command=\"{Binding UpdateNowCommand}\"",xaml);
    }

    [Fact]
    public void LibraryArtworkIsPreparedBeforeCollectionsBecomeVisible()
    {
        var viewModel=Read(FindCodigo(),"MainViewModel.cs");var preload=viewModel.IndexOf("await GameArtworkResolver.PreloadAsync",StringComparison.Ordinal);var replace=viewModel.IndexOf("Replace(LibraryGames,items)",preload,StringComparison.Ordinal);Assert.True(preload>=0&&replace>preload);
    }

    private static string Read(string root,string file)=>File.ReadAllText(Path.Combine(root,"src","SynCore.App",file));
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
