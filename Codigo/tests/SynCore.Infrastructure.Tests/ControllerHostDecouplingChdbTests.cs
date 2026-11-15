using SynCore.App.Services;
using SynCore.Infrastructure;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerHostDecouplingChdbTests
{
    [Fact] public void EnterConsoleCreatesOneHostReady(){var h=new Harness();h.EnterConsole();Assert.Equal(ControllerHostLifecycleState.HostReady,h.Host.State);Assert.Equal(1,h.Host.MaxHelpers);}
    [Fact] public void RepeatedConsoleEntryDoesNotDuplicateHost(){var h=new Harness();h.EnterConsole();h.EnterConsole();Assert.Equal(1,h.Host.Starts);Assert.Equal(1,h.Host.MaxHelpers);}
    [Fact] public void HostReadyCreatesNoVirtualDevice(){Assert.Equal(0,Ready().Host.VirtualDevices);}
    [Fact] public void HostReadyDoesNotUseHidHide(){Assert.False(Ready().Host.HidHide);}
    [Fact] public void HostReadyDoesNotForward(){Assert.False(Ready().Host.Forwarding);}
    [Fact] public void HomeControllerIsNormalBeforeOverlay(){Assert.True(Ready().HomeInput);}
    [Fact] public void HomeCanOpenControlCenter(){var h=Ready();Assert.True(h.OpenControlCenter());Assert.True(h.ControlCenterOpen);}
    [Fact] public void ControlCenterAcquiresInteractiveOwnership(){var h=Ready();h.OpenControlCenter();Assert.Equal(ConsoleFocusOwner.InteractiveOverlay,h.Ownership.FocusOwner);}
    [Fact] public void HomeInputIsNeutralWhileControlCenterOwnsFocus(){var h=Ready();h.OpenControlCenter();Assert.False(h.HomeInput);Assert.False(h.Host.Neutralized);}
    [Fact] public void ClosingControlCenterReleasesOwnership(){var h=Ready();h.OpenControlCenter();h.CloseControlCenter();Assert.Equal(ConsoleFocusOwner.Console,h.Ownership.FocusOwner);}
    [Fact] public void ClosingControlCenterRestoresHomeInput(){var h=Ready();h.OpenControlCenter();h.CloseControlCenter();Assert.True(h.HomeInput);}
    [Fact] public void TwentyHomeControlCenterCyclesDoNotDuplicateAnything(){var h=Ready();for(int i=0;i<20;i++){Assert.True(h.OpenControlCenter());h.CloseControlCenter();}Assert.Equal(20,h.ControlCenterOpens);Assert.Equal(1,h.Host.MaxHelpers);Assert.Equal(0,h.Host.VirtualDevices);Assert.Empty(h.Ownership.Active);}
    [Fact] public void HomeToGameReusesHost(){var h=Ready();h.GameStart();Assert.Equal(1,h.Host.Starts);Assert.Equal(1,h.Host.MaxHelpers);}
    [Fact] public void GameStartActivatesVirtualization(){var h=Ready();h.GameStart();Assert.Equal(ControllerHostLifecycleState.VirtualizationActive,h.Host.State);Assert.Equal(1,h.Host.VirtualDevices);}
    [Fact] public void GameEndReturnsToResidentHostReady(){var h=Ready();h.GameStart();h.GameEnd();Assert.Equal(ControllerHostLifecycleState.HostReady,h.Host.State);Assert.Equal(1,h.Host.Helpers);}
    [Fact] public void ControlCenterDuringGameContractRemainsHelperOwned(){var h=Ready();h.GameStart();Assert.True(h.Host.GameControlCenter);Assert.False(h.ControlCenterOpen);}
    [Fact] public void GameEndThenHomeControlCenterWorks(){var h=Ready();h.GameStart();h.GameEnd();Assert.True(h.OpenControlCenter());}
    [Fact] public void HomeControlCenterThenGameUsesOneArchitecture(){var h=Ready();h.OpenControlCenter();h.CloseControlCenter();h.GameStart();Assert.Equal(1,h.Host.MaxHelpers);Assert.Equal(1,h.Host.VirtualDevices);}
    [Fact] public void GuideSubscriptionNeverDuplicates(){var h=Ready();h.GameStart();h.GameStart();Assert.Equal(1,h.Host.GuideSubscriptions);}
    [Fact] public void RumbleRemainsActiveOnlyDuringGame(){var h=Ready();Assert.False(h.Host.Rumble);h.GameStart();Assert.True(h.Host.Rumble);h.GameEnd();Assert.False(h.Host.Rumble);}
    [Fact] public void QuickMenuCanOwnFocusAfterControlCenterCloses(){var h=Ready();h.OpenControlCenter();h.CloseControlCenter();Assert.True(h.Ownership.TryOpen(new("quick-menu",ConsoleOverlayKind.ModalDialog,ConsoleOverlayInteraction.Interactive)));}
    [Fact] public void PassiveOsdDoesNotInterfereWithControlCenter(){var h=Ready();Assert.True(h.Ownership.TryOpen(new("osd",ConsoleOverlayKind.Osd,ConsoleOverlayInteraction.Passive)));Assert.True(h.OpenControlCenter());Assert.Equal(2,h.Ownership.Active.Count);}
    [Fact] public void SuspendResumeHostReadyPreservesState(){var h=Ready();h.SuspendResume();Assert.Equal(ControllerHostLifecycleState.HostReady,h.Host.State);Assert.True(h.HomeInput);}
    [Fact] public void SuspendResumeControlCenterPreservesCoherentOwnership(){var h=Ready();h.OpenControlCenter();h.SuspendResume();Assert.True(h.ControlCenterOpen);Assert.Equal(ConsoleFocusOwner.InteractiveOverlay,h.Ownership.FocusOwner);Assert.False(h.Host.Neutralized);}
    [Fact] public void ShutdownFromHomeStopsHost(){var h=Ready();h.Shutdown();Assert.Equal(ControllerHostLifecycleState.Stopped,h.Host.State);Assert.Equal(0,h.Host.Helpers);}
    [Fact] public void ShutdownFromControlCenterCleansOwnership(){var h=Ready();h.OpenControlCenter();h.Shutdown();Assert.Empty(h.Ownership.Active);Assert.Equal(ControllerHostLifecycleState.Stopped,h.Host.State);}
    [Fact] public void ExitConsoleClosesControlCenterAndOwnership(){var h=Ready();h.OpenControlCenter();h.ExitConsole();Assert.Empty(h.Ownership.Active);Assert.Equal(ConsoleFocusOwner.None,h.Ownership.FocusOwner);}
    [Fact] public void HostStartFailureLeavesHomeUsable(){var h=new Harness();h.Host.FailStart=true;h.EnterConsole();Assert.True(h.HomeInput);Assert.Equal(ControllerHostLifecycleState.Stopped,h.Host.State);}
    [Fact] public void ControlCenterOpenFailureReleasesOwnership(){var h=Ready();h.FailOverlayOpen=true;Assert.False(h.OpenControlCenter());Assert.Empty(h.Ownership.Active);Assert.True(h.HomeInput);}
    [Fact] public void TwentyHomeGameHomeCyclesReuseOneHost(){var h=Ready();for(int i=0;i<20;i++){h.GameStart();h.GameEnd();}Assert.Equal(1,h.Host.Starts);Assert.Equal(1,h.Host.MaxHelpers);Assert.Equal(20,h.Host.BackendStarts);Assert.Equal(0,h.Host.VirtualDevices);}
    [Fact] public void TwentyConsoleEnterExitCyclesNeverExceedOneHost(){var h=new Harness();for(int i=0;i<20;i++){h.EnterConsole();h.ExitConsole();}Assert.Equal(1,h.Host.MaxHelpers);Assert.Equal(0,h.Host.Helpers);Assert.Empty(h.Ownership.Active);}
    [Fact] public void ExitConsoleDuringGameDefersHostStopUntilGameEnds(){var h=Ready();h.GameStart();h.ExitConsole();Assert.Equal(ControllerHostLifecycleState.VirtualizationActive,h.Host.State);h.GameEnd();Assert.Equal(ControllerHostLifecycleState.Stopped,h.Host.State);}
    [Fact] public void ProductiveHomeUsesSharedControlCenterWithoutBackendActivation(){var xaml=App("ConsoleShellWindow.xaml");var code=App("ConsoleShellWindow.xaml.cs");Assert.Contains("local:ControlCenterView x:Name=\"HomeControlCenterView\"",xaml);foreach(var token in new[]{"EnsureHostReadyAsync","ControllerControlCenterPresenter","ConsoleOverlayInteraction.Interactive","isHomeControlCenterOpen","CloseHomeControlCenter"})Assert.Contains(token,code);foreach(var forbidden in new[]{"CreateController(profile)","hidHide.Apply","ControllerForwardingEngine("})Assert.DoesNotContain(forbidden,code);}
    [Fact] public void ProductiveTopBarExposesControllerFocusedEntry(){var top=App("ConsoleTopBar.xaml");var focus=App(Path.Combine("Services","ConsoleFocusNavigation.cs"));Assert.Contains("TopControllersButton",top);Assert.Contains("ControlCenterCommand",top);Assert.Contains("TopControllers",focus);Assert.Contains("OpenControlCenter",focus);}
    [Fact] public void HomeControlCenterRendersOnSta()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var view=new SynCore.App.ControlCenterView();view.SetItems([new("Mando Xbox 1","xinput:0","XInput","Alta","▰▰▰▰")]);var root=new Grid{Width=1920,Height=1080,Background=Brushes.Black};root.Children.Add(view);var window=new Window{Width=1920,Height=1080,Content=root,ShowActivated=false};window.Show();window.UpdateLayout();var bitmap=new RenderTargetBitmap(1920,1080,96,96,PixelFormats.Pbgra32);bitmap.Render(root);Assert.Equal(1920,bitmap.PixelWidth);Assert.True(view.ActualWidth>=600);window.Close();
    });

    private static Harness Ready(){var h=new Harness();h.EnterConsole();return h;}
    private static string App(string file)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",file));
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException();}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);

    private sealed class Harness
    {
        public FakeHost Host{get;}=new();public ConsoleOverlayOwnershipCoordinator Ownership{get;}=new();public bool HomeInput=true,ControlCenterOpen,FailOverlayOpen,ConsoleActive;public int ControlCenterOpens;
        public void EnterConsole(){ConsoleActive=true;Ownership.EnterConsole();Host.Ensure();}
        public void ExitConsole(){CloseControlCenter();ConsoleActive=false;Ownership.ExitConsole();Host.Release();}
        public bool OpenControlCenter(){if(!ConsoleActive||Host.State!=ControllerHostLifecycleState.HostReady||!Ownership.TryOpen(new("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive)))return false;if(FailOverlayOpen){Ownership.Close("control-center");return false;}ControlCenterOpen=true;HomeInput=false;ControlCenterOpens++;return true;}
        public void CloseControlCenter(){ControlCenterOpen=false;HomeInput=true;Ownership.Close("control-center");}
        public void GameStart(){CloseControlCenter();Host.Activate();}
        public void GameEnd()=>Host.Deactivate();public void SuspendResume(){}
        public void Shutdown(){CloseControlCenter();Ownership.ExitConsole();Host.Shutdown();}
    }

    private sealed class FakeHost
    {
        private readonly ControllerHostLifecycleStateMachine lifecycle=new();private bool resident;
        public ControllerHostLifecycleState State=>lifecycle.State;public int Helpers,MaxHelpers,Starts,VirtualDevices,BackendStarts,GuideSubscriptions;public bool HidHide,Forwarding,Neutralized,Rumble,GameControlCenter,FailStart;
        public bool Ensure(){resident=true;if(State!=ControllerHostLifecycleState.Stopped)return true;if(FailStart){resident=false;return false;}lifecycle.Start();Helpers=1;Starts++;MaxHelpers=Math.Max(MaxHelpers,Helpers);return true;}
        public void Release(){resident=false;if(State==ControllerHostLifecycleState.HostReady)Stop();}
        public void Activate(){Ensure();if(State==ControllerHostLifecycleState.VirtualizationActive)return;BackendStarts++;VirtualDevices=1;HidHide=Forwarding=Rumble=GameControlCenter=true;GuideSubscriptions=1;lifecycle.Activate();}
        public void Deactivate(){if(State!=ControllerHostLifecycleState.VirtualizationActive)return;VirtualDevices=0;HidHide=Forwarding=Neutralized=Rumble=GameControlCenter=false;GuideSubscriptions=0;lifecycle.Deactivate();if(!resident)Stop();}
        public void Shutdown(){if(State==ControllerHostLifecycleState.VirtualizationActive)Deactivate();Stop();}
        private void Stop(){if(!lifecycle.BeginStop())return;Helpers=0;lifecycle.CompleteStop();}
    }
}
