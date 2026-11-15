using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;

namespace SynCore.Infrastructure;

public interface ICloudRepairAuthorizationEpoch
{
    Task<string> GetRepairAuthorizationEpochAsync(CancellationToken ct=default);
}

// Retry state belongs to an immutable work revision, not to the lifetime of the agent.
public sealed class CloudRepairRetryJournal(string directory, TimeProvider? time = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> Gates=new(StringComparer.OrdinalIgnoreCase);
    public sealed record Entry(string Revision, int Attempts, DateTimeOffset RetryAfter, bool RequiresAttention, string Error)
    {
        public bool? Retryable { get; init; }
        public bool InvalidJournal { get; init; }
        public long Sequence { get; init; }
    }
    private string FileFor(string key) => Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
    public async Task<Entry?> ReadAsync(string key, CancellationToken ct = default)
    {
        var file=FileFor(key);var primary=await ReadFileAsync(file,ct);
        var backup=await ReadFileAsync(file+".previous",ct);
        if(primary.Entry is not null)
        {
            if(backup.Entry is null)return primary.Entry;
            // A legacy primary has no comparable sequence. For different work
            // revisions it remains authoritative until a classified write replaces it.
            if(primary.Entry.Sequence==0&&primary.Entry.Revision!=backup.Entry.Revision)return primary.Entry;
            if(primary.Entry.Revision==backup.Entry.Revision)
            {
                // A later sequence cannot silently clear a terminal budget for the
                // same revision. Only ResetAsync explicitly clears both checkpoints.
                if(primary.Entry.RequiresAttention!=backup.Entry.RequiresAttention)return primary.Entry.RequiresAttention?primary.Entry:backup.Entry;
                if(primary.Entry.Attempts!=backup.Entry.Attempts)return primary.Entry.Attempts>backup.Entry.Attempts?primary.Entry:backup.Entry;
            }
            return backup.Entry.Sequence>primary.Entry.Sequence?backup.Entry:primary.Entry;
        }
        if(backup.Entry is not null)return backup.Entry;
        return primary.Invalid||backup.Invalid
            ?new Entry(string.Empty,0,DateTimeOffset.MaxValue,true,"El journal de reintentos está dañado; se conserva sin reiniciar su presupuesto."){Retryable=false,InvalidJournal=true}
            :null;
    }
    private static async Task<(Entry? Entry,bool Invalid)> ReadFileAsync(string file,CancellationToken ct)
    {
        try
        {
            await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,4096,FileOptions.Asynchronous|FileOptions.SequentialScan);
            using var document=await JsonDocument.ParseAsync(stream,cancellationToken:ct);
            var entry=document.RootElement.Deserialize<Entry>();
            JsonElement checksum=default,format=default;
            var hasChecksum=document.RootElement.ValueKind==JsonValueKind.Object&&document.RootElement.TryGetProperty("DurableChecksum",out checksum);
            var hasFormat=document.RootElement.ValueKind==JsonValueKind.Object&&document.RootElement.TryGetProperty("DurableFormatVersion",out format);
            if(entry is not null&&(hasChecksum||hasFormat)
                &&(!hasChecksum||!hasFormat||format.ValueKind!=JsonValueKind.Number||!format.TryGetInt32(out var version)||version!=1
                    ||checksum.ValueKind!=JsonValueKind.String||!ValidChecksum(checksum.GetString(),JsonSerializer.SerializeToUtf8Bytes(entry))))return(null,true);
            return entry is not null&&!entry.InvalidJournal&&!string.IsNullOrWhiteSpace(entry.Revision)&&entry.Attempts>0&&entry.Sequence>=0&&entry.RetryAfter!=default&&entry.Error is not null
                ?(entry,false):(null,true);
        }
        catch(FileNotFoundException){return(null,false);}
        catch(DirectoryNotFoundException){return(null,false);}
        catch(JsonException){return(null,true);}
        catch(IOException){return(null,true);}
        catch(UnauthorizedAccessException){return(null,true);}
    }
    private static bool ValidChecksum(string? checksum,byte[] bytes)
    {
        try{return !string.IsNullOrWhiteSpace(checksum)&&CryptographicOperations.FixedTimeEquals(Convert.FromHexString(checksum),SHA256.HashData(bytes));}
        catch(FormatException){return false;}
    }
    internal static TimeSpan RetryDelay(int attempts)=>TimeSpan.FromMinutes(Math.Min(120,2*Math.Pow(2,Math.Min(6,attempts-1))));
    private bool RetryDelayElapsed(Entry entry)
    {
        var remaining=entry.RetryAfter-clock.GetUtcNow();
        // A corrected wall clock can precede the recorded failure. Keep its attempt
        // budget, but do not strand transient work until the old future date arrives.
        return remaining<=TimeSpan.Zero||remaining>RetryDelay(entry.Attempts);
    }
    public async Task<bool> CanAttemptAsync(string key, string revision, CancellationToken ct = default)
    {
        var entry = await ReadAsync(key, ct);
        return entry is null || !entry.InvalidJournal&&(entry.Revision != revision || !entry.RequiresAttention && RetryDelayElapsed(entry));
    }
    public async Task<bool> CanRevalidateLegacyAsync(string key,string revision,CancellationToken ct=default)
    {
        var entry=await ReadAsync(key,ct);
        return entry is {RequiresAttention:true,Retryable:null,Attempts:>=6}&&entry.Revision==revision&&RetryDelayElapsed(entry);
    }
    public async Task<Entry> FailedAsync(string key, string revision, Exception error, CancellationToken ct = default)
    {
        var gate=Gates.GetOrAdd(FileFor(key),_=>new(1,1));await gate.WaitAsync(ct);
        try
        {
        var previous = await ReadAsync(key, ct);
        if(previous is {InvalidJournal:true})throw new InvalidDataException(previous.Error);
        var attempts = previous?.Revision == revision ? (int)Math.Min(int.MaxValue,(long)previous.Attempts + 1) : 1;
        var transient = error is TimeoutException or CloudRepairDeferredException || error is IOException io&&(io.HResult&0xffff) is 32 or 33
            || error is HttpRequestException http && (http.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)http.StatusCode.GetValueOrDefault()>=500)
            || error is GoogleDriveApiException { ErrorCode: SynCore.Core.SaveSyncErrorCode.ProviderUnavailable or SynCore.Core.SaveSyncErrorCode.RateLimited };
        var terminal = previous?.Revision==revision&&previous.RequiresAttention
            || error is InvalidDataException or UnauthorizedAccessException
            || error is GoogleDriveApiException {ErrorCode:SynCore.Core.SaveSyncErrorCode.AuthenticationRequired or SynCore.Core.SaveSyncErrorCode.AccessRevoked or SynCore.Core.SaveSyncErrorCode.AccessDenied}
            || error is HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
            || error is GoogleDriveApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed }
                and not GoogleDriveApiException { ErrorCode: SynCore.Core.SaveSyncErrorCode.RateLimited }
            || !transient && attempts >= 6;
        var entry = new Entry(revision, attempts, clock.GetUtcNow().Add(RetryDelay(attempts)), terminal, error.Message){Retryable=!terminal&&transient,Sequence=previous is null?1:previous.Sequence==long.MaxValue?long.MaxValue:previous.Sequence+1};
        Directory.CreateDirectory(directory);
        var file = FileFor(key);var bytes=JsonSerializer.SerializeToUtf8Bytes(entry);
        var json=JsonNode.Parse(bytes)!.AsObject();json["DurableFormatVersion"]=1;json["DurableChecksum"]=Convert.ToHexString(SHA256.HashData(bytes));bytes=JsonSerializer.SerializeToUtf8Bytes(json);
        await PreserveInvalidAsync(file,ct);await PreserveInvalidAsync(file+".previous",ct);
        // Publish the same budget to the durable recovery copy first. An older budget
        // must never turn a terminal failure into an automatic retry after corruption.
        await WriteDurableAsync(file+".previous",bytes,ct);await WriteDurableAsync(file,bytes,ct);
        return entry;
        }
        finally{gate.Release();}
    }
    public async Task ResetAsync(string key)
    {
        var file=FileFor(key);var gate=Gates.GetOrAdd(file,_=>new(1,1));await gate.WaitAsync();
        try
        {
            foreach(var path in new[]{file,file+".previous"})
            {
                await PreserveInvalidAsync(path,CancellationToken.None);
                if(File.Exists(path))File.Delete(path);
            }
        }
        finally{gate.Release();}
    }
    private static async Task PreserveInvalidAsync(string file,CancellationToken ct)
    {
        if((await ReadFileAsync(file,ct)).Invalid)File.Move(file,file+".corrupt-"+Guid.NewGuid().ToString("N"));
    }
    private static async Task WriteDurableAsync(string file,byte[] bytes,CancellationToken ct)
    {
        var temp=file+".tmp";
        await using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,4096,FileOptions.Asynchronous|FileOptions.WriteThrough))
        {
            await stream.WriteAsync(bytes,ct);await stream.FlushAsync(ct);stream.Flush(true);
        }
        File.Move(temp,file,true);
    }
}
