using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using SynCore.Infrastructure;

namespace SynCore.Infrastructure.Tests;

internal sealed class GoogleDriveDeferredTrashAdapter(IGoogleDriveApi api,Func<string,bool,CancellationToken,Task<GoogleDriveItem>> update,Guid probe,Guid game,Guid set,string root)
{
    private readonly HashSet<string> registered=[];
    public void Register(GoogleDriveItem item){if(!Safe(item))throw new InvalidOperationException("unsafe synthetic object");registered.Add(item.Id);}
    public Task<GoogleDriveItem> TrashAsync(string id,CancellationToken ct=default)=>SetAsync(id,true,ct);
    public Task<GoogleDriveItem> UntrashAsync(string id,CancellationToken ct=default)=>SetAsync(id,false,ct);
    private async Task<GoogleDriveItem> SetAsync(string id,bool trashed,CancellationToken ct){var item=await api.GetAsync(id,ct)??throw new InvalidOperationException("missing object");if(!registered.Contains(id)||!Safe(item))throw new InvalidOperationException("mutation rejected");if(item.Trashed==trashed)return item;var updated=await update(id,trashed,ct);if(updated.Id!=id||updated.Trashed!=trashed||!Safe(updated))throw new InvalidDataException("unsafe trash result");return updated;}
    private bool Safe(GoogleDriveItem item)=>item.Parents.Contains(root)&&item.AppProperties.GetValueOrDefault("DeferredChaos")=="true"&&item.AppProperties.GetValueOrDefault("ProbeId")==probe.ToString("N")&&item.AppProperties.GetValueOrDefault("GameId")==game.ToString("N")&&item.AppProperties.GetValueOrDefault("SaveSetId")==set.ToString("N");
    internal static Func<string,bool,CancellationToken,Task<GoogleDriveItem>> FilesUpdate(HttpClient http,GoogleAccessTokenProvider tokens,GoogleApiEndpoints endpoints)=>async(id,trashed,ct)=>{using var request=new HttpRequestMessage(HttpMethod.Patch,new Uri(endpoints.DriveApi,$"files/{Uri.EscapeDataString(id)}?fields=id,name,mimeType,parents,appProperties,trashed,size,md5Checksum,version")){Content=new StringContent(JsonSerializer.Serialize(new{trashed}),Encoding.UTF8,"application/json")};request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",await tokens.GetAsync(ct));using var response=await http.SendAsync(request,ct);response.EnsureSuccessStatusCode();using var document=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));var x=document.RootElement;return new GoogleDriveItem(x.GetProperty("id").GetString()!,x.GetProperty("name").GetString()!,x.GetProperty("mimeType").GetString()!,x.GetProperty("parents").EnumerateArray().Select(v=>v.GetString()!).ToArray(),x.TryGetProperty("appProperties",out var p)?p.EnumerateObject().ToDictionary(v=>v.Name,v=>v.Value.GetString()??""):new Dictionary<string,string>(),x.GetProperty("trashed").GetBoolean(),x.TryGetProperty("size",out var s)&&long.TryParse(s.GetString(),out var size)?size:null,x.TryGetProperty("md5Checksum",out var m)?m.GetString():null,null,x.TryGetProperty("version",out var v)&&long.TryParse(v.GetString(),out var version)?version:null);};
}
