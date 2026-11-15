using System.Security.Cryptography;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsolePolishV048Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact] public void DownFromCardAndUpFromEveryActionKeepTheRequiredFocusMatrix()
    {
        var navigator=new ConsoleFocusNavigator();
        Assert.True(navigator.Move(ConsoleAction.Down));Assert.Equal(FocusedConsoleElement.ActionPlay,navigator.FocusedElement);
        Assert.True(navigator.Move(ConsoleAction.Right));Assert.Equal(FocusedConsoleElement.ActionMore,navigator.FocusedElement);
        Assert.True(navigator.Move(ConsoleAction.Right));Assert.Equal(FocusedConsoleElement.ActionPlay,navigator.FocusedElement);
        Assert.True(navigator.Move(ConsoleAction.Up));Assert.Equal(FocusedConsoleElement.GameCarousel,navigator.FocusedElement);
        navigator.Move(ConsoleAction.Down);navigator.Move(ConsoleAction.Right);Assert.True(navigator.Move(ConsoleAction.Up));Assert.Equal(FocusedConsoleElement.GameCarousel,navigator.FocusedElement);
    }

    [Fact] public void ActionPanelStaysVisibleWhileActionsHaveFocus()
    {
        var shell=AppFile("ConsoleShellView.xaml");var viewModel=AppFile("ConsoleShellViewModel.cs");
        Assert.Contains("Visibility=\"{Binding IsGameDetailsVisible,Converter={StaticResource Visible}}\"",shell);
        Assert.Contains("FocusedConsoleElement.ActionPlay or FocusedConsoleElement.ActionMore",viewModel);
    }

    [Fact] public void CarouselUsesAFramelessTemplateWithoutNativeFocusGuide()
    {
        var shell=AppFile("ConsoleShellView.xaml");var styles=AppFile("ConsoleStyles.xaml");
        Assert.Contains("Style=\"{StaticResource ConsoleCarouselList}\"",shell);Assert.DoesNotContain("Style=\"{x:Null}\"",shell);
        Assert.Contains("x:Key=\"ConsoleCarouselList\"",styles);Assert.Contains("FocusVisualStyle\" Value=\"{x:Null}",styles);
        Assert.DoesNotContain("StrokeDashArray",shell+styles,StringComparison.OrdinalIgnoreCase);
    }

    [Fact] public void TopBarAndCompactLegendUseSafeDimensions()
    {
        var top=AppFile("ConsoleTopBar.xaml");var command=AppFile("ConsoleCommandBar.xaml");var styles=AppFile("ConsoleStyles.xaml");
        Assert.Contains("FontSize=\"{DynamicResource ConsoleFontClock}\"",top);Assert.DoesNotContain("MinWidth=\"180\"",top);
        Assert.Contains("Width=\"76\"",styles);Assert.Contains("ClipToBounds\" Value=\"False\"",styles);
        Assert.Contains("Height=\"{DynamicResource ConsoleControlCompactHeight}\"",command);Assert.Contains("ControllerAcceptGlyph",command);Assert.Contains("<WrapPanel HorizontalAlignment=\"Center\"",command);Assert.Contains("ClipToBounds=\"False\"",command);
    }

    [Fact] public void NewOriginalSoundsAreShortDistinctAndUseControlledPooling()
    {
        var audio=Path.Combine(Codigo,"Assets","Console","Audio");
        var files=new[]{"navigation.wav","accept.wav","back.wav"};var hashes=files.Select(file=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audio,file))))).ToArray();
        Assert.Equal(3,hashes.Distinct().Count());Assert.InRange(new FileInfo(Path.Combine(audio,"navigation.wav")).Length,5_000,20_000);
        Assert.True(new FileInfo(Path.Combine(audio,"accept.wav")).Length>new FileInfo(Path.Combine(audio,"navigation.wav")).Length);
        Assert.InRange(new FileInfo(Path.Combine(audio,"back.wav")).Length,20_000,40_000);
        var service=AppFile(Path.Combine("Services","ConsoleAmbientSound.cs"));
        Assert.Contains("MoveVoiceCount=5",service);Assert.Contains("ActionVoiceCount=2",service);Assert.Contains("sound==ConsoleUiSound.Move)return true",service);Assert.Contains("AudioCache\",\"v0.4.12",service);
    }

    [Fact] public void DeviceNoticeRemainsReadableAndThenExpires()
    {
        var viewModel=AppFile("ConsoleShellViewModel.cs");Assert.Contains("delay=message.EndsWith",viewModel);Assert.Contains("?5800:3800",viewModel);Assert.Contains("Task.Delay(delay,token)",viewModel);Assert.Contains("InputDeviceNotice=\"\"",viewModel);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
