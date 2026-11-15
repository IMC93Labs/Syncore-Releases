using System.Xml.Linq;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleInteractionFinishV0427aTests
{
    private static readonly string Codigo=FindCodigo();

    [Fact] public void BackIsHarmlessAtRootAndStillNavigatesOverlaysAndSubscreens()
    {
        Assert.Equal(ConsoleBackTarget.None,ConsoleBackPolicy.Resolve(ConsoleView.Library,false));
        Assert.Equal(ConsoleBackTarget.CloseOverlay,ConsoleBackPolicy.Resolve(ConsoleView.Library,true));
        Assert.Equal(ConsoleBackTarget.PreviousView,ConsoleBackPolicy.Resolve(ConsoleView.Settings,false));
        Assert.Equal(ConsoleBackTarget.PreviousView,ConsoleBackPolicy.Resolve(ConsoleView.QuickMenu,false));
    }

    [Fact] public void ExplicitExitRequiresConfirmationAndCancellationKeepsConsoleOpen()
    {
        var exits=0;var confirmation=false;var coordinator=new ConsoleExitCoordinator(()=>confirmation,()=>exits++);
        Assert.False(coordinator.RequestExit());Assert.Equal(0,exits);
        confirmation=true;Assert.True(coordinator.RequestExit());Assert.Equal(1,exits);
    }

    [Theory]
    [InlineData(1,8,55,true,true,55)]
    [InlineData(0,8,55,true,false,55)]
    [InlineData(1,1,100,true,false,100)]
    [InlineData(0,0,55,true,false,55)]
    [InlineData(255,128,255,false,false,null)]
    [InlineData(255,255,255,false,false,null)]
    public void ChargingRequiresBatteryAcPowerAndWindowsChargingFlag(byte ac,byte flag,byte percent,bool hasBattery,bool charging,int? expectedPercent)
    {
        var status=WindowsSystemPowerStatusProvider.FromNative(ac,flag,percent);
        Assert.Equal(hasBattery,status.HasBattery);Assert.Equal(charging,status.IsCharging);Assert.Equal(expectedPercent,status.Percent);
    }

    [Fact] public void ExitCommandsUseTheConfirmationRouteAndDisconnectRemainsIndependent()
    {
        var viewModel=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellViewModel.cs"));
        var window=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));
        var windowXaml=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellWindow.xaml"));Assert.Contains("ExitConfirmationRequested?.Invoke()",viewModel);Assert.Contains("x:Name=\"ExitConsoleOverlay\"",windowXaml);Assert.Contains("Salir del modo consola",windowXaml);Assert.Contains("SYNCORE seguirá abierto en segundo plano.",windowXaml);Assert.Contains("Salir y minimizar",windowXaml);Assert.Contains("ConsolePrimaryButton",windowXaml);
        Assert.DoesNotContain("ThemedDialogWindow.Show(\"Salir\"",window);Assert.Contains("HandleExitOverlayAction",window);Assert.Contains("powerCoordinator.CancelConfirmation()",window);
        Assert.Contains("ConfirmExitConsole",window);Assert.Contains("internal Task ReturnToTrayAsync()",window);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
