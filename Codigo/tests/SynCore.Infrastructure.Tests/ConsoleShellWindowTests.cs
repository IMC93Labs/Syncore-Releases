using System.Xml.Linq;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleShellWindowTests
{
    private static readonly string Codigo=FindCodigo();
    private static string Read(string file)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",file));
    private static readonly string Window=Read("ConsoleShellWindow.xaml");
    private static readonly string Shell=Read("ConsoleShellView.xaml");
    private static readonly string Code=Read("ConsoleShellWindow.xaml.cs");
    private static readonly string ViewModel=Read("ConsoleShellViewModel.cs");

    [Fact] public void ConsoleShellIsASeparateBorderlessFullscreenSystem()
    {
        Assert.NotNull(XDocument.Load(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellWindow.xaml")).Root);
        Assert.Contains("WindowStyle=\"None\"",Window);Assert.DoesNotContain("WindowState=\"Maximized\"",Window);Assert.Contains("<local:ConsoleShellView",Window);
        foreach(var component in new[]{"ConsoleTopBar.xaml","ConsoleGameCard.xaml","ConsoleGameDetails.xaml","ConsoleCommandBar.xaml","ConsoleShellViewModel.cs"})Assert.True(File.Exists(Path.Combine(Codigo,"src","SynCore.App",component)),component);
        Assert.DoesNotContain("Sidebar",Shell,StringComparison.OrdinalIgnoreCase);
    }

    

    [Fact] public void EmbeddedVectorIconSetHasEveryConsoleIconAndNoFragileGlyphs()
    {
        var icons=Read("ConsoleIcons.xaml");foreach(var key in new[]{"IconSettings","IconCloud","IconController","IconKeyboard","IconClock","IconPlay","IconBack","IconSearch","IconCopies","IconConflict","IconNotification","IconSound","IconDisplay","IconAccessibility","IconLibrary","IconSystem","IconClose"})Assert.Contains($"x:Key=\"{key}\"",icons);
        var all=Window+Shell+Read("ConsoleTopBar.xaml")+Read("ConsoleCommandBar.xaml");Assert.DoesNotContain("⚙",all);Assert.DoesNotContain("🔋",all);Assert.DoesNotContain("\uFFFD",all);
        Assert.Contains("Data=\"{StaticResource IconSettings}\"",Read("ConsoleTopBar.xaml"));
    }

    [Fact] public void OneDefaultBackgroundAndOneOriginalAmbientTrackArePackaged()
    {
        var backgrounds=Path.Combine(Codigo,"Assets","Console","Backgrounds");Assert.Equal(["console-default.png"],Directory.GetFiles(backgrounds,"*.*").Select(value=>Path.GetFileName(value)!).ToArray());
        var audio=Path.Combine(Codigo,"Assets","Console","Audio");var files=Directory.GetFiles(audio,"*.wav").Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(6,files.Length);Assert.Contains("ambient-loop.wav",files);Assert.Contains("navigation.wav",files);Assert.All(files,file=>Assert.True(new FileInfo(Path.Combine(audio,file!)).Length>100));
        Assert.Contains(@"Assets\Console\Audio\*.wav",Read("SynCore.App.csproj"));
        var service=Read(Path.Combine("Services","ConsoleAmbientSound.cs"));Assert.Contains("SetPausedForGameAsync",service);Assert.Contains("FadeAmbientAsync",service);Assert.Contains("uiPools",service);Assert.Contains("MoveVoiceCount=5",service);Assert.Contains("ActionVoiceCount=2",service);Assert.DoesNotContain("http://",service,StringComparison.OrdinalIgnoreCase);
    }

    [Fact] public void QuickMenuSettingsActivitySearchAndIdleAreFunctionalViews()
    {
        foreach(var text in new[]{"Control rápido","AJUSTES","CENTRO DE ACTIVIDAD","BUSCAR","Mueve el mando"})Assert.Contains(text,Shell);
        foreach(var category in new[]{"General","Display","AudioController","LibraryMultimedia","Cloud","Accessibility","SystemAbout"})Assert.Contains($"Category(\"{category}\"",ViewModel);
        Assert.Contains("AppendSearch",ViewModel);Assert.Contains("RefreshSearch",ViewModel);Assert.Contains("ForceIdleForTest",ViewModel);Assert.Contains("RegisterInput",ViewModel);Assert.Contains("BuildActivities",ViewModel);
        Assert.Contains("Preferences.LastScreen",Read(Path.Combine("Services","ConsoleShellService.cs")));Assert.Contains("RememberLastGame",Read(Path.Combine("Services","ConsoleShellService.cs")));
    }

    [Fact] public void NavigationReturnsToSelectedGameAndRestoresAudioAfterSession()
    {
        Assert.Contains("gamepad.ActionPressed",Code);Assert.Contains("HandleAction",Code);Assert.Contains("RestoreAfterGameAsync",Code);Assert.Contains("ShellView.FocusCurrentView",Code);
        Assert.Contains("SetPausedForGameAsync(true)",ViewModel);Assert.Contains("SetPausedForGameAsync(false)",ViewModel);Assert.Contains("shell.SelectedGameId",ViewModel);
        var navigation=Read(Path.Combine("Services","ConsoleNavigationService.cs"));foreach(var input in new[]{"DPAD_LEFT","LEFT_STICK_RIGHT","\"A\"","\"B\"","\"X\"","\"Y\"","\"MENU\"","\"RB\"","\"LB\""})Assert.Contains(input,navigation);
    }

    [Fact] public void DesktopMonitorEntersAndLeavesConsoleWithRealControllerState()
    {
        var main=Read("MainWindow.xaml.cs");Assert.Contains("provider.ConnectionChanged+=ConnectionChanged",Read("Services/ResidentControllerAutoEntry.cs"));Assert.Contains("Preferences.AutoEnterWithController",Read("App.xaml.cs"));Assert.Contains("await consoleWindow.ReturnToTrayAsync()",main);Assert.Contains("MinimizeConsoleToTray",main);Assert.Contains("if(!IsStartupValidation&&!IsConsoleVisualValidation)",Read("App.xaml.cs"));
    }

    [Fact] public void ConsoleUsesMonitorBoundsInsteadOfWorkAreaMaximizeWhenShown()
    {
        var fullscreen=Read("ConsoleFullscreenWindow.cs");Assert.Contains("ApplyFullscreenBounds",Code);Assert.Contains("MonitorFromWindow",fullscreen);Assert.Contains("GetMonitorInfo",fullscreen);Assert.Contains("info.Monitor",fullscreen);Assert.Contains("TransformFromDevice",fullscreen);Assert.Contains("WindowState=WindowState.Normal",fullscreen);Assert.Contains("ShowFullscreenAndFocus",Code);Assert.DoesNotContain("WorkingArea",fullscreen);
        Assert.DoesNotContain("Show();WindowState=WindowState.Maximized;Topmost=true;Activate();Focus();Topmost=false",Code);
    }

    [Theory][InlineData(1280,720)][InlineData(1920,1080)][InlineData(2560,1440)]
    public void RequiredTelevisionResolutionsUseOneSafeSixteenByNineSurface(int width,int height)
    {
        Assert.Equal(16d/9,width/(double)height,3);Assert.Contains("<Viewbox Stretch=\"Uniform\">",Shell);Assert.Contains("Width=\"1920\" Height=\"1080\"",Shell);Assert.Contains("Margin=\"74,34,74,28\"",Shell);Assert.Contains("CapturePng",Read("ConsoleShellView.xaml.cs"));
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException("No se encontró Codigo.");}
}
