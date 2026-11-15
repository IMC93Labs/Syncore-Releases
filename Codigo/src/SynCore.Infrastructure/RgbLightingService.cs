using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public enum RgbLightingScene { Desktop, Console, Launching, Playing, LowBattery }

public sealed record RgbSceneStyle
{
    public SoyoRgbEffect Effect { get; init; } = SoyoRgbEffect.Static;
    public string Color { get; init; } = "#80B838";
    public int BrightnessPercent { get; init; } = 30;
    public int SpeedPercent { get; init; } = 50;

    public SoyoRgbFrame ToFrame()
    {
        if (!Enum.IsDefined(Effect) || Color is null || Color.Length != 7 || Color[0] != '#'
            || !uint.TryParse(Color.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var rgb)
            || BrightnessPercent is < 0 or > 100 || SpeedPercent is < 0 or > 100)
            throw new InvalidDataException("Efecto, color o intensidad RGB no válidos.");
        return new(Effect, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb,
            (byte)Math.Round(BrightnessPercent * 255d / 100), (byte)Math.Round(Math.Pow(SpeedPercent / 100d, 2) * 255));
    }
}

public sealed record RgbLightingPreferences
{
    public bool Enabled { get; init; }
    public bool AutomaticScenes { get; init; } = true;
    public RgbSceneStyle Desktop { get; init; } = new();
    public RgbSceneStyle Console { get; init; } = new() { Effect = SoyoRgbEffect.Breathing, Color = "#107C10" };
    public RgbSceneStyle Launching { get; init; } = new() { Effect = SoyoRgbEffect.Breathing, Color = "#C89A48" };
    public RgbSceneStyle Playing { get; init; } = new() { Effect = SoyoRgbEffect.Breathing, Color = "#164878", BrightnessPercent = 22, SpeedPercent = 20 };
    public RgbSceneStyle LowBattery { get; init; } = new() { Effect = SoyoRgbEffect.Breathing, Color = "#E02828", BrightnessPercent = 45, SpeedPercent = 85 };

    public RgbSceneStyle Style(RgbLightingScene scene) => scene switch
    {
        RgbLightingScene.Desktop => Desktop,
        RgbLightingScene.Console => Console,
        RgbLightingScene.Launching => Launching,
        RgbLightingScene.Playing => Playing,
        RgbLightingScene.LowBattery => LowBattery,
        _ => throw new ArgumentOutOfRangeException(nameof(scene))
    };

    public void Validate()
    {
        foreach (var scene in Enum.GetValues<RgbLightingScene>())
            (Style(scene) ?? throw new InvalidDataException("Falta una escena RGB.")).ToFrame();
    }
}

public interface IRgbLightingOutput
{
    // Delivery is not a physical readback of LED colour.
    Task ApplyAsync(SoyoRgbFrame frame, CancellationToken cancellationToken);
}

public sealed record RgbLightingStatus(string Message, bool IsError = false, RgbLightingScene? Scene = null);

// Event-driven: never polls the game, Cloud, sensors or controller input.
public sealed class RgbLightingService(ISettingsRepository settings, IRgbLightingOutput output, bool hardwareAllowed = true) : IDisposable
{
    internal const string SettingsKey = "rgb.soyo-b650-itx.v1";
    private readonly SemaphoreSlim initializeGate = new(1, 1), applyGate = new(1, 1), saveGate = new(1, 1);
    private readonly object sync = new();
    private readonly CancellationTokenSource lifetime = new();
    private RgbLightingPreferences preferences = new();
    private RgbLightingPreferences? preview;
    private RgbLightingScene? previewScene;
    private bool lowBattery;
    private RgbLightingScene scene;
    private SoyoRgbFrame? lastDelivered;
    private long revision;
    private bool initialized, disposed, suspended, hadControl, loadError;
    private RgbLightingStatus status = new("Control RGB desactivado");
    public RgbLightingPreferences Preferences { get { lock (sync) return preferences; } }
    public bool HasPreview { get { lock (sync) return preview is not null; } }
    public RgbLightingStatus Status { get { lock (sync) return status; } }
    public event EventHandler? StatusChanged;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await initializeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (initialized) return;
            try
            {
                var json = await settings.GetAsync(SettingsKey, ct).ConfigureAwait(false);
                var loaded = json is null ? new RgbLightingPreferences() : JsonSerializer.Deserialize<RgbLightingPreferences>(json)
                    ?? throw new InvalidDataException("Preferencias RGB vacías.");
                loaded.Validate();
                lock (sync) { preferences = loaded; initialized = true; }
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
            {
                // Preserve invalid data for diagnosis; do not reset or enable hardware implicitly.
                lock (sync) { preferences = new(); initialized = true; loadError = true; }
                SetStatus(new("Preferencias RGB no válidas; control desactivado. Revisa y guarda los ajustes.", true));
            }
        }
        finally { initializeGate.Release(); }
    }

    public async Task SaveAsync(RgbLightingPreferences value, CancellationToken ct = default)
    {
        value.Validate();
        await InitializeAsync(ct).ConfigureAwait(false);
        await saveGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await settings.SetAsync(SettingsKey, JsonSerializer.Serialize(value), ct).ConfigureAwait(false);
            lock (sync) { preferences = value; preview = null; previewScene = null; loadError = false; revision++; lastDelivered = null; }
        }
        finally { saveGate.Release(); }
        await RefreshAsync().ConfigureAwait(false);
    }

    public Task PreviewAsync(RgbLightingPreferences value, RgbLightingScene? selectedScene = null)
    {
        value.Validate();
        lock (sync) { if (disposed) return Task.CompletedTask; preview = value; previewScene = selectedScene; revision++; }
        return RefreshAsync();
    }

    public Task DiscardPreviewAsync()
    {
        lock (sync) { preview = null; previewScene = null; revision++; lastDelivered = null; }
        return RefreshAsync();
    }

    public Task SetLowBatteryAsync(bool active)
    {
        lock (sync) { if (lowBattery == active) return Task.CompletedTask; lowBattery = active; revision++; }
        return RefreshAsync();
    }

    public Task SetContextAsync(bool consoleActive, GameSessionStatus? gameStatus, bool gameEnded = false)
    {
        var next = !gameEnded && gameStatus == GameSessionStatus.Starting ? RgbLightingScene.Launching
            : !gameEnded && gameStatus is GameSessionStatus.Running or GameSessionStatus.Recovered ? RgbLightingScene.Playing
            : consoleActive ? RgbLightingScene.Console : RgbLightingScene.Desktop;
        lock (sync) { if (scene == next) return Task.CompletedTask; scene = next; revision++; }
        return RefreshAsync();
    }

    public Task ReapplyAsync()
    {
        lock (sync) { lastDelivered = null; revision++; }
        return RefreshAsync();
    }

    public void Suspend() { lock (sync) { suspended = true; revision++; lastDelivered = null; } }
    public Task ResumeAsync() { lock (sync) { suspended = false; revision++; } return RefreshAsync(); }

    public async Task RefreshAsync()
    {
        try
        {
            await InitializeAsync(lifetime.Token).ConfigureAwait(false);
            long requested;
            lock (sync) { if (disposed || suspended || loadError) return; requested = revision; }
            await applyGate.WaitAsync(lifetime.Token).ConfigureAwait(false);
            try
            {
                RgbLightingPreferences config; RgbLightingScene current;
                lock (sync)
                {
                    if (disposed || suspended || requested != revision) return;
                    config = preview ?? preferences; current = previewScene ?? (config.AutomaticScenes && lowBattery ? RgbLightingScene.LowBattery : config.AutomaticScenes ? scene : RgbLightingScene.Desktop);
                }
                if (!hardwareAllowed) { SetStatus(new("RGB sin acceso al hardware en esta ejecución aislada.")); return; }
                if (!config.Enabled && !hadControl) { SetStatus(new("Control RGB desactivado")); return; }
                var frame = config.Enabled ? config.Style(current).ToFrame() : new(SoyoRgbEffect.Off, 0, 0, 0);
                if (lastDelivered == frame) return;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                await output.ApplyAsync(frame, timeout.Token).ConfigureAwait(false);
                lock (sync) { lastDelivered = frame; hadControl = config.Enabled; }
                SetStatus(new(config.Enabled ? $"Orden RGB enviada · {SceneLabel(current)}" : "Barra apagada · control RGB desactivado", Scene: config.Enabled ? current : null));
            }
            finally { applyGate.Release(); }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // No tight retries, no fake success. A new scene, resume or explicit Reapply may retry.
            lock (sync) lastDelivered = null;
            SetStatus(new("RGB no aplicado: " + ex.Message, true));
        }
    }

    public static string SceneLabel(RgbLightingScene scene) => scene switch
    {
        RgbLightingScene.Desktop => "Escritorio", RgbLightingScene.Console => "Modo Consola",
        RgbLightingScene.Launching => "Iniciando juego", RgbLightingScene.Playing => "Juego activo", RgbLightingScene.LowBattery => "Batería baja del mando", _ => "RGB"
    };

    private void SetStatus(RgbLightingStatus value)
    {
        lock (sync) { if (disposed) return; status = value; }
        // A view failing to update must never affect launch or lighting delivery.
        foreach (var subscriber in StatusChanged?.GetInvocationList() ?? [])
            try { ((EventHandler)subscriber)(this, EventArgs.Empty); } catch { }
    }

    public void Dispose()
    {
        lock (sync) { if (disposed) return; disposed = true; revision++; }
        lifetime.Cancel();
        // Last hardware effect is retained; do not wait on hardware in application shutdown.
    }
}
