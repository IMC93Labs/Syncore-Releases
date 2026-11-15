using SynCore.Core;

namespace SynCore.App.Services;

internal enum OsdLifecycleState { Disabled,Idle,Active,Suspended }
internal interface IOsdOverlay:IDisposable { bool IsVisible{get;} void Show(OsdTelemetrySnapshot snapshot);void Update(OsdTelemetrySnapshot snapshot);void Hide(); }

internal sealed class OsdLifecycleHost:IDisposable
{
    private readonly object sync=new();private readonly SemaphoreSlim policyGate=new(1,1);private readonly IGameLauncherService launcher;private readonly IOsdTelemetryProvider provider;private readonly IOsdOverlay overlay;private readonly ConsoleOverlayOwnershipCoordinator ownership;private readonly IConsoleShellService? preferenceSource;private readonly IPerformanceOverlayService? rtss;private readonly OsdModePolicy policy=new();private readonly OsdSettings legacySettings;private readonly TimeSpan visualInterval=TimeSpan.FromMilliseconds(250);
    private bool started,disposed,resumeActive,providerRunning,lastFrameSourceAvailable;private int settingsHash;private DateTimeOffset lastVisualUpdate=DateTimeOffset.MinValue;private OsdLifecycleState state;private OsdModeDecision decision=new(false,false,false);
    private (Guid? Session,int? Renderer,int? Launched)? providerTarget;
    private static readonly ConsoleOverlayRegistration Registration=new("syncore-osd",ConsoleOverlayKind.Osd,ConsoleOverlayInteraction.Passive);
    private Func<GameSession,bool> rendererVisible=_=>true;
    internal OsdLifecycleHost(IGameLauncherService launcher,IOsdTelemetryProvider provider,IOsdOverlay overlay,ConsoleOverlayOwnershipCoordinator ownership,bool enabled=false):this(launcher,provider,overlay,ownership,null,null,new OsdSettings(){Mode=enabled?OsdMode.Own:OsdMode.Disabled}){}
    internal OsdLifecycleHost(IGameLauncherService launcher,IOsdTelemetryProvider provider,IOsdOverlay overlay,ConsoleOverlayOwnershipCoordinator ownership,IConsoleShellService preferences,IPerformanceOverlayService rtss,Func<GameSession,bool>? rendererVisible=null):this(launcher,provider,overlay,ownership,preferences,rtss,legacy:null){this.rendererVisible=rendererVisible??(_=>true);}
    internal static bool HasRendererWindow(GameSession session)=>session.TrackedProcessId is{} pid&&session.TrackedProcessStartUtc is{} start&&WindowsGameRateBackend.Resolve(pid,start) is not null&&new WindowsGameWindowPlatform().FindWindows(pid).Any(window=>!window.IsMinimized);
    private OsdLifecycleHost(IGameLauncherService launcher,IOsdTelemetryProvider provider,IOsdOverlay overlay,ConsoleOverlayOwnershipCoordinator ownership,IConsoleShellService? preferences,IPerformanceOverlayService? rtss,OsdSettings? legacy)
    {this.launcher=launcher;this.provider=provider;this.overlay=overlay;this.ownership=ownership;preferenceSource=preferences;this.rtss=rtss;legacySettings=legacy??new();state=Settings.Mode==OsdMode.Disabled?OsdLifecycleState.Disabled:OsdLifecycleState.Idle;}
    private OsdSettings Settings=>preferenceSource?.Preferences.Osd??legacySettings;
    public OsdLifecycleState State{get{lock(sync)return state;}}
    internal OsdModeDecision Decision{get{lock(sync)return decision;}}
    public void Start(){lock(sync){ObjectDisposedException.ThrowIf(disposed,this);if(started)return;started=true;settingsHash=ConfigurationHash(Settings);launcher.SessionChanged+=OnSessionChanged;provider.SnapshotChanged+=OnSnapshotChanged;if(preferenceSource is not null)preferenceSource.PreferencesChanged+=OnPreferencesChanged;}ConfigureOverlay();if(preferenceSource is not null||IsActive(launcher.ActiveSession))ApplyPolicyAsync().GetAwaiter().GetResult();}
    private void OnSessionChanged(object? sender,GameSession session)
    {
        if(!IsActive(session)){lock(sync){state=Settings.Mode==OsdMode.Disabled?OsdLifecycleState.Disabled:OsdLifecycleState.Idle;decision=new(false,false,false);}overlay.Hide();}
        _=ApplySessionAsync(session);
    }
    private void OnPreferencesChanged(object? sender,EventArgs e){var hash=ConfigurationHash(Settings);lock(sync){if(hash==settingsHash)return;settingsHash=hash;}ConfigureOverlay();_=ApplyPolicyAsync();}
    internal Task ApplySessionAsync(GameSession session,CancellationToken ct=default)=>IsActive(session)?ApplyPolicyAsync(ct):DeactivateAsync(ct);
    internal Task ApplyPreferencesAsync(CancellationToken ct=default){ConfigureOverlay();return ApplyPolicyAsync(ct);}
    private void ConfigureOverlay(){if(overlay is IConfigurableOsdOverlay configurable)configurable.Configure(Settings);}
    private void OnSnapshotChanged(object? sender,OsdTelemetrySnapshot snapshot)
    {
        var session=launcher.ActiveSession;
        if(session is null||!IsActive(session)||!rendererVisible(session)){overlay.Hide();return;}
        var frameAvailable=snapshot.FramesPerSecond is not null||snapshot.FrameTimeMilliseconds is not null;bool reevaluate=false,show=false;
        lock(sync){if(disposed||state!=OsdLifecycleState.Active||!IsActive(launcher.ActiveSession)||snapshot.SessionId!=launcher.ActiveSession?.Id)return;if(Settings.Mode==OsdMode.Auto&&frameAvailable!=lastFrameSourceAvailable){lastFrameSourceAvailable=frameAvailable;reevaluate=true;}show=decision.ShowOwnOverlay&&snapshot.Timestamp-lastVisualUpdate>=visualInterval;if(show)lastVisualUpdate=snapshot.Timestamp;}
        if(reevaluate){_=ApplyPolicyAsync();return;}if(!show)return;
        lock(sync){if(disposed||state!=OsdLifecycleState.Active||!IsActive(launcher.ActiveSession)||snapshot.SessionId!=launcher.ActiveSession?.Id)return;try{if(overlay.IsVisible)overlay.Update(snapshot);else overlay.Show(snapshot);}catch{overlay.Hide();}}
    }
    private async Task ApplyPolicyAsync(CancellationToken ct=default)
    {
        await policyGate.WaitAsync(ct).ConfigureAwait(false);try
        {
            lock(sync){if(!started||disposed||state==OsdLifecycleState.Suspended)return;}
            var session=launcher.ActiveSession;if(!IsActive(session)){await DeactivateCoreAsync(ct).ConfigureAwait(false);return;}
            var settings=Settings;ConfigureOverlay();var status=rtss?.Inspect(preferenceSource?.Preferences.PerformanceOverlayHotkey??PerformanceOverlayService.Automatic);var rtssAvailable=status?.RtssRoot is not null;
            var next=policy.Decide(settings.Mode,lastFrameSourceAvailable,rtssAvailable);
            if(preferenceSource is not null||settings.Mode is OsdMode.Own or OsdMode.Auto)await EnsureProviderStartedAsync(session!,ct).ConfigureAwait(false);else await StopProviderAsync(ct).ConfigureAwait(false);
            if(next.ShowOwnOverlay&&rendererVisible(session!))
            {
                await SetRtssVisibleAsync(false,ct).ConfigureAwait(false);lock(sync){if(!IsActive(launcher.ActiveSession)||launcher.ActiveSession?.Id!=session?.Id)return;decision=next;if(ownership.IsConsoleActive)ownership.TryOpen(Registration);if(provider.CurrentSnapshot is {} snapshot&&snapshot.SessionId==session?.Id&&rendererVisible(session!)){if(overlay.IsVisible)overlay.Update(snapshot);else overlay.Show(snapshot);}}
            }
            else
            {
                ownership.Close(Registration.Id);overlay.Hide();var rtssShown=next.ShowRtssOverlay&&await SetRtssVisibleAsync(true,ct).ConfigureAwait(false);
                if(next.ShowRtssOverlay&&!rtssShown&&settings.Mode==OsdMode.Auto){next=new(true,false,true);await EnsureProviderStartedAsync(session!,ct).ConfigureAwait(false);lock(sync){if(!IsActive(launcher.ActiveSession)||launcher.ActiveSession?.Id!=session?.Id)return;if(ownership.IsConsoleActive)ownership.TryOpen(Registration);if(provider.CurrentSnapshot is {} snapshot&&snapshot.SessionId==session?.Id&&rendererVisible(session!))overlay.Show(snapshot);}}
                else if(!next.ShowRtssOverlay)await SetRtssVisibleAsync(false,ct).ConfigureAwait(false);lock(sync)decision=next;
            }
            lock(sync)state=settings.Mode==OsdMode.Disabled?OsdLifecycleState.Disabled:IsActive(launcher.ActiveSession)&&launcher.ActiveSession?.Id==session?.Id?OsdLifecycleState.Active:OsdLifecycleState.Idle;
        }
        catch when(!ct.IsCancellationRequested){await DeactivateCoreAsync(CancellationToken.None).ConfigureAwait(false);}
        finally{policyGate.Release();}
    }
    private async Task<bool> SetRtssVisibleAsync(bool visible,CancellationToken ct){if(rtss is null)return false;var result=await rtss.SetVisibleAsync(visible,preferenceSource?.Preferences.PerformanceOverlayHotkey??PerformanceOverlayService.Automatic,ct).ConfigureAwait(false);return result.Sent;}
    private async Task EnsureProviderStartedAsync(GameSession? session,CancellationToken ct){var target=(session?.Id,session?.TrackedProcessId,session?.LaunchedProcessId);if(providerRunning&&providerTarget==target)return;await provider.StartAsync(session?.GameId,session?.Id,session?.TrackedProcessId,session?.LaunchedProcessId,ct).ConfigureAwait(false);providerRunning=true;providerTarget=target;}
    private async Task StopProviderAsync(CancellationToken ct){if(!providerRunning)return;providerRunning=false;providerTarget=null;try{await provider.StopAsync(ct).ConfigureAwait(false);}catch when(!ct.IsCancellationRequested){}}
    private async Task DeactivateCoreAsync(CancellationToken ct)
    {
        lock(sync){if(state!=OsdLifecycleState.Suspended)state=Settings.Mode==OsdMode.Disabled?OsdLifecycleState.Disabled:OsdLifecycleState.Idle;decision=new(false,false,false);}
        ownership.Close(Registration.Id);overlay.Hide();if(preferenceSource is not null)await EnsureProviderStartedAsync(null,ct).ConfigureAwait(false);else await StopProviderAsync(ct).ConfigureAwait(false);await SetRtssVisibleAsync(false,ct).ConfigureAwait(false);lock(sync){if(state!=OsdLifecycleState.Suspended)state=Settings.Mode==OsdMode.Disabled?OsdLifecycleState.Disabled:OsdLifecycleState.Idle;decision=new(false,false,false);lastFrameSourceAvailable=false;lastVisualUpdate=DateTimeOffset.MinValue;}
    }
    private async Task DeactivateAsync(CancellationToken ct=default){await policyGate.WaitAsync(ct).ConfigureAwait(false);try{await DeactivateCoreAsync(ct).ConfigureAwait(false);}finally{policyGate.Release();}}
    public async Task SuspendAsync(CancellationToken ct=default)
    {
        await policyGate.WaitAsync(ct).ConfigureAwait(false);try{lock(sync){if(disposed||state==OsdLifecycleState.Suspended)return;resumeActive=state==OsdLifecycleState.Active;state=OsdLifecycleState.Suspended;}ownership.Close(Registration.Id);overlay.Hide();await StopProviderAsync(ct).ConfigureAwait(false);await SetRtssVisibleAsync(false,ct).ConfigureAwait(false);}finally{policyGate.Release();}
    }
    public async Task ResumeAsync(CancellationToken ct=default)
    {
        bool reactivate;lock(sync){if(disposed||state!=OsdLifecycleState.Suspended)return;reactivate=resumeActive&&IsActive(launcher.ActiveSession);resumeActive=false;state=Settings.Mode==OsdMode.Disabled?OsdLifecycleState.Disabled:OsdLifecycleState.Idle;}if(reactivate||preferenceSource is not null)await ApplyPolicyAsync(ct).ConfigureAwait(false);
    }
    public void Dispose(){lock(sync){if(disposed)return;disposed=true;if(started){launcher.SessionChanged-=OnSessionChanged;provider.SnapshotChanged-=OnSnapshotChanged;if(preferenceSource is not null)preferenceSource.PreferencesChanged-=OnPreferencesChanged;}started=false;}ownership.Close(Registration.Id);overlay.Hide();try{provider.StopAsync().GetAwaiter().GetResult();if(rtss is not null)SetRtssVisibleAsync(false,CancellationToken.None).GetAwaiter().GetResult();}catch{}provider.Dispose();overlay.Dispose();policyGate.Dispose();}
    private static int ConfigurationHash(OsdSettings value)=>HashCode.Combine(HashCode.Combine(value.Mode,value.Position,value.ShowFps,value.ShowFrameTime,value.ShowCpu,value.ShowGpu,value.ShowRam,value.ShowVram),value.SizePercent,value.ShowGpuTemperature,value.ShowCpuTemperature);
    private static bool IsActive(GameSession? session)=>session is {EndUtc:null,Status:GameSessionStatus.Starting or GameSessionStatus.Running or GameSessionStatus.Recovered};
}

internal sealed class OsdPowerLifecycleParticipant(OsdLifecycleHost host):ISystemPowerLifecycleParticipant
{
    public int SuspendOrder=>300;public int ResumeOrder=>300;public Task PrepareForSuspendAsync(CancellationToken ct)=>host.SuspendAsync(ct);public Task ResumeAsync(CancellationToken ct)=>host.ResumeAsync(ct);
}
