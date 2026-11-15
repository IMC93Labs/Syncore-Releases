using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using SynCore.Core;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public sealed record AgentMessage(string Command,Guid? GameId=null,int ProtocolVersion=1,Guid? OperationId=null);

public sealed class CloudAgentHost(ProtectedGameLaunchCoordinator launches,ResilientCloudEngine cloud,IGameInstallationRepository installations,ISaveProfileRepository profiles,IGameRepository games,AppPaths paths,ApplicationInstanceCoordinator instances,ILogger<CloudAgentHost>? logger=null,IRemoteLibraryService? remoteLibrary=null)
{
    private static readonly JsonSerializerOptions JsonOptions=new(){PropertyNameCaseInsensitive=true};private readonly Dictionary<Guid,DirectProcess> direct=[];private readonly SemaphoreSlim localRecoveryGate=new(1,1),directDetectionGate=new(1,1);private int reconcileAfterResume,recoveryPending;
    public string PipeName=>instances.PipeName;public Func<AgentMessage,CancellationToken,Task<bool>>? CommandHandler{get;set;}
    public void PrepareForSystemSuspend()=>cloud.PrepareForSystemSuspend();
    public void ResumeAfterSystemSuspend(){cloud.ResumeAfterSystemSuspend();Interlocked.Exchange(ref reconcileAfterResume,1);}
    public async Task<int> RunAsync(CancellationToken ct=default)
    {
        if(!instances.OwnsAgent)return 0;instances.Diagnostics.AgentStarted();using var gcStop=CancellationTokenSource.CreateLinkedTokenSource(ct);Task pipeTask=Task.CompletedTask,gcTask=Task.CompletedTask,healthTask=Task.CompletedTask,deletionsTask=Task.CompletedTask;
        try
        {
            try{await RecoverLocalStateAsync(ct);}catch(OperationCanceledException)when(!ct.IsCancellationRequested){}catch(Exception ex)when(ex is not OperationCanceledException){logger?.LogError(ex,"La recuperación del agente quedó pendiente; el agente seguirá disponible.");}
            pipeTask=ListenAsync(ct);gcTask=new RetentionGcBackgroundWorker(async token=>{await cloud.WaitForSystemResumeAsync(token);await cloud.ProcessRetentionGcAsync(token);},ex=>logger?.LogWarning(ex,"GC quedó pendiente; se reintentará en el próximo ciclo.")).RunAsync(gcStop.Token);
            // Maintenance can scan a large remote history. It must not monopolize the
            // durable upload loop; existing per-save-set gates still serialize writes.
            healthTask=new RetentionGcBackgroundWorker(async token=>{await cloud.WaitForSystemResumeAsync(token);if(Volatile.Read(ref recoveryPending)!=0)await RecoverLocalStateAsync(token);else await cloud.RecoverPendingDownloadsAsync(token);await cloud.BackfillManualRecoveryAsync(token);await cloud.ProcessDeferredHistoryAuditsAsync(token);await MonitorProtectionAsync(token);},ex=>logger?.LogWarning(ex,"La revisión Cloud quedó pendiente; la cola sigue disponible."),initialDelay:TimeSpan.Zero,interval:TimeSpan.FromSeconds(30)).RunAsync(gcStop.Token);
            if(remoteLibrary is not null)deletionsTask=new RetentionGcBackgroundWorker(async token=>
            {
                await cloud.WaitForSystemResumeAsync(token);
                await cloud.ReconcileRemoteDeletionsAsync(remoteLibrary,token);
            },ex=>logger?.LogWarning(ex,"La lectura de los borrados remotos se reintentará."),initialDelay:TimeSpan.Zero,interval:TimeSpan.FromMinutes(2)).RunAsync(gcStop.Token);
            while(!ct.IsCancellationRequested){await cloud.WaitForSystemResumeAsync(ct);try{if(Interlocked.Exchange(ref reconcileAfterResume,0)!=0){await RecoverLocalStateAsync(ct);logger?.LogInformation("Cloud reconciliation completed after resume.");}await DetectDirectGamesAsync(ct);await cloud.ProcessRemoteQueueAsync(ct);}catch(OperationCanceledException)when(!ct.IsCancellationRequested){continue;}catch(Exception ex)when(ex is not OperationCanceledException){logger?.LogWarning(ex,"La cola remota durable quedó pendiente; se reintentará.");}await Task.Delay(TimeSpan.FromSeconds(2),ct);}
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        finally{gcStop.Cancel();try{await Task.WhenAll(healthTask,gcTask,deletionsTask);}catch(OperationCanceledException){}try{await pipeTask.WaitAsync(TimeSpan.FromMilliseconds(150),CancellationToken.None);}catch{}instances.Diagnostics.AgentStopped();}
        return 0;
    }
    private async Task RecoverLocalStateAsync(CancellationToken ct){await localRecoveryGate.WaitAsync(ct);try{Interlocked.Exchange(ref recoveryPending,1);await DetectDirectGamesAsync(ct);var recovered=await cloud.RecoverAsync(ct);Interlocked.Exchange(ref recoveryPending,recovered.Any(value=>!value.Success)?1:0);}finally{localRecoveryGate.Release();}}
    public async Task<bool> SendAsync(AgentMessage message,CancellationToken ct=default)=>await instances.SendAsync(message,TimeSpan.FromSeconds(1),ct);
    private async Task ListenAsync(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            await using var server=new NamedPipeServerStream(PipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);try{await server.WaitForConnectionAsync(ct);var sizeBytes=new byte[4];await server.ReadExactlyAsync(sizeBytes,ct);var size=BitConverter.ToInt32(sizeBytes);if(size is<=0 or>4096)throw new InvalidDataException("Mensaje IPC fuera de límites.");var payload=new byte[size];await server.ReadExactlyAsync(payload,ct);var message=JsonSerializer.Deserialize<AgentMessage>(payload,JsonOptions)??throw new InvalidDataException("Mensaje IPC vacío.");var success=message.ProtocolVersion==1&&message.Command switch{"Launch" when message.GameId.HasValue=>(await launches.LaunchAsync(message.GameId.Value,ct)).Success,"Ping"=>true,"QueryStatus"=>true,_=>CommandHandler is not null&&await CommandHandler(message,ct)};await server.WriteAsync(new byte[]{success?(byte)1:(byte)0},CancellationToken.None);await server.FlushAsync(CancellationToken.None);}catch(OperationCanceledException)when(ct.IsCancellationRequested){break;}catch(Exception ex)when(ex is IOException or InvalidDataException or JsonException){}catch(Exception ex){logger?.LogWarning(ex,"El comando del agente falló; el canal sigue disponible para la siguiente solicitud.");}
        }
    }
    private async Task DetectDirectGamesAsync(CancellationToken ct)
    {
        await directDetectionGate.WaitAsync(ct);
        try
        {
        foreach(var pair in direct.ToArray()){if(IsSameProcessAlive(pair.Value))continue;var replacement=FindExactProcess(pair.Value.ExecutablePath,pair.Value.StartedUtc);if(replacement is not null){direct[pair.Key]=replacement;continue;}direct.Remove(pair.Key);await launches.CompleteDirectAsync(pair.Key,ct);}var configured=(await installations.GetAllAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId&&value.IsInstalled&&!string.IsNullOrWhiteSpace(value.ExecutablePath)).ToArray();foreach(var installation in configured){if(direct.ContainsKey(installation.GameId))continue;var expected=Path.GetFullPath(installation.ExecutablePath!);var process=FindExactProcess(expected);if(process is null)continue;var result=await launches.RegisterDirectAsync(installation.GameId,process.ExecutablePath,process.ProcessId,process.StartedUtc,ct);if(result.Success)direct[installation.GameId]=process;}
        }
        finally{directDetectionGate.Release();}
    }
    private async Task MonitorProtectionAsync(CancellationToken ct)
    {
        try
        {
            var allProfiles=await profiles.GetAllAsync(ct);var allGames=await games.GetAllAsync(ct);
            foreach(var profile in allProfiles)
            {
                var game=profile.GameId is Guid gameId?allGames.FirstOrDefault(value=>value.Id==gameId):null;
                if(!IsDefinitivelyObsoleteProfile(profile,game,paths.CurrentDeviceId,OriginalPathIsReparsePoint(profile)))continue;
                await profiles.DeleteAsync(profile.Id,ct);logger?.LogInformation("Referencia local obsoleta retirada para el juego eliminado {GameId}.",profile.GameId);allProfiles=allProfiles.Where(value=>value.Id!=profile.Id).ToArray();
            }
            var gameIds=SelectMonitoredGameIds(allProfiles,allGames,paths.CurrentDeviceId);
            foreach(var gameId in gameIds){var result=await launches.CheckLocalProtectionAsync(gameId,ct);if(!result.Success)logger?.LogWarning("La protección local de {GameId} requiere revisión: {Message}",gameId,result.Message);}
        }
        catch(Exception ex) when(ex is not OperationCanceledException){logger?.LogWarning(ex,"La comprobación periódica de protecciones quedó pendiente.");}
    }
    internal static Guid[] SelectMonitoredGameIds(IEnumerable<SaveProfile> profiles,IEnumerable<Game> games,Guid deviceId)
    {
        var activeGames=games.Where(game=>!game.IsRemovedFromLibrary&&game.RemoteContentDeletedUtc is null).Select(game=>game.Id).ToHashSet();
        return profiles.Where(profile=>profile.DeviceId==deviceId&&profile.GameId is Guid gameId&&activeGames.Contains(gameId)&&profile.JunctionStatus=="Active"&&!string.IsNullOrWhiteSpace(profile.LocalCachePath)).Select(profile=>profile.GameId!.Value).Distinct().ToArray();
    }
    internal static bool IsDefinitivelyObsoleteProfile(SaveProfile profile,Game? game,Guid deviceId,bool originalPathIsReparsePoint)=>profile.DeviceId==deviceId&&game is{IsRemovedFromLibrary:true,RemoteContentDeletedUtc:not null}&&!originalPathIsReparsePoint;
    private static bool OriginalPathIsReparsePoint(SaveProfile profile)
    {
        var path=profile.NormalizedPath??profile.ExpandedOriginalPath;if(string.IsNullOrWhiteSpace(path))return true;
        try{return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);}catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException){return true;}
    }
    private static DirectProcess? FindExactProcess(string expected,DateTimeOffset? notBefore=null){foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(expected))){using(process){try{var started=new DateTimeOffset(process.StartTime);var path=process.MainModule?.FileName;if(path is not null&&Path.GetFullPath(path).Equals(expected,StringComparison.OrdinalIgnoreCase)&&(!notBefore.HasValue||started>=notBefore.Value-TimeSpan.FromSeconds(2)))return new(process.Id,started,Path.GetFullPath(path));}catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){}}}return null;}
    private static bool IsSameProcessAlive(DirectProcess expected){try{using var process=Process.GetProcessById(expected.ProcessId);return !process.HasExited&&Math.Abs((new DateTimeOffset(process.StartTime)-expected.StartedUtc).TotalSeconds)<2;}catch(Exception ex)when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){return false;}}
    private sealed record DirectProcess(int ProcessId,DateTimeOffset StartedUtc,string ExecutablePath);
}

internal sealed class RetentionGcBackgroundWorker(Func<CancellationToken,Task> run,Action<Exception>? onError=null,Func<TimeSpan,CancellationToken,Task>? delay=null,TimeSpan? initialDelay=null,TimeSpan? interval=null)
{
    internal static readonly TimeSpan InitialDelay=TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan Interval=TimeSpan.FromHours(24);
    public async Task RunAsync(CancellationToken ct)
    {
        var wait=delay??Task.Delay;
        try
        {
            await wait(initialDelay??InitialDelay,ct);
            while(!ct.IsCancellationRequested)
            {
                try{await run(ct);}
                catch(OperationCanceledException)when(ct.IsCancellationRequested){break;}
                catch(Exception ex){onError?.Invoke(ex);}
                await wait(interval??Interval,ct);
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
    }
}
