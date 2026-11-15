using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConfigureAdoptionFinishV0430Tests
{
    private static readonly string Codigo=FindCodigo();

    [Fact]
    public void SuccessfulConfigureClosesAndReturnsTheExistingMainWindowToLibrary()
    {
        var app=Path.Combine(Codigo,"src","SynCore.App");var configure=File.ReadAllText(Path.Combine(app,"ConfigureThisDeviceWindow.xaml.cs"));var main=File.ReadAllText(Path.Combine(app,"MainWindow.xaml.cs"));var viewModel=File.ReadAllText(Path.Combine(app,"MainViewModel.cs"));
        Assert.DoesNotContain("Ir a la biblioteca",configure);Assert.Contains("Succeeded=true",configure);Assert.Contains("Close();return",configure);Assert.Contains("if(!window.DeviceConfigurationSucceeded)return",main);Assert.Contains("ViewModel.CurrentPage=\"Library\"",main);Assert.Contains("LibraryConsoleButton.Focus()",main);Assert.Contains("if(saveHealth is not null)await RefreshGameHealthAsync(request.GameId);CurrentPage=\"Library\";",viewModel);
    }

    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException("Codigo no encontrado");}
}
