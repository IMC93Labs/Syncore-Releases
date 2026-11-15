using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleTransferRoutingTests
{
    [Fact]
    public void ModeChangesHideExistingDesktopPanelAndRestoreItWithoutChangingTransfers()=>WpfTestHost.Run(async()=>
    {
        using var test=new Harness();
        Assert.True(test.Panel.IsVisible);
        test.Transfers.Fail(test.Operation,"Aviso encolado antes del cambio de modo");
        var snapshot=test.Transfers.Current;
        test.Mode.EnterConsole();
        Assert.False(test.Panel.IsVisible);
        Assert.Same(snapshot,test.Transfers.Current);
        await Drain(); // Includes transfer events queued before entering console.
        Assert.False(test.Panel.IsVisible);
        test.Mode.ExitConsole();
        Assert.True(test.Panel.IsVisible);
        Assert.Same(snapshot,test.Transfers.Current);
    });

    [Fact]
    public void ErrorsRemainAvailableInConsoleWithoutOpeningDesktopWindowOrTakingFocus()=>WpfTestHost.Run(async()=>
    {
        using var test=new Harness(console:true);
        var button=new Button{Content="Juego seleccionado"};
        var console=new Window{Content=button,Width=200,Height=100,Left=-8000};console.Show();button.Focus();
        var focus=Keyboard.FocusedElement;
        test.Transfers.Fail(test.Operation,"Conflicto: requiere atención");
        await Drain();
        Assert.False(test.Panel.IsVisible);
        Assert.True(test.Transfers.Current.IsVisible);
        Assert.True(test.Transfers.Current.HasError);
        Assert.Equal("Conflicto: requiere atención",Assert.Single(test.Transfers.Current.Operations).Error);
        Assert.Same(focus,Keyboard.FocusedElement);
        test.Mode.ExitConsole();
        Assert.True(test.Panel.IsVisible);
        Assert.Same(focus,Keyboard.FocusedElement);
        Assert.Single(WpfTestHost.Application.Windows.Cast<Window>(),window=>window.Title==ProductIdentity.DisplayName+" · Transferencias");
        console.Close();
    });

    [Fact]
    public void ManualHideSurvivesModeChangesAndDisposedHostIgnoresFurtherChanges()=>WpfTestHost.Run(async()=>
    {
        using var test=new Harness();
        test.Transfers.HideManually();await Drain();
        test.Mode.EnterConsole();test.Mode.ExitConsole();
        Assert.False(test.Panel.IsVisible);
        Assert.Single(test.Transfers.Current.Operations);
        test.Host.Dispose();
        test.Mode.EnterConsole();test.Mode.ExitConsole();
        test.Transfers.Fail(test.Operation,"Error posterior al cierre");await Drain();
        Assert.DoesNotContain(test.Panel,WpfTestHost.Application.Windows.Cast<Window>());
    });

    [Fact]
    public void ModeNotificationsOnlyFireForActualTransitions()
    {
        var mode=new ConsoleOverlayOwnershipCoordinator();var observed=new List<bool>();
        mode.ConsoleActiveChanged+=(_,_)=>observed.Add(mode.IsConsoleActive);
        mode.ExitConsole();mode.EnterConsole();mode.EnterConsole();mode.ExitConsole();mode.ExitConsole();
        Assert.Equal(new[]{true,false},observed);
    }

    private static Task Drain()=>Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;

    private sealed class Harness:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-transfer-routing-"+Guid.NewGuid());
        public TransferCenterService Transfers{get;}=new();
        public ConsoleOverlayOwnershipCoordinator Mode{get;}=new();
        public Guid Operation{get;}=Guid.NewGuid();
        public AgentUiHost Host{get;}
        public Window Panel{get;}
        public Harness(bool console=false)
        {
            if(console)Mode.EnterConsole();
            Transfers.StartOrUpdate(Operation,Guid.NewGuid(),"Juego de prueba","Current",TransferStage.Uploading,5,10);
            // An error publishes immediately, without waiting for the progress notification throttle.
            Transfers.Fail(Operation,"Aviso de prueba");
            Host=new AgentUiHost(Environment.ProcessPath!,new Windows(),()=>Task.CompletedTask,new InstanceDiagnostics(new AppPaths(true,explicitDataRoot:root),"test","test","test","test"),Transfers,new Launcher(),Mode);
            Panel=WpfTestHost.Application.Windows.Cast<Window>().Single(window=>window.Title==ProductIdentity.DisplayName+" · Transferencias");
        }
        public void Dispose(){Host.Dispose();if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    private sealed class Windows:IMainWindowCoordinator
    {
        public bool IsAlive=>false;public bool IsVisible=>false;public MainWindow? Current=>null;
        public event EventHandler? FirstHiddenToTray{add{}remove{}}
        public Task EnsureForConsoleAsync()=>Task.CompletedTask;public Task ShowOrActivateAsync()=>Task.CompletedTask;public Task HideAsync()=>Task.CompletedTask;public Task ToggleVisibilityAsync()=>Task.CompletedTask;public Task HandleTrayLeftClickAsync()=>Task.CompletedTask;public Task MinimizeAsync()=>Task.CompletedTask;public Task RequestUserCloseAsync()=>Task.CompletedTask;public Task CloseUiAsync()=>Task.CompletedTask;public Task ExitUiAsync()=>Task.CompletedTask;
    }
    private sealed class Launcher:IGameLauncherService
    {
        public GameSession? ActiveSession=>null;public event EventHandler<GameSession>? SessionChanged{add{}remove{}}
        public Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>throw new NotSupportedException();public Task CancelAsync(Game game,CancellationToken ct=default)=>throw new NotSupportedException();public Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>([]);public Task PrepareForShutdownAsync(CancellationToken ct=default)=>Task.CompletedTask;
    }
}
