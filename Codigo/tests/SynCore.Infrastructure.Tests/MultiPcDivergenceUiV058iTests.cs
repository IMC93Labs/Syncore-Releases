using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class MultiPcDivergenceUiV058iTests
{
    [Fact] public void DesktopShowsConflictBranchesWithoutWinnerActions()
    {
        var code=AppFile("MainWindow.xaml.cs");var viewModel=AppFile("MainViewModel.cs");Assert.Contains("🔴 Conflicto de partidas",code);Assert.Contains("Revisar y corregir partidas",viewModel);Assert.Contains("ShowVersionChoice",code);Assert.Contains("USAR PARTIDA LOCAL",code);Assert.Contains("USAR PARTIDA DE NUBE",code);Assert.Contains("if(review.PayloadsEqual)",code);Assert.Contains("if(chosenCommit is null)",code);Assert.DoesNotContain("result=await ViewModel.ResolveConflictAsync(result.ConflictId.Value",code);
    }

    [Fact] public void ConsoleConflictUsesControllerNavigableOwnedDialog()
    {
        var main=AppFile("MainWindow.xaml.cs");var dialog=AppFile("ThemedDialogWindow.xaml.cs");Assert.Contains("owner:launchOwner",main);Assert.Contains("ConsoleAction.Accept",dialog);Assert.Contains("ConsoleAction.Back",dialog);Assert.Contains("owner.Activate();owner.Focus();",dialog);
    }

    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
}
