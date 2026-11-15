using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public sealed partial class GoogleDriveImmutableCloudStore
{
    private sealed record ManualMetadataChange(GoogleDriveItem Original, string ETag, Dictionary<string,string?> Changes, string? ContentHash);
    private sealed record ManualMetadataRepairJournal(string RootId,Guid GameId,Guid SaveSetId,ManualMetadataChange[] Changes);

    private async Task<ManualRemoteInventory> RepairManualMetadataAsync(GoogleDriveItem root, ManualRecoverySnapshot snapshot, string local, ManualRemoteInventory inventory, CancellationToken ct)
    {
        var journal=Path.Combine(paths.CloudJournalDirectory,"manual-metadata",snapshot.GameId.ToString("N")+".json");
        if(api is not IGoogleDriveConditionalMetadataApi conditional)return inventory;
        if(root.AppProperties.GetValueOrDefault("gshGame")!=snapshot.GameId.ToString("N")||root.AppProperties.GetValueOrDefault("gshSaveSet")!=snapshot.SaveSetId.ToString("N"))
            throw new InvalidDataException("La raíz auxiliar no pertenece a esta partida; se conserva.");
        // A crash at any instruction is reconciled before another plan can be applied.
        if(File.Exists(journal))
        {
            var pending=JsonSerializer.Deserialize<ManualMetadataRepairJournal>(await File.ReadAllTextAsync(journal,ct))??throw new InvalidDataException("Journal de reparación inválido; se conserva.");
            if(pending.RootId!=root.Id||pending.GameId!=snapshot.GameId||pending.SaveSetId!=snapshot.SaveSetId)throw new InvalidDataException("El journal auxiliar pertenece a otra raíz o partida; se conserva.");
            await RollbackManualMetadataAsync(pending.Changes,conditional,ct);File.Delete(journal);
            inventory=await ReadRemoteManualInventoryAsync(root.Id,ct);
        }
        // The game-filtered flat listing cannot prove the absence of foreign/unindexed children.
        inventory=await ReadRemoteManualInventoryAsync(root.Id,ct);
        if(inventory.Layout is not null&&inventory.ItemCount==inventory.Files.Count+inventory.Folders.Count&&SaveCollisionBackupStore.Detect(inventory.Files.Select(p=>new SaveCollisionCandidate(p.Value,p.Key))).Count==0)return inventory;
        var collisionFiles = new List<SaveCollisionCandidate>();
        var collisionIds = new HashSet<string> { root.Id };
        async Task ScanCollisions(string parent, string prefix, int depth)
        {
            if (depth > 128) throw new InvalidDataException("La jerarquía auxiliar excede el límite seguro.");
            foreach (var item in await api.ListAsync(parent, new Dictionary<string,string>(), ct))
            {
                if (!collisionIds.Add(item.Id) || item.Parents.Count != 1 || item.Parents[0] != parent || item.Name is "." or ".." || item.Name.IndexOfAny(['/', '\\']) >= 0) throw new InvalidDataException("Jerarquía auxiliar ambigua; se conserva.");
                var relative = prefix.Length == 0 ? item.Name : prefix + "/" + item.Name;
                if (item.MimeType == FolderMime) await ScanCollisions(item.Id, relative, depth + 1);
                else collisionFiles.Add(new(item, relative));
            }
        }
        await ScanCollisions(root.Id, "", 0);
        var collisions = SaveCollisionBackupStore.Detect(collisionFiles);
        if (collisions.Count > 0)
        {
            var backups = new SaveCollisionBackupStore(Path.Combine(paths.Root, "CollisionBackups"));
            var preserved = new List<string>();
            foreach (var group in collisions)
                preserved.Add((await backups.PreserveAsync(snapshot.GameId, snapshot.SaveSetId, root.Id, group, api, ct)).Id);
            // Only this auxiliary restoration remains pending. Primary packages/HEAD are independent.
            throw ProtectedManualCollision.Create(root.Id,"Variantes incompatibles con Windows verificadas y preservadas en CollisionBackups. Decisión de destino pendiente; no se modifica ninguna partida. Respaldos: " + string.Join(", ", preserved));
        }
        logger?.LogInformation("Auxiliary metadata audit required. GameId={GameId}; RootId={RootId}; Items={Items}",snapshot.GameId,root.Id,inventory.ItemCount);
        var changes=new List<ManualMetadataChange>();var ids=new HashSet<string>{root.Id};var relativePaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        async Task Walk(string parent,string prefix)
        {
            foreach(var listed in await api.ListAsync(parent,new Dictionary<string,string>(),ct))
            {
                var relative=prefix.Length==0?listed.Name:prefix+"/"+listed.Name;
                if(!ids.Add(listed.Id)||!relativePaths.Add(relative)||relative.Count(c=>c=='/')>128||listed.Name is "." or ".."||listed.Name.IndexOfAny(['/', '\\', ':'])>=0)
                    throw new InvalidDataException("La recuperación auxiliar contiene una ruta ambigua; se conserva.");
                var etag=await conditional.ReadETagAsync(listed.Id,ct);
                var item=await api.GetAsync(listed.Id,ct)??throw new IOException("El inventario cambió durante su reparación.");
                if(etag!=await conditional.ReadETagAsync(item.Id,ct)||item.Name!=listed.Name||item.Parents.Count!=1||item.Parents[0]!=parent)
                    throw new IOException("El inventario cambió durante su reparación.");
                var folder=item.MimeType==FolderMime;
                if(item.Trashed||item.AppProperties.GetValueOrDefault("gshGame")!=snapshot.GameId.ToString("N")||(item.AppProperties.TryGetValue("gshSaveSet",out var set)&&set!=snapshot.SaveSetId.ToString("N"))||item.AppProperties.GetValueOrDefault("gshType")!=(folder?"manual-recovery-folder":"manual-recovery-file"))
                    throw new InvalidDataException($"El elemento auxiliar {item.Id} ({relative}) no tiene identidad verificable; se conserva.");
                var patch=new Dictionary<string,string?>();string? hash=null;
                if(!ManualRelativeMatches(item,relative))patch["gshRelative"]=ManualRelativeProperty(relative);
                if(!folder&&(patch.Count>0||!IsSha256(item.AppProperties.GetValueOrDefault("gshSha256"))))
                {
                    var bytes=await api.DownloadAsync(item.Id,ct);hash=Convert.ToHexString(SHA256.HashData(bytes));
                    var declared=item.AppProperties.GetValueOrDefault("gshSha256");
                    if(!IsSha256(declared))
                    {
                        // Missing metadata is reconstructed only from the exact verified materialization.
                        var source=Path.GetFullPath(Path.Combine(local,relative.Replace('/',Path.DirectorySeparatorChar)));
                        if(!source.StartsWith(Path.GetFullPath(local)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!File.Exists(source)||!hash.Equals(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source,ct))),StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"La copia auxiliar {item.Id} ({relative}) sin hash no coincide con una versión verificada; se conserva.");
                        patch["gshSha256"]=hash;
                    }
                    else if(!hash.Equals(declared,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException($"El contenido auxiliar {item.Id} ({relative}) no coincide con su hash; se conserva.");
                }
                if(patch.Count>0)changes.Add(new(item,etag,patch,hash));
                if(folder)await Walk(item.Id,relative);
            }
        }
        await Walk(root.Id,""); // Validate the complete plan before the first mutation.
        if(changes.Count==0)return await ReadRemoteManualInventoryAsync(root.Id,ct);
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);var temp=journal+".tmp";
        await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(new ManualMetadataRepairJournal(root.Id,snapshot.GameId,snapshot.SaveSetId,changes.ToArray())),ct);File.Move(temp,journal,true);
        try
        {
            foreach(var change in changes)
            {
                try{await conditional.PatchMetadataConditionalAsync(change.Original.Id,change.Changes,change.ETag,ct);}
                catch(Exception ex)when(ex is HttpRequestException or IOException)
                {
                    // A lost response is not a failed write if readback proves exactly our patch.
                    var read=await api.GetAsync(change.Original.Id,ct);
                    if(read is null||!MatchesManualChange(read,change,true))throw;
                }
                var item=await api.GetAsync(change.Original.Id,ct);
                if(item is null||!MatchesManualChange(item,change,true))throw new IOException("No se confirmó la reparación auxiliar.");
                if(change.ContentHash is not null&&!change.ContentHash.Equals(Convert.ToHexString(SHA256.HashData(await api.DownloadAsync(item.Id,ct))),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("El contenido cambió durante la reparación; se conserva.");
            }
            var verified=await ReadRemoteManualInventoryAsync(root.Id,ct);
            if(verified.Layout is null||verified.ItemCount!=verified.Files.Count+verified.Folders.Count)throw new InvalidDataException("La reparación auxiliar no supera el inventario final.");
            File.Delete(journal);logger?.LogInformation("Auxiliary metadata repair verified. GameId={GameId}; RootId={RootId}; RepairedItems={Items}",snapshot.GameId,root.Id,changes.Count);return verified;
        }
        catch
        {
            // If offline, retain the journal; startup/backfill resumes this rollback first.
            try{await RollbackManualMetadataAsync(changes,conditional,ct);File.Delete(journal);}catch{}
            throw;
        }
    }

    private static bool MatchesManualChange(GoogleDriveItem item,ManualMetadataChange change,bool patched)
        =>item.Name==change.Original.Name&&item.MimeType==change.Original.MimeType&&!item.Trashed&&item.Parents.SequenceEqual(change.Original.Parents)
          &&item.AppProperties.Count==change.Original.AppProperties.Count+change.Changes.Keys.Count(key=>!change.Original.AppProperties.ContainsKey(key)&&patched)
          &&change.Original.AppProperties.Keys.Concat(change.Changes.Keys).Distinct().All(key=>item.AppProperties.GetValueOrDefault(key)==(patched&&change.Changes.TryGetValue(key,out var value)?value:change.Original.AppProperties.GetValueOrDefault(key)));

    private async Task RollbackManualMetadataAsync(IEnumerable<ManualMetadataChange> changes,IGoogleDriveConditionalMetadataApi conditional,CancellationToken ct)
    {
        foreach(var change in changes.Reverse())
        {
            var etag=await conditional.ReadETagAsync(change.Original.Id,ct);
            var item=await api.GetAsync(change.Original.Id,ct)??throw new IOException("El elemento reparado ya no está disponible.");
            if(MatchesManualChange(item,change,false))continue;
            if(!MatchesManualChange(item,change,true))throw new InvalidDataException("El elemento reparado cambió concurrentemente; no se revierte.");
            await conditional.PatchMetadataConditionalAsync(item.Id,change.Changes.Keys.ToDictionary(key=>key,key=>change.Original.AppProperties.GetValueOrDefault(key)),etag,ct);
            var read=await api.GetAsync(item.Id,ct);
            if(read is null||!MatchesManualChange(read,change,false))throw new IOException("Rollback auxiliar pendiente de verificación.");
        }
    }
}
