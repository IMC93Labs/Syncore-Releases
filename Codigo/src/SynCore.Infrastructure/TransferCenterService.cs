using System.Collections.Concurrent;
using SynCore.Core;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public enum TransferStage { Queued,Preparing,Uploading,Downloading,Verifying,Retrying,OfflinePending,Completed,Error }
public sealed record TransferOperationSnapshot(Guid OperationId,Guid? GameId,string GameName,string Operation,TransferStage Stage,long BytesTransferred=0,long? TotalBytes=null,string? Error=null,string? CurrentItem=null)
{
    public bool IsBlocking=>Stage is not TransferStage.Completed;
    public bool IsCritical=>Stage is TransferStage.Preparing or TransferStage.Uploading or TransferStage.Downloading or TransferStage.Verifying;
    // This model represents cloud transport only. Local save writes, restores,
    // migrations and junction changes are tracked outside the transfer center.
    public bool IsCriticalForUpdaterShutdown=>false;
    public bool IsError=>Stage==TransferStage.Error;
    public bool IsOffline=>Stage==TransferStage.OfflinePending;
    public double? Percentage=>TotalBytes is >0?Math.Clamp(BytesTransferred*100d/TotalBytes.Value,0,100):null;
    public string StageText=>Stage switch{TransferStage.Queued=>"En cola",TransferStage.Preparing=>"Preparando",TransferStage.Uploading=>"Subiendo",TransferStage.Downloading=>"Descargando",TransferStage.Verifying=>"Verificando",TransferStage.Retrying=>"Reintentando",TransferStage.OfflinePending=>"Sin conexión",TransferStage.Completed=>"✓ Todo sincronizado",_=>"Error"};
}
public sealed record TransferCenterSnapshot(IReadOnlyList<TransferOperationSnapshot> Operations,string GlobalStatus,bool IsVisible,bool HasBlockingWork,bool HasError,int PendingCount,bool JustCompleted=false)
{
    public static TransferCenterSnapshot Empty {get;}=new([],"Todo sincronizado",false,false,false,0);
    public double? GlobalPercentage
    {
        get
        {
            var pending=Operations.Where(value=>value.IsBlocking).ToArray();
            return pending.Length>0&&pending.All(value=>value.TotalBytes is >0)
                ?Math.Clamp(pending.Sum(value=>value.BytesTransferred)*100d/pending.Sum(value=>value.TotalBytes!.Value),0,100)
                :null;
        }
    }
    public bool HasCriticalWork=>Operations.Any(value=>value.IsCritical);
    public bool HasCriticalForUpdaterShutdown=>Operations.Any(value=>value.IsCriticalForUpdaterShutdown);
    public bool HasRecoverableCloudWork=>Operations.Any(value=>value.IsBlocking&&!value.IsCriticalForUpdaterShutdown);
    // Low-level Drive reads have no game identity. They must not be presented as a second game.
    public int PendingGameCount
    {
        get
        {
            var games=LogicalGameGroups().Count();return games==0&&Operations.Any(value=>value.IsBlocking)?1:games;
        }
    }
    public string PrimaryGameName
    {
        get
        {
            var games=LogicalGameGroups().Select(group=>group.Select(value=>value.GameName).FirstOrDefault(value=>!string.IsNullOrWhiteSpace(value))??"Juego sin nombre").ToArray();
            return games.Length switch{0=>"Google Drive",1=>games[0],_=>$"{games.Length} juegos"};
        }
    }
    private IEnumerable<IGrouping<string,TransferOperationSnapshot>> LogicalGameGroups()=>Operations.Where(value=>value.IsBlocking&&value.GameId.HasValue).GroupBy(value=>value.GameId!.Value.ToString("N"),StringComparer.OrdinalIgnoreCase);
    public string CompactStatus
    {
        get
        {
            var pending=Operations.Where(value=>value.IsBlocking).ToArray();
            if(pending.Any(value=>value.IsError))return "Error de sincronización";
            if(pending.Any(value=>value.IsOffline))return "Sin conexión · Sincronización pendiente";
            if(pending.Any(value=>value.Stage==TransferStage.Uploading))return "Subiendo datos...";
            if(pending.Any(value=>value.Stage==TransferStage.Downloading))return "Descargando datos...";
            if(pending.Any(value=>value.Stage==TransferStage.Verifying))return "Verificando datos...";
            if(pending.Any(value=>value.Stage==TransferStage.Retrying))return "Reintentando conexión...";
            if(pending.Any(value=>value.Stage==TransferStage.Queued))return "En cola para sincronizar...";
            return pending.Length>0?"Preparando datos...":"Todo sincronizado";
        }
    }
}

public sealed class TransferCenterService
{
    private static readonly TimeSpan VisualDelay=TimeSpan.FromSeconds(1);private static readonly TimeSpan CompletionQuiet=TimeSpan.FromSeconds(1.2);private static readonly TimeSpan CompletionVisible=TimeSpan.FromSeconds(3);private static readonly TimeSpan ActivityVisible=TimeSpan.FromSeconds(5);
    private const string NotificationsKey="transferCenter.showNotifications";private readonly ISettingsRepository? settings;
    private readonly object gate=new();private readonly Dictionary<Guid,TransferOperationSnapshot> operations=[];private readonly Dictionary<Guid,int> references=[];private readonly Dictionary<Guid,DateTimeOffset> progressActivity=[];private CancellationTokenSource? completionDelay;private CancellationTokenSource? visualRefresh;private TransferCenterSnapshot current=TransferCenterSnapshot.Empty;private bool manuallyHidden,visualSuppressed,batchWasPublished;private bool notificationsEnabled=true;private string lastPublishedStatus=TransferCenterSnapshot.Empty.CompactStatus;
    private readonly ILogger<TransferCenterService>? logger;
    private CancellationTokenSource? activityNoticeDelay;private bool activityNoticeHidden;
    public TransferCenterService(ISettingsRepository? settings=null,ILogger<TransferCenterService>? logger=null){this.settings=settings;this.logger=logger;}
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,string> gameNames=new();
    /// <summary>Operations that only know the game's identifier are shown with its name.</summary>
    public void RememberGameNames(IEnumerable<Game> games){foreach(var game in games)if(!string.IsNullOrWhiteSpace(game.Name))gameNames[game.Id]=game.Name;}
    private string? NameFor(Guid? gameId,string? gameName)
    {
        if(gameId is not {} id)return gameName;
        if(!string.IsNullOrWhiteSpace(gameName)){gameNames[id]=gameName;return gameName;}
        return gameNames.TryGetValue(id,out var known)?known:gameName;
    }
    private readonly AsyncLocal<int> backgroundDepth=new();
    private readonly HashSet<Guid> backgroundOperations=[];
    public IDisposable EnterBackgroundWork(){var before=backgroundDepth.Value;backgroundDepth.Value=before+1;return new BackgroundScope(()=>backgroundDepth.Value=before);}
    private sealed class BackgroundScope(Action restore):IDisposable{public void Dispose()=>restore();}
    public event EventHandler<TransferCenterSnapshot>? Changed;
    public TransferCenterSnapshot Current{get{lock(gate)return current;}}
    public bool NotificationsEnabled{get{lock(gate)return notificationsEnabled;}}
    public async Task InitializeAsync(CancellationToken ct=default){if(settings is null)return;var stored=await settings.GetAsync(NotificationsKey,ct);lock(gate)notificationsEnabled=!bool.TryParse(stored,out var enabled)||enabled;}
    public async Task SetNotificationsEnabledAsync(bool enabled,CancellationToken ct=default){TransferCenterSnapshot value;lock(gate){notificationsEnabled=enabled;value=Rebuild(false);}if(settings is not null)await settings.SetAsync(NotificationsKey,enabled.ToString(),ct);EmitChanged(value);}

    public async Task RestorePendingAsync(ICloudStateRepository repository,IGameRepository games,Guid deviceId,CancellationToken ct=default)
    {
        var sets=(await repository.GetSaveSetsAsync(ct)).Where(value=>value.DeviceId==deviceId).ToDictionary(value=>value.Id);foreach(var operation in await repository.GetIncompleteOperationsAsync(ct)){if(IsTracked(operation.OperationId)||!sets.TryGetValue(operation.SaveSetId,out var set))continue;var game=await games.GetAsync(set.GameId,ct);if(game is null||game.IsRemovedFromLibrary||game.RemoteDeletePending||game.RemoteContentDeletedUtc.HasValue)continue;var hasDurableGeneration=!string.IsNullOrWhiteSpace(operation.PackageId);var stage=set.State==CloudEngineState.OfflinePending?TransferStage.OfflinePending:operation.Stage==CloudOperationStage.Interrupted&&!hasDurableGeneration?TransferStage.Error:TransferStage.Queued;string? currentItem=null;if(hasDurableGeneration){var package=await repository.GetPackageAsync(operation.PackageId!,ct);currentItem=package is null?operation.PackageId+".gshpack":Path.GetFileName(package.LocalPath);}StartOrUpdate(operation.OperationId,set.GameId,game.Name,"Current / Previous",stage,currentItem:currentItem);if(stage==TransferStage.Error)Fail(operation.OperationId,operation.Error??"La operación pendiente requiere atención.");}
    }

    private bool IsTracked(Guid operationId){lock(gate)return operations.ContainsKey(operationId);}
    public DateTimeOffset? GetLastProgressUtc(Guid operationId){lock(gate)return progressActivity.TryGetValue(operationId,out var value)?value:null;}
    private readonly AsyncLocal<RemoteProgressScope?> remoteProgressScope=new();
    internal bool HasRemoteProgressScope=>remoteProgressScope.Value is {Active:true};
    // Ownership follows the awaited operation, not whichever child transfer ID
    // happens to be visible. Unrelated tasks cannot keep this watchdog alive.
    internal RemoteProgressScope ObserveRemoteProgress()
    {
        var scope=new RemoteProgressScope(this,remoteProgressScope.Value);remoteProgressScope.Value=scope;return scope;
    }
    internal void VerifiedRemoteStep(string identity)
    {
        if(!HasRemoteProgressScope)return;
        lock(gate)for(var scope=remoteProgressScope.Value;scope is not null&&scope.Active;scope=scope.Parent)
            if(scope.Seen.Add(identity))scope.LastProgressUtc=DateTimeOffset.UtcNow;
    }
    internal sealed class RemoteProgressScope(TransferCenterService owner,RemoteProgressScope? parent):IDisposable
    {
        internal readonly RemoteProgressScope? Parent=parent;
        internal readonly HashSet<string> Seen=new(StringComparer.Ordinal);
        internal bool Active=true;
        internal DateTimeOffset? LastProgressUtc;
        internal DateTimeOffset? Read(){lock(owner.gate)return LastProgressUtc;}
        public void Dispose(){lock(owner.gate){Active=false;Seen.Clear();}owner.remoteProgressScope.Value=Parent;}
    }

    public void StartOrUpdate(Guid operationId,Guid? gameId,string? gameName,string operation,TransferStage stage,long transferred=0,long? total=null,string? currentItem=null,bool acquireReference=false)
    {
        gameName=NameFor(gameId,gameName);TransferCenterSnapshot value;lock(gate){if(operations.Count==0&&completionDelay is null)ResetActivityNotice();completionDelay?.Cancel();completionDelay?.Dispose();completionDelay=null;if(operations.TryGetValue(operationId,out var prior)){if(acquireReference)references[operationId]=references.GetValueOrDefault(operationId,1)+1;var updated=prior with{GameId=gameId??prior.GameId,GameName=string.IsNullOrWhiteSpace(gameName)?prior.GameName:gameName,Operation=prior.GameId.HasValue?prior.Operation:operation,Stage=stage,BytesTransferred=transferred,TotalBytes=total??prior.TotalBytes,Error=null,CurrentItem=currentItem??prior.CurrentItem};operations[operationId]=updated;if(IsRealProgress(prior,updated))progressActivity[operationId]=DateTimeOffset.UtcNow;}else{references[operationId]=1;if(backgroundDepth.Value>0)backgroundOperations.Add(operationId);operations[operationId]=new(operationId,gameId,gameName??"",operation,stage,transferred,total,null,currentItem);progressActivity[operationId]=DateTimeOffset.UtcNow;}value=Rebuild(false);}Publish(value,false);
    }
    public void Report(Guid operationId,TransferStage stage,long transferred=0,long? total=null,string? operation=null)
    {
        TransferCenterSnapshot? value=null;lock(gate)if(operations.TryGetValue(operationId,out var prior)){var updated=prior with{Stage=stage,BytesTransferred=transferred,TotalBytes=total??prior.TotalBytes,Operation=operation??prior.Operation,Error=null};operations[operationId]=updated;if(IsRealProgress(prior,updated))progressActivity[operationId]=DateTimeOffset.UtcNow;value=Rebuild(false);}if(value is not null)Publish(value,false);
    }
    // A logical operation can move from a byte-counted package transfer to metadata, copies or
    // reconciliation work where a truthful byte total is not available. Do not leave the old
    // "100 %" on screen while that real work is still pending.
    public void ReportIndeterminate(Guid operationId,TransferStage stage,string? operation=null)
    {
        TransferCenterSnapshot? value=null;lock(gate)if(operations.TryGetValue(operationId,out var prior)){var updated=prior with{Stage=stage,BytesTransferred=0,TotalBytes=null,Operation=operation??prior.Operation,Error=null};operations[operationId]=updated;if(IsRealProgress(prior,updated))progressActivity[operationId]=DateTimeOffset.UtcNow;value=Rebuild(false);}if(value is not null)Publish(value,false);
    }
    public void Complete(Guid operationId)
    {
        TransferCenterSnapshot? value=null;CancellationTokenSource? delay=null;var completed=false;lock(gate)if(operations.ContainsKey(operationId)){var count=references.GetValueOrDefault(operationId,1)-1;if(count>0){references[operationId]=count;value=Rebuild(false);}else{references.Remove(operationId);operations.Remove(operationId);backgroundOperations.Remove(operationId);progressActivity.Remove(operationId);var stillBlocking=operations.Values.Any(item=>item.IsBlocking);value=Rebuild(false);if(!stillBlocking){completed=true;visualRefresh?.Cancel();visualRefresh?.Dispose();visualRefresh=null;completionDelay?.Cancel();completionDelay?.Dispose();completionDelay=delay=new();}}}if(value is not null&&!completed)Publish(value,false);if(delay is not null)_=CompleteAfterQuietAsync(delay);
    }
    public void Fail(Guid operationId,string error,bool offline=false)
    {
        TransferCenterSnapshot? value=null;lock(gate)if(operations.TryGetValue(operationId,out var prior)){var count=references.GetValueOrDefault(operationId,1);if(count>1)references[operationId]=count-1;if(prior.Stage==(offline?TransferStage.OfflinePending:TransferStage.Error)&&prior.Error==error)return;if(!offline)backgroundOperations.Remove(operationId);operations[operationId]=prior with{Stage=offline?TransferStage.OfflinePending:TransferStage.Error,Error=error};value=Rebuild(false);}if(value is not null)Publish(value,true);
    }
    public void Retry(Guid operationId){Report(operationId,TransferStage.Retrying);}
    public void Cancel(Guid operationId){TransferCenterSnapshot? value=null;lock(gate)if(operations.ContainsKey(operationId)){var count=references.GetValueOrDefault(operationId,1)-1;if(count>0)references[operationId]=count;else{references.Remove(operationId);operations.Remove(operationId);backgroundOperations.Remove(operationId);progressActivity.Remove(operationId);}value=Rebuild(false);}if(value is not null)EmitChanged(value);}
    // Cloud operations are durable. The worker is cancelled during application
    // shutdown and resumes/reconciles persisted work on the next start.
    public int DeferRecoverableWorkForUpdate()
    {
        TransferCenterSnapshot value;int deferred;
        lock(gate)
        {
            var ids=operations.Values.Where(value=>value.IsBlocking&&!value.IsCriticalForUpdaterShutdown).Select(value=>value.OperationId).ToArray();
            foreach(var id in ids){references.Remove(id);operations.Remove(id);backgroundOperations.Remove(id);progressActivity.Remove(id);}
            deferred=ids.Length;value=Rebuild(false);
        }
        if(deferred>0)EmitChanged(value);
        return deferred;
    }
    public void HideManually(){TransferCenterSnapshot value;lock(gate){manuallyHidden=true;value=Rebuild(false);}EmitChanged(value);}
    internal void PromoteToForeground(Guid operationId)
    {
        TransferCenterSnapshot value;lock(gate){if(!backgroundOperations.Remove(operationId))return;value=Rebuild(false);}Publish(value,false);
    }
    public void SetVisualSuppressed(bool suppressed){TransferCenterSnapshot value;lock(gate){if(visualSuppressed==suppressed)return;visualSuppressed=suppressed;value=Rebuild(false);}EmitChanged(value);}
    public void Clear(Guid operationId){TransferCenterSnapshot value;lock(gate){references.Remove(operationId);operations.Remove(operationId);backgroundOperations.Remove(operationId);progressActivity.Remove(operationId);value=Rebuild(false);}EmitChanged(value);}
    private void EmitChanged(TransferCenterSnapshot value)
    {
        CancellationTokenSource? notice=null;string previous;lock(gate){previous=lastPublishedStatus;lastPublishedStatus=value.CompactStatus;if(value.IsVisible&&value.HasBlockingWork&&!value.HasError&&!value.Operations.Any(item=>item.IsOffline)&&!activityNoticeHidden&&activityNoticeDelay is null){batchWasPublished=true;activityNoticeDelay=notice=new();}}
        if(!string.Equals(previous,value.CompactStatus,StringComparison.Ordinal))logger?.LogInformation("Transfer footer transition. From={From}; To={To}; Operations={Operations}",previous,value.CompactStatus,string.Join(',',value.Operations.Where(item=>item.IsBlocking).Select(item=>item.OperationId.ToString("N"))));
        Changed?.Invoke(this,value);
        if(notice is not null)_=HideActivityNoticeAsync(notice);
    }
    // Only the transient presentation expires. Work, progress and verification remain tracked.
    private void ResetActivityNotice(){activityNoticeDelay?.Cancel();activityNoticeDelay=null;activityNoticeHidden=false;}
    private async Task HideActivityNoticeAsync(CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(ActivityVisible,request.Token);TransferCenterSnapshot value;
            lock(gate){if(!ReferenceEquals(activityNoticeDelay,request))return;activityNoticeHidden=true;if(!current.HasBlockingWork)return;value=Rebuild(false);}
            EmitChanged(value);
        }
        catch(OperationCanceledException){}finally{lock(gate){if(ReferenceEquals(activityNoticeDelay,request))activityNoticeDelay=null;request.Dispose();}}
    }
    private static bool IsRealProgress(TransferOperationSnapshot prior,TransferOperationSnapshot updated)=>updated.BytesTransferred>prior.BytesTransferred||updated.Stage!=prior.Stage||!string.Equals(updated.CurrentItem,prior.CurrentItem,StringComparison.Ordinal);
    private TransferCenterSnapshot Rebuild(bool completed)
    {
        var values=operations.Values.OrderByDescending(value=>value.IsError).ThenBy(value=>value.GameName).ThenBy(value=>value.Operation).ToArray();var blocking=values.Count(value=>value.IsBlocking);var error=values.Any(value=>value.IsError);var offline=values.Any(value=>value.IsOffline);var visibleWork=values.Any(value=>value.IsBlocking&&!backgroundOperations.Contains(value.OperationId));var status=error?"Error de sincronización":offline?$"Sin conexión · {blocking} pendientes":blocking>0?$"Sincronizando · {blocking} pendientes":"Todo sincronizado";current=new(values,status,!visualSuppressed&&notificationsEnabled&&((visibleWork&&(!activityNoticeHidden||error||offline))||completed)&&!manuallyHidden,blocking>0,error,blocking,completed);return current;
    }
    private void Publish(TransferCenterSnapshot value,bool immediate)
    {
        CancellationTokenSource? request=null;lock(gate){if(immediate){visualRefresh?.Cancel();visualRefresh?.Dispose();visualRefresh=null;}else if(visualRefresh is null)visualRefresh=request=new();}
        if(immediate){lock(gate)batchWasPublished|=value.IsVisible;EmitChanged(value);}else if(request is not null)_=PublishDelayedAsync(request);
    }
    private async Task PublishDelayedAsync(CancellationTokenSource request)
    {
        try{await Task.Delay(VisualDelay,request.Token);TransferCenterSnapshot value;lock(gate){if(!ReferenceEquals(visualRefresh,request))return;visualRefresh=null;value=current;batchWasPublished|=value.IsVisible;}EmitChanged(value);}catch(OperationCanceledException){}finally{request.Dispose();}
    }
    private async Task CompleteAfterQuietAsync(CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(CompletionQuiet,request.Token);TransferCenterSnapshot value;var announce=true;var publish=true;lock(gate){if(!ReferenceEquals(completionDelay,request)||operations.Values.Any(item=>item.IsBlocking))return;if(!batchWasPublished){completionDelay=null;current=TransferCenterSnapshot.Empty;value=current;announce=false;publish=!string.Equals(lastPublishedStatus,value.CompactStatus,StringComparison.Ordinal);}else value=Rebuild(true);}if(publish)EmitChanged(value);if(!announce)return;
            await Task.Delay(CompletionVisible,request.Token);lock(gate){if(!ReferenceEquals(completionDelay,request)||operations.Values.Any(item=>item.IsBlocking))return;completionDelay=null;batchWasPublished=false;ResetActivityNotice();current=TransferCenterSnapshot.Empty;value=current;}EmitChanged(value);
        }
        catch(OperationCanceledException){}finally{request.Dispose();}
    }
}
