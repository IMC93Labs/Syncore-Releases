using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

// Preparation alone never archives a tree; rebuilding requires a published,
// verified HEAD and exact package sources.
internal static class ProtectedManualCollision
{
    internal const string RootKey="SynCore.ProtectedManualCollision.RootId";
    internal static InvalidDataException Create(string rootId,string message)
    {var error=new InvalidDataException(message);error.Data[RootKey]=rootId;return error;}
}

public sealed partial class GoogleDriveImmutableCloudStore
{
    private sealed record ArchivedManualItem(GoogleDriveItem Item,string ETag,string? Sha256);
    private sealed record ManualRebuildJournal(Guid GameId,Guid SaveSetId,string CommitId,string CurrentPackageId,string? PreviousPackageId,ArchivedManualItem Root,ArchivedManualItem[] Children,ManualRecoveryPreparation? Preparation,string Stage);
    private string ManualRebuildPath(Guid game)=>Path.Combine(paths.CloudJournalDirectory,"manual-rebuild",game.ToString("N")+".json");
    private async Task<bool> HasPendingManualRebuildAsync(Guid game,CancellationToken ct)
        =>File.Exists(ManualRebuildPath(game))&&JsonSerializer.Deserialize<ManualRebuildJournal>(await File.ReadAllTextAsync(ManualRebuildPath(game),ct))?.Stage!="Completed";
    private async Task SaveManualRebuildAsync(ManualRebuildJournal journal,CancellationToken ct)
    {
        var file=ManualRebuildPath(journal.GameId);var temp=file+".tmp";
        if(File.Exists(file)&&JsonSerializer.Deserialize<ManualRebuildJournal>(await File.ReadAllTextAsync(file,ct)) is {Stage:"Completed"} previous&&previous.Root.Item.Id!=journal.Root.Item.Id)
        {
            var history=file+".completed-"+Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(previous.Root.Item.Id)));
            if(!File.Exists(history))File.Copy(file,history,false);
        }
        await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(journal),ct);File.Move(temp,file,true);
    }
    private async Task<RemoteCloudState> VerifyRebuildHeadAsync(ManualRecoverySnapshot snapshot,CancellationToken ct)
    {
        var head=await ReadStateAsync(snapshot.GameId,ct)??throw new InvalidDataException("Sin HEAD verificado no se reconstruye la copia auxiliar.");
        if(head.GameId!=snapshot.GameId||head.SaveSetId!=snapshot.SaveSetId||head.CurrentPackageId!=snapshot.CurrentPackageId||head.PreviousPackageId!=snapshot.PreviousPackageId)throw new InvalidDataException("HEAD cambió; se conserva la copia auxiliar histórica.");
        return head;
    }
    private async Task VerifyRebuildPackageAsync(ManualRecoverySnapshot snapshot,string? packageId,string? source,string? commitId,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(packageId)||string.IsNullOrWhiteSpace(source))throw new InvalidDataException("Falta una fuente verificada de reconstrucción auxiliar.");
        var file=Path.Combine(paths.TempDirectory,"manual-rebuild-"+Guid.NewGuid().ToString("N")+".gshpack");Directory.CreateDirectory(paths.TempDirectory);
        try
        {
            var structure=await ResolveStructureAfterNotFoundAsync(snapshot.GameId,false,ct)??throw new InvalidDataException("Falta la estructura del paquete.");
            var item=await SingleAsync(structure.DataId,new Dictionary<string,string>{{"gshType","package"},{"gshPackage",packageId}},false,ct)
                ??await SingleAsync(structure.RecoveryId,new Dictionary<string,string>{{"gshType","orphan-package"},{"gshPackage",packageId}},false,ct)
                ??throw new InvalidDataException("Falta el paquete protegido.");
            var revisions=(IGoogleDriveConditionalMetadataApi)api;var etag=await revisions.ReadETagAsync(item.Id,ct);
            await using(var input=await OpenPackageAsync(snapshot.GameId,packageId,ct))
            await using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))await input.CopyToAsync(output,ct);
            var package=await codec.ValidateAsync(file,snapshot.GameId,snapshot.SaveSetId,ct);
            if(package.Manifest.PackageId!=packageId||package.Manifest.CommitId!=commitId||package.PackageHash!=item.AppProperties.GetValueOrDefault("gshSha256")||etag!=await revisions.ReadETagAsync(item.Id,ct))throw new InvalidDataException("Identidad o integridad de paquete auxiliar incorrecta.");
            var entries=package.Manifest.Entries.Where(e=>!e.IsDirectory).ToArray();
            var files=Directory.GetFiles(source,"*",SearchOption.AllDirectories).ToDictionary(f=>Path.GetRelativePath(source,f).Replace('\\','/'),StringComparer.Ordinal);
            if(entries.Length!=files.Count)throw new InvalidDataException("La fuente auxiliar difiere del paquete verificado.");
            foreach(var entry in entries)
                if(!files.TryGetValue(entry.RelativePath.Replace('\\','/'),out var local)||new FileInfo(local).Length!=entry.Size||Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(local,ct)))!=entry.Sha256)throw new InvalidDataException("La fuente auxiliar cambió; no se reconstruye.");
        }
        finally{if(File.Exists(file))File.Delete(file);}
    }
    private static bool SameArchivedItem(GoogleDriveItem a,GoogleDriveItem b,bool archivedRoot=false)
        =>a.Id==b.Id&&a.Name==b.Name&&a.MimeType==b.MimeType&&!a.Trashed&&a.Parents.SequenceEqual(b.Parents)&&a.AppProperties.Count==b.AppProperties.Count&&b.AppProperties.All(p=>a.AppProperties.GetValueOrDefault(p.Key)==(archivedRoot&&p.Key=="gshType"?"manual-recovery-archive":p.Value));
    private async Task VerifyManualArchiveAsync(ManualRebuildJournal journal,IGoogleDriveConditionalMetadataApi revisions,bool archived,CancellationToken ct)
    {
        var root=await api.GetAsync(journal.Root.Item.Id,ct)??throw new InvalidDataException("Falta el árbol histórico; no se continúa.");
        if(!SameArchivedItem(root,journal.Root.Item,archived)||!archived&&await revisions.ReadETagAsync(root.Id,ct)!=journal.Root.ETag)throw new InvalidDataException("La raíz histórica cambió; no se continúa.");
        var expected=journal.Children.ToDictionary(v=>v.Item.Id,StringComparer.Ordinal);
        var seen=new HashSet<string>();
        async Task Walk(string parent)
        {
            foreach(var item in await api.ListAsync(parent,new Dictionary<string,string>(),ct))
            {
                if(!seen.Add(item.Id)||!expected.TryGetValue(item.Id,out var original)||!SameArchivedItem(item,original.Item)||await revisions.ReadETagAsync(item.Id,ct)!=original.ETag)throw new InvalidDataException("El contenido histórico cambió; se conserva sin reparar.");
                if(item.MimeType==FolderMime)await Walk(item.Id);
                else if(Convert.ToHexString(SHA256.HashData(await api.DownloadAsync(item.Id,ct)))!=original.Sha256)throw new InvalidDataException("Contenido histórico no verificable.");
            }
        }
        await Walk(root.Id);if(seen.Count!=expected.Count)throw new InvalidDataException("Inventario histórico incompleto.");
    }
    private async Task VerifyRebuiltCanonicalAsync(ManualRecoverySnapshot snapshot,ManualRebuildJournal journal,CancellationToken ct)
    {
        var structure=await ResolveStructureAfterNotFoundAsync(snapshot.GameId,false,ct)??throw new InvalidDataException("Falta la estructura reconstruida.");
        var current=await SingleAsync(structure.SavesId,Props("manual-recovery",snapshot.GameId),false,ct)??throw new InvalidDataException("Falta la nueva copia auxiliar.");
        var inventory=await ReadRemoteManualInventoryAsync(current.Id,ct);
        if(current.Id==journal.Root.Item.Id||journal.Preparation is null||inventory.Layout?.Fingerprint!=journal.Preparation.LayoutFingerprint)throw new InvalidDataException("La copia auxiliar reconstruida no supera el manifiesto completo.");
        await VerifyManualStagingContentAsync(current,inventory,snapshot.GameId,ct);
    }
    private async Task RebuildProtectedManualRecoveryAsync(ManualRecoverySnapshot snapshot,string? rootId,CancellationToken ct)
    {
        using var transferScope=(api as IGoogleDriveTransferScopeApi)?.EnterTransferScope(ManualTransferOperationId(snapshot),snapshot.GameId,"Recuperación manual");
        if(api is not IGoogleDriveConditionalMetadataApi revisions)throw new InvalidDataException("No hay CAS para conservar la copia histórica.");
        var file=ManualRebuildPath(snapshot.GameId);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await using var lease=new FileStream(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var head=await VerifyRebuildHeadAsync(snapshot,ct);
        await VerifyRebuildPackageAsync(snapshot,snapshot.CurrentPackageId,snapshot.CurrentSource,head.CurrentCommitId,ct);
        if(snapshot.PreviousPackageId is not null)await VerifyRebuildPackageAsync(snapshot,snapshot.PreviousPackageId,snapshot.PreviousSource,head.PreviousCommitId,ct);
        ManualRebuildJournal journal;
        if(File.Exists(file)&&JsonSerializer.Deserialize<ManualRebuildJournal>(await File.ReadAllTextAsync(file,ct)) is {} pending&&pending.Stage!="Completed")
        {
            journal=pending;
            if(journal.GameId!=snapshot.GameId||journal.SaveSetId!=snapshot.SaveSetId||journal.CommitId!=head.CurrentCommitId||journal.CurrentPackageId!=head.CurrentPackageId||journal.PreviousPackageId!=head.PreviousPackageId)throw new InvalidDataException("La reconstrucción pendiente pertenece a otra revisión; se conserva.");
        }
        else
        {
            var root=await api.GetAsync(rootId??throw new InvalidDataException("Falta la raíz histórica."),ct)??throw new InvalidDataException("Falta la raíz histórica.");
            if(root.AppProperties.GetValueOrDefault("gshGame")!=snapshot.GameId.ToString("N")||root.AppProperties.GetValueOrDefault("gshSaveSet")!=snapshot.SaveSetId.ToString("N")||root.AppProperties.GetValueOrDefault("gshType")!="manual-recovery")throw new InvalidDataException("Raíz histórica ajena; no se modifica.");
            var rootETag=await revisions.ReadETagAsync(root.Id,ct);var children=new List<ArchivedManualItem>();var ids=new HashSet<string>{root.Id};
            async Task Walk(string parent,int depth)
            {
                if(depth>128)throw new InvalidDataException("Jerarquía histórica excesiva.");
                foreach(var item in await api.ListAsync(parent,new Dictionary<string,string>(),ct))
                {
                    if(!ids.Add(item.Id)||item.Parents.Count!=1||item.Parents[0]!=parent||item.AppProperties.GetValueOrDefault("gshGame")!=snapshot.GameId.ToString("N")||item.AppProperties.TryGetValue("gshSaveSet",out var set)&&set!=snapshot.SaveSetId.ToString("N"))throw new InvalidDataException("Contenido histórico ajeno o ambiguo.");
                    var etag=await revisions.ReadETagAsync(item.Id,ct);string? hash=null;
                    if(item.MimeType!=FolderMime){hash=Convert.ToHexString(SHA256.HashData(await api.DownloadAsync(item.Id,ct)));if(hash!=item.AppProperties.GetValueOrDefault("gshSha256"))throw new InvalidDataException("El historial no supera SHA256; se conserva.");}
                    children.Add(new(item,etag,hash));if(item.MimeType==FolderMime)await Walk(item.Id,depth+1);
                }
            }
            await Walk(root.Id,0);
            journal=new(snapshot.GameId,snapshot.SaveSetId,head.CurrentCommitId!,head.CurrentPackageId!,head.PreviousPackageId,new(root,rootETag,null),children.ToArray(),null,"Inventoried");
            await VerifyManualArchiveAsync(journal,revisions,false,ct);await SaveManualRebuildAsync(journal,ct);
        }
        var liveRoot=await api.GetAsync(journal.Root.Item.Id,ct)??throw new InvalidDataException("Falta el archivo histórico.");
        var archived=liveRoot.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-archive";
        if(!archived&&journal.Stage=="Restoring")
        {
            // The rollback CAS can succeed even if its response is lost. Only a
            // durable restoration intent and the exact original tree authorize
            // rebinding its ETag before the same prepared rebuild is resumed.
            var restored=journal with{Root=journal.Root with{ETag=await revisions.ReadETagAsync(liveRoot.Id,ct)},Stage="Prepared"};
            await VerifyManualArchiveAsync(restored,revisions,false,ct);await SaveManualRebuildAsync(restored,ct);journal=restored;
        }
        await VerifyManualArchiveAsync(journal,revisions,archived,ct);
        if(archived&&await IsManualRecoveryCurrentAsync(snapshot.GameId,head.CurrentPackageId!,head.PreviousPackageId,snapshot.PortablePath,ct))
        {await VerifyRebuiltCanonicalAsync(snapshot,journal,ct);await SaveManualRebuildAsync(journal with{Stage="Completed"},ct);return;}
        if(journal.Preparation is null)
        {
            var preparation=await PrepareManualRecoveryCoreAsync(snapshot,true,ct)??throw new InvalidDataException("No se preparó la copia nueva.");
            journal=journal with{Preparation=preparation,Stage="Prepared"};await SaveManualRebuildAsync(journal,ct);
        }
        await VerifyRebuildHeadAsync(snapshot,ct);
        await VerifyRebuildPackageAsync(snapshot,snapshot.CurrentPackageId,snapshot.CurrentSource,head.CurrentCommitId,ct);
        if(snapshot.PreviousPackageId is not null)await VerifyRebuildPackageAsync(snapshot,snapshot.PreviousPackageId,snapshot.PreviousSource,head.PreviousCommitId,ct);
        await VerifyManualArchiveAsync(journal,revisions,archived,ct);
        if(!archived)
        {
            try{await revisions.PatchMetadataConditionalAsync(journal.Root.Item.Id,new Dictionary<string,string?>{{"gshType","manual-recovery-archive"}},journal.Root.ETag,ct);}
            catch(HttpRequestException){var read=await api.GetAsync(journal.Root.Item.Id,ct);if(read is null||!SameArchivedItem(read,journal.Root.Item,true))throw;}
            await VerifyManualArchiveAsync(journal,revisions,true,ct);await SaveManualRebuildAsync(journal with{Stage="Archived"},ct);
        }
        // No original file is renamed, moved, overwritten or deleted. The verified
        // staging folder becomes canonical only after the old root is archived by CAS.
        await VerifyRebuildHeadAsync(snapshot,ct);
        try{await PromoteManualRecoveryAsync(snapshot,journal.Preparation!,ct);}
        catch
        {
            // If publication did not occur, restore only the old root's identity
            // by CAS. A lost successful response is reconciled on the next run.
            try
            {
                var structure=await ResolveStructureAfterNotFoundAsync(snapshot.GameId,false,CancellationToken.None);
                var canonical=structure is null?null:await SingleAsync(structure.SavesId,Props("manual-recovery",snapshot.GameId),false,CancellationToken.None);
                if(canonical is null)
                {
                    await VerifyManualArchiveAsync(journal,revisions,true,CancellationToken.None);
                    var etag=await revisions.ReadETagAsync(journal.Root.Item.Id,CancellationToken.None);
                    journal=journal with{Stage="Restoring"};await SaveManualRebuildAsync(journal,CancellationToken.None);
                    await revisions.PatchMetadataConditionalAsync(journal.Root.Item.Id,new Dictionary<string,string?>{{"gshType",journal.Root.Item.AppProperties["gshType"]}},etag,CancellationToken.None);
                    journal=journal with{Root=journal.Root with{ETag=await revisions.ReadETagAsync(journal.Root.Item.Id,CancellationToken.None)},Stage="Prepared"};
                    await VerifyManualArchiveAsync(journal,revisions,false,CancellationToken.None);await SaveManualRebuildAsync(journal,CancellationToken.None);
                }
            }
            catch{ /* The durable journal retains everything needed to resume safely. */ }
            throw;
        }
        if(!await IsManualRecoveryCurrentAsync(snapshot.GameId,head.CurrentPackageId!,head.PreviousPackageId,snapshot.PortablePath,ct))throw new IOException("La reconstrucción auxiliar aún no está confirmada.");
        await VerifyRebuiltCanonicalAsync(snapshot,journal,ct);
        await VerifyRebuildHeadAsync(snapshot,ct);await VerifyManualArchiveAsync(journal,revisions,true,ct);
        await SaveManualRebuildAsync(journal with{Stage="Completed"},ct);
    }
}
