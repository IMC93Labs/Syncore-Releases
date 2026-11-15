using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleLayoutV0410Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact] public void VersionAndScopeAreCurrentV0413()
    {
        Assert.Equal(System.Xml.Linq.XDocument.Load(Path.Combine(Codigo,"Directory.Build.props")).Descendants("InformationalVersion").Single().Value,File.ReadAllText(Path.Combine(Codigo,"VERSION")).Trim());
        var props=File.ReadAllText(Path.Combine(Codigo,"Directory.Build.props"));
        Assert.Contains("<GameSyncHubPhase>2.1</GameSyncHubPhase>",props);
    }

        [Fact] public void ContextMenuContainsAllSecondaryActionsAndRestoresFocus()
    {
        var shell=AppFile("ConsoleShellView.xaml");var window=AppFile("ConsoleShellWindow.xaml.cs");
        foreach(var action in new[]{"Editar","Eliminar de SYNCORE"})Assert.Contains($"Content=\"{action}\"",shell);Assert.Contains("HideRestoreGameText",shell);Assert.DoesNotContain("Localizar ejecutable",shell);Assert.DoesNotContain("Quitar de este equipo",shell);
        Assert.Contains("IsGameActionsOpen",window);Assert.Contains("FocusedConsoleElement.ActionMore",window);Assert.Contains("FocusGameAction",window);
    }

    

    [Fact] public void ArtworkFallbackNeverReturnsAWhiteOrEmptyEmergencyDrawing()
    {
        var resolver=AppFile(Path.Combine("Services","LibraryImageResolver.cs"));
        foreach(var token in new[]{"archivo inexistente","archivo vacío","imagen transparente","imagen prácticamente blanca","FileShare.ReadWrite|FileShare.Delete","Geometry.Parse","DefaultImage.Value"})Assert.Contains(token,resolver);
    }

    [Fact] public void PremiumAudioRemainsPooledAndUsesTheV0410Cache()
    {
        var service=AppFile(Path.Combine("Services","ConsoleAmbientSound.cs"));
        Assert.Contains("ConsoleSoundPool",service);Assert.Contains("MoveVoiceCount=5",service);Assert.Contains("ActionVoiceCount=2",service);Assert.Contains("sound==ConsoleUiSound.Move)return true",service);Assert.Contains("AudioCache\",\"v0.4.12",service);
        var audio=Path.Combine(Codigo,"Assets","Console","Audio");
        foreach(var file in new[]{"navigation.wav","accept.wav","back.wav","ambient-loop.wav"})Assert.True(File.Exists(Path.Combine(audio,file)),file);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
