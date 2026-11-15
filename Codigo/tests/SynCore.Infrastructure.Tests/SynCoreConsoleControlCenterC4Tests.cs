using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreConsoleControlCenterC4Tests
{
    [Fact] public void ControlCenterUsesDedicatedSynCoreXamlAndTheExistingTelemetryContract()
    {
        var view=AppFile("ControlCenterView.xaml");var code=AppFile("ControlCenterView.xaml.cs");var host=SourceFile("SynCore.ControllerVirtualization","ControllerVirtualizationHost.cs");
        foreach(var value in new[]{"SynCore.Console.ControlCenter","SynCore.Console.TelemetryItem","ConsoleVisualTokens.xaml","x:Name=\"ControllerRows\"","Name","ConnectionIcon","Battery","x:Name=\"EmptyState\""})Assert.Contains(value,view);
        foreach(var value in new[]{"SetItems","ControllerRows.ItemsSource=controllerItems.Select","controllerItems.Count==0"})Assert.Contains(value,code);
        foreach(var value in new[]{"Content=controlCenter","controlCenter.SetItems(controllers.Items)","ControlCenterWindowLayout.Configure(this,controlCenter,overlayWorkArea)","AllowsTransparency=true","Background=Brushes.Transparent","Topmost=true","ShowInTaskbar=false"})Assert.Contains(value,host);
        Assert.DoesNotContain("CONTROL CENTER TEST\",FontSize",host);Assert.DoesNotContain("controllerRows.Children",host);
    }

    [Fact] public void OwnershipGuideNeutralizationForwardingAndSessionContractsAreUnchanged()
    {
        var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();var overlay=new ConsoleOverlayRegistration("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive);Assert.True(ownership.TryOpen(overlay));Assert.True(ownership.TryOpen(overlay));Assert.Single(ownership.Active);Assert.Equal(ConsoleFocusOwner.InteractiveOverlay,ownership.FocusOwner);Assert.True(ownership.Close(overlay.Id));Assert.Equal(ConsoleFocusOwner.Console,ownership.FocusOwner);
        var host=SourceFile("SynCore.ControllerVirtualization","ControllerVirtualizationHost.cs");foreach(var value in new[]{"ToggleFromGuide","setNeutralized(true)","controllers.Open()","ShowCount++","Activate()","setNeutralized(false)","controllers.Close()","Hide();HideCount++","ResumeForwardingFailSafe","CloseForSessionEnd","callbackRegistered()"})Assert.Contains(value,host);
        var presenter=AppFile(Path.Combine("Services","ControllerControlCenter.cs"));foreach(var value in new[]{"ConsoleOverlayKind.ControlCenter","ConsoleOverlayInteraction.Interactive","TimeSpan.FromSeconds(1)","ownership?.Close(\"control-center\")"})Assert.Contains(value,presenter);
    }

    [Fact] public void ControlCenterRendersOnStaWithSyntheticControllersAndTvScaling()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var view=new ControlCenterView();var items=new[]{new ControllerControlCenterItem("Mando Xbox 1","physical:0","Bluetooth","Alta","▰▰▰▰"),new ControllerControlCenterItem("Mando Xbox 2","physical:1","USB","Baja","▰▰▱▱")};view.SetItems(items);
        var window=new Window{Width=760,Content=view,SizeToContent=SizeToContent.Height,ShowActivated=false,WindowStyle=WindowStyle.None};window.Show();window.UpdateLayout();Assert.Equal(2,view.ItemCount);Assert.True(view.HasControllerSection);Assert.NotNull(view.FindName("ControlCenterSurface"));Assert.Equal(Visibility.Collapsed,Assert.IsType<TextBlock>(view.FindName("EmptyState")).Visibility);
        foreach(var scale in new[]{1d,4d/3d,2d}){view.LayoutTransform=new System.Windows.Media.ScaleTransform(scale,scale);window.UpdateLayout();Assert.True(view.ActualWidth>=600);Assert.True(view.ActualHeight>200);}
        view.LayoutTransform=System.Windows.Media.Transform.Identity;view.SetItems([]);window.UpdateLayout();Assert.Equal(Visibility.Visible,Assert.IsType<TextBlock>(view.FindName("EmptyState")).Visibility);window.Close();
    });

        private static string AppFile(string name)=>File.ReadAllText(Path.Combine(AppRoot(),name));
    private static string SourceFile(string project,string name)=>File.ReadAllText(Path.Combine(AppRoot(),"..",project,name));
    private static string AppRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
    private static string RunGit(string arguments){var root=Path.GetFullPath(Path.Combine(AppRoot(),"..",".."));var start=new System.Diagnostics.ProcessStartInfo("git",arguments){WorkingDirectory=root,RedirectStandardOutput=true,UseShellExecute=false};using var process=System.Diagnostics.Process.Start(start)!;var output=process.StandardOutput.ReadToEnd();process.WaitForExit();return output;}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
}
