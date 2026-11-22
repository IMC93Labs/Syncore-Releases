using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using SynCore.Core;

namespace SynCore.App.Services;

internal enum Dlss5Phase{Unavailable,UnavailableGpu,Analyzing,Available,Preparing,Activating,Active,Deactivating,Error}
internal enum Dlss5RouteKind{Native,Adapted}
internal sealed record Dlss5Status(Dlss5Phase Phase,string Text,bool Available=false,bool Active=false,string? Detail=null);
internal sealed record Dlss5Route(Dlss5RouteKind Kind,string RuntimeSha256,Version MinimumDriver,bool CapabilityConfirmed)
{internal TimeSpan EvidenceMaxAge{get;init;}=TimeSpan.FromSeconds(3);internal bool AllowsEvaluationEvidence{get;init;}internal bool Experimental{get;init;}}
internal sealed record Dlss5Evidence(int Pid,DateTimeOffset Started,string AdapterLuid,string RuntimeSha256,string Api,
    bool CreateFeatureSucceeded,bool FeatureReady,long Evaluations,long FramesProcessed,bool Enabled,bool ConfirmedOff,DateTimeOffset Timestamp);
internal interface IDlss5Backend
{
    // Analyze must query a supported integration, not infer native NR from a DLL filename.
    Task<Dlss5Route?> AnalyzeAsync(Dlss5Session session,Dlss5Gpu gpu,CancellationToken ct);
    Task PrepareAsync(Dlss5Session session,Dlss5Route route,CancellationToken ct);
    Task SetEnabledAsync(Dlss5Session session,bool enabled,CancellationToken ct);
    Task<Dlss5Evidence?> ReadEvidenceAsync(Dlss5Session session,CancellationToken ct);
    // Must retain the durable transaction journal if loaded files cannot yet be restored.
    Task RestoreAsync(Dlss5Session session,CancellationToken ct);
    Task EndSessionAsync(Dlss5Session session,CancellationToken ct)=>RestoreAsync(session,ct);
}
internal interface IDlss5BackendCatalog{IDlss5Backend? Find(Dlss5Session session,Dlss5Gpu gpu);}
internal interface IDlss5AvailabilityDetails{string UnavailableReason{get;}}
internal sealed class Dlss5Service
{
    internal static readonly Dlss5Service Shared=new(new WindowsDlss5HardwareProbe(),Dlss5SwapperBackend.Shared);
    private readonly IDlss5HardwareProbe hardware;private readonly IDlss5BackendCatalog catalog;private readonly string journal;
    private readonly SemaphoreSlim gate=new(1,1);private readonly object sync=new();private CancellationTokenSource cancellation=new();
    private (int? Pid,DateTimeOffset? Started) requested;private long generation;private Task? refresh;private DateTimeOffset refreshedAt,hardwareAt;
    private Dlss5Session? session;private Dlss5Gpu? gpu;private IDlss5Backend? backend;private Dlss5Route? route;private Dlss5Evidence? evidence;
    private volatile Dlss5Status status=new(Dlss5Phase.Unavailable,"No disponible");
    private (int Pid,DateTimeOffset Started,OsdTelemetrySnapshot Sample)? telemetry;
    // A failed activation is rolled back; the user may try again a few times per game session before it latches.
    private int retryAttempts;private const int MaxRetries=3;
    internal Dlss5Service(IDlss5HardwareProbe hardware,IDlss5BackendCatalog catalog,string? journal=null)
    {this.hardware=hardware;this.catalog=catalog;this.journal=journal??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore","Logs","dlss5-capability.jsonl");}
    private bool Supports(Dlss5Gpu value)=>Dlss5Capabilities.Supports(value)||(catalog is Dlss5SwapperBackend&&Dlss5Capabilities.ExperimentalSwapper(value));
    private bool SupportsFamily(Dlss5Gpu value)=>Dlss5Capabilities.SupportsFamily(value)||(catalog is Dlss5SwapperBackend&&Dlss5Capabilities.ExperimentalSwapper(value));
    internal Dlss5HardwareObservation? Hardware{get;private set;}
    internal void RecordTelemetry(int pid,DateTimeOffset started,OsdTelemetrySnapshot sample){lock(sync)telemetry=(pid,started,sample);}
    internal string Describe(int? pid,DateTimeOffset? started)
    {
        var value=Capture(pid,started);var proof=evidence;
        return value.Active&&proof is not null&&proof.Pid==pid&&proof.Started==started
            ?$"ON · {proof.Evaluations} evaluaciones verificadas · composición visual no confirmada{(value.Text.Contains("Experimental",StringComparison.Ordinal)?" · Experimental":"")}"
            :value.Phase==Dlss5Phase.Error&&!string.IsNullOrWhiteSpace(value.Detail)?value.Text+" · "+ShortReason(value.Detail)
            :value.Text;
    }
    private static string ShortReason(string detail){var line=detail.ReplaceLineEndings(" ").Trim();return line.Length<=90?line:line[..87]+"…";}
    internal void Observe(int? pid,DateTimeOffset? started)=>_ = RefreshAsync(pid,started);
    internal Task RefreshAsync(int? pid,DateTimeOffset? started)
    {
        lock(sync)
        {
            if(requested!=(pid,started))
            {requested=(pid,started);retryAttempts=0;generation++;cancellation.Cancel();cancellation.Dispose();cancellation=new();status=new(Dlss5Phase.Analyzing,"Preparando…");refresh=null;refreshedAt=DateTimeOffset.MinValue;}
            if(refresh is {IsCompleted:false})return refresh;
            if(DateTimeOffset.UtcNow-refreshedAt<TimeSpan.FromSeconds(1))return Task.CompletedTask;
            var identity=requested;var version=generation;var token=cancellation.Token;
            return refresh=Task.Run(()=>RefreshCoreAsync(identity,version,token));
        }
    }
    internal Dlss5Status Capture(int? pid,DateTimeOffset? started)
    {
        lock(sync){if(requested!=(pid,started)||status.Active&&(evidence is null||DateTimeOffset.UtcNow-evidence.Timestamp>(route?.EvidenceMaxAge??TimeSpan.FromSeconds(3))))return new(Dlss5Phase.Unavailable,"No disponible");return status;}
    }
    private void Set(long version,Dlss5Phase phase,string text,bool available=false,bool active=false,string? detail=null)
    {
        if(route?.Experimental==true||gpu is not null&&Dlss5Capabilities.ExperimentalSwapper(gpu))text+=" · Experimental";
        lock(sync){if(version!=generation)return;var next=new Dlss5Status(phase,text,available,active,detail);if(next==status&&!active&&detail is null)return;status=next;}
        OsdTelemetrySnapshot? metrics;lock(sync)metrics=telemetry is {} value&&value.Pid==session?.Pid&&value.Started==session.Started&&DateTimeOffset.UtcNow-value.Sample.Timestamp<TimeSpan.FromSeconds(3)?value.Sample:null;
        try{Directory.CreateDirectory(Path.GetDirectoryName(journal)!);File.AppendAllText(journal,JsonSerializer.Serialize(new{At=DateTimeOffset.UtcNow,phase,text,detail,session,gpu,route,evidence,hardware=Hardware,metrics})+Environment.NewLine);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    private async Task RefreshCoreAsync((int? Pid,DateTimeOffset? Started) identity,long version,CancellationToken ct)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if(session is not null&&(session.Pid!=identity.Pid||session.Started!=identity.Started))
            {if(backend is not null)await backend.EndSessionAsync(session,CancellationToken.None).ConfigureAwait(false);session=null;gpu=null;backend=null;route=null;evidence=null;}
            // Unsupported hardware is cached for a minute; no recurring process polling on RTX 40.
            if(Hardware is not null&&!Hardware.Adapters.Any(Supports)&&DateTimeOffset.UtcNow-hardwareAt<TimeSpan.FromMinutes(1))
            {Set(version,Dlss5Phase.UnavailableGpu,"No disponible en esta GPU");return;}
            var reading=await hardware.ReadAsync(identity.Pid,identity.Started,ct).ConfigureAwait(false);ct.ThrowIfCancellationRequested();Hardware=reading;hardwareAt=DateTimeOffset.UtcNow;
            if(reading.Adapters.Count>0&&!reading.Adapters.Any(SupportsFamily))
            {Set(version,Dlss5Phase.UnavailableGpu,"No disponible en esta GPU");return;}
            var rendering=Dlss5Capabilities.RenderingGpu(reading);
            // An absent GPU activity sample is not evidence of a device change.
            // Sustain only an already verified session with fresh NR work and the
            // same sole adapter still inventoried; never guess between adapters
            // or use this path to enable NR.
            if(rendering is null&&status.Active&&reading.SessionAlive&&session is not null&&
               session.Pid==identity.Pid&&session.Started==identity.Started&&reading.Executable==session.Executable&&
               gpu is not null&&reading.Adapters.Count==1&&reading.Adapters.Contains(gpu)&&backend is not null&&route is not null)
            {
                var sustained=await backend.ReadEvidenceAsync(session,ct).ConfigureAwait(false);
                if(Confirms(sustained,session,gpu,route,0)&&sustained!.Evaluations>=evidence!.Evaluations&&sustained.FramesProcessed>=evidence.FramesProcessed)
                {evidence=sustained;Set(version,Dlss5Phase.Active,"ON",true,true);return;}
            }
            if(!reading.SessionAlive||identity.Pid is null||identity.Started is null||rendering is null||reading.Executable is null)
            {if(status.Active)await RollbackAsync().ConfigureAwait(false);Set(version,Dlss5Phase.Unavailable,"No disponible");return;}
            if(!Supports(rendering)){if(status.Active)await RollbackAsync().ConfigureAwait(false);Set(version,Dlss5Phase.UnavailableGpu,"No disponible en esta GPU");return;}
            if(session is null)
            {
                session=new(identity.Pid.Value,identity.Started.Value,reading.Executable);gpu=rendering;backend=catalog.Find(session,rendering);
            }
            // The renderer may publish its PID before the addons finish loading.
            if(backend is not null&&route is null)route=await backend.AnalyzeAsync(session,rendering,ct).ConfigureAwait(false);
            if(backend is null||route is not {CapabilityConfirmed:true}||!Regex.IsMatch(route.RuntimeSha256,@"\A[0-9a-fA-F]{64}\z")||!Version.TryParse(rendering.Driver,out var driver)||driver<route.MinimumDriver)
            {Set(version,Dlss5Phase.Unavailable,backend is IDlss5AvailabilityDetails details?details.UnavailableReason:"No disponible para este juego");return;}
            if(gpu?.Luid!=rendering.Luid){await RollbackAsync().ConfigureAwait(false);Set(version,Dlss5Phase.Unavailable,"No disponible");return;}
            if(status.Active)
            {
                var next=await backend.ReadEvidenceAsync(session,ct).ConfigureAwait(false);
                if(!Confirms(next,session,rendering,route,0)||next!.Evaluations<evidence!.Evaluations||next.FramesProcessed<evidence.FramesProcessed)
                {await RollbackAsync().ConfigureAwait(false);retryAttempts++;Set(version,Dlss5Phase.Error,"Error",retryAttempts<MaxRetries,detail:"NR dejó de confirmarse; se restauraron los archivos del juego");return;}
                evidence=next;Set(version,Dlss5Phase.Active,"ON",true,true);
            }
            else if(status.Phase!=Dlss5Phase.Error)Set(version,Dlss5Phase.Available,"OFF",true);
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception ex){string detail=ex.Message;try{await RollbackAsync().ConfigureAwait(false);}catch(Exception recovery){detail+="; recuperación pendiente: "+recovery.Message;}Set(version,Dlss5Phase.Error,"Error",detail:detail);}
        finally{refreshedAt=DateTimeOffset.UtcNow;gate.Release();}
    }
    internal async Task SetEnabledAsync(int pid,DateTimeOffset started,bool enabled)
    {
        await RefreshAsync(pid,started).ConfigureAwait(false);await gate.WaitAsync().ConfigureAwait(false);long version;CancellationToken ct;
        lock(sync){version=generation;ct=cancellation.Token;}
        try
        {
            if(requested!=(pid,started)||session is null||session.Pid!=pid||session.Started!=started||gpu is null||route is null||backend is null||!status.Available)return;
            var latest=await hardware.ReadAsync(pid,started,ct).ConfigureAwait(false);var adapter=Dlss5Capabilities.RenderingGpu(latest);
            if(!latest.SessionAlive||adapter is null||!Supports(adapter)||!Version.TryParse(adapter.Driver,out var driver)||driver<route.MinimumDriver||adapter.Luid!=gpu.Luid||!string.Equals(latest.Executable,session.Executable,StringComparison.OrdinalIgnoreCase))
            {await RollbackAsync().ConfigureAwait(false);Set(version,Dlss5Phase.Unavailable,"No disponible");return;}
            var before=await backend.ReadEvidenceAsync(session,ct).ConfigureAwait(false);long baseline=before?.Evaluations??0;long frames=before?.FramesProcessed??0;
            if(!enabled&&SameSession(before,session,gpu,route)&&before is {ConfirmedOff:true,Enabled:false})
            {evidence=before;Set(version,Dlss5Phase.Available,"OFF",true);return;}
            Set(version,enabled?Dlss5Phase.Preparing:Dlss5Phase.Deactivating,enabled?"Preparando…":"Desactivando…");
            if(enabled&&route.Kind==Dlss5RouteKind.Adapted)await backend.PrepareAsync(session,route,ct).ConfigureAwait(false);
            Set(version,enabled?Dlss5Phase.Activating:Dlss5Phase.Deactivating,enabled?"Activando…":"Desactivando…");
            var commandAt=DateTimeOffset.UtcNow;await backend.SetEnabledAsync(session,enabled,ct).ConfigureAwait(false);
            var after=await backend.ReadEvidenceAsync(session,ct).ConfigureAwait(false);ct.ThrowIfCancellationRequested();
            if(after is null||after.Timestamp<commandAt)throw new InvalidOperationException("Respuesta anterior al comando");
            if(enabled)
            {
                if(!Confirms(after,session,gpu,route,baseline)||!route.AllowsEvaluationEvidence&&after!.FramesProcessed<=frames)throw new InvalidOperationException("NR no confirmado");
                evidence=after;Set(version,Dlss5Phase.Active,"ON",true,true);
            }
            else
            {
                if(!SameSession(after,session,gpu,route)||after!.Enabled||!after.ConfirmedOff)throw new InvalidOperationException("OFF no confirmado");
                evidence=after;Set(version,Dlss5Phase.Available,"OFF",true);
            }
        }
        catch(Exception ex)
        {
            string detail=ex.Message;var recovered=true;
            try{await RollbackAsync().ConfigureAwait(false);}catch(Exception recovery){recovered=false;detail+="; recuperación pendiente: "+recovery.Message;}
            // Only a fully restored game may be retried; an unrecovered one stays blocked until the journal is resolved.
            retryAttempts++;Set(version,Dlss5Phase.Error,"Error",recovered&&retryAttempts<MaxRetries,detail:detail);
        }
        finally{gate.Release();}
    }
    private async Task RollbackAsync()
    {
        if(backend is null||session is null)return;
        try{await backend.SetEnabledAsync(session,false,CancellationToken.None).ConfigureAwait(false);}
        finally{await backend.RestoreAsync(session,CancellationToken.None).ConfigureAwait(false);evidence=null;}
    }
    private static bool SameSession(Dlss5Evidence? value,Dlss5Session session,Dlss5Gpu gpu,Dlss5Route route)=>value is not null&&
        value.Pid==session.Pid&&value.Started==session.Started&&string.Equals(value.AdapterLuid,gpu.Luid,StringComparison.OrdinalIgnoreCase)&&
        string.Equals(value.RuntimeSha256,route.RuntimeSha256,StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(value.Api)&&
        value.Timestamp<=DateTimeOffset.UtcNow.AddSeconds(1)&&DateTimeOffset.UtcNow-value.Timestamp<=route.EvidenceMaxAge;
    internal static bool Confirms(Dlss5Evidence? value,Dlss5Session session,Dlss5Gpu gpu,Dlss5Route route,long baseline)=>
        SameSession(value,session,gpu,route)&&value!.Enabled&&value.CreateFeatureSucceeded&&value.FeatureReady&&value.Evaluations>baseline&&(value.FramesProcessed>0||route.AllowsEvaluationEvidence);
}

