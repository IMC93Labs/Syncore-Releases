namespace SynCore.Core;

public sealed record OsdTelemetrySnapshot(
    DateTimeOffset Timestamp,
    double? FramesPerSecond=null,
    double? FrameTimeMilliseconds=null,
    double? CpuUsagePercent=null,
    double? CpuTemperatureCelsius=null,
    double? GpuUsagePercent=null,
    double? GpuTemperatureCelsius=null,
    ulong? GpuVramUsageBytes=null,
    ulong? RamUsageBytes=null,
    Guid? GameId=null,
    Guid? SessionId=null);

public interface IOsdTelemetryProvider:IDisposable
{
    OsdTelemetrySnapshot? CurrentSnapshot{get;}
    event EventHandler<OsdTelemetrySnapshot>? SnapshotChanged;
    Task StartAsync(Guid? gameId=null,Guid? sessionId=null,int? primaryProcessId=null,int? launchedProcessId=null,CancellationToken ct=default);
    Task StopAsync(CancellationToken ct=default);
}
