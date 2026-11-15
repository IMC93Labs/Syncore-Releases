using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SynCore.App.Services;
using SynCore.Infrastructure;
using SynCore.Core;
using Microsoft.Extensions.DependencyInjection;

namespace SynCore.App;

public interface IMainWindowCoordinator
{
    Task EnsureForConsoleAsync();Task ShowOrActivateAsync();Task HideAsync();Task ToggleVisibilityAsync();Task HandleTrayLeftClickAsync();Task MinimizeAsync();Task RequestUserCloseAsync();Task CloseUiAsync();Task ExitUiAsync();bool IsAlive{get;}bool IsVisible{get;}MainWindow? Current{get;}event EventHandler? FirstHiddenToTray;
}

public static class TrayWindowBehavior
{
    public static bool ShouldHideOnToggle(bool isCreated,bool isVisible,WindowState state)=>isCreated&&isVisible&&state!=WindowState.Minimized;
    public static bool ShouldHideOnTrayClick(bool isCreated,bool isVisible,WindowState state,bool isActive,bool wasJustActive=false)=>isCreated&&isVisible&&state!=WindowState.Minimized&&(isActive||wasJustActive);
    public static bool WasJustActive(long now,long lastDeactivated,int threshold)=>lastDeactivated>0&&now-lastDeactivated>=0&&now-lastDeactivated<=threshold;
}

public sealed class MainWindowCoordinator(IServiceProvider services,ApplicationInstanceCoordinator instances,BackgroundPreferencesService background,WindowPlacementService placement,ShellSessionStateCoordinator shellState):IMainWindowCoordinator
{
    private ISettingsRepository Settings=>services.GetRequiredService<ISettingsRepository>();
    private readonly SemaphoreSlim gate=new(1,1);private MainWindow? window;private bool allowClose;private WindowState restoreState=WindowState.Normal;
    public bool IsAlive=>window is not null;public bool IsVisible=>window?.IsVisible==true;public MainWindow? Current=>window;public event EventHandler? FirstHiddenToTray;
    public async Task EnsureForConsoleAsync(){await gate.WaitAsync();try{await Application.Current.Dispatcher.InvokeAsync(()=>ShowCoreAsync(false)).Task.Unwrap();}finally{gate.Release();}}
    public async Task ShowOrActivateAsync(){await gate.WaitAsync();try{if(shellState.State==ShellSessionState.ConsoleVisible){await Application.Current.Dispatcher.InvokeAsync(()=>window?.RestoreConsolePresentation());return;}if(shellState.State==ShellSessionState.Transitioning)return;var began=shellState.TryBegin(ShellSessionState.DesktopVisible);try{await Application.Current.Dispatcher.InvokeAsync(()=>ShowCoreAsync()).Task.Unwrap();if(began)shellState.Complete(ShellSessionState.DesktopVisible);}catch{if(began)shellState.Cancel(ShellSessionState.DesktopVisible);throw;}}finally{gate.Release();}}
    public async Task HideAsync(){await gate.WaitAsync();try{if(shellState.State is ShellSessionState.ConsoleVisible or ShellSessionState.Transitioning)return;var began=shellState.TryBegin(ShellSessionState.ResidentHidden);try{await Application.Current.Dispatcher.InvokeAsync(()=>HideCoreAsync()).Task.Unwrap();if(began)shellState.Complete(ShellSessionState.ResidentHidden);}catch{if(began)shellState.Cancel(ShellSessionState.ResidentHidden);throw;}}finally{gate.Release();}}
    public Task ToggleVisibilityAsync()=>TransitionVisibilityAsync();
    public Task HandleTrayLeftClickAsync()=>TransitionVisibilityAsync();
    public async Task MinimizeAsync()=>await Application.Current.Dispatcher.InvokeAsync(()=>{if(window is not null)window.WindowState=WindowState.Minimized;});
    public async Task RequestUserCloseAsync()=>await Application.Current.Dispatcher.InvokeAsync(()=>window?.Close());
    public async Task CloseUiAsync(){await gate.WaitAsync();try{await Application.Current.Dispatcher.InvokeAsync(async()=>{if(window is null)return;await placement.SaveAsync(window,restoreState);await window.SaveLibraryUiAsync(Settings);allowClose=true;try{window.Close();}finally{allowClose=false;}shellState.SetStable(ShellSessionState.ResidentHidden);}).Task.Unwrap();}finally{gate.Release();}}
    public Task ExitUiAsync()=>CloseUiAsync();
    private async Task TransitionVisibilityAsync()
    {
        await gate.WaitAsync();try
        {
            var current=shellState.State;if(current==ShellSessionState.ConsoleVisible){await Application.Current.Dispatcher.InvokeAsync(()=>window?.RestoreConsolePresentation());return;}if(current==ShellSessionState.Transitioning)return;var target=current==ShellSessionState.DesktopVisible?ShellSessionState.ResidentHidden:ShellSessionState.DesktopVisible;if(!shellState.TryBegin(target))return;
            try{Func<Task> action=target==ShellSessionState.ResidentHidden?()=>HideCoreAsync():()=>ShowCoreAsync();await Application.Current.Dispatcher.InvokeAsync(action).Task.Unwrap();shellState.Complete(target);}catch{shellState.Cancel(target);throw;}
        }
        finally{gate.Release();}
    }
    private async Task ShowCoreAsync(bool showDesktop=true)
    {
        if(window is null){if(!instances.TryAcquireUi())return;StartupTiming.Mark("MainWindowCreating");window=services.GetRequiredService<MainWindow>();StartupTiming.Mark("MainWindowCreated");StartupTiming.Observe(window);window.Closing+=WindowClosing;window.Closed+=WindowClosed;window.StateChanged+=WindowStateChanged;Application.Current.MainWindow=window;StartupTiming.Mark("PresentationWait");await placement.RestoreAsync(window);await window.RestoreLibraryUiAsync(Settings);restoreState=window.WindowState;if(showDesktop){StartupTiming.Mark("ShowBegin");window.Show();StartupTiming.Mark("ShowEnd");}instances.Diagnostics.WindowChanged(1,new WindowInteropHelper(window).Handle.ToInt64());}
        else if(showDesktop){window.ShowInTaskbar=true;if(window.WindowState==WindowState.Minimized)window.WindowState=restoreState is WindowState.Maximized?WindowState.Maximized:WindowState.Normal;if(!window.IsVisible)window.Show();}if(!showDesktop)return;window.Activate();window.Focus();instances.Diagnostics.WindowPresentationChanged(true,true,window.WindowState.ToString());
    }
    private async Task HideCoreAsync(){await HideCoreAsync(false);}
    private async Task HideCoreAsync(bool onlyIfStillMinimized)
    {
        if(window is null)return;if(window.WindowState is WindowState.Normal or WindowState.Maximized)restoreState=window.WindowState;await placement.SaveAsync(window,restoreState);await window.SaveLibraryUiAsync(Settings);if(window is null||onlyIfStillMinimized&&window.WindowState!=WindowState.Minimized)return;window.ShowInTaskbar=false;window.Hide();instances.Diagnostics.WindowPresentationChanged(false,false,"Hidden");if(background.Current.ShowTrayNotice){await background.MarkTrayNoticeShownAsync();FirstHiddenToTray?.Invoke(this,EventArgs.Empty);}
    }
    private async void WindowClosing(object? sender,CancelEventArgs e){if(sender is MainWindow closing&&!closing.ConfirmRgbSettingsLeave()){e.Cancel=true;return;}RuntimeLifecycleDiagnostics.Write("MainWindowClosing",$"allowClose={allowClose}; action={(allowClose?"application-exit":"hide-to-tray")}");if(allowClose)return;e.Cancel=true;try{await HideAsync();}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}}
    private async void WindowStateChanged(object? sender,EventArgs e)
    {
        if(window is null)return;if(window.WindowState is WindowState.Normal or WindowState.Maximized)restoreState=window.WindowState;if(window.WindowState==WindowState.Minimized&&background.Current.MinimizeToTray){try{await Application.Current.Dispatcher.InvokeAsync(async()=>{await gate.WaitAsync();try{if(window?.WindowState==WindowState.Minimized){await HideCoreAsync(true);if(window?.WindowState==WindowState.Minimized&&!window.IsVisible)shellState.SetStable(ShellSessionState.ResidentHidden);}}finally{gate.Release();}},DispatcherPriority.ApplicationIdle).Task.Unwrap();}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}return;}instances.Diagnostics.WindowPresentationChanged(window.IsVisible,window.ShowInTaskbar,window.WindowState.ToString());
    }
    private void WindowClosed(object? sender,EventArgs e){if(sender is not MainWindow closed||!ReferenceEquals(window,closed))return;RuntimeLifecycleDiagnostics.Write("MainWindowClosed","observed");closed.Closing-=WindowClosing;closed.Closed-=WindowClosed;closed.StateChanged-=WindowStateChanged;window=null;instances.ReleaseUi();instances.Diagnostics.WindowChanged(0);instances.Diagnostics.WindowPresentationChanged(false,false,"Closed");}
}

public sealed class OAuthApplicationActivator(IMainWindowCoordinator windows):IOAuthApplicationActivator
{
    public async Task ActivateAsync(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();await windows.ShowOrActivateAsync();var app=Application.Current;if(app is null)return;
        await app.Dispatcher.InvokeAsync(()=>{var target=(Window?)app.Windows.OfType<FirstRunWindow>().FirstOrDefault(value=>value.IsVisible)??windows.Current;if(target is null)return;if(target.WindowState==WindowState.Minimized)target.WindowState=WindowState.Normal;target.ShowInTaskbar=true;target.Activate();target.Focus();},DispatcherPriority.Input,ct);
    }
}
