using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App.Services;

internal sealed class RgbLightingHost(RgbLightingService lighting, IGameLauncherService launcher,
    ConsoleOverlayOwnershipCoordinator ownership, ControllerBatteryTelemetry battery) : IDisposable, ISystemPowerLifecycleParticipant
{
    private bool started, disposed;
    public int SuspendOrder => 400;
    public int ResumeOrder => 400;
    public void Start()
    {
        if (started || disposed) return;
        started = true;
        launcher.SessionChanged += SessionChanged;
        ownership.ConsoleActiveChanged += ConsoleChanged;
        battery.Changed += BatteryChanged;
        _ = InitializeAsync();
    }
    private async Task InitializeAsync()
    {
        try { await lighting.InitializeAsync().ConfigureAwait(false); await UpdateAsync().ConfigureAwait(false); BatteryChanged(this, EventArgs.Empty); await lighting.RefreshAsync().ConfigureAwait(false); }
        catch (Exception ex) { RuntimeLifecycleDiagnostics.Write("RgbInitializationError", ex.Message); }
    }
    private void BatteryChanged(object? sender, EventArgs e) { _ = lighting.SetLowBatteryAsync(battery.Current.Any(value => value.IsCharging != true && value.Level is ControllerBatteryLevel.Low or ControllerBatteryLevel.Critical)); }
    private void SessionChanged(object? sender, GameSession session) { _ = UpdateAsync(); }
    private void ConsoleChanged(object? sender, EventArgs e) { _ = UpdateAsync(); }
    private Task UpdateAsync()
    {
        if (disposed) return Task.CompletedTask;
        var session = launcher.ActiveSession;
        return lighting.SetContextAsync(ownership.IsConsoleActive, session?.Status, session?.EndUtc is not null);
    }
    public Task PrepareForSuspendAsync(CancellationToken ct) { lighting.Suspend(); return Task.CompletedTask; }
    public Task ResumeAsync(CancellationToken ct) => disposed ? Task.CompletedTask : lighting.ResumeAsync();
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (started) { launcher.SessionChanged -= SessionChanged; ownership.ConsoleActiveChanged -= ConsoleChanged; battery.Changed -= BatteryChanged; }
        lighting.Dispose();
    }
}
