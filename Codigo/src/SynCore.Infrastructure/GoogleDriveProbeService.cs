using System.Text;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class GoogleDriveProbeJournal
{
    public Guid ProbeRunId{get;set;}public string TestRunId{get;set;}="";public string ValidatorVersion{get;set;}="0.4.23";public DateTimeOffset CreatedUtc{get;set;}public DateTimeOffset ExpiresUtc{get;set;}
    public string Profile{get;set;}="";public string State{get;set;}="Planned";public string? FolderId{get;set;}public List<string> ResourceIds{get;set;}=[];public bool CleanupVerified{get;set;}public List<string> PendingIds{get;set;}=[];public string? Error{get;set;}
}
public sealed record GoogleDriveProbeResult(bool Success,Guid ProbeRunId,IReadOnlyList<string> CreatedIds,IReadOnlyList<string> DeletedIds,IReadOnlyList<string> PendingIds,string Message);

public sealed class GoogleDriveProbeContext
{
    private readonly IGoogleDriveApi api;private readonly GoogleDriveProbeJournal journal;private readonly Func<Task> persist;private readonly AppPaths paths;
    internal GoogleDriveProbeContext(IGoogleDriveApi api,GoogleDriveProbeJournal journal,Func<Task> persist,AppPaths paths,string folderId){this.api=api;this.journal=journal;this.persist=persist;this.paths=paths;FolderId=folderId;}
    public string FolderId{get;}
    public async Task<GoogleDriveItem> CreateFolderAsync(string name,CancellationToken ct=default){var item=await api.CreateFolderAsync(FolderId,name,GoogleDriveProbeService.Properties(journal),ct);journal.ResourceIds.Add(item.Id);await persist();return item;}
    public async Task<GoogleDriveItem> UploadAsync(string name,ReadOnlyMemory<byte> content,CancellationToken ct=default)
    {
        Directory.CreateDirectory(paths.TempDirectory);var file=Path.Combine(paths.TempDirectory,$"probe-{journal.ProbeRunId:N}-{Guid.NewGuid():N}.tmp");await File.WriteAllBytesAsync(file,content.ToArray(),ct);
        try{var item=await api.UploadAsync(new(journal.ProbeRunId,FolderId,name,file,"application/octet-stream",GoogleDriveProbeService.Properties(journal)),ct);journal.ResourceIds.Add(item.Id);await persist();return item;}finally{if(File.Exists(file))File.Delete(file);}
    }
}

public sealed class GoogleDriveProbeService(IGoogleDriveApi api,IGoogleCredentialStore credentials,AppPaths paths)
{
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};private string JournalDirectory=>Path.Combine(paths.OperationsDirectory,"GoogleDriveProbes");
    public async Task<GoogleDriveProbeResult> ExecuteAsync(string testRunId,Func<GoogleDriveProbeContext,CancellationToken,Task> action,CancellationToken ct=default)
    {
        if(api is GoogleDriveApiClient&&(Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE")!="1"||Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE_APPROVED")!="1"||!paths.IsIsolatedTestMode))throw new InvalidOperationException("Una sonda real exige script específico, aprobación explícita y data-root aislado.");
        await RecoverInterruptedAsync(ct);var credential=await credentials.LoadCredentialAsync(ct)??throw new InvalidOperationException("Google Drive no está conectado.");
        var journal=new GoogleDriveProbeJournal{ProbeRunId=Guid.NewGuid(),TestRunId=testRunId,CreatedUtc=DateTimeOffset.UtcNow,ExpiresUtc=DateTimeOffset.UtcNow.AddHours(2),Profile=paths.Root};await SaveAsync(journal,ct);
        var before=await GamesFingerprintAsync(credential.RootFolderId,ct);var deleted=new List<string>();GoogleDriveItem? container=null;GoogleDriveItem? run=null;var containerCreated=false;
        try
        {
            var roots=await api.ListAsync("root",new Dictionary<string,string>{{"gshType","probe-root"}},ct);if(roots.Count>1)throw new InvalidDataException("Hay varias raíces de sondas.");
            if(roots.Count==0){container=await api.CreateFolderAsync("root","SYNCORE Test Probes",new Dictionary<string,string>{{"gshType","probe-root"},{"gshApp",LegacyGameSyncHubCompatibility.DriveAppMarker}},ct);containerCreated=true;journal.ResourceIds.Add(container.Id);await SaveAsync(journal,ct);}else container=roots[0];
            var name=$"PROBE_GSH_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}_{journal.ProbeRunId.ToString("N")[..8]}";run=await api.CreateFolderAsync(container.Id,name,Properties(journal),ct);journal.FolderId=run.Id;journal.ResourceIds.Add(run.Id);journal.State="Running";await SaveAsync(journal,ct);
            await action(new(api,journal,()=>SaveAsync(journal,CancellationToken.None),paths,run.Id),ct);journal.State="Completed";
        }
        catch(Exception ex){journal.State="Failed";journal.Error=ex.GetType().Name;}
        finally
        {
            foreach(var id in journal.ResourceIds.AsEnumerable().Reverse().ToArray())
            {
                if(id==container?.Id&&!containerCreated)continue;try{await api.DeleteAsync(id,CancellationToken.None);if(await api.GetAsync(id,CancellationToken.None) is null)deleted.Add(id);}catch{}
            }
            journal.PendingIds=journal.ResourceIds.Where(id=>id!=container?.Id||containerCreated).Except(deleted).ToList();journal.CleanupVerified=journal.PendingIds.Count==0;
            var after=await GamesFingerprintAsync(credential.RootFolderId,CancellationToken.None);if(before!=after){journal.CleanupVerified=false;journal.Error="La carpeta Juegos cambió durante la sonda.";}
            journal.State=journal.CleanupVerified?(journal.Error is null?"Cleaned":"FailedCleaned"):"CleanupPending";await SaveAsync(journal,CancellationToken.None);
        }
        return new(journal.Error is null&&journal.CleanupVerified,journal.ProbeRunId,journal.ResourceIds,deleted,journal.PendingIds,journal.CleanupVerified?(journal.Error is null?"Sonda completada con cero residuos.":"La sonda falló, pero se limpió sin residuos."):"Limpieza incompleta; consulta el journal por ID.");
    }

    public async Task<IReadOnlyList<GoogleDriveProbeResult>> RecoverInterruptedAsync(CancellationToken ct=default)
    {
        if(!Directory.Exists(JournalDirectory))return [];var results=new List<GoogleDriveProbeResult>();
        foreach(var file in Directory.EnumerateFiles(JournalDirectory,"*.json").OrderBy(value=>value,StringComparer.OrdinalIgnoreCase))
        {
            var journal=JsonSerializer.Deserialize<GoogleDriveProbeJournal>(await File.ReadAllBytesAsync(file,ct),JsonOptions);if(journal is null||journal.CleanupVerified)continue;var deleted=new List<string>();
            foreach(var id in journal.ResourceIds.AsEnumerable().Reverse()){try{await api.DeleteAsync(id,ct);if(await api.GetAsync(id,ct) is null)deleted.Add(id);}catch{}}
            journal.PendingIds=journal.ResourceIds.Except(deleted).ToList();journal.CleanupVerified=journal.PendingIds.Count==0;journal.State=journal.CleanupVerified?"RecoveredAndCleaned":"CleanupPending";await SaveAsync(journal,ct);results.Add(new(journal.CleanupVerified,journal.ProbeRunId,journal.ResourceIds,deleted,journal.PendingIds,journal.CleanupVerified?"Sonda interrumpida recuperada.":"Persisten IDs pendientes."));
        }return results;
    }
    internal static Dictionary<string,string> Properties(GoogleDriveProbeJournal journal)=>new(){{"gshType","synthetic-probe"},{"ProbeRunId",journal.ProbeRunId.ToString("N")},{"TestRunId",journal.TestRunId},{"CreatedUtc",journal.CreatedUtc.ToString("O")},{"ExpiresUtc",journal.ExpiresUtc.ToString("O")},{"ValidatorVersion",journal.ValidatorVersion},{"IsSyntheticProbe","true"}};
    private async Task SaveAsync(GoogleDriveProbeJournal value,CancellationToken ct){Directory.CreateDirectory(JournalDirectory);var path=Path.Combine(JournalDirectory,value.ProbeRunId.ToString("N")+".json");var temp=path+".tmp";await File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions),ct);File.Move(temp,path,true);}
    private async Task<string> GamesFingerprintAsync(string? root,CancellationToken ct){if(string.IsNullOrWhiteSpace(root))return "NO_ROOT";var games=await api.ListAsync(root,new Dictionary<string,string>{{"gshType","games"}},ct);if(games.Count==0)return "NO_GAMES";var ids=await api.ListAsync(games.Single().Id,new Dictionary<string,string>(),ct);return string.Join("|",ids.OrderBy(value=>value.Id).Select(value=>$"{value.Id}:{value.ETag}:{value.Version}"));}
}
