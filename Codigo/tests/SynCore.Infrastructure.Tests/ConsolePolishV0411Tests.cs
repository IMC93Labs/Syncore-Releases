using System.Security.Cryptography;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsolePolishV0411Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    

    [Fact] public void SettingsIconNeverScalesAndKeepsAContainedFocusHalo()
    {
        var styles=AppFile("ConsoleStyles.xaml");
        Assert.Contains("x:Key=\"ConsoleIconButton\"",styles);Assert.Contains("x:Name=\"IconHost\"",styles);
        Assert.DoesNotContain("TargetName=\"IconHost\" Property=\"RenderTransform\"",styles);
        Assert.Contains("BlurRadius=\"7\"",styles);Assert.Contains("Width=\"76\"",styles);Assert.Contains("BorderThickness=\"{DynamicResource ConsoleBorderFocus}\" Padding=\"9\"",styles);
    }

    [Fact] public void ConsoleSettingsUseOpaqueHighContrastSurfaces()
    {
        var shell=AppFile("ConsoleShellView.xaml");var styles=AppFile("ConsoleStyles.xaml");
        Assert.Contains("Background=\"{DynamicResource ConsoleVisualOverlayBrush}\"",shell);Assert.Contains("Foreground=\"{DynamicResource ConsoleVisualTextPrimaryBrush}\"",shell);
        Assert.Contains("Background=\"{DynamicResource ConsoleVisualSurfaceStrongBrush}\"",shell);Assert.Contains("Background\" Value=\"{DynamicResource ConsoleVisualSurfaceBrush}\"",styles);
        Assert.Contains("ConsoleVisualSurfaceStrongBrush",styles);
    }

    [Fact] public void OriginalAudioPackChangedAndUsesSixVoiceRapidInputProtection()
    {
        var generator=File.ReadAllText(Path.Combine(Codigo,"scripts","generate-v0411-console-audio.ps1"));
        Assert.DoesNotContain("http",generator,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("PS5",generator,StringComparison.OrdinalIgnoreCase);
        var service=AppFile(Path.Combine("Services","ConsoleAmbientSound.cs"));
        Assert.Contains("MoveVoiceCount=5",service);Assert.Contains("ActionVoiceCount=2",service);Assert.Contains("sound==ConsoleUiSound.Move)return true",service);Assert.Contains("AudioCache\",\"v0.4.12",service);
        var audio=Path.Combine(Codigo,"Assets","Console","Audio");var hashes=new[]{"navigation.wav","accept.wav","back.wav","ambient-loop.wav"}.Select(name=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audio,name))))).ToArray();
        Assert.Equal(4,hashes.Distinct().Count());
    }

    [Fact] public void PrimaryLayoutFallbackAndInputContractsRemainConnected()
    {
        var details=AppFile("ConsoleGameDetails.xaml");var shell=AppFile("ConsoleShellView.xaml");var resolver=AppFile(Path.Combine("Services","LibraryImageResolver.cs"));
        Assert.Contains("Text=\"{Binding PlayActionText}\"",details);Assert.Contains("Content=\"•••\"",details);Assert.Contains("GameActionsOverlay",shell);
        Assert.Contains("DefaultImage.Value",resolver);Assert.Contains("imagen prácticamente blanca",resolver);Assert.Contains("FileShare.ReadWrite|FileShare.Delete",resolver);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
