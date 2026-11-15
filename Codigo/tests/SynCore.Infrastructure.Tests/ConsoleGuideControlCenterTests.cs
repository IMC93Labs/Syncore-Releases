using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ConsoleGuideControlCenterTests
{
    [Theory][InlineData(true,false)][InlineData(false,false)][InlineData(true,true)]
    public void LibraryIsNavigableWhileLocalProtectionIsPendingWithoutAllowingSameGameMutations(bool verified,bool launchIndependentGame)=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();shell.Preferences.AmbientMusic=false;shell.Preferences.InterfaceSounds=false;shell.Preferences.InterfaceVibration=false;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();var game=new Game{Name="Pending local copy"};var independent=new Game{Name="Independent game"};source.LibraryGames.Add(new LibraryGameItem(game,new GameInstallation{GameId=game.Id,IsInstalled=true}));source.LibraryGames.Add(new LibraryGameItem(independent,new GameInstallation{GameId=independent.Id,IsInstalled=true}));
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var protection=(ProtectedGameLaunchCoordinator)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ProtectedGameLaunchCoordinator));
        var durable=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(ProtectedGameLaunchCoordinator).GetField("localSaveWaiters",flags)!.SetValue(protection,new System.Collections.Concurrent.ConcurrentDictionary<Guid,TaskCompletionSource<bool>>([new(game.Id,durable)]));
        typeof(MainViewModel).GetField("protectedLauncher",flags)!.SetValue(source,protection);
        var gamepad=new SimulatedGamepadInputProvider();gamepad.SetConnected(true);var launches=0;
        var window=new ConsoleShellWindow(source,shell,new ConsoleNavigationService(),new ConsoleInputService(),gamepad,new AppPaths(true,explicitDataRoot:Path.Combine(Path.GetTempPath(),"pending-return-"+Guid.NewGuid())),_=>launches++,()=>{},()=>{},()=>{},new ConsoleMonitorBounds(-8000,0,-6080,1080),new ConsoleOverlayOwnershipCoordinator(),new GuideHost(),gameWindowActivation:new SuccessfulGameWindowActivation());
        try
        {
            window.Show();await window.WaitUntilUsableAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var session=new GameSession{GameId=game.Id,EndUtc=DateTimeOffset.UtcNow,Status=GameSessionStatus.Completed,CompletedNormally=true};
            var tracker=(ConsoleGameReturnTracker)typeof(ConsoleShellWindow).GetField("gameReturn",flags)!.GetValue(window)!;tracker.Begin(game.Id);tracker.Confirm(game.Id,session.Id);
            var flow=(ConsoleLaunchFlowState)typeof(ConsoleShellWindow).GetField("launchFlow",flags)!.GetValue(window)!;flow.Begin(game.Id);flow.Confirm(game.Id,session.Id);flow.Running(game.Id,session.Id);
            typeof(ConsoleShellWindow).GetField("activeLaunchProtected",flags)!.SetValue(window,true);
            ((ConsoleShellView)window.FindName("ShellView")).IsEnabled=false;
            typeof(ConsoleShellWindow).GetMethod("Source_SessionCompleted",flags)!.Invoke(window,[null,session]);
            for(var i=0;i<100&&flow.Current!.Stage!=ConsoleLaunchStage.Saving;i++)await Task.Delay(20);
            await Task.Delay(100);
            Assert.False(durable.Task.IsCompleted);Assert.True(((ConsoleShellView)window.FindName("ShellView")).IsEnabled);Assert.True(window.ViewModel.IsLibrary);
            Assert.Contains("segundo plano",window.ViewModel.Notification);
            var selected=window.ViewModel.SelectedItem;gamepad.Press(ConsoleAction.Right);await Task.Delay(40);Assert.NotSame(selected,window.ViewModel.SelectedItem);
            typeof(ConsoleShellWindow).GetMethod("ViewModel_GameContextActionRequested",flags)!.Invoke(window,[ConsoleGameContextAction.Edit,source.LibraryGames[0]]);Assert.False(((ConsoleGameEditorOverlay)window.FindName("ConsoleEditor")).IsOpen);
            typeof(ConsoleShellWindow).GetMethod("PlaySelected",flags)!.Invoke(window,[source.LibraryGames[0]]);await Task.Delay(20);Assert.Equal(0,launches);
            if(launchIndependentGame)
            {
                typeof(ConsoleShellWindow).GetMethod("PlaySelected",flags)!.Invoke(window,[source.LibraryGames[1]]);await Task.Delay(60);Assert.Equal(1,launches);
                durable.SetResult(verified);await Task.Delay(100);
                Assert.Equal(source.LibraryGames[1].Game.Id,flow.Current!.GameId);Assert.Equal(ConsoleLaunchStage.Launching,flow.Current.Stage);
                Assert.False(((ConsoleShellView)window.FindName("ShellView")).IsEnabled);return;
            }
            durable.SetResult(verified);
            for(var i=0;i<100&&flow.Current!.Stage!=ConsoleLaunchStage.Returned;i++)await Task.Delay(20);
            Assert.Equal(ConsoleLaunchStage.Returned,flow.Current!.Stage);Assert.True(((ConsoleShellView)window.FindName("ShellView")).IsEnabled);
            Assert.Contains(verified?"protegida localmente":"necesita atención",window.ViewModel.Notification);
        }
        finally{durable.TrySetResult(false);window.Close();}
    });
    [Fact] public void ConsoleRemainsComposedBehindRendererWithoutActivationOrWindowRecreation()=>WpfTestHost.Run(async()=>
    {
        var console=new Window{Width=400,Height=240,Left=-8000,ShowActivated=false,ShowInTaskbar=false};
        var renderer=new Window{Width=400,Height=240,Left=-8000,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            console.Show();renderer.Show();await console.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.Render);
            var handle=new WindowInteropHelper(console).Handle;var rendererHandle=new WindowInteropHelper(renderer).Handle;var presentation=HwndSource.FromHwnd(handle)!;var root=presentation.RootVisual;var foreground=GetForegroundWindow();
            var service=new GameWindowActivationService(new RendererWindowPlatform(renderer));
            Assert.True(service.PlaceConsoleBehindGame(handle,()=>Environment.ProcessId));Assert.True(console.IsVisible);Assert.False(console.Topmost);Assert.Equal(rendererHandle,GetWindow(handle,3));Assert.Equal(foreground,GetForegroundWindow());
            renderer.Close();Assert.True(console.IsVisible);Assert.Same(presentation,HwndSource.FromHwnd(handle));Assert.Same(root,presentation.RootVisual);Assert.Equal(RenderMode.Default,presentation.CompositionTarget!.RenderMode);
            Assert.False(service.PlaceConsoleBehindGame(handle,()=>Environment.ProcessId));
        }
        finally{console.Close();if(renderer.IsLoaded)renderer.Close();}
    });
    [Fact] public void NormalHideShowPreservesWindowContentAndTextSelectionWithoutChangingRenderMode()=>WpfTestHost.Run(async()=>
    {
        var input=new System.Windows.Controls.TextBox{Text="Same library selection"};
        var window=new Window{Width=400,Height=240,Left=-8000,Top=0,ShowActivated=false,ShowInTaskbar=false,Content=input};
        try
        {
            window.Show();await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
            var handle=new WindowInteropHelper(window).Handle;var source=HwndSource.FromHwnd(handle)!;var root=source.RootVisual;
            input.Focus();input.Select(5,7);
            for(int i=0;i<3;i++)
            {
                window.Hide();Assert.False(window.IsVisible);
                ConsoleFullscreenWindow.Apply(window,new ConsoleMonitorBounds(-8000,0,-7600,240));window.Show();input.Focus();
                await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
                Assert.True(window.IsVisible);Assert.Equal(RenderMode.Default,source.CompositionTarget!.RenderMode);
                Assert.Same(source,HwndSource.FromHwnd(handle));Assert.Same(root,source.RootVisual);Assert.Same(input,window.Content);
                Assert.Same(input,System.Windows.Input.Keyboard.FocusedElement);Assert.Equal(5,input.SelectionStart);Assert.Equal(7,input.SelectionLength);
            }
        }
        finally{window.Close();}
    });
    [Theory][InlineData(false,false,false)][InlineData(true,true,false)][InlineData(true,false,false)][InlineData(true,true,true)] public void GameReturnRestoresLogicalStateOnlyAfterBackendRestoreAndGuideStillWorks(bool completedNormally,bool rendererExited,bool windowClosedFirst)=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();shell.Preferences.AmbientMusic=false;shell.Preferences.InterfaceSounds=false;shell.Preferences.InterfaceVibration=false;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();var game=new Game{Name="Return regression"};source.LibraryGames.Add(new LibraryGameItem(game,null));
        var host=new GuideHost{Restoration=new(TaskCreationOptions.RunContinuationsAsynchronously)};var gamepad=new SimulatedGamepadInputProvider();gamepad.SetConnected(true);
        var renderer=new Window{Width=400,Height=240,Left=-8000,Top=0,ShowActivated=false,ShowInTaskbar=false};
        var external=new Window{Width=300,Height=200,Left=-8000,ShowInTaskbar=false};
        var activation=new SuccessfulGameWindowActivation(windowClosedFirst?new GameWindowActivationService(new RendererWindowPlatform(renderer),retryDelay:TimeSpan.FromMilliseconds(10)):null,windowClosedFirst?renderer:null);
        var window=new ConsoleShellWindow(source,shell,new ConsoleNavigationService(),new ConsoleInputService(),gamepad,new AppPaths(true,explicitDataRoot:Path.Combine(Path.GetTempPath(),"guide-return-ui-"+Guid.NewGuid())),_=>{},()=>{},()=>{},()=>{},new ConsoleMonitorBounds(-8000,0,-6080,1080),new ConsoleOverlayOwnershipCoordinator(),host,gameWindowActivation:activation);
        try
        {
            window.Show();await window.WaitUntilUsableAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var handle=new WindowInteropHelper(window).Handle;var presentationSource=HwndSource.FromHwnd(handle)!;
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;var session=new GameSession{GameId=game.Id,EndUtc=DateTimeOffset.UtcNow,Status=GameSessionStatus.Completed,CompletedNormally=completedNormally,EndReason=completedNormally?"ProcessExited":"TrackingLost",TrackedProcessId=rendererExited?int.MaxValue:Environment.ProcessId};
            if(windowClosedFirst){renderer.Show();typeof(MainViewModel).GetProperty(nameof(MainViewModel.ActiveSession))!.SetValue(source,new GameSession{Id=session.Id,GameId=game.Id,TrackedProcessId=Environment.ProcessId});}
            var tracker=(ConsoleGameReturnTracker)typeof(ConsoleShellWindow).GetField("gameReturn",flags)!.GetValue(window)!;tracker.Begin(game.Id);
            var flow=(ConsoleLaunchFlowState)typeof(ConsoleShellWindow).GetField("launchFlow",flags)!.GetValue(window)!;flow.Begin(game.Id);
            var hidden=0;presentationSource.AddHook((IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)=>{if(message==0x0018&&wParam==IntPtr.Zero)hidden++;return IntPtr.Zero;});
            typeof(ConsoleShellWindow).GetMethod("ShowLaunchTransition",flags)!.Invoke(window,[source.LibraryGames[0]]);
            activation.OnFollow=()=>{Assert.Equal(Visibility.Visible,((FrameworkElement)window.FindName("LaunchTransitionOverlay")).Visibility);var arcade=(LaunchExperienceView)window.FindName("LaunchPresentation");Assert.False(arcade.IsRunning);Assert.Null(arcade.Engine);Assert.Null(((MiniArcadeSurface)arcade.FindName("Arena")).Engine);};
            activation.OnActivate=()=>Assert.Equal(Visibility.Visible,((FrameworkElement)window.FindName("LaunchTransitionOverlay")).Visibility);
            window.ConfirmConsoleLaunch(game.Id,session.Id,"renderer.exe");await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
            Assert.Equal(1,activation.Calls);Assert.Equal(1,activation.FollowCalls);Assert.Equal(ConsoleLaunchStage.Running,flow.Current!.Stage);Assert.True(window.IsVisible);Assert.False(window.Topmost);Assert.Equal(0,hidden);Assert.False(((ConsoleShellView)window.FindName("ShellView")).IsEnabled);
            if(windowClosedFirst)Assert.Equal(new WindowInteropHelper(renderer).Handle,GetWindow(handle,3));
            Assert.True(GetWindowRect(handle,out var hiddenBounds));Assert.Equal(-8000,hiddenBounds.Left);
            Assert.Same(presentationSource,HwndSource.FromHwnd(handle));
            if(windowClosedFirst)
            {
                renderer.Hide();await Task.Delay(50);Assert.True(window.IsVisible);Assert.False(host.WaitRequested);Assert.Equal(ConsoleLaunchStage.Running,flow.Current!.Stage);
                renderer.Show();renderer.Close();
                await Task.Delay(50);
                Assert.True(window.IsVisible);Assert.False(window.Topmost);Assert.Equal(ConsoleLaunchStage.Running,flow.Current!.Stage);Assert.False(host.WaitRequested);
                Assert.False((bool)typeof(ConsoleShellWindow).GetField("isLaunchTransitionVisible",flags)!.GetValue(window)!);
                gamepad.Press(ConsoleAction.Accept);await Task.Delay(30);Assert.Equal(ConsoleLaunchStage.Running,flow.Current!.Stage);Assert.False(host.WaitRequested);
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.ActiveSession))!.SetValue(source,null);
            }
            external.Show();external.Activate();await Task.Delay(30);var externalForeground=GetForegroundWindow();
            typeof(ConsoleShellWindow).GetMethod("Source_SessionCompleted",flags)!.Invoke(window,[null,session]);
            await Task.Delay(120);Assert.True(host.WaitRequested);Assert.True(window.IsVisible);Assert.False(window.Topmost);Assert.Equal(externalForeground,GetForegroundWindow());
            Assert.Equal(ConsoleLaunchStage.Returning,flow.Current!.Stage);
            Assert.True(((ConsoleShellView)window.FindName("ShellView")).IsEnabled);Assert.True(window.ViewModel.IsLibrary);
            Assert.False((bool)typeof(ConsoleShellWindow).GetField("isLaunchTransitionVisible",flags)!.GetValue(window)!);
            if(rendererExited){gamepad.Press(ConsoleAction.Accept);await Task.Delay(40);Assert.Equal(ConsoleLaunchStage.Returning,flow.Current!.Stage);}
            host.Restoration.SetResult(true);
            for(var i=0;i<100&&flow.Current!.Stage!=ConsoleLaunchStage.Returned;i++)await Task.Delay(20);
            await Task.Delay(120);Assert.True(window.IsVisible);Assert.Equal(1d,window.GetAnimationBaseValue(UIElement.OpacityProperty));Assert.InRange(window.Opacity,.84,1);Assert.True(window.ShowActivated);Assert.True(window.ViewModel.IsLibrary);Assert.False(window.Topmost);Assert.Equal(externalForeground,GetForegroundWindow());Assert.True(((ConsoleShellView)window.FindName("ShellView")).IsEnabled);
            Assert.Same(presentationSource,HwndSource.FromHwnd(handle));
            Assert.Equal(0,hidden);Assert.True(GetWindowRect(handle,out var returned));Assert.Equal(-8000,returned.Left);
            Assert.Equal(RenderMode.Default,presentationSource.CompositionTarget!.RenderMode);
            Assert.False((bool)typeof(ConsoleShellWindow).GetField("isLaunchTransitionVisible",flags)!.GetValue(window)!);
            Assert.Equal(Visibility.Collapsed,((FrameworkElement)window.FindName("LaunchTransitionOverlay")).Visibility);
            host.Press();await Task.Delay(60);Assert.Equal(Visibility.Visible,((FrameworkElement)window.FindName("HomeControlCenterOverlay")).Visibility);
            gamepad.Press(ConsoleAction.Back);await Task.Delay(60);Assert.Equal(Visibility.Collapsed,((FrameworkElement)window.FindName("HomeControlCenterOverlay")).Visibility);
            Assert.Equal(FocusedConsoleElement.GameCarousel,window.ViewModel.FocusedConsoleElement);
            typeof(ConsoleShellWindow).GetMethod("Window_Deactivated",flags)!.Invoke(window,[window,EventArgs.Empty]);Assert.False(window.Topmost);
            window.Hide();var desktop=new MainWindow(source,true);var shellState=new ShellSessionStateCoordinator();shellState.SetStable(ShellSessionState.ConsoleVisible);var coordinator=new MainWindowCoordinator(null!,null!,null!,null!,shellState);
            typeof(MainWindow).GetField("consoleWindow",flags)!.SetValue(desktop,window);typeof(MainWindowCoordinator).GetField("window",flags)!.SetValue(coordinator,desktop);
            try
            {
                await coordinator.ShowOrActivateAsync();Assert.True(window.IsVisible);Assert.True(window.Topmost);Assert.False(desktop.IsVisible);Assert.Equal(ShellSessionState.ConsoleVisible,shellState.State);
                window.Hide();await coordinator.HandleTrayLeftClickAsync();Assert.True(window.IsVisible);Assert.False(desktop.IsVisible);
                Assert.Equal(RenderMode.Default,presentationSource.CompositionTarget!.RenderMode);
                window.Hide();typeof(MainViewModel).GetProperty(nameof(MainViewModel.ActiveSession))!.SetValue(source,new GameSession{GameId=game.Id});await coordinator.ShowOrActivateAsync();Assert.False(window.IsVisible);Assert.False(desktop.IsVisible);typeof(MainViewModel).GetProperty(nameof(MainViewModel.ActiveSession))!.SetValue(source,null);
            }
            finally{desktop.Close();}
        }
        finally{host.Restoration.TrySetResult(true);window.Close();if(renderer.IsLoaded)renderer.Close();if(external.IsLoaded)external.Close();}
    });
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [DllImport("user32.dll")]private static extern IntPtr GetWindow(IntPtr window,uint command);
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)]private struct PaintRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetWindowRect(IntPtr window,out PaintRect rect);
    [Fact] public void GuideAndBackRestoreTheActualWindowSelectionAndFocus()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();shell.Preferences.AmbientMusic=false;shell.Preferences.InterfaceVibration=false;shell.Preferences.InterfaceSounds=false;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();var game=new Game{Name="Guide regression"};source.LibraryGames.Add(new LibraryGameItem(game,new GameInstallation{GameId=game.Id,IsInstalled=true}));
        var host=new GuideHost();var ownership=new ConsoleOverlayOwnershipCoordinator();var paths=new AppPaths(true,explicitDataRoot:Path.Combine(Path.GetTempPath(),"SynCore-Guide-test-"+Guid.NewGuid()));
        var gamepad=new SimulatedGamepadInputProvider();gamepad.SetConnected(true);
        var window=new ConsoleShellWindow(source,shell,new ConsoleNavigationService(),new ConsoleInputService(),gamepad,paths,_=>throw new InvalidOperationException(),()=>{},()=>{},()=>{},new ConsoleMonitorBounds(-8000,0,-6080,1080),ownership,host);
        try
        {
            window.Show();await window.WaitUntilUsableAsync().WaitAsync(TimeSpan.FromSeconds(15));window.ViewModel.Open(ConsoleView.Library);await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);var selected=window.ViewModel.SelectedItem;Assert.NotNull(selected);
            var overlay=(FrameworkElement)window.FindName("HomeControlCenterOverlay");
            foreach(var focus in new[]{FocusedConsoleElement.GameCarousel,FocusedConsoleElement.ActionPlay,FocusedConsoleElement.ActionMore})
            {
                window.ViewModel.SetFocus(focus);((ConsoleShellView)window.FindName("ShellView")).ApplyFocus(window.ViewModel);await Task.Delay(40);Assert.Equal(focus,window.ViewModel.FocusedConsoleElement);host.Press();await Task.Delay(40);Assert.Equal(Visibility.Visible,overlay.Visibility);Assert.True(window.ForceCursor);Assert.Same(System.Windows.Input.Cursors.None,window.Cursor);Assert.True(window.ViewModel.IsControllerInput);Assert.Single(ownership.Active);
                host.Press();await Task.Delay(40);Assert.Equal(Visibility.Collapsed,overlay.Visibility);Assert.Empty(ownership.Active);Assert.Same(selected,window.ViewModel.SelectedItem);Assert.Equal(focus,window.ViewModel.FocusedConsoleElement);
            }
            host.Press();await Task.Delay(40);typeof(ConsoleShellWindow).GetMethod("HandleAction",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(window,[ConsoleAction.Back]);Assert.Equal(Visibility.Collapsed,overlay.Visibility);Assert.Empty(ownership.Active);
            var stamp=System.Diagnostics.Stopwatch.GetTimestamp();host.State(new(true,"physical-one",stamp));await Task.Delay(40);Assert.Equal(Visibility.Collapsed,overlay.Visibility);
            host.State(new(false,"physical-one",stamp+(long)(System.Diagnostics.Stopwatch.Frequency*.15)));await Task.Delay(60);Assert.Equal(Visibility.Visible,overlay.Visibility);Assert.Equal("physical-one",((ControlCenterView)window.FindName("HomeControlCenterView")).OpeningControllerIdentity);
            await window.CloseControlCenterForExitAsync();Assert.Equal(Visibility.Collapsed,overlay.Visibility);Assert.Empty(ownership.Active);Assert.Equal(1,host.CloseCalls);
        }
        finally{window.Close();}
    });
    private sealed class SuccessfulGameWindowActivation(IGameWindowActivationService? lifetime=null,Window? renderer=null):IGameWindowActivationService
    {
        public int Calls,FollowCalls;public Action? OnFollow,OnActivate;
        public Task<bool> ActivateAsync(Func<int?> trackedProcessId,CancellationToken ct=default,Func<bool>? launchChainAlive=null,IProgress<bool>? slowLaunch=null,bool activateWindow=true){Assert.False(activateWindow);Calls++;renderer?.Activate();return Task.FromResult(true);}
        public Task<bool> ActivateOnceWhenReadyAsync(Func<int?> trackedProcessId,Func<bool> mayTakeFocus,CancellationToken ct=default){OnActivate?.Invoke();return Task.FromResult(true);}
        public Task FollowStartupWindowsAsync(Func<int?> trackedProcessId,Func<bool> mayTakeFocus,CancellationToken ct=default){FollowCalls++;OnFollow?.Invoke();return Task.CompletedTask;}
        public bool PlaceConsoleBehindGame(nint handle,Func<int?> trackedProcessId)=>lifetime?.PlaceConsoleBehindGame(handle,trackedProcessId)??false;
    }
    private sealed class RendererWindowPlatform(Window renderer):IGameWindowPlatform
    {
        public Window Current=renderer;
        public bool IsForegroundProcess(int id)=>true;
        public IReadOnlyList<GameWindowCandidate> FindWindows(int id)=>Current.IsVisible?[new(new WindowInteropHelper(Current).Handle,id,false,96000)]:[];
        public void Activate(GameWindowCandidate window){}
        public bool WindowExists(nint handle)=>new WindowsGameWindowPlatform().WindowExists(handle);
        public bool PlaceWindowBehind(nint handle,nint target)=>new WindowsGameWindowPlatform().PlaceWindowBehind(handle,target);
    }
    [Fact]public void DisconnectHidesConsoleBeforeWaitingForHelperCleanup()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();shell.Preferences.AmbientMusic=false;shell.Preferences.InterfaceSounds=false;shell.Preferences.InterfaceVibration=false;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();source.LibraryGames.Add(new LibraryGameItem(new Game{Name="Disconnect fixture"},null));var host=new GuideHost{CloseGate=new(TaskCreationOptions.RunContinuationsAsynchronously)};var tray=false;var gamepad=new SimulatedGamepadInputProvider();
        var window=new ConsoleShellWindow(source,shell,new ConsoleNavigationService(),new ConsoleInputService(),gamepad,new AppPaths(true,explicitDataRoot:Path.Combine(Path.GetTempPath(),"disconnect-cleanup-"+Guid.NewGuid())),_=>{},()=>{},()=>tray=true,()=>{},new ConsoleMonitorBounds(-8000,0,-6080,1080),new ConsoleOverlayOwnershipCoordinator(),host);
        try{window.Show();await window.WaitUntilUsableAsync().WaitAsync(TimeSpan.FromSeconds(15));var exit=window.ReturnToTrayAsync();Assert.False(window.IsVisible);Assert.True(tray);Assert.False(exit.IsCompleted);host.CloseGate.SetResult(true);await exit.WaitAsync(TimeSpan.FromSeconds(5));}
        finally{host.CloseGate.TrySetResult(true);window.Close();}
    });
    private sealed class GuideHost:IControllerHostResidency,IControllerControlCenterHost
    {
        public TaskCompletionSource<bool>? Restoration;public bool WaitRequested;
        public Task WaitForBackendRestoredAsync(){WaitRequested=true;return Restoration?.Task??Task.CompletedTask;}
        public event EventHandler? GuidePressed;
        public event Action<GuideButtonState>? GuideStateChanged;
        public void State(GuideButtonState state)=>GuideStateChanged?.Invoke(state);
        public int CloseCalls;
        public TaskCompletionSource<bool>? CloseGate;
        public Task CloseControlCenterAsync(){CloseCalls++;return CloseGate?.Task??Task.CompletedTask;}
        public void Press()=>GuidePressed?.Invoke(this,EventArgs.Empty);
        public ControllerHostLifecycleState HostState=>ControllerHostLifecycleState.HostReady;
        public Task<ControllerHostReadiness> EnsureHostReadyAsync(CancellationToken ct=default)=>Task.FromResult(new ControllerHostReadiness(true,"test"));
        public Task ReleaseHostReadyAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public void SetControllerInventory(IReadOnlyList<ControllerControlCenterItem> items){}
    }
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
}
