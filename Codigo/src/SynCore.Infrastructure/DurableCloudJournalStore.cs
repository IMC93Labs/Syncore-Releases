using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using SynCore.Core;

namespace SynCore.Infrastructure;

public enum DurableJournalWritePoint { BeforeTemporaryWrite,DuringTemporaryWrite,AfterTemporaryFlush,AfterAtomicReplace }
public interface IDurableJournalFaultInjector { Task HitAsync(DurableJournalWritePoint point,string path,CancellationToken ct=default); }

public sealed class DurableCloudJournalStore
{
    private readonly AppPaths paths;private readonly IDurableJournalFaultInjector? faults;
    public DurableCloudJournalStore(AppPaths paths){this.paths=paths;}
    public DurableCloudJournalStore(AppPaths paths,IDurableJournalFaultInjector faults){this.paths=paths;this.faults=faults;}
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> WriteGates=new(StringComparer.OrdinalIgnoreCase);
    public Task WriteSessionAsync(CloudSessionJournal value,CancellationToken ct=default)=>WriteAsync(Path.Combine(paths.CloudJournalDirectory,"sessions",value.SessionId.ToString("N")+".json"),value,ct,()=>{value.Sequence++;value.UpdatedUtc=DateTimeOffset.UtcNow;value.Checksum=Checksum(value,false);});
    public Task WriteOperationAsync(CloudSyncOperation value,CancellationToken ct=default)=>WriteAsync(Path.Combine(paths.CloudJournalDirectory,"operations",value.OperationId.ToString("N")+".json"),value,ct,()=>{value.Sequence++;value.UpdatedUtc=DateTimeOffset.UtcNow;});
    public async Task<CloudSyncOperation?> ReadOperationAsync(Guid id,CancellationToken ct=default)
    {
        var path=Path.Combine(paths.CloudJournalDirectory,"operations",id.ToString("N")+".json");var current=await TryReadOperationAsync(path,id,ct);var previous=await TryReadOperationAsync(path+".previous",id,ct);
        if(current is null)return previous;if(previous is null)return current;
        return IsTerminal(previous.Stage)&&!IsTerminal(current.Stage)?previous:current;
    }
    public async Task<CloudSessionJournal?> ReadSessionAsync(Guid id,CancellationToken ct=default)
    {
        var path=Path.Combine(paths.CloudJournalDirectory,"sessions",id.ToString("N")+".json");var exists=File.Exists(path)||File.Exists(path+".previous");var current=await TryReadSessionAsync(path,id,ct);var previous=await TryReadSessionAsync(path+".previous",id,ct);if(exists&&current is null&&previous is null)throw new InvalidDataException("Checksum o identidad de journal inválidos o contenido truncado.");
        if(current is null)return previous;if(previous is null)return current;
        return IsTerminalSession(previous.State)&&!IsTerminalSession(current.State)?previous:current;
    }
    public Task WriteLocalApplyAsync(LocalApplyJournal value,CancellationToken ct=default)=>WriteAsync(LocalApplyPath(value.SaveSetId),value,ct);
    public bool HasLocalApplyJournal(Guid saveSetId)=>File.Exists(LocalApplyPath(saveSetId))||File.Exists(LocalApplyPath(saveSetId)+".previous");
    public async Task<IReadOnlyList<LocalApplyJournal>> ReadLocalAppliesAsync(CancellationToken ct=default)
    {
        var recovery=await ReadLocalApplyRecoveryAsync(ct);
        if(recovery.Errors.Count>0)throw new InvalidDataException("No se pudo verificar el journal de promoción local: "+string.Join(", ",recovery.Errors.Keys));
        return recovery.Journals;
    }
    public async Task<LocalApplyRecoveryRead> ReadLocalApplyRecoveryAsync(CancellationToken ct=default)
    {
        var directory=Path.Combine(paths.CloudJournalDirectory,"local-apply");var values=new List<LocalApplyJournal>();var errors=new Dictionary<Guid,string>();
        if(!Directory.Exists(directory))return new(values,errors);
        var files=Directory.EnumerateFiles(directory,"*.json").Concat(Directory.EnumerateFiles(directory,"*.json.previous").Select(value=>value[..^9])).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        foreach(var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out var id))continue;
            // Keep damaged evidence in place. A valid previous checkpoint is sufficient:
            // recovery verifies package identity and the actual active/staging bytes again.
            var value=await ReadLocalApplyCandidateAsync(file,id,ct)??await ReadLocalApplyCandidateAsync(file+".previous",id,ct);
            if(value is not null)values.Add(value);else errors[id]="El journal de promoción local y su copia anterior no son válidos o no están disponibles; se conservan todas las copias de la partida.";
        }
        return new(values,errors);
    }
    private static async Task<LocalApplyJournal?> ReadLocalApplyCandidateAsync(string file,Guid saveSetId,CancellationToken ct)
    {
        try
        {
            var value=await ReadAsync<LocalApplyJournal>(file,ct);
            return value is not null&&value.SaveSetId==saveSetId&&value.GameId!=Guid.Empty&&value.DeviceId!=Guid.Empty&&value.OperationId!=Guid.Empty&&Enum.IsDefined(value.Stage)
                &&!string.IsNullOrWhiteSpace(value.CommitId)&&!string.IsNullOrWhiteSpace(value.PackageId)&&!string.IsNullOrWhiteSpace(value.ActivePath)
                &&!string.IsNullOrWhiteSpace(value.StagingPath)&&!string.IsNullOrWhiteSpace(value.PreviousPath)&&!string.IsNullOrWhiteSpace(value.DownloadPath)?value:null;
        }
        catch(JsonException){return null;}
        catch(InvalidDataException){return null;}
        catch(IOException){return null;}
        catch(UnauthorizedAccessException){return null;}
    }
    public async Task DeleteLocalApplyAsync(Guid saveSetId,CancellationToken ct=default)
    {
        var path=Path.GetFullPath(LocalApplyPath(saveSetId));var gate=WriteGates.GetOrAdd(path,_=>new(1,1));await gate.WaitAsync(ct);
        try{if(!Directory.Exists(Path.GetDirectoryName(path)))return;await using var processLock=await AcquireWriteLockAsync(path,ct);ct.ThrowIfCancellationRequested();if(File.Exists(path))File.Delete(path);var previous=path+".previous";if(File.Exists(previous))File.Delete(previous);}
        finally{gate.Release();}
    }
    private string LocalApplyPath(Guid saveSetId)=>Path.Combine(paths.CloudJournalDirectory,"local-apply",saveSetId.ToString("N")+".json");
    private static string Checksum(CloudSessionJournal value,bool withChecksum){var json=JsonSerializer.Serialize(new{value.SessionId,value.GameId,value.SaveSetId,value.DeviceId,value.DeviceDisplayName,value.LaunchOrigin,value.BaseCommitId,value.BaseManifestHash,value.State,value.StartedUtc,value.EndedUtc,value.Duration,value.FilesChanged,value.BytesChanged,value.WasInterrupted,value.WasOffline,value.ExitCode,value.MainProcessPath,value.MainProcessId,value.ProcessStartUtc,value.OperationId,value.UpdatedUtc,value.Sequence,Checksum=withChecksum?value.Checksum:""});return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));}
    private static async Task<T?> ReadAsync<T>(string path,CancellationToken ct)
    {
        try
        {
            await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
            using var document=await JsonDocument.ParseAsync(stream,cancellationToken:ct);var value=document.RootElement.Deserialize<T>(JsonOptions);
            // Legacy journals remain readable. New checkpoints detect valid-JSON bit rot
            // before a changed stage or path can authorize reconciliation or cleanup.
            if(value is not null&&document.RootElement.TryGetProperty("DurableChecksum",out var checksum))
            {
                if(checksum.ValueKind!=JsonValueKind.String||!ValidChecksum(checksum.GetString(),JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions)))throw new InvalidDataException("Checksum durable del journal inválido.");
            }
            return value;
        }
        catch(FileNotFoundException){return default;}
        catch(DirectoryNotFoundException){return default;}
    }
    private static bool ValidChecksum(string? checksum,byte[] bytes)
    {
        try{return !string.IsNullOrWhiteSpace(checksum)&&CryptographicOperations.FixedTimeEquals(Convert.FromHexString(checksum),SHA256.HashData(bytes));}
        catch(FormatException){return false;}
    }
    private static async Task<T?> TryReadAsync<T>(string path,CancellationToken ct){try{return await ReadAsync<T>(path,ct);}catch(JsonException){return default;}catch(InvalidDataException){return default;}catch(IOException){return default;}catch(UnauthorizedAccessException){return default;}}
    private static async Task<CloudSyncOperation?> TryReadOperationAsync(string path,Guid id,CancellationToken ct){var value=await TryReadAsync<CloudSyncOperation>(path,ct);return value is not null&&value.OperationId==id&&id!=Guid.Empty&&value.GameId!=Guid.Empty&&value.SaveSetId!=Guid.Empty&&Enum.IsDefined(value.Stage)?value:null;}
    private static async Task<CloudSessionJournal?> TryReadSessionAsync(string path,Guid id,CancellationToken ct){var value=await TryReadAsync<CloudSessionJournal>(path,ct);if(value is null||value.SessionId!=id||value.SessionId==Guid.Empty||value.GameId==Guid.Empty||value.SaveSetId==Guid.Empty||value.DeviceId==Guid.Empty||string.IsNullOrWhiteSpace(value.Checksum))return null;try{return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(value.Checksum),Convert.FromHexString(Checksum(value,false)))?value:null;}catch(FormatException){return null;}}
    private static bool IsTerminal(CloudOperationStage stage)=>stage is CloudOperationStage.Completed or CloudOperationStage.Superseded or CloudOperationStage.Blocked;
    private static bool IsTerminalSession(CloudEngineState state)=>state is CloudEngineState.Synced or CloudEngineState.Conflict or CloudEngineState.ReadyToPlay;
    private async Task WriteAsync<T>(string path,T value,CancellationToken ct,Action? prepare=null)
    {
        path=Path.GetFullPath(path);var gate=WriteGates.GetOrAdd(path,_=>new(1,1));await gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);await using var processLock=await AcquireWriteLockAsync(path,ct);
            if(await WouldRegressTerminalAsync(value,ct))return;
            prepare?.Invoke();
            var temp=path+".tmp";var previous=path+".previous";var bytes=JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions);
            if(value is CloudSyncOperation or LocalApplyJournal)
            {
                var json=JsonNode.Parse(bytes)!.AsObject();json["DurableChecksum"]=Convert.ToHexString(SHA256.HashData(bytes));bytes=JsonSerializer.SerializeToUtf8Bytes(json,JsonOptions);
            }
            await HitAsync(DurableJournalWritePoint.BeforeTemporaryWrite,path,ct);
            await using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.WriteThrough))
            {
                var split=Math.Max(1,bytes.Length/2);await stream.WriteAsync(bytes.AsMemory(0,split),ct);await HitAsync(DurableJournalWritePoint.DuringTemporaryWrite,path,ct);if(split<bytes.Length)await stream.WriteAsync(bytes.AsMemory(split),ct);await stream.FlushAsync(ct);stream.Flush(true);
            }
            await HitAsync(DurableJournalWritePoint.AfterTemporaryFlush,path,ct);
            await PreserveInvalidCheckpointAsync(path,value,ct);await PreserveInvalidCheckpointAsync(previous,value,ct);
            if(File.Exists(path)){try{File.Replace(temp,path,previous,true);}catch(PlatformNotSupportedException){File.Move(path,previous,true);File.Move(temp,path,true);}}else File.Move(temp,path);
            await HitAsync(DurableJournalWritePoint.AfterAtomicReplace,path,ct);
        }
        finally{gate.Release();}
    }
    private async Task<bool> WouldRegressTerminalAsync<T>(T value,CancellationToken ct)
    {
        if(value is CloudSyncOperation operation&&!IsTerminal(operation.Stage))
        {
            var durable=await ReadOperationAsync(operation.OperationId,ct);return durable is not null&&durable.GameId==operation.GameId&&durable.SaveSetId==operation.SaveSetId&&IsTerminal(durable.Stage);
        }
        if(value is CloudSessionJournal session&&!IsTerminalSession(session.State))
        {
            try{var durable=await ReadSessionAsync(session.SessionId,ct);return durable is not null&&durable.GameId==session.GameId&&durable.SaveSetId==session.SaveSetId&&durable.DeviceId==session.DeviceId&&IsTerminalSession(durable.State);}
            catch(InvalidDataException){}
        }
        return false;
    }
    private static async Task PreserveInvalidCheckpointAsync<T>(string path,T expected,CancellationToken ct)
    {
        if(!File.Exists(path))return;
        var valid=expected switch
        {
            CloudSyncOperation operation=>await TryReadOperationAsync(path,operation.OperationId,ct) is not null,
            CloudSessionJournal session=>await TryReadSessionAsync(path,session.SessionId,ct) is not null,
            LocalApplyJournal apply=>await ReadLocalApplyCandidateAsync(path,apply.SaveSetId,ct) is not null,
            _=>true
        };
        if(!valid)File.Move(path,path+".corrupt-"+Guid.NewGuid().ToString("N"));
    }
    private static async Task<FileStream> AcquireWriteLockAsync(string path,CancellationToken ct)
    {
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            try{return new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException error)when((error.HResult&0xffff) is 32 or 33){await Task.Delay(25,ct);}
        }
    }
    private Task HitAsync(DurableJournalWritePoint point,string path,CancellationToken ct)=>faults?.HitAsync(point,path,ct)??Task.CompletedTask;
}

public enum LocalApplyStage { Prepared,PreviousPreserved,ActivePromoted,MetadataCommitted }
public sealed record LocalApplyRecoveryRead(IReadOnlyList<LocalApplyJournal> Journals,IReadOnlyDictionary<Guid,string> Errors);
public sealed record LocalApplyJournal(Guid SaveSetId,Guid GameId,Guid DeviceId,Guid OperationId,string CommitId,string PackageId,string? PreviousPackageId,string ActivePath,string StagingPath,string PreviousPath,string DownloadPath,LocalApplyStage Stage,string? OriginalContentHash=null);
