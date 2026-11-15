using System.Xml.Linq;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreVisualPolishP1Tests
{
    private static readonly string Codigo=FindCodigo();
    private static readonly string AppRoot=Path.Combine(Codigo,"src","SynCore.App");

    [Fact] public void StartupUsesOnlyTheNewSynCoreVisualAssetsAndKeepsExistingTiming()
    {
        var intro=File.ReadAllText(Path.Combine(AppRoot,"ConsoleStartupIntroWindow.xaml.cs"));var startup=Path.Combine(Codigo,"Assets","Console","Startup");
        foreach(var asset in new[]{"SynCore_startup_visual.mp4","SynCore_startup_reduced_visual.mp4"}){var path=Path.Combine(startup,asset);Assert.True(File.Exists(path),asset);Assert.True(new FileInfo(path).Length>40_000,asset);Assert.Contains(asset,intro);}
        Assert.DoesNotContain("GameSyncHub_digital_assembly_visual.mp4",intro);Assert.DoesNotContain("GameSyncHub_digital_assembly_reduced_visual.mp4",intro);
        foreach(var contract in new[]{"StandardVisual,StandardSfx,120,2200","ReducedVisual,ReducedSfx,40,700","Task.Delay(fallbackDuration)","public void Cancel()","Finish(false)"})Assert.Contains(contract,intro);
    }

    [Fact] public void MainWindowUsesSafeCustomChromeAndKeepsWindowAndTrayContracts()
    {
        var xaml=File.ReadAllText(Path.Combine(AppRoot,"MainWindow.xaml"));var code=File.ReadAllText(Path.Combine(AppRoot,"MainWindow.xaml.cs"));var coordinator=File.ReadAllText(Path.Combine(AppRoot,"MainWindowCoordinator.cs"));
        foreach(var contract in new[]{"WindowStyle=\"None\"","ResizeMode=\"CanResize\"","WindowChrome CaptionHeight=\"44\"","ResizeBorderThickness=\"7\"","UseAeroCaptionButtons=\"False\"","MinimizeWindowButton","MaximizeRestoreWindowButton","CloseWindowButton","IsHitTestVisibleInChrome=\"True\""})Assert.Contains(contract,xaml);
        foreach(var contract in new[]{"WindowState=WindowState.Minimized","WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized","Close()"})Assert.Contains(contract,code);
        Assert.Contains("e.Cancel=true",coordinator);Assert.Contains("await HideAsync()",coordinator);Assert.Contains("ShowInTaskbar",coordinator);Assert.Contains("syncore-app.ico",xaml);Assert.DoesNotContain("Margin=\"12,8\"",xaml);
    }

    [Fact] public void SynCoreScrollBarsAndComboBoxesCoverAllContrastStates()
    {
        var path=Path.Combine(AppRoot,"Themes","SynCore.Controls.xaml");var controls=File.ReadAllText(path);Assert.NotNull(XDocument.Load(path).Root);
        foreach(var contract in new[]{"SynCore.ScrollBar.VerticalTemplate","SynCore.ScrollBar.HorizontalTemplate","Orientation=\"Horizontal\"","IsDragging","IsMouseOver","IsKeyboardFocusWithin","IsEnabled","SynCore.Input.ComboBox","PART_Popup","IsDropDownOpen","ComboBoxItem","IsHighlighted","IsSelected","SynCore.Brush.TextDisabled"})Assert.Contains(contract,controls);
        foreach(var legacy in new[]{"BrandCyanBrush","BrandBlueBrush","#00B2FF","#1A3CFF","#7A2CFF","#FF28D6","Background=\"White\""})Assert.DoesNotContain(legacy,controls,StringComparison.OrdinalIgnoreCase);
        var main=File.ReadAllText(Path.Combine(AppRoot,"MainWindow.xaml"));Assert.Contains("x:Name=\"LibraryFilterSelector\"",main);Assert.Contains("x:Name=\"LibrarySortSelector\"",main);Assert.Contains("BasedOn=\"{StaticResource SynCore.ScrollBar}\"",main);
    }

    [Fact] public void P11UsesSynCoreInstallerBrandingEverywhere()
    {
        var installer=File.ReadAllText(Path.Combine(Codigo,"installer","SynCore.iss"));
        foreach(var contract in new[]{"AppName=SYNCORE","AppVerName={#VisibleAppName}",@"SetupIconFile=..\Assets\Branding\SynCore\syncore-app.ico",@"WizardImageFile=..\Assets\Branding\SynCore\syncore-installer-wizard.png",@"WizardSmallImageFile=..\Assets\Branding\SynCore\syncore-installer-wizard-small.png","VersionInfoProductName=SYNCORE","VersionInfoDescription=SYNCORE Setup"})Assert.Contains(contract,installer);
        Assert.DoesNotContain(@"SetupIconFile=..\Assets\Generated\SynCore.ico",installer);
        foreach(var asset in new[]{"syncore-installer-wizard.png","syncore-installer-wizard-small.png"})Assert.True(new FileInfo(Path.Combine(Codigo,"Assets","Branding","SynCore",asset)).Length>10_000,asset);
        foreach(var xaml in Directory.EnumerateFiles(AppRoot,"*.xaml"))Assert.DoesNotContain("Assets/Generated/SynCore.ico",File.ReadAllText(xaml));
    }

    [Fact] public void P11RaisesRadiusTokensAndPinsDarkAccentForeground()
    {
        var tokens=File.ReadAllText(Path.Combine(AppRoot,"Themes","SynCore.Tokens.xaml"));
        foreach(var contract in new[]{">6</CornerRadius>",">10</CornerRadius>",">14</CornerRadius>",">18</CornerRadius>"})Assert.Contains(contract,tokens);
        var controls=File.ReadAllText(Path.Combine(AppRoot,"Themes","SynCore.Controls.xaml"));Assert.True(controls.Split("SynCore.Brush.AccentForeground").Length-1>=4);
        var main=File.ReadAllText(Path.Combine(AppRoot,"MainWindow.xaml"));Assert.Contains("Property=\"CornerRadius\" Value=\"16\"",main);
        foreach(var asset in new[]{"SynCore_startup_visual.mp4","SynCore_startup_reduced_visual.mp4"})Assert.True(new FileInfo(Path.Combine(Codigo,"Assets","Console","Startup",asset)).Length>200_000,asset);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
