using System.Windows;
using SynCore.App;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class PerformanceStateRegressionTests
{
    [Theory][InlineData("Progman",true)][InlineData("WorkerW",true)][InlineData("Shell_TrayWnd",true)][InlineData("Chrome_WidgetWin_1",false)][InlineData("CabinetWClass",false)]
    public void ReturnOnlyAutomaticallyActivatesFromDesktop(string windowClass,bool expected)=>Assert.Equal(expected,ConsoleShellWindow.IsReturnDesktopClass(windowClass));
    [Fact]public void UnverifiedFpsBackendRejectsInsteadOfSimulatingApplication()
    {
        var backend=new WindowsGameRateBackend();Assert.Throws<InvalidOperationException>(()=>backend.SetFps(@"C:\Ficticio\Game.exe",60));Assert.Throws<InvalidOperationException>(()=>backend.ReadFps(@"C:\Ficticio\Game.exe"));
    }
    [Fact] public void OsdOnlyShowsConfirmedActiveDlss()
    {
        foreach(var phase in Enum.GetValues<Dlss5Phase>())
        {
            Assert.False(OsdOverlayViewModel.VerifiedDlss(new(phase,"",true,false)));
            Assert.Equal(phase==Dlss5Phase.Active,OsdOverlayViewModel.VerifiedDlss(new(phase,"",true,true)));
        }
        Assert.False(new OsdOverlayViewModel().ShowDlss);
    }
    [Fact] public void FrequencyConfirmationReceivesControllerFocusAndAccept()=>WpfTestHost.Run(async()=>
    {
        var view=new ControlCenterView();var host=new Window{Content=view,ShowInTaskbar=false,Left=-10000};string? key=null;
        view.Configure(command=>{key=command.Key;return Task.CompletedTask;});
        var state=new ControlCenterQuickSnapshot(false,false,false,false,false,false,false,true,42,DateTimeOffset.UtcNow,"Ficticio","240 Hz",Rates:new(Frequencies:[60,240],Hz:240));
        try
        {
            host.Show();view.SetQuickSnapshot(state);view.BeginNavigation();view.Navigate(ControlCenterNavigation.Down);view.Navigate(ControlCenterNavigation.Down);view.Navigate(ControlCenterNavigation.Accept);
            view.SetQuickSnapshot(state with{Rates=state.Rates! with{Hz=60,ConfirmHz=true}});
            Assert.Equal("frequency-revert",view.FocusedQuickKey);Assert.Equal("Cancelar",(System.Windows.Input.Keyboard.FocusedElement as System.Windows.Controls.Button)?.Content);
            var cancel=(System.Windows.Controls.Button)System.Windows.Input.Keyboard.FocusedElement;cancel.ApplyTemplate();var border=(System.Windows.Controls.Border)cancel.Template.FindName("HzBorder",cancel);Assert.Equal(new Thickness(2),border.BorderThickness);Assert.Same(cancel.BorderBrush,border.BorderBrush);Assert.Same(view.FindResource("ConsoleVisualFocusBrush"),border.BorderBrush);view.BeginNavigation();Assert.Equal("frequency-revert",view.FocusedQuickKey);view.Navigate(ControlCenterNavigation.Accept);Assert.Equal("frequency-revert",key);view.Navigate(ControlCenterNavigation.Left);view.Navigate(ControlCenterNavigation.Accept);Assert.Equal("frequency-revert",key);view.Navigate(ControlCenterNavigation.Back);Assert.Equal("frequency-revert",key);view.Navigate(ControlCenterNavigation.Right);Assert.Equal("frequency-confirm",view.FocusedQuickKey);view.Navigate(ControlCenterNavigation.Accept);Assert.Equal("frequency-confirm",key);
            view.SetQuickSnapshot(state);Assert.Equal("frequency",view.FocusedQuickKey);
            await Task.CompletedTask;
        }finally{host.Close();}
    });
}
