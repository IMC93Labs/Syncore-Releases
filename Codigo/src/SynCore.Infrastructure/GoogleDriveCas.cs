using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public interface IGoogleDriveCasApi
{
    Task<string> ReadETagAsync(string fileId,CancellationToken ct);
    Task WriteConditionalAsync(string fileId,byte[] content,IReadOnlyDictionary<string,string> properties,string etag,CancellationToken ct);
    Task<GoogleDriveItem> EnsureStateSlotAsync(string folderId,IReadOnlyDictionary<string,string> properties,CancellationToken ct);
}

public interface IGoogleDriveConditionalDeleteApi
{
    Task DeleteConditionalAsync(string fileId,string etag,CancellationToken ct);
}

public interface IGoogleDriveConditionalMoveApi
{
    Task<GoogleDriveItem> MoveConditionalAsync(string fileId,string expectedParentId,string newParentId,string newName,IReadOnlyDictionary<string,string> properties,string etag,CancellationToken ct);
}

public interface IGoogleDriveConditionalMetadataApi
{
    Task<string> ReadETagAsync(string fileId,CancellationToken ct);
    Task PatchMetadataConditionalAsync(string fileId,IReadOnlyDictionary<string,string?> changes,string etag,CancellationToken ct);
}

public sealed partial class GoogleDriveApiClient:IGoogleDriveConditionalDeleteApi,IGoogleDriveConditionalMetadataApi,IGoogleDriveConditionalMoveApi
{
    private Uri CasUri(Uri endpoint,string suffix)=>new(new Uri(endpoint.AbsoluteUri.Replace("/v3/","/v2/",StringComparison.Ordinal)),suffix);

    public async Task<GoogleDriveItem> MoveConditionalAsync(string fileId,string expectedParentId,string newParentId,string newName,IReadOnlyDictionary<string,string> properties,string etag,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("Movimiento sin revisión CAS fuerte.");
        bool Matches(GoogleDriveItem? item)=>item is not null&&!item.Trashed&&item.Id==fileId&&item.Parents.Count==1&&item.Parents[0]==newParentId&&item.Name==newName&&properties.All(pair=>item.AppProperties.GetValueOrDefault(pair.Key)==pair.Value);
        try
        {
            using var response=await SendAsync(()=>
            {
                var message=new HttpRequestMessage(HttpMethod.Patch,CasUri(endpoints.DriveApi,"files/"+Uri.EscapeDataString(fileId)+"?addParents="+Uri.EscapeDataString(newParentId)+"&removeParents="+Uri.EscapeDataString(expectedParentId)))
                {Content=JsonContent.Create(new{title=newName,properties=properties.Select(p=>new{key=p.Key,value=p.Value,visibility="PRIVATE"}).ToArray()})};
                message.Headers.TryAddWithoutValidation("If-Match",etag);return message;
            },ct);
        }
        catch(Exception ex)when(ex is HttpRequestException or GoogleDriveApiException)
        {
            var observed=await GetAsync(fileId,ct);if(Matches(observed))return observed!;throw;
        }
        var confirmed=await GetAsync(fileId,ct);
        return Matches(confirmed)?confirmed!:throw new InvalidDataException("El movimiento condicional no supera read-back.");
    }

    public async Task PatchMetadataConditionalAsync(string fileId,IReadOnlyDictionary<string,string?> changes,string etag,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("Reparación de metadatos sin revisión CAS fuerte.");
        using var response=await SendAsync(()=>
        {
            var message=new HttpRequestMessage(HttpMethod.Patch,CasUri(endpoints.DriveApi,"files/"+Uri.EscapeDataString(fileId)))
            {Content=JsonContent.Create(new{properties=changes.Select(p=>new{key=p.Key,value=p.Value,visibility="PRIVATE"}).ToArray()})};
            message.Headers.TryAddWithoutValidation("If-Match",etag);return message;
        },ct);
    }

    public async Task<string> ReadETagAsync(string fileId,CancellationToken ct)
    {
        using var response=await SendAsync(()=>new(HttpMethod.Get,CasUri(endpoints.DriveApi,"files/"+Uri.EscapeDataString(fileId)+"?fields=id,etag")),ct);
        using var json=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        var etag=json.RootElement.TryGetProperty("etag",out var value)?value.GetString():null;
        if(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("Drive no proporcionó una revisión fuerte; no se publicará sin CAS.");
        return etag;
    }

    public async Task DeleteConditionalAsync(string fileId,string etag,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("DELETE sin revisión CAS fuerte.");
        using var response=await SendAsync(()=>{var request=new HttpRequestMessage(HttpMethod.Delete,CasUri(endpoints.DriveApi,"files/"+Uri.EscapeDataString(fileId)));request.Headers.TryAddWithoutValidation("If-Match",etag);return request;},ct);
    }

    public async Task WriteConditionalAsync(string fileId,byte[] content,IReadOnlyDictionary<string,string> properties,string etag,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("Publicación sin revisión CAS fuerte.");
        // Content and its managed metadata are one conditional mutation. A lost response is
        // resolved by the store reading the exact intended state, never by refreshing the ETag.
        using var response=await SendAsync(()=>
        {
            var mime=properties.GetValueOrDefault("gshType") is "package" or "orphan-package"?"application/octet-stream":"application/json";
            var body=new MultipartContent("related");
            body.Add(JsonContent.Create(new{mimeType=mime,properties=properties.Select(p=>new{key=p.Key,value=p.Value,visibility="PRIVATE"}).ToArray()}));
            var data=new ByteArrayContent(content);data.Headers.ContentType=new(mime);body.Add(data);
            var message=new HttpRequestMessage(HttpMethod.Put,CasUri(endpoints.DriveUpload,"files/"+Uri.EscapeDataString(fileId)+"?uploadType=multipart")){Content=body};
            message.Headers.TryAddWithoutValidation("If-Match",etag);return message;
        },ct);
    }

    public async Task<GoogleDriveItem> EnsureStateSlotAsync(string folderId,IReadOnlyDictionary<string,string> properties,CancellationToken ct)
    {
        string? id=null;
        for(var attempt=0;attempt<5&&id is null;attempt++)
        {
            using var read=await SendAsync(()=>new(HttpMethod.Get,CasUri(endpoints.DriveApi,"files/"+Uri.EscapeDataString(folderId)+"?fields=id,etag,properties")),ct);
            using var json=JsonDocument.Parse(await read.Content.ReadAsStreamAsync(ct));
            var metadata=json.RootElement;var existing=metadata.TryGetProperty("properties",out var list)?list.EnumerateArray().Select(p=>new{key=p.GetProperty("key").GetString(),value=p.GetProperty("value").GetString(),visibility=p.GetProperty("visibility").GetString()}).ToList():[];
            id=existing.FirstOrDefault(p=>p.key=="gshCasStateId"&&p.visibility=="PRIVATE")?.value;
            if(!string.IsNullOrWhiteSpace(id))break;
            var etag=metadata.GetProperty("etag").GetString();if(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("No se puede reservar el estado sin CAS.");
            using var generated=await SendAsync(()=>new(HttpMethod.Get,new Uri(endpoints.DriveApi,"files/generateIds?count=1&space=drive&type=files")),ct);
            using var ids=JsonDocument.Parse(await generated.Content.ReadAsStreamAsync(ct));var candidate=ids.RootElement.GetProperty("ids")[0].GetString()!;
            existing.Add(new{key=(string?)"gshCasStateId",value=(string?)candidate,visibility=(string?)"PRIVATE"});
            try
            {
                using var claimed=await SendAsync(()=>{var request=new HttpRequestMessage(HttpMethod.Patch,CasUri(endpoints.DriveApi,"files/"+Uri.EscapeDataString(folderId))){Content=JsonContent.Create(new{properties=existing})};request.Headers.TryAddWithoutValidation("If-Match",etag);return request;},ct);id=candidate;
            }
            catch(GoogleDriveApiException ex)when(ex.StatusCode==HttpStatusCode.PreconditionFailed){ }
        }
        if(string.IsNullOrWhiteSpace(id))throw new IOException("No se pudo reservar un estado único; se reintentará sin publicar.");
        GoogleDriveItem ValidateSlot(GoogleDriveItem item)
        {
            if(!item.Parents.Contains(folderId)||!properties.All(p=>item.AppProperties.GetValueOrDefault(p.Key)==p.Value))throw new InvalidDataException("La reserva CAS apunta a otro recurso; no se modificará.");return item;
        }
        var found=await GetAsync(id,ct);if(found is not null)return ValidateSlot(found);
        try
        {
            using var created=await SendAsync(()=>
            {
                var body=new MultipartContent("related");body.Add(JsonContent.Create(new{id,name="Estado de la partida.json",mimeType="application/json",parents=new[]{folderId},appProperties=properties}));var data=new ByteArrayContent("null"u8.ToArray());data.Headers.ContentType=new("application/json");body.Add(data);
                return new(HttpMethod.Post,new Uri(endpoints.DriveUpload,"files?uploadType=multipart&fields="+Uri.EscapeDataString(Fields))){Content=body};
            },ct);return ValidateSlot(await ReadItemAsync(created,ct));
        }
        catch(GoogleDriveApiException ex)when(ex.StatusCode==HttpStatusCode.Conflict){return ValidateSlot(await GetAsync(id,ct)??throw new IOException("Estado reservado aún no disponible."));}
    }
}
