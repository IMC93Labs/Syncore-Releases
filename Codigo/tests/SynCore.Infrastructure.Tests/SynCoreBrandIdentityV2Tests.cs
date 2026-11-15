using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreBrandIdentityV2Tests
{
    private static readonly string Root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../.."));
    private static readonly string AppRoot=Path.Combine(Root,"Codigo","src","SynCore.App");
    private static readonly string BrandRoot=Path.Combine(Root,"Codigo","Assets","Branding","SynCore");

    [Fact] public void VisibleIdentityAndClaimAreOfficial(){Assert.Equal("SYNCORE",ProductIdentity.DisplayName);Assert.Equal("ALL YOUR GAMES / SYNC",ProductIdentity.Claim);Assert.StartsWith("SYNCORE",AppVersionInfo.AboutTitle);}
    [Fact] public void CriticalBrandAssetsExist(){foreach(var name in new[]{"syncore-app.ico","syncore-app-icon-1024.png","syncore-symbol-color-transparent-2048.png","syncore-logo-horizontal-color-transparent-2400x900.png","syncore-logo-full-color-transparent-2048.png","syncore-splash-1920x1080.png","syncore-tray-16.png","syncore-tray-20.png","syncore-tray-24.png","syncore-tray-32.png","syncore-tray-48.png","syncore-tray-64.png"})Assert.True(File.Exists(Path.Combine(BrandRoot,name)),name);}
    [Fact] public void ExecutableWindowsTrayAndAboutUseOfficialAssetsAndCentralIdentity()
    {
        var project=Read("SynCore.App.csproj");var main=Read("MainWindow.xaml");var mainCode=Read("MainWindow.xaml.cs");var console=Read("ConsoleShellWindow.xaml");var consoleView=Read("ConsoleShellView.xaml");var tray=Read("AgentUiHost.cs");Assert.Contains("syncore-app.ico</ApplicationIcon>",project);Assert.Contains("Assets/Branding/SynCore/syncore-app.ico",main);Assert.Contains("Assets/Branding/SynCore/syncore-app.ico",console);Assert.Contains("ProductIdentity.DisplayName",mainCode);Assert.Contains("syncore-logo-horizontal-color-transparent-2400x900.png",main);Assert.Contains("AboutVersionTitle",main);Assert.Contains("ALL YOUR GAMES / SYNC",main);Assert.Equal(File.ReadAllBytes(Path.Combine(BrandRoot,"syncore-symbol-color-transparent-2048.png")),File.ReadAllBytes(Path.Combine(Root,"Codigo","Assets","Branding","avatar-tile-logo.png")));Assert.Contains("syncore-logo-full-color-transparent-2048.png",consoleView);Assert.Contains("LoadTrayIcon(executable)",tray);Assert.Contains("ProductIdentity.DisplayName",tray);
    }
        [Fact] public void IconContainsMultipleImages(){var bytes=File.ReadAllBytes(Path.Combine(BrandRoot,"syncore-app.ico"));Assert.Equal(0,BitConverter.ToUInt16(bytes,0));Assert.Equal(1,BitConverter.ToUInt16(bytes,2));Assert.True(BitConverter.ToUInt16(bytes,4)>1);}
    private static string Read(string relative)=>File.ReadAllText(Path.Combine(AppRoot,relative));
}
