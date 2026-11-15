using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SimplifiedUxV043Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

        [Fact] public void FirstRunHasTwoHumanPagesAndLocalFallback()
    {
        var xaml=AppFile("FirstRunWindow.xaml");var code=AppFile("FirstRunWindow.xaml.cs");
        Assert.Contains("Paso 1 de 2",xaml);Assert.Contains("Conectar con Google Drive",xaml);Assert.Contains("Usar solo este equipo",xaml);
        Assert.Contains("RootState==RemoteRootState.Verified",code);Assert.Contains("WizardVersion=3",code);
    }

    [Fact] public void AddGameUsesExplicitAssistantAndSafeJunctionMotor()
    {
        var xaml=AppFile("AddGameWizardWindow.xaml");var main=AppFile("MainWindow.xaml.cs");
        Assert.Contains("Paso 2 de 5",xaml);Assert.Contains("Candidatos",xaml);Assert.Contains("Configurar partidas",xaml);Assert.Contains("Confirmación",AppFile("AddGameWizardWindow.xaml.cs"));
        Assert.Contains("AssociateSaveAsync",main);Assert.Contains("PrepareJunctionAsync",main);
    }

    [Fact] public void ConsoleAlwaysStartsInLibraryAndHasNoSpacerCards()
    {
        var shell=AppFile(Path.Combine("Services","ConsoleShellService.cs"));var viewModel=AppFile("ConsoleShellViewModel.cs");
        Assert.Contains("View=ConsoleView.Library",shell);Assert.DoesNotContain("while(carousel.Count<visible)",viewModel);Assert.DoesNotContain("visible/2",viewModel);
    }

    [Fact] public void SimulatedProviderCannotClaimPhysicalController()
    {
        IGamepadInputProvider gamepad=new SimulatedGamepadInputProvider();Assert.False(gamepad.IsPhysicalDevice);
        var source=AppFile(Path.Combine("Services","GamepadInputProvider.cs"));Assert.Contains("TryReadHid",source);Assert.Contains("IsPhysicalDevice",source);
    }

    [Theory][InlineData(ConsoleAction.Home,0)][InlineData(ConsoleAction.End,9)]
    public void AbsoluteCarouselNavigationWorks(ConsoleAction action,int expected)=>Assert.Equal(expected,new ConsoleNavigationService().Move(5,10,action,6));

    [Fact] public void EscapeFromLibraryReturnsToDesktopInCurrentConsoleContract()
    {
        Assert.Equal(ConsoleBackTarget.None,ConsoleBackPolicy.Resolve(ConsoleView.Library,false));
    }

    [Fact] public void MetadataContractHasPublicProviderImplementation()
    {
        var contracts=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.Core","Contracts.cs"));Assert.Contains("interface IGameMetadataProvider",contracts);
        var provider=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.Infrastructure","SteamPublicMetadataProvider.cs"));Assert.Contains(":IProgressiveGameMetadataProvider",provider);Assert.Contains("l=spanish",provider);Assert.DoesNotContain("apiKey",provider,StringComparison.OrdinalIgnoreCase);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
