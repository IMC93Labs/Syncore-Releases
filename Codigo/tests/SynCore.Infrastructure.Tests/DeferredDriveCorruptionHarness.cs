using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Infrastructure;

namespace SynCore.Infrastructure.Tests;

internal interface IDeferredDriveSyntheticRecoveryApi
{
    Task<GoogleDriveItem> RestoreSyntheticAsync(GoogleDriveItem item, ReadOnlyMemory<byte> bytes, CancellationToken ct=default);
}

internal sealed class DeferredDriveCorruptionHarness(IGoogleDriveApi api, Guid probe, Guid game, Guid set, string root, string? journalPath=null)
{
    private const int Schema=1;
    private readonly Dictionary<string, GoogleDriveItem> entries=[];
    private readonly Dictionary<string, BackupRecord> backups=[];
    private readonly HashSet<string> pending=[];
    private readonly Dictionary<string,int> attempts=[];
    private readonly Dictionary<string,string> lastErrors=[];
    private readonly string? journalFile=journalPath;

    public enum Phase { Prepared, BackedUp, MutationApplied, Restoring, Restored, Cleaning, Completed }
    public Phase State { get; private set; }=Phase.Prepared;
    public bool SimulatePersistFailureBeforeReplace { get; set; }
    public bool SimulateCleanupFailure { get; set; }
    internal sealed record BackupRecord(GoogleDriveItem Item, byte[] Bytes, string Sha256);
    private sealed record JournalEntry(GoogleDriveItem Item, string? BytesBase64, string? Sha256, bool Pending, int Attempts, string? LastError);
    private sealed record Journal(int Version, string ProbeId, string GameId, string SaveSetId, string Root, Phase State, List<JournalEntry> Entries);
    public IReadOnlyCollection<string> PendingIds=>pending;
    public int Attempts(string id)=>attempts.GetValueOrDefault(id);
    public string? LastError(string id)=>lastErrors.GetValueOrDefault(id);
    public BackupRecord Backup(string id)=>backups.TryGetValue(id,out var backup) ? backup : throw new InvalidOperationException("backup missing");

    public static async Task<DeferredDriveCorruptionHarness> LoadAsync(IGoogleDriveApi api, string path, CancellationToken ct=default)
    {
        Journal journal;
        try { journal=JsonSerializer.Deserialize<Journal>(await File.ReadAllTextAsync(path,ct)) ?? throw new InvalidDataException("empty journal"); }
        catch(JsonException ex) { throw new InvalidDataException("corrupt journal",ex); }
        if(journal.Version!=Schema || !Guid.TryParseExact(journal.ProbeId,"N",out var probe) || !Guid.TryParseExact(journal.GameId,"N",out var game) || !Guid.TryParseExact(journal.SaveSetId,"N",out var set))
            throw new InvalidDataException("unsupported journal");
        var harness=new DeferredDriveCorruptionHarness(api,probe,game,set,journal.Root,path){State=journal.State};
        foreach(var entry in journal.Entries)
        {
            if(!harness.Safe(entry.Item)) throw new InvalidDataException("unsafe journal entry");
            harness.entries.Add(entry.Item.Id,entry.Item);
            if(entry.BytesBase64 is not null && entry.Sha256 is not null) harness.backups.Add(entry.Item.Id,new(entry.Item,Convert.FromBase64String(entry.BytesBase64),entry.Sha256));
            if(entry.Pending) harness.pending.Add(entry.Item.Id);
            if(entry.Attempts>0) harness.attempts[entry.Item.Id]=entry.Attempts;
            if(entry.LastError is not null) harness.lastErrors[entry.Item.Id]=entry.LastError;
        }
        return harness;
    }

    public void RegisterSyntheticObject(GoogleDriveItem item, byte[] bytes)
    {
        if(!Safe(item)) throw new InvalidOperationException("synthetic barrier");
        entries.Add(item.Id,item);
    }

    private void Guard(string id)
    {
        if(!entries.TryGetValue(id,out var item)||!Safe(item)) throw new InvalidOperationException("mutation rejected");
    }
    private void RequireBackup(string id){Guard(id);if(!backups.ContainsKey(id)) throw new InvalidOperationException("backup required before mutation");}
    private bool Safe(GoogleDriveItem item)=>item.Parents.Contains(root)
        &&item.AppProperties.GetValueOrDefault("DeferredChaos")=="true"
        &&item.AppProperties.GetValueOrDefault("ProbeId")==probe.ToString("N")
        &&item.AppProperties.GetValueOrDefault("GameId")==game.ToString("N")
        &&item.AppProperties.GetValueOrDefault("SaveSetId")==set.ToString("N");

    public async Task PersistAsync(CancellationToken ct=default)
    {
        if(journalFile is null) return;
        var state=new Journal(Schema,probe.ToString("N"),game.ToString("N"),set.ToString("N"),root,State,entries.Values.Select(item=>
        {
            backups.TryGetValue(item.Id,out var backup);
            return new JournalEntry(item,backup is null?null:Convert.ToBase64String(backup.Bytes),backup?.Sha256,pending.Contains(item.Id),attempts.GetValueOrDefault(item.Id),lastErrors.GetValueOrDefault(item.Id));
        }).ToList());
        var temp=journalFile+".tmp"; Directory.CreateDirectory(Path.GetDirectoryName(journalFile)!);
        await using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
        { await JsonSerializer.SerializeAsync(stream,state,cancellationToken:ct); await stream.FlushAsync(ct); stream.Flush(true); }
        if(SimulatePersistFailureBeforeReplace) throw new IOException("synthetic pre-replace failure");
        File.Move(temp,journalFile,true);
    }

    public async Task BackupObjectAsync(string id)
    {
        Guard(id); if(backups.ContainsKey(id)) { State=Phase.BackedUp; return; }
        var bytes=await api.DownloadAsync(id); backups[id]=new(entries[id],bytes,Convert.ToHexString(SHA256.HashData(bytes))); State=Phase.BackedUp;
    }
    public async Task CorruptContentAsync(string id, ReadOnlyMemory<byte>? replacement=null)
    { RequireBackup(id); pending.Add(id); await api.UpdateContentAsync(id,replacement??"corrupt"u8.ToArray(),"application/octet-stream",null); State=Phase.MutationApplied; }
    public async Task CorruptMetadataAsync(string id)
    { RequireBackup(id); pending.Add(id); await api.UpdateMetadataAsync(id,new Dictionary<string,string>{{"DeferredChaos","true"}},default); State=Phase.MutationApplied; }
    public async Task RestoreObjectAsync(string id)
    {
        RequireBackup(id); var backup=backups[id]; State=Phase.Restoring; pending.Add(id);
        if(await api.GetAsync(id) is null)
        { if(api is not IDeferredDriveSyntheticRecoveryApi recovery) throw new InvalidOperationException("deleted object requires synthetic recovery API"); await recovery.RestoreSyntheticAsync(backup.Item,backup.Bytes); }
        else await api.UpdateContentAsync(id,backup.Bytes,backup.Item.MimeType,null);
        await api.UpdateMetadataAsync(id,backup.Item.AppProperties);
        if(!await VerifyObjectAsync(id)) throw new InvalidDataException("restore verification failed");
        State=Phase.Restored;
    }
    public async Task DeleteSyntheticObjectAsync(string id)
    { RequireBackup(id); if(await api.GetAsync(id) is null) { State=Phase.MutationApplied; pending.Add(id); return; } State=Phase.Cleaning; pending.Add(id); await api.DeleteAsync(id); State=Phase.MutationApplied; }
    public async Task<bool> VerifyObjectAsync(string id)
    {
        Guard(id); if(!backups.TryGetValue(id,out var backup)) return false; var item=await api.GetAsync(id); if(item is null) return false; var current=await api.DownloadAsync(id);
        return current.AsSpan().SequenceEqual(backup.Bytes) && Convert.ToHexString(SHA256.HashData(current))==backup.Sha256 && item.MimeType==backup.Item.MimeType && item.Parents.SequenceEqual(backup.Item.Parents) && item.AppProperties.Count==backup.Item.AppProperties.Count && item.AppProperties.All(pair=>backup.Item.AppProperties.GetValueOrDefault(pair.Key)==pair.Value);
    }
    public async Task<bool> VerifyAbsentAsync(string id){Guard(id);return await api.GetAsync(id) is null;}
    public async Task ReconcileAsync()
    {
        if(State==Phase.Completed) return;
        foreach(var id in backups.Keys.ToArray())
        {
            try
            {
                if(await api.GetAsync(id) is null) { if(pending.Contains(id)) State=Phase.Cleaning; continue; }
                if(!await VerifyObjectAsync(id)) { pending.Add(id); await RestoreObjectAsync(id); }
                else if(pending.Contains(id)) State=Phase.Restored;
            }
            catch(Exception ex) when(ex is IOException or TimeoutException or InvalidDataException)
            { pending.Add(id); attempts[id]=attempts.GetValueOrDefault(id)+1; lastErrors[id]=ex.Message; }
        }
    }
    public Task CleanupAsync(){State=Phase.Cleaning;if(SimulateCleanupFailure)throw new IOException("synthetic cleanup failure");pending.Clear();State=Phase.Completed;return Task.CompletedTask;}
}
