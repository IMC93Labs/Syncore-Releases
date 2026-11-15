using System.Diagnostics;
using System.Reflection;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class DesktopControlCenterSessionTests
{
    [Fact] public void DesktopLaunchPublishesTheHandoffPidAndUsesTheExistingQuickCommandFlow()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();
        var model=new MainViewModel(true);var game=new Game{Name="Red Dead Redemption 2"};model.Games.Add(game);
        var window=new MainWindow(model,true);var host=new RecordingHost();window.ConfigureDesktopQuickControls(shell,host);
        try
        {
            var session=new GameSession{GameId=game.Id,TrackedProcessId=Environment.ProcessId,TrackedProcessStartUtc=new DateTimeOffset(Process.GetCurrentProcess().StartTime),DetectedProcess="RDR2",Status=GameSessionStatus.Running};
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.ActiveSession))!.SetValue(model,session);
            Assert.Equal(session.TrackedProcessId,host.Snapshot!.GameProcessId);Assert.Equal(session.TrackedProcessStartUtc,host.Snapshot.GameProcessStart);Assert.Equal(game.Name,host.Snapshot.GameName);
            host.Send(new("osd-position",((int)OsdPosition.TopRight).ToString()));await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
            Assert.Equal(OsdPosition.TopRight,shell.Preferences.Osd.Position);Assert.Equal((int)OsdPosition.TopRight,host.Snapshot.OsdPosition);
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.ActiveSession))!.SetValue(model,null);
            Assert.Null(host.Snapshot.GameProcessId);Assert.Equal("",host.Snapshot.GameName);
        }finally{window.Close();}
    });
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
    private sealed class RecordingHost:IControllerControlCenterHost
    {
        public event EventHandler? GuidePressed {add{}remove{}}
        public event Action<ControlCenterQuickCommand>? QuickCommandReceived;
        public ControlCenterQuickSnapshot? Snapshot;
        public void SetQuickState(ControlCenterQuickSnapshot state)=>Snapshot=state;
        public void SetControllerInventory(IReadOnlyList<ControllerControlCenterItem> items){}
        public void Send(ControlCenterQuickCommand command)=>QuickCommandReceived?.Invoke(command);
    }
}
