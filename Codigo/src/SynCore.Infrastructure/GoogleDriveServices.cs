using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public static class GoogleDriveRemoteLocator
{
    private const string Prefix="gdrive://";
    public static bool IsGoogleDrive(string value)=>value.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase);
    public static string Create(string accountId,string rootFolderId,Guid profileId)=>$"{Prefix}{AccountNamespace(accountId)}/{Uri.EscapeDataString(rootFolderId)}/{profileId:N}";
    public static string Create(string accountId,string rootFolderId,Guid profileId,Guid gameId,string gameName,string profileName)=>$"{Create(accountId,rootFolderId,profileId)}?game={gameId:N}&gameName={Uri.EscapeDataString(gameName)}&profileName={Uri.EscapeDataString(profileName)}";
    public static GoogleDriveRemoteReference Parse(string value)
    {
        if(!Uri.TryCreate(value,UriKind.Absolute,out var uri)||uri.Scheme!="gdrive")throw new InvalidDataException("El locator de Google Drive no es válido.");var segments=uri.AbsolutePath.Trim('/').Split('/',StringSplitOptions.RemoveEmptyEntries);if(segments.Length!=2||!Guid.TryParseExact(segments[1],"N",out var profile))throw new InvalidDataException("El locator de Google Drive está incompleto.");var query=uri.Query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries).Select(item=>item.Split('=',2)).Where(item=>item.Length==2).ToDictionary(item=>Uri.UnescapeDataString(item[0]),item=>Uri.UnescapeDataString(item[1]),StringComparer.OrdinalIgnoreCase);_ = Guid.TryParseExact(query.GetValueOrDefault("game"),"N",out var game);return new(uri.Host,Uri.UnescapeDataString(segments[0]),profile,game,query.GetValueOrDefault("gameName")??"Juego",query.GetValueOrDefault("profileName")??"Partida principal");
    }
    public static string AccountNamespace(string accountId)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accountId)))[..32].ToLowerInvariant();
}
public sealed record GoogleDriveRemoteReference(string AccountNamespace,string RootFolderId,Guid ProfileId,Guid GameId,string GameName,string ProfileName);
public sealed record GoogleDriveIdentity(string AccountId,string? DisplayName,string? EmailAddress=null);
public sealed record GoogleDriveItem(string Id,string Name,string MimeType,IReadOnlyList<string> Parents,IReadOnlyDictionary<string,string> AppProperties,bool Trashed,long? Size,string? Md5Checksum,string? ETag,long? Version);
public sealed record GoogleDriveUploadRequest(Guid OperationId,string ParentId,string Name,string LocalPath,string MimeType,IReadOnlyDictionary<string,string> AppProperties);

public interface IGoogleDriveApi
{
    Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default);Task<GoogleDriveItem?> GetAsync(string fileId,CancellationToken ct=default);Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parentId,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default);Task<GoogleDriveItem> CreateFolderAsync(string parentId,string name,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default);Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default);Task<byte[]> DownloadAsync(string fileId,CancellationToken ct=default);Task DeleteAsync(string fileId,CancellationToken ct=default);Task<GoogleDriveItem> UpdateContentAsync(string fileId,ReadOnlyMemory<byte> content,string mimeType,string? expectedEtag,CancellationToken ct=default);Task<GoogleDriveItem> UpdateMetadataAsync(string fileId,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default);Task<GoogleDriveItem> MoveAsync(string fileId,string newParentId,string newName,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default);
}

// Optional: legacy providers retain the upload-and-download verification fallback.
public interface IGoogleDriveContentCopyApi
{
    Task<GoogleDriveItem> CopyAsync(string sourceFileId,string parentId,string name,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default);
}

// A scoped logical operation keeps the Transfer Center truthful while a single
// recovery reconciliation performs several verified child requests.
internal interface IGoogleDriveTransferScopeApi
{
    IDisposable EnterTransferScope(Guid operationId,Guid gameId,string operation);
    void VerifiedStep(string identity){}
}
internal interface IGoogleDriveInternalReadScopeApi
{
    IDisposable EnterInternalReadScope();
}
internal interface IGoogleDriveBackgroundWorkScopeApi
{
    IDisposable? EnterBackgroundWorkScope();
}

[SupportedOSPlatform("windows")]
public sealed class GoogleUploadSessionStore(AppPaths paths)
{
    private readonly DpapiFileProtector protector=new("google-resumable-session");private static readonly JsonSerializerOptions JsonOptions=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    private string FileFor(Guid operationId,string key)=>Path.Combine(paths.GoogleCredentialsDirectory,"UploadSessions",$"{operationId:N}-{key}.dat");
    public async Task SaveAsync(GoogleResumableUploadState value,CancellationToken ct){var file=FileFor(value.OperationId,value.FileKey);Directory.CreateDirectory(Path.GetDirectoryName(file)!);var clear=JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions);try{var protectedValue=protector.Protect(clear);await File.WriteAllBytesAsync(file+".tmp",protectedValue,ct);File.Move(file+".tmp",file,true);CryptographicOperations.ZeroMemory(protectedValue);}finally{CryptographicOperations.ZeroMemory(clear);}}
    public async Task<GoogleResumableUploadState?> LoadAsync(Guid operationId,string key,CancellationToken ct){var file=FileFor(operationId,key);if(!File.Exists(file))return null;var encrypted=await File.ReadAllBytesAsync(file,ct);var clear=protector.Unprotect(encrypted);try{return JsonSerializer.Deserialize<GoogleResumableUploadState>(clear,JsonOptions);}finally{CryptographicOperations.ZeroMemory(clear);CryptographicOperations.ZeroMemory(encrypted);}}
    public void Delete(Guid operationId,string key){var file=FileFor(operationId,key);if(File.Exists(file))File.Delete(file);}
}
public sealed record GoogleResumableUploadState(Guid OperationId,string FileKey,string SessionUri,string? RemoteFileId,long BytesSent,long TotalBytes,string Sha256,int Attempts,DateTimeOffset CreatedUtc);

public sealed partial class GoogleDriveApiClient(HttpClient http,GoogleAccessTokenProvider tokens,GoogleApiEndpoints endpoints,GoogleUploadSessionStore sessions,TransferCenterService? transfers=null,Microsoft.Extensions.Logging.ILogger<GoogleDriveApiClient>? logger=null):IGoogleDriveApi,IGoogleDriveContentCopyApi,IGoogleDriveTransferScopeApi,IGoogleDriveInternalReadScopeApi,IGoogleDriveBackgroundWorkScopeApi,IGoogleDriveCasApi
{
    private const string Fields="id,name,mimeType,parents,appProperties,trashed,size,md5Checksum,version";private const int MaximumNoProgressResponses=3;private const int ResumableUploadChunkSize=10*1024*1024;private static readonly TimeSpan UploadRequestTimeout=TimeSpan.FromSeconds(30);private static readonly JsonSerializerOptions JsonOptions=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    private readonly AsyncLocal<DriveTransferScope?> transferScope=new();
    private readonly AsyncLocal<bool> internalReadScope=new();
    private readonly ConcurrentDictionary<string,(Guid? GameId,Guid? SaveSetId)> readIdentities=new(StringComparer.Ordinal);
    private sealed record DriveTransferScope(Guid OperationId,Guid GameId,string Operation);
    private sealed class TransferScopeLease(GoogleDriveApiClient owner,DriveTransferScope? prior):IDisposable { public void Dispose()=>owner.transferScope.Value=prior; }
    IDisposable IGoogleDriveTransferScopeApi.EnterTransferScope(Guid operationId,Guid gameId,string operation){var prior=transferScope.Value;transferScope.Value=new(operationId,gameId,operation);return new TransferScopeLease(this,prior);}
    void IGoogleDriveTransferScopeApi.VerifiedStep(string identity)=>transfers?.VerifiedRemoteStep("verified-tree:"+identity);
    private sealed class InternalReadScopeLease(GoogleDriveApiClient owner,bool prior):IDisposable { public void Dispose()=>owner.internalReadScope.Value=prior; }
    IDisposable IGoogleDriveInternalReadScopeApi.EnterInternalReadScope(){var prior=internalReadScope.Value;internalReadScope.Value=true;return new InternalReadScopeLease(this,prior);}
    IDisposable? IGoogleDriveBackgroundWorkScopeApi.EnterBackgroundWorkScope()=>transfers?.EnterBackgroundWork();
    public async Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default){using var response=await SendAsync(()=>new(HttpMethod.Get,new Uri(endpoints.DriveApi,"about?fields=user(displayName,permissionId,emailAddress)")),ct);using var document=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));var user=document.RootElement.GetProperty("user");var id=user.GetProperty("permissionId").GetString();if(string.IsNullOrWhiteSpace(id))throw new InvalidDataException("Drive no devolvió un identificador estable de cuenta.");return new(id,user.TryGetProperty("displayName",out var name)?name.GetString():null,user.TryGetProperty("emailAddress",out var email)?email.GetString():null);}
    public async Task<GoogleDriveItem?> GetAsync(string fileId,CancellationToken ct=default)
    {
        var correlation=Guid.NewGuid();var watch=Stopwatch.StartNew();var source=ReadCaller();LogReadStart(correlation,"Metadata",source,fileId,null);
        try
        {
            using var response=await SendAsync(()=>new(HttpMethod.Get,new Uri(endpoints.DriveApi,$"files/{Uri.EscapeDataString(fileId)}?fields={Uri.EscapeDataString(Fields)}")),ct,true);
            if(response.StatusCode==HttpStatusCode.NotFound){LogReadEnd(correlation,"Metadata",source,fileId,0,watch,"NotFound");return null;}
            var bytes=await response.Content.ReadAsByteArrayAsync(ct);using var document=JsonDocument.Parse(bytes);var item=ParseItem(document.RootElement,response.Headers.ETag?.Tag);RememberReadIdentity(item);VerifiedMetadata(item);LogReadEnd(correlation,"Metadata",source,fileId,bytes.Length,watch,"Success");return item;
        }
        catch(Exception ex){LogReadEnd(correlation,"Metadata",source,fileId,0,watch,ex.GetType().Name);throw;}
    }
    public async Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parentId,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default)
    {
        var correlation=Guid.NewGuid();var watch=Stopwatch.StartNew();var source=ReadCaller();var queryGame=TrackedGame(appProperties);var querySet=Guid.TryParse(appProperties.GetValueOrDefault("gshSaveSet"),out var parsedSet)?parsedSet:(Guid?)null;LogReadStart(correlation,"List",source,null,parentId,null,queryGame,querySet);long received=0;
        try
        {
            var values=new List<GoogleDriveItem>();var seenPageTokens=new HashSet<string>(StringComparer.Ordinal);string? pageToken=null;do{ct.ThrowIfCancellationRequested();var clauses=new List<string>{"trashed = false"};if(parentId is not null)clauses.Add($"'{EscapeQuery(parentId)}' in parents");clauses.AddRange(appProperties.Select(value=>$"appProperties has {{ key='{EscapeQuery(value.Key)}' and value='{EscapeQuery(value.Value)}' }}"));var query=$"files?q={Uri.EscapeDataString(string.Join(" and ",clauses))}&spaces=drive&pageSize=100&fields={Uri.EscapeDataString("nextPageToken,incompleteSearch,files("+Fields+")")}"+(pageToken is null?"":"&pageToken="+Uri.EscapeDataString(pageToken));using var response=await SendAsync(()=>new(HttpMethod.Get,new Uri(endpoints.DriveApi,query)),ct);var bytes=await response.Content.ReadAsByteArrayAsync(ct);received+=bytes.Length;using var document=JsonDocument.Parse(bytes);if(document.RootElement.TryGetProperty("incompleteSearch",out var incomplete)&&incomplete.GetBoolean())throw new HttpRequestException("Drive devolvió una búsqueda incompleta; se reintentará sin usar resultados parciales.");var pageItems=new List<GoogleDriveItem>();if(document.RootElement.TryGetProperty("files",out var files))foreach(var value in files.EnumerateArray()){var item=ParseItem(value,null);RememberReadIdentity(item);values.Add(item);pageItems.Add(item);}foreach(var item in pageItems)VerifiedMetadata(item);transfers?.VerifiedRemoteStep("list:"+(parentId??"all")+":"+string.Join("&",appProperties.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>p.Key+"="+p.Value)));pageToken=document.RootElement.TryGetProperty("nextPageToken",out var next)?next.GetString():null;if(!string.IsNullOrWhiteSpace(pageToken)&&!seenPageTokens.Add(pageToken))throw new HttpRequestException("Drive repitió un token de página; se reintentará sin usar resultados parciales.");}while(!string.IsNullOrWhiteSpace(pageToken));LogReadEnd(correlation,"List",source,null,received,watch,"Success",null,queryGame,querySet);return values;
        }
        catch(Exception ex){LogReadEnd(correlation,"List",source,null,received,watch,ex.GetType().Name,null,queryGame,querySet);throw;}
    }
    public Task<GoogleDriveItem> CreateFolderAsync(string parentId,string name,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default)=>CreateMetadataAsync(new{name,mimeType="application/vnd.google-apps.folder",parents=new[]{parentId},appProperties},ct);
    public async Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Las sesiones reanudables protegidas requieren Windows.");var trackedGame=TrackedGame(request.AppProperties);var trackedName=TrackedOperation(request.Name,request.AppProperties);var trackedItem=TrackedItem(request.Name,request.AppProperties);var trackedLength=new FileInfo(request.LocalPath).Length;var parentOperation=TrackedTransferOperation(request.AppProperties);var joinsLogicalOperation=parentOperation.HasValue&&transfers?.Current.Operations.Any(value=>value.OperationId==parentOperation.Value)==true;var trackedOperation=joinsLogicalOperation?parentOperation!.Value:TransferId($"upload:{request.OperationId:N}:{request.Name}");var scopedManualRecovery=joinsLogicalOperation&&transferScope.Value?.OperationId==trackedOperation;transfers?.StartOrUpdate(trackedOperation,trackedGame,"",trackedName,TransferStage.Preparing,0,scopedManualRecovery?null:trackedLength,trackedItem,joinsLogicalOperation);using var trackingCancellation=ct.Register(()=>transfers?.Cancel(trackedOperation));
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Name)))[..16];var fileInfo=new FileInfo(request.LocalPath);var sha=await SyncFileTools.HashFileAsync(request.LocalPath,ct);GoogleResumableUploadState? state=await sessions.LoadAsync(request.OperationId,key,ct);logger?.LogInformation("Drive upload prepared. Operation={Operation}; Item={Item}; Bytes={Bytes}; Sha256={Sha256}; Resumed={Resumed}",request.OperationId,trackedItem,fileInfo.Length,sha,state is not null);
        try
        {
            for(var sessionAttempt=0;sessionAttempt<2;sessionAttempt++)
            {
                var resumed=state is not null;
                if(state?.RemoteFileId is not null){if(state.TotalBytes!=fileInfo.Length||state.Sha256!=sha)throw new InvalidDataException("El archivo local no coincide con la operación remota ya completada.");var completed=await GetAsync(state.RemoteFileId,ct);if(completed is not null){transfers?.Complete(trackedOperation);return completed;}sessions.Delete(request.OperationId,key);state=null;resumed=false;}
                if(state is null)state=await CreateUploadSessionAsync(request,key,fileInfo,sha,ct);
                else{ValidateSessionUri(new(state.SessionUri));if(state.TotalBytes!=fileInfo.Length||state.Sha256!=sha)throw new InvalidDataException("El archivo local cambió durante una subida reanudable.");}
                try{return await UploadSessionAsync(request,state,resumed,fileInfo,trackedOperation,scopedManualRecovery,ct);}
                catch(Exception ex)when(sessionAttempt==0&&(ex is GoogleDriveApiException{StatusCode:HttpStatusCode.NotFound}||ex is GoogleResumableUploadNoProgressException))
                {
                    logger?.LogWarning("Drive upload session discarded and recreated. Operation={Operation}; Reason={Reason}; ConfirmedBytes={ConfirmedBytes}",request.OperationId,ex.GetType().Name,state.BytesSent);sessions.Delete(request.OperationId,key);state=null;
                }
            }
            throw new HttpRequestException("La subida reanudable no pudo recuperarse con una sesión nueva.");
        }
        catch(HttpRequestException ex){if(state is not null)await sessions.SaveAsync(state with{Attempts=state.Attempts+1},ct);logger?.LogWarning(ex,"Drive upload ended as recoverable error. Operation={Operation}; ConfirmedBytes={ConfirmedBytes}; TotalBytes={TotalBytes}",request.OperationId,state?.BytesSent??0,fileInfo.Length);transfers?.Fail(trackedOperation,ex.Message,true);throw;}
        catch(Exception ex)when(ex is not OperationCanceledException){if(ex is GoogleDriveApiException driveError)logger?.LogWarning("Drive upload rejected. Operation={Operation}; ParentFileId={ParentFileId}; Http={Http}; ErrorCode={ErrorCode}; SessionAttempts={SessionAttempts}",request.OperationId,request.ParentId,(int)driveError.StatusCode,driveError.ErrorCode,state?.Attempts??0);transfers?.Fail(trackedOperation,ex.Message,ex is GoogleDriveApiException{ErrorCode:SaveSyncErrorCode.ProviderUnavailable or SaveSyncErrorCode.RateLimited});throw;}
    }
    [SupportedOSPlatform("windows")]
    private async Task<GoogleResumableUploadState> CreateUploadSessionAsync(GoogleDriveUploadRequest request,string key,FileInfo fileInfo,string sha,CancellationToken ct)
    {
        var metadata=JsonSerializer.SerializeToUtf8Bytes(new{name=request.Name,mimeType=request.MimeType,parents=new[]{request.ParentId},appProperties=request.AppProperties},JsonOptions);using var initiation=await SendAsync(()=>{var message=new HttpRequestMessage(HttpMethod.Post,new Uri(endpoints.DriveUpload,"files?uploadType=resumable&fields="+Uri.EscapeDataString(Fields))){Content=new ByteArrayContent(metadata)};message.Content.Headers.ContentType=new("application/json");message.Headers.TryAddWithoutValidation("X-Upload-Content-Type",request.MimeType);message.Headers.TryAddWithoutValidation("X-Upload-Content-Length",fileInfo.Length.ToString());return message;},ct);var sessionUri=initiation.Headers.Location??throw new InvalidDataException("Drive no devolvió URI de sesión reanudable.");ValidateSessionUri(sessionUri);var state=new GoogleResumableUploadState(request.OperationId,key,sessionUri.AbsoluteUri,null,0,fileInfo.Length,sha,0,DateTimeOffset.UtcNow);await sessions.SaveAsync(state,ct);logger?.LogInformation("Drive resumable session started. Operation={Operation}; Bytes={Bytes}",request.OperationId,fileInfo.Length);return state;
    }
    [SupportedOSPlatform("windows")]
    private async Task<GoogleDriveItem> UploadSessionAsync(GoogleDriveUploadRequest request,GoogleResumableUploadState state,bool resumed,FileInfo fileInfo,Guid trackedOperation,bool scopedManualRecovery,CancellationToken ct)
    {
        const int chunkSize=ResumableUploadChunkSize;var sessionUri=new Uri(state.SessionUri);
        if(resumed){using var statusResponse=await SendUploadAsync(()=>{var message=new HttpRequestMessage(HttpMethod.Put,sessionUri){Content=new ByteArrayContent([])};message.Content.Headers.ContentLength=0;message.Content.Headers.ContentRange=new ContentRangeHeaderValue(fileInfo.Length);return message;},ct,request.OperationId,request.ParentId,"ResumeStatus");if(statusResponse.IsSuccessStatusCode)return await FinishUploadAsync(statusResponse,request,state,fileInfo,trackedOperation,scopedManualRecovery,ct);var confirmed=ReadCommittedBytes(statusResponse)??0;ValidateCommittedBytes(confirmed,fileInfo.Length);state=state with{BytesSent=confirmed,Attempts=state.Attempts+1};await sessions.SaveAsync(state,ct);logger?.LogInformation("Drive upload status checked. Operation={Operation}; Http={Status}; ConfirmedBytes={ConfirmedBytes}; TotalBytes={TotalBytes}",request.OperationId,(int)statusResponse.StatusCode,state.BytesSent,fileInfo.Length);transfers?.Report(trackedOperation,TransferStage.Uploading,state.BytesSent,scopedManualRecovery?null:fileInfo.Length);}
        await using var stream=new FileStream(request.LocalPath,FileMode.Open,FileAccess.Read,FileShare.Read,chunkSize,FileOptions.Asynchronous|FileOptions.SequentialScan);stream.Position=state.BytesSent;transfers?.Report(trackedOperation,TransferStage.Uploading,state.BytesSent,scopedManualRecovery?null:fileInfo.Length);if(fileInfo.Length==0){for(var attempt=0;attempt<MaximumNoProgressResponses;attempt++){ct.ThrowIfCancellationRequested();using var emptyResponse=await SendUploadAsync(()=>{var message=new HttpRequestMessage(HttpMethod.Put,sessionUri){Content=new ByteArrayContent([])};message.Content.Headers.ContentType=new(request.MimeType);message.Content.Headers.ContentRange=new ContentRangeHeaderValue(0);return message;},ct,request.OperationId,request.ParentId,"EmptyFile");if(emptyResponse.IsSuccessStatusCode)return await FinishUploadAsync(emptyResponse,request,state,fileInfo,trackedOperation,scopedManualRecovery,ct);}throw new GoogleResumableUploadNoProgressException("Google Drive no confirmó la subida del archivo vacío.");}
        var noProgress=0;
        while(state.BytesSent<fileInfo.Length)
        {
            ct.ThrowIfCancellationRequested();var count=(int)Math.Min(chunkSize,fileInfo.Length-state.BytesSent);var buffer=new byte[count];await stream.ReadExactlyAsync(buffer,ct);var start=state.BytesSent;var end=start+count-1;using var response=await SendUploadAsync(()=>{var message=new HttpRequestMessage(HttpMethod.Put,sessionUri){Content=new ByteArrayContent(buffer)};message.Content.Headers.ContentType=new(request.MimeType);message.Content.Headers.ContentRange=new ContentRangeHeaderValue(start,end,fileInfo.Length);return message;},ct,request.OperationId,request.ParentId,"ContentChunk");if(response.IsSuccessStatusCode)return await FinishUploadAsync(response,request,state,fileInfo,trackedOperation,scopedManualRecovery,ct);var committed=ReadCommittedBytes(response);if(!committed.HasValue||committed.Value<=state.BytesSent){noProgress++;logger?.LogWarning("Drive upload made no progress. Operation={Operation}; Http={Status}; RequestedStart={RequestedStart}; RequestedEnd={RequestedEnd}; ConfirmedBytes={ConfirmedBytes}; Attempt={Attempt}",request.OperationId,(int)response.StatusCode,start,end,state.BytesSent,noProgress);if(noProgress>=MaximumNoProgressResponses)throw new GoogleResumableUploadNoProgressException("Google Drive no confirmó progreso real en la subida reanudable.");stream.Position=state.BytesSent;continue;}ValidateCommittedBytes(committed.Value,fileInfo.Length,end+1);noProgress=0;state=state with{BytesSent=committed.Value};transfers?.VerifiedRemoteStep($"upload:{request.OperationId}:{request.Name}:{state.BytesSent}");await sessions.SaveAsync(state,ct);stream.Position=state.BytesSent;logger?.LogInformation("Drive upload progress confirmed. Operation={Operation}; Http={Status}; RequestedStart={RequestedStart}; RequestedEnd={RequestedEnd}; ConfirmedBytes={ConfirmedBytes}; TotalBytes={TotalBytes}",request.OperationId,(int)response.StatusCode,start,end,state.BytesSent,fileInfo.Length);transfers?.Report(trackedOperation,TransferStage.Uploading,state.BytesSent,scopedManualRecovery?null:fileInfo.Length);
        }
        throw new HttpRequestException("La sesión reanudable no confirmó el archivo completo.");
    }
    [SupportedOSPlatform("windows")]
    private async Task<GoogleDriveItem> FinishUploadAsync(HttpResponseMessage response,GoogleDriveUploadRequest request,GoogleResumableUploadState state,FileInfo fileInfo,Guid trackedOperation,bool scopedManualRecovery,CancellationToken ct)
    {
        var item=await ReadItemAsync(response,ct);await sessions.SaveAsync(state with{RemoteFileId=item.Id,BytesSent=fileInfo.Length},ct);logger?.LogInformation("Drive upload completed. Operation={Operation}; Http={Status}; ConfirmedBytes={ConfirmedBytes}; RemoteFile={RemoteFile}",request.OperationId,(int)response.StatusCode,fileInfo.Length,item.Id);transfers?.Report(trackedOperation,TransferStage.Verifying,fileInfo.Length,scopedManualRecovery?null:fileInfo.Length);transfers?.Complete(trackedOperation);return item;
    }
    public async Task<byte[]> DownloadAsync(string fileId,CancellationToken ct=default)
    {
        var correlation=Guid.NewGuid();var watch=Stopwatch.StartNew();var source=ReadCaller();var scope=transferScope.Value;
        var joinsLogicalOperation=scope is not null&&transfers?.Current.Operations.Any(value=>value.OperationId==scope.OperationId)==true;
        // A physical read needs its own identity even when two callers request the same FileId.
        var operation=joinsLogicalOperation?scope!.OperationId:correlation;var visible=joinsLogicalOperation||!internalReadScope.Value;long received=0;
        LogReadStart(correlation,"Content",source,fileId,null,visible?operation:null);
        if(visible)transfers?.StartOrUpdate(operation,joinsLogicalOperation?scope!.GameId:null,"",joinsLogicalOperation?scope!.Operation:"Datos de Google Drive",TransferStage.Downloading,acquireReference:joinsLogicalOperation);
        using var trackingCancellation=ct.Register(()=>{if(visible)transfers?.Cancel(operation);});
        try
        {
            using var response=await SendAsync(()=>new(HttpMethod.Get,new Uri(endpoints.DriveApi,$"files/{Uri.EscapeDataString(fileId)}?alt=media")),ct);
            if(response.StatusCode!=HttpStatusCode.OK)throw new HttpRequestException("Drive no confirmó una descarga completa del recurso solicitado.");
            var total=response.Content.Headers.ContentLength;await using var input=await response.Content.ReadAsStreamAsync(ct);
            using var output=total is >0 and <=int.MaxValue?new MemoryStream((int)total.Value):new MemoryStream();var buffer=new byte[128*1024];int read;
            while((read=await input.ReadAsync(buffer,ct))>0){await output.WriteAsync(buffer.AsMemory(0,read),ct);received+=read;transfers?.VerifiedRemoteStep($"download:{fileId}:{received}");if(visible)transfers?.Report(operation,TransferStage.Downloading,received,joinsLogicalOperation?null:total);}
            if(total.HasValue&&received!=total.Value)throw new HttpRequestException("Drive devolvió un contenido incompleto o de tamaño incoherente.");
            if(visible){transfers?.Report(operation,TransferStage.Verifying,received,joinsLogicalOperation?null:total);transfers?.Complete(operation);}
            LogReadEnd(correlation,"Content",source,fileId,received,watch,"Success",visible?operation:null);return output.ToArray();
        }
        catch(Exception ex)
        {
            if(ex is OperationCanceledException){if(visible)transfers?.Cancel(operation);}
            else{if(!visible)transfers?.StartOrUpdate(operation,null,"","Comprobación de Google Drive",TransferStage.Verifying);transfers?.Fail(operation,ex.Message,ex is HttpRequestException or GoogleDriveApiException{ErrorCode:SaveSyncErrorCode.ProviderUnavailable or SaveSyncErrorCode.RateLimited});}
            LogReadEnd(correlation,"Content",source,fileId,received,watch,ex.GetType().Name,visible||ex is not OperationCanceledException?operation:null);throw;
        }
    }
    public async Task DeleteAsync(string fileId,CancellationToken ct=default){using var response=await SendAsync(()=>new(HttpMethod.Delete,new Uri(endpoints.DriveApi,$"files/{Uri.EscapeDataString(fileId)}")),ct);transfers?.VerifiedRemoteStep("delete:"+fileId);}
    public async Task<GoogleDriveItem> UpdateContentAsync(string fileId,ReadOnlyMemory<byte> content,string mimeType,string? expectedEtag,CancellationToken ct=default){var scope=transferScope.Value;var joinsLogicalOperation=scope is not null&&transfers?.Current.Operations.Any(value=>value.OperationId==scope.OperationId)==true;var operation=joinsLogicalOperation?scope!.OperationId:TransferId("update:"+fileId);transfers?.StartOrUpdate(operation,joinsLogicalOperation?scope!.GameId:null,"",joinsLogicalOperation?scope!.Operation:"Metadata y estadísticas",TransferStage.Uploading,0,joinsLogicalOperation?null:content.Length,acquireReference:joinsLogicalOperation);using var trackingCancellation=ct.Register(()=>transfers?.Cancel(operation));try{using var response=await SendAsync(()=>{var message=new HttpRequestMessage(HttpMethod.Patch,new Uri(endpoints.DriveUpload,$"files/{Uri.EscapeDataString(fileId)}?uploadType=media&fields={Uri.EscapeDataString(Fields)}")){Content=new ByteArrayContent(content.ToArray())};message.Content.Headers.ContentType=new(mimeType);if(!string.IsNullOrWhiteSpace(expectedEtag))message.Headers.TryAddWithoutValidation("If-Match",expectedEtag);return message;},ct);var item=await ReadItemAsync(response,ct);transfers?.Report(operation,TransferStage.Verifying,content.Length,joinsLogicalOperation?null:content.Length);transfers?.Complete(operation);return item;}catch(Exception ex)when(ex is not OperationCanceledException){transfers?.Fail(operation,ex.Message,ex is HttpRequestException or GoogleDriveApiException{ErrorCode:SaveSyncErrorCode.ProviderUnavailable or SaveSyncErrorCode.RateLimited});throw;}}
    public async Task<GoogleDriveItem> UpdateMetadataAsync(string fileId,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default){using var response=await SendAsync(()=>new(HttpMethod.Patch,new Uri(endpoints.DriveApi,$"files/{Uri.EscapeDataString(fileId)}?fields={Uri.EscapeDataString(Fields)}")){Content=JsonContent.Create(new{appProperties})},ct);return await ReadItemAsync(response,ct);}
    public async Task<GoogleDriveItem> MoveAsync(string fileId,string newParentId,string newName,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default){var current=await GetAsync(fileId,ct)??throw new GoogleDriveApiException(SaveSyncErrorCode.InvalidManifest,"El recurso gestionado ya no existe.",HttpStatusCode.NotFound);var remove=string.Join(',',current.Parents.Where(parent=>!parent.Equals(newParentId,StringComparison.Ordinal)));var query=$"files/{Uri.EscapeDataString(fileId)}?fields={Uri.EscapeDataString(Fields)}"+(current.Parents.Contains(newParentId)?"":"&addParents="+Uri.EscapeDataString(newParentId))+(remove.Length==0?"":"&removeParents="+Uri.EscapeDataString(remove));using var response=await SendAsync(()=>new(HttpMethod.Patch,new Uri(endpoints.DriveApi,query)){Content=JsonContent.Create(new{name=newName,appProperties})},ct);return await ReadItemAsync(response,ct);}
    public async Task<GoogleDriveItem> CopyAsync(string sourceFileId,string parentId,string name,IReadOnlyDictionary<string,string> appProperties,CancellationToken ct=default)
    {
        var trackedGame=TrackedGame(appProperties);var parentOperation=TrackedTransferOperation(appProperties);var joinsLogicalOperation=parentOperation.HasValue&&transfers?.Current.Operations.Any(value=>value.OperationId==parentOperation.Value)==true;var trackedOperation=joinsLogicalOperation?parentOperation!.Value:TransferId("copy:"+sourceFileId+":"+parentId+":"+name);transfers?.StartOrUpdate(trackedOperation,trackedGame,"",TrackedOperation(name,appProperties),TransferStage.Uploading,currentItem:TrackedItem(name,appProperties),acquireReference:joinsLogicalOperation);using var trackingCancellation=ct.Register(()=>transfers?.Cancel(trackedOperation));
        try
        {
            using var response=await SendAsync(()=>new(HttpMethod.Post,new Uri(endpoints.DriveApi,$"files/{Uri.EscapeDataString(sourceFileId)}/copy?fields={Uri.EscapeDataString(Fields)}")){Content=JsonContent.Create(new{name,parents=new[]{parentId},appProperties})},ct);var copied=await ReadItemAsync(response,ct);transfers?.Report(trackedOperation,TransferStage.Verifying);transfers?.Complete(trackedOperation);return copied;
        }
        catch(Exception ex)when(ex is not OperationCanceledException){transfers?.Fail(trackedOperation,ex.Message,ex is HttpRequestException or GoogleDriveApiException{ErrorCode:SaveSyncErrorCode.ProviderUnavailable or SaveSyncErrorCode.RateLimited});throw;}
    }

    private async Task<GoogleDriveItem> CreateMetadataAsync(object body,CancellationToken ct){using var response=await SendAsync(()=>new(HttpMethod.Post,new Uri(endpoints.DriveApi,"files?fields="+Uri.EscapeDataString(Fields))){Content=JsonContent.Create(body)},ct);return await ReadItemAsync(response,ct);}
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> factory,CancellationToken ct,bool allowNotFound=false)
    {
        var session=tokens.Generation;var renewed=false;
        for(var attempt=0;;attempt++){tokens.EnsureCurrent(session);using var message=factory();var access=await tokens.GetAsync(ct);tokens.EnsureCurrent(session);message.Headers.Authorization=new("Bearer",access);HttpResponseMessage response;try{response=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,ct);}catch(HttpRequestException)when(attempt<3){await DelayAsync(attempt,null,ct);continue;}if(response.IsSuccessStatusCode||allowNotFound&&response.StatusCode==HttpStatusCode.NotFound)return response;if(response.StatusCode==HttpStatusCode.Unauthorized&&!renewed){response.Dispose();renewed=true;tokens.InvalidateRejectedToken(session,access);continue;}var errorBody=await response.Content.ReadAsStringAsync(ct);var rateLimitedForbidden=response.StatusCode==HttpStatusCode.Forbidden&&errorBody.Contains("rateLimitExceeded",StringComparison.OrdinalIgnoreCase);if((IsTemporary(response.StatusCode)||rateLimitedForbidden)&&attempt<3){var retry=response.Headers.RetryAfter?.Delta;response.Dispose();await DelayAsync(attempt,retry,ct);continue;}var status=response.StatusCode;response.Dispose();throw Map(status,errorBody);}
    }
    private async Task<HttpResponseMessage> SendUploadAsync(Func<HttpRequestMessage> factory,CancellationToken ct,Guid operationId,string parentFileId,string phase,long? expectedSession=null){var session=expectedSession??tokens.Generation;var renewed=false;var sendsContent=phase is "ContentChunk" or "EmptyFile";for(var attempt=0;;attempt++){tokens.EnsureCurrent(session);using var message=factory();var access=await tokens.GetAsync(ct);tokens.EnsureCurrent(session);message.Headers.Authorization=new("Bearer",access);using var requestTimeout=CancellationTokenSource.CreateLinkedTokenSource(ct);requestTimeout.CancelAfter(UploadRequestTimeout);HttpResponseMessage response;try{response=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,requestTimeout.Token);}catch(OperationCanceledException)when(!ct.IsCancellationRequested&&attempt<3){logger?.LogWarning("Drive upload request timed out; retry={Retry}",attempt+1);await DelayAsync(attempt,null,ct);if(sendsContent)return await ProbeUploadAsync(message.RequestUri!,message.Content!.Headers.ContentRange!.Length!.Value,ct,operationId,parentFileId,session);continue;}catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new HttpRequestException("Google Drive no respondió a la subida dentro del tiempo permitido.");}catch(HttpRequestException)when(attempt<3){await DelayAsync(attempt,null,ct);if(sendsContent)return await ProbeUploadAsync(message.RequestUri!,message.Content!.Headers.ContentRange!.Length!.Value,ct,operationId,parentFileId,session);continue;}if(response.IsSuccessStatusCode||response.StatusCode==(HttpStatusCode)308)return response;if(response.StatusCode==HttpStatusCode.Unauthorized&&!renewed){response.Dispose();renewed=true;tokens.InvalidateRejectedToken(session,access);continue;}var status=response.StatusCode;var body=await response.Content.ReadAsStringAsync(ct);if(IsTemporary(status)&&attempt<3){var retry=response.Headers.RetryAfter?.Delta;response.Dispose();await DelayAsync(attempt,retry,ct);if(sendsContent)return await ProbeUploadAsync(message.RequestUri!,message.Content!.Headers.ContentRange!.Length!.Value,ct,operationId,parentFileId,session);continue;}logger?.LogWarning("Drive resumable upload request rejected. Operation={Operation}; ParentFileId={ParentFileId}; Phase={Phase}; Http={Http}; Reason={Reason}",operationId,parentFileId,phase,(int)status,SafeDriveReason(body));response.Dispose();throw Map(status,body);}}
    private Task<HttpResponseMessage> ProbeUploadAsync(Uri sessionUri,long total,CancellationToken ct,Guid operationId,string parentFileId,long generation)=>SendUploadAsync(()=>{var message=new HttpRequestMessage(HttpMethod.Put,sessionUri){Content=new ByteArrayContent([])};message.Content.Headers.ContentRange=new ContentRangeHeaderValue(total);return message;},ct,operationId,parentFileId,"ResumeStatus",generation);
    internal static string SafeDriveReason(string? body,bool includeStatus=true)
    {
        if(string.IsNullOrWhiteSpace(body))return "unspecified";
        try
        {
            using var document=JsonDocument.Parse(body);if(document.RootElement.ValueKind!=JsonValueKind.Object||!document.RootElement.TryGetProperty("error",out var error)||error.ValueKind!=JsonValueKind.Object)return "unspecified";
            if(error.TryGetProperty("errors",out var errors)&&errors.ValueKind==JsonValueKind.Array)
                foreach(var item in errors.EnumerateArray())if(item.ValueKind==JsonValueKind.Object&&item.TryGetProperty("reason",out var reason)&&reason.ValueKind==JsonValueKind.String)return SafeReasonCode(reason.GetString());
            if(includeStatus&&error.TryGetProperty("status",out var status)&&status.ValueKind==JsonValueKind.String)return SafeReasonCode(status.GetString());
        }
        catch(JsonException){}
        return "unspecified";
    }
    private static string SafeReasonCode(string? value)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=80&&value.All(character=>char.IsAsciiLetterOrDigit(character)||character is '_' or '-' or '.')?value:"unspecified";
    private static long? ReadCommittedBytes(HttpResponseMessage response){if(!response.Headers.TryGetValues("Range",out var values))return null;var range=values.FirstOrDefault();var dash=range?.LastIndexOf('-')??-1;return dash>=0&&long.TryParse(range![(dash+1)..],out var end)?end+1:null;}
    private static void ValidateCommittedBytes(long committed,long total,long? maximum=null){if(committed<0||committed>total||maximum.HasValue&&committed>maximum.Value)throw new InvalidDataException("Drive devolvió un rango de subida incoherente.");}
    private static bool IsTemporary(HttpStatusCode status)=>status is HttpStatusCode.RequestTimeout or (HttpStatusCode)429 or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
    private static Task DelayAsync(int attempt,TimeSpan? retryAfter,CancellationToken ct)=>Task.Delay(retryAfter??TimeSpan.FromMilliseconds(Math.Min(8000,250*Math.Pow(2,attempt)+Random.Shared.Next(50,250))),ct);
    private static Exception Map(HttpStatusCode status,string? body=null){var quota=status==HttpStatusCode.Forbidden&&!string.IsNullOrEmpty(body)&&(body.Contains("quotaExceeded",StringComparison.OrdinalIgnoreCase)||body.Contains("dailyLimitExceeded",StringComparison.OrdinalIgnoreCase)||body.Contains("storageQuota",StringComparison.OrdinalIgnoreCase));var rate=status==HttpStatusCode.Forbidden&&!string.IsNullOrEmpty(body)&&body.Contains("rateLimitExceeded",StringComparison.OrdinalIgnoreCase);return status switch{HttpStatusCode.Unauthorized=>new GoogleDriveApiException(SaveSyncErrorCode.AuthenticationRequired,"Google Drive requiere iniciar sesión.",status),HttpStatusCode.Forbidden when SafeDriveReason(body)=="propertyLengthLimitExceeded"=>new GoogleDriveApiException(SaveSyncErrorCode.InvalidManifest,"Google Drive rechazó metadatos que exceden el límite de longitud.",status),HttpStatusCode.Forbidden when quota=>new GoogleDriveApiException(SaveSyncErrorCode.QuotaExceeded,"Google Drive informó de cuota agotada.",status),HttpStatusCode.Forbidden when rate=>new GoogleDriveApiException(SaveSyncErrorCode.RateLimited,"Google Drive limitó temporalmente las solicitudes.",status),HttpStatusCode.Forbidden=>new GoogleDriveApiException(SaveSyncErrorCode.AccessDenied,"Google Drive denegó el acceso.",status){Reason=SafeDriveReason(body,includeStatus:false)},HttpStatusCode.NotFound=>new GoogleDriveApiException(SaveSyncErrorCode.InvalidManifest,"El recurso gestionado de Google Drive ya no existe.",status),HttpStatusCode.PreconditionFailed=>new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"El HEAD remoto cambió concurrentemente.",status),(HttpStatusCode)429=>new GoogleDriveApiException(SaveSyncErrorCode.RateLimited,"Google Drive limitó temporalmente las solicitudes.",status),_=>new GoogleDriveApiException(IsTemporary(status)?SaveSyncErrorCode.ProviderUnavailable:SaveSyncErrorCode.Unexpected,"Google Drive devolvió un error controlado.",status)};}
    private async Task<GoogleDriveItem> ReadItemAsync(HttpResponseMessage response,CancellationToken ct){using var document=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));var item=ParseItem(document.RootElement,response.Headers.ETag?.Tag);VerifiedMetadata(item);return item;}
    private static GoogleDriveItem ParseItem(JsonElement value,string? etag){var properties=new Dictionary<string,string>(StringComparer.Ordinal);if(value.TryGetProperty("appProperties",out var props))foreach(var property in props.EnumerateObject())properties[property.Name]=property.Value.GetString()??"";var parents=value.TryGetProperty("parents",out var parentValues)?parentValues.EnumerateArray().Select(item=>item.GetString()??"").Where(item=>item.Length>0).ToArray():[];return new(value.GetProperty("id").GetString()??throw new InvalidDataException("Drive devolvió FileId vacío."),value.TryGetProperty("name",out var name)?name.GetString()??"":"",value.TryGetProperty("mimeType",out var mime)?mime.GetString()??"":"",parents,properties,value.TryGetProperty("trashed",out var trashed)&&trashed.GetBoolean(),TryLong(value,"size"),value.TryGetProperty("md5Checksum",out var md5)?md5.GetString():null,etag,TryLong(value,"version"));}
    private static long? TryLong(JsonElement value,string name)=>value.TryGetProperty(name,out var property)&&(property.ValueKind==JsonValueKind.Number&&property.TryGetInt64(out var numeric)||property.ValueKind==JsonValueKind.String&&long.TryParse(property.GetString(),out numeric))?numeric:null;
    private static Guid? TrackedGame(IReadOnlyDictionary<string,string> props){foreach(var key in new[]{"gshGameId","gshGame","gameId"})if(Guid.TryParse(props.GetValueOrDefault(key),out var game))return game;return null;}
    private static Guid? TrackedTransferOperation(IReadOnlyDictionary<string,string> props)=>Guid.TryParse(props.GetValueOrDefault("gshTransferOperation"),out var operation)?operation:null;
    private static string TrackedOperation(string name,IReadOnlyDictionary<string,string> props){var type=props.GetValueOrDefault("gshType")??"";if(type.Contains("manual-recovery",StringComparison.OrdinalIgnoreCase))return "Recuperación manual";if(type.Contains("profile",StringComparison.OrdinalIgnoreCase)||name.Equals("metadata.json",StringComparison.OrdinalIgnoreCase))return "Metadata y multimedia";if(name.EndsWith(".gshpack",StringComparison.OrdinalIgnoreCase))return "Current / Previous";if(name.Contains("stat",StringComparison.OrdinalIgnoreCase))return "Estadísticas";return name;}
    private static string TrackedItem(string name,IReadOnlyDictionary<string,string> props)=>props.GetValueOrDefault("gshRelative")??name;
    private static Guid TransferId(string value)=>new(SHA256.HashData(Encoding.UTF8.GetBytes("drive-download:"+value)).AsSpan(0,16));
    private static string ReadCaller()
    {
        // Captured before the first await: no URL, token, local path or save content is recorded.
        foreach(var frame in new StackTrace(2,false).GetFrames()??[])
        {
            var method=frame.GetMethod();var type=method?.DeclaringType?.FullName;
            if(type is null||type.Contains(nameof(GoogleDriveApiClient),StringComparison.Ordinal)||type.StartsWith("System.",StringComparison.Ordinal))continue;
            return type+"."+method!.Name;
        }
        return "UnknownCaller";
    }
    private void VerifiedMetadata(GoogleDriveItem item)
    {
        if(transfers?.HasRemoteProgressScope!=true)return;
        // Canonical metadata, not response order/correlation IDs. Polling the same
        // page or item cannot indefinitely refresh an inactivity watchdog.
        var state=JsonSerializer.Serialize(new{item.Id,item.Name,item.MimeType,Parents=item.Parents.Order(StringComparer.Ordinal),Properties=item.AppProperties.OrderBy(p=>p.Key,StringComparer.Ordinal),item.Trashed,item.Size,item.Md5Checksum,item.Version});
        transfers?.VerifiedRemoteStep("metadata:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state))));
    }
    private void RememberReadIdentity(GoogleDriveItem item)
    {
        var game=TrackedGame(item.AppProperties);var set=Guid.TryParse(item.AppProperties.GetValueOrDefault("gshSaveSet"),out var parsed)?parsed:(Guid?)null;
        if(game.HasValue||set.HasValue){if(readIdentities.Count>4096)readIdentities.Clear();readIdentities[item.Id]=(game,set);}
    }
    private (Guid? GameId,Guid? SaveSetId) ReadIdentity(string? fileId)
    {
        var known=fileId is not null&&readIdentities.TryGetValue(fileId,out var value)?value:default;
        return(transferScope.Value?.GameId??known.GameId,known.SaveSetId);
    }
    private void LogReadStart(Guid correlation,string kind,string source,string? fileId,string? parentId,Guid? footerOperation=null,Guid? gameId=null,Guid? saveSetId=null)
    {
        var identity=ReadIdentity(fileId);
        logger?.LogInformation("Drive read START. CorrelationId={CorrelationId}; Component={Component}; Trigger={Trigger}; GameId={GameId}; SaveSetId={SaveSetId}; Kind={Kind}; FileId={FileId}; ParentFileId={ParentFileId}; FooterOperation={FooterOperation}; FooterStage={FooterStage}",correlation,source,transferScope.Value?.Operation??source,gameId??identity.GameId,saveSetId??identity.SaveSetId,kind,fileId,parentId,footerOperation,footerOperation.HasValue?"Downloading":"None");
    }
    private void LogReadEnd(Guid correlation,string kind,string source,string? fileId,long bytes,Stopwatch watch,string result,Guid? footerOperation=null,Guid? gameId=null,Guid? saveSetId=null)
    {
        var identity=ReadIdentity(fileId);
        logger?.LogInformation("Drive read END. CorrelationId={CorrelationId}; Component={Component}; Trigger={Trigger}; GameId={GameId}; SaveSetId={SaveSetId}; Kind={Kind}; FileId={FileId}; ContentBytes={ContentBytes}; DurationMs={DurationMs}; Result={Result}; FooterOperation={FooterOperation}; FooterStage={FooterStage}",correlation,source,transferScope.Value?.Operation??source,gameId??identity.GameId,saveSetId??identity.SaveSetId,kind,fileId,kind=="Content"?bytes:0,watch.ElapsedMilliseconds,result,footerOperation,footerOperation.HasValue?"Completed":"None");
        if(kind!="Content")logger?.LogInformation("Drive metadata read. CorrelationId={CorrelationId}; ResponseBytes={ResponseBytes}",correlation,bytes);
    }
    private static string EscapeQuery(string value)=>value.Replace("\\","\\\\",StringComparison.Ordinal).Replace("'","\\'",StringComparison.Ordinal);
    private void ValidateSessionUri(Uri uri){if(endpoints.IsTest){if(!uri.IsLoopback)throw new InvalidDataException("La sesión falsa no usa loopback.");}else if(uri.Scheme!="https"||!uri.Host.Equals("www.googleapis.com",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Drive devolvió una URI de sesión no oficial.");}
}

public sealed class GoogleDriveApiException(SaveSyncErrorCode errorCode,string message,HttpStatusCode statusCode):Exception(message){public SaveSyncErrorCode ErrorCode{get;}=errorCode;public HttpStatusCode StatusCode{get;}=statusCode;public string Reason{get;init;}="unspecified";}
internal sealed class GoogleResumableUploadNoProgressException(string message):HttpRequestException(message);

public sealed partial class GoogleDriveAccountService(IGoogleCredentialStore store,GoogleOAuthClientImporter importer,GoogleOAuthService oauth,GoogleAccessTokenProvider tokens,IGoogleDriveApi api,IAuditTrailService audit,bool realSmokeTest=false):IGoogleDriveAccountService
{
    private const string AppMarker=LegacyGameSyncHubCompatibility.DriveAppMarker;
    private const string ManagedRoot=LegacyGameSyncHubCompatibility.DriveCurrentRootName;
    private GoogleDriveAccountStatus? cachedStatus;private string? verifiedRootId;
    private readonly SemaphoreSlim credentialGate=new(1,1);
    private GoogleDriveAccountStatus CurrentStatus{get{lock(tokens.SessionSync)return cachedStatus??new(GoogleDriveConnectionState.ConfigurationImported,"Configuración OAuth importada; falta conectar la cuenta.");}}
    private GoogleDriveAccountStatus Publish(long generation,GoogleDriveAccountStatus status,string? rootId=null)
    {
        lock(tokens.SessionSync){if(generation==tokens.Generation){cachedStatus=status;verifiedRootId=rootId;}return CurrentStatus;}
    }
    private long BeginSession(GoogleDriveAccountStatus status)
    {
        lock(tokens.SessionSync){var generation=tokens.BeginSession();cachedStatus=status;verifiedRootId=null;return generation;}
    }
    private async Task SaveCredentialAsync(long generation,GoogleCredentialRecord credential,CancellationToken ct)
    {
        // Serialize only durable commits, never network waits. Disconnect deletes after any save already entered.
        await credentialGate.WaitAsync(ct);
        try{tokens.EnsureCurrent(generation);await store.SaveCredentialAsync(credential,ct);tokens.EnsureCurrent(generation);}
        finally{credentialGate.Release();}
    }
    private async Task DeleteCredentialAsync(CancellationToken ct)
    {
        await credentialGate.WaitAsync(ct);
        try{await store.DeleteCredentialAsync(ct);}
        finally{credentialGate.Release();}
    }
    public async Task<GoogleOAuthImportResult> ImportDesktopConfigurationAsync(string absoluteJsonPath,CancellationToken ct=default)
    {
        var generation=tokens.Generation;
        try
        {
            var existing=await store.LoadClientConfigurationAsync(ct);var value=await importer.ImportAsync(absoluteJsonPath,existing,ct);
            await credentialGate.WaitAsync(ct);
            try{tokens.EnsureCurrent(generation);await store.SaveClientConfigurationAsync(value,ct);lock(tokens.SessionSync)permissionUpgradeRevision++;}
            finally{credentialGate.Release();}
            await AuditAsync("GoogleOAuthConfigurationImported","ImportConfiguration","Completed","Configuración OAuth Desktop protegida para el usuario actual.",ct);Publish(generation,new(GoogleDriveConnectionState.ConfigurationImported,"Configuración OAuth importada."));return new(true,"Configuración OAuth importada y protegida.",Mask(value.ClientId));
        }
        catch(OperationCanceledException){return new(false,"La conexión cambió durante la importación; no se aplicó una configuración antigua.");}
        catch(Exception ex)when(ex is IOException or JsonException or InvalidDataException or CryptographicException){await AuditAsync("GoogleOAuthFailed","ImportConfiguration","Blocked","La configuración OAuth fue rechazada.",ct);return new(false,ex.Message);}
    }
    public async Task<GoogleDriveAccountStatus> GetStatusAsync(CancellationToken ct=default)
    {
        var generation=tokens.Generation;
        var client=await store.LoadClientConfigurationAsync(ct);
        if(client is null)return Publish(generation,new(GoogleDriveConnectionState.NotConfigured,"Sin configurar."));
        var credential=await store.LoadCredentialAsync(ct);
        lock(tokens.SessionSync){if(generation!=tokens.Generation)return CurrentStatus;if(!tokens.CanUseCredential)return CurrentStatus.State==GoogleDriveConnectionState.Connected?Publish(generation,new(GoogleDriveConnectionState.SignInRequired,"Reconecta Google Drive; los datos locales se conservan.")):CurrentStatus;if(credential is null)return Publish(generation,new(GoogleDriveConnectionState.ConfigurationImported,"Configuración OAuth importada; falta conectar la cuenta."));if(cachedStatus is not null)return cachedStatus;}
        Publish(generation,Resolving(credential));return await ResolveExistingRootAsync(generation,client,credential,ct);
    }
    public async Task<GoogleDriveAccountStatus> ConnectAsync(CancellationToken ct=default)
    {
        long generation=-1,revision=-1;var sessionStarted=false;
        try
        {
            await permissionUpgradeCommitGate.WaitAsync(ct);
            try{lock(tokens.SessionSync){generation=tokens.Generation;revision=++permissionUpgradeRevision;}}
            finally{permissionUpgradeCommitGate.Release();}
            var client=await store.LoadClientConfigurationAsync(ct);EnsurePermissionUpgradeCurrent(generation,revision);
            if(client is null)return Publish(generation,new(GoogleDriveConnectionState.NotConfigured,"Esta compilación no incluye la conexión con Google Drive. Puedes configurarla desde Opciones avanzadas."));
            var existing=await store.LoadCredentialAsync(ct);EnsurePermissionUpgradeCurrent(generation,revision);
            if(existing is not null&&existing.ClientId==client.ClientId&&!string.IsNullOrWhiteSpace(existing.AccountId)&&!string.IsNullOrWhiteSpace(existing.RootFolderId)&&!existing.Scopes.Contains(GoogleOAuthService.DriveScope))
                return await UpgradePermissionsCoreAsync(ct,generation,revision);
            lock(tokens.SessionSync){EnsurePermissionUpgradeCurrent(generation,revision);generation=BeginSession(new(GoogleDriveConnectionState.Connecting,"Conectando…"));sessionStarted=true;}
            await AuditAsync("GoogleOAuthStarted","Connect","Started","OAuth iniciado en navegador externo con PKCE S256 y loopback.",ct);EnsurePermissionUpgradeCurrent(generation,revision);
            var session=await oauth.AuthorizeAsync(client,ct);EnsurePermissionUpgradeCurrent(generation,revision);tokens.SetTransient(generation,session.AccessToken,session.ExpiresUtc);
            var identity=await api.GetIdentityAsync(ct);EnsurePermissionUpgradeCurrent(generation,revision);
            var credential=new GoogleCredentialRecord{RefreshToken=session.RefreshToken,ClientId=client.ClientId,AccountId=identity.AccountId,DisplayName=identity.DisplayName,EmailAddress=identity.EmailAddress,Scopes=session.Scopes.ToList(),AuthorizedUtc=DateTimeOffset.UtcNow};
            await SaveCredentialAsync(generation,credential,ct);EnsurePermissionUpgradeCurrent(generation,revision);
            var root=await EnsureRootAsync(generation,client,credential,true,ct);EnsurePermissionUpgradeCurrent(generation,revision);
            credential.RootFolderId=root.Id;credential.LastVerifiedUtc=DateTimeOffset.UtcNow;await SaveCredentialAsync(generation,credential,ct);EnsurePermissionUpgradeCurrent(generation,revision);
            await AuditAsync("GoogleOAuthCompleted","Connect","Completed","OAuth completado con los permisos solicitados y concedidos.",ct);await AuditAsync("GoogleDriveConnected","Connect","Completed","Cuenta conectada y raíz gestionada verificada.",ct);EnsurePermissionUpgradeCurrent(generation,revision);
            return Publish(generation,new(GoogleDriveConnectionState.Connected,"Cuenta y carpeta de SYNCORE verificadas.",GoogleDriveRemoteLocator.AccountNamespace(identity.AccountId),identity.DisplayName,ManagedRoot,string.Join(" ",credential.Scopes),credential.LastVerifiedUtc,true,RemoteRootState.Verified,identity.EmailAddress),root.Id);
        }
        catch(OperationCanceledException){if(generation!=tokens.Generation||revision!=permissionUpgradeRevision)return CurrentStatus;await AuditAsync("GoogleOAuthCancelled","Connect","Cancelled","OAuth cancelado sin cerrar la aplicación.",CancellationToken.None);if(!sessionStarted)return PermissionUpgradeUnchangedStatus(generation,revision,"Conexión cancelada. La conexión anterior se conserva.");return Publish(generation,new(GoogleDriveConnectionState.ConfigurationImported,"Autorización cancelada."));}
        catch(Exception ex){if(generation!=tokens.Generation||revision!=permissionUpgradeRevision)return CurrentStatus;await AuditAsync("GoogleOAuthFailed","Connect","Failed","OAuth falló de forma controlada; no se registraron secretos.",CancellationToken.None);if(!sessionStarted)return PermissionUpgradeUnchangedStatus(generation,revision,"No se inició una conexión nueva. La conexión anterior se conserva.");return Publish(generation,StatusFrom(ex));}
    }
    private static GoogleDriveAccountStatus Resolving(GoogleCredentialRecord credential)=>new(GoogleDriveConnectionState.Connected,"Comprobando la carpeta remota…",GoogleDriveRemoteLocator.AccountNamespace(credential.AccountId),credential.DisplayName,null,string.Join(" ",credential.Scopes),credential.LastVerifiedUtc,false,RemoteRootState.Resolving,credential.EmailAddress);
    public async Task<GoogleDriveAccountStatus> TestConnectionAsync(CancellationToken ct=default)
    {
        var generation=tokens.Generation;
        try{if(!tokens.CanUseCredential)return CurrentStatus;var credential=await store.LoadCredentialAsync(ct)??throw new InvalidOperationException("Google Drive requiere iniciar sesión.");var client=await store.LoadClientConfigurationAsync(ct)??throw new InvalidOperationException("Configuración OAuth ausente.");tokens.EnsureCurrent(generation);Publish(generation,Resolving(credential));return await ResolveExistingRootAsync(generation,client,credential,ct);}
        catch(Exception ex){return Publish(generation,StatusFrom(ex));}
    }
    public async Task DisconnectAsync(CancellationToken ct=default)
    {
        // Queue deletion with invalidation so a later connection cannot save ahead of it.
        Task deletion;
        lock(tokens.SessionSync){BeginSession(new(GoogleDriveConnectionState.ConfigurationImported,"Desconectado de este equipo; los datos locales y remotos permanecen."));deletion=DeleteCredentialAsync(ct);}
        await deletion;
        await AuditAsync("GoogleDriveDisconnected","Disconnect","Completed","Credencial local eliminada; caché, snapshots y Drive permanecen.",ct);
    }
    public async Task<GoogleDriveAccountStatus> RevokeAsync(CancellationToken ct=default)
    {
        var generation=tokens.Generation;
        var credential=await store.LoadCredentialAsync(ct);if(credential is null)return new(GoogleDriveConnectionState.SignInRequired,"No hay una credencial local que revocar.");
        try
        {
            tokens.EnsureCurrent(generation);await oauth.RevokeAsync(credential.RefreshToken,ct);
            Task deletion;
            lock(tokens.SessionSync){tokens.EnsureCurrent(generation);generation=BeginSession(new(GoogleDriveConnectionState.AccessRevoked,"Acceso revocado; los archivos remotos permanecen."));deletion=DeleteCredentialAsync(ct);}
            await deletion;await AuditAsync("GoogleAccessRevoked","Revoke","Completed","Acceso revocado y credencial local eliminada; Drive no se borró.",ct);return CurrentStatus;
        }
        catch(Exception){return Publish(generation,new(GoogleDriveConnectionState.Error,"No se pudo confirmar la revocación; la credencial local se conserva para reintentar."));}
    }
    public async Task ForgetConfigurationAsync(CancellationToken ct=default){var generation=tokens.Generation;if(await store.LoadCredentialAsync(ct) is not null)throw new InvalidOperationException("Desconecta la cuenta antes de olvidar su configuración.");await store.DeleteClientConfigurationAsync(ct);Publish(generation,new(GoogleDriveConnectionState.NotConfigured,"Configuración olvidada; no se borraron datos."));}
    public async Task<string> GetProfileRemoteLocatorAsync(Guid profileId,CancellationToken ct=default){var credential=await store.LoadCredentialAsync(ct)??throw new InvalidOperationException("Conecta primero una cuenta de Google Drive.");if(string.IsNullOrWhiteSpace(credential.RootFolderId)){var tested=await TestConnectionAsync(ct);if(!tested.CanOpenRoot)throw new InvalidOperationException(tested.Message);credential=await store.LoadCredentialAsync(ct)??throw new InvalidOperationException("Credencial ausente.");}return GoogleDriveRemoteLocator.Create(credential.AccountId,credential.RootFolderId!,profileId);}
    public async Task<string> GetProfileRemoteLocatorAsync(Guid profileId,Guid gameId,string gameName,string profileName,CancellationToken ct=default){var legacy=await GetProfileRemoteLocatorAsync(profileId,ct);var credential=await store.LoadCredentialAsync(ct)??throw new InvalidOperationException("Credencial ausente.");return GoogleDriveRemoteLocator.Create(credential.AccountId,GoogleDriveRemoteLocator.Parse(legacy).RootFolderId,profileId,gameId,gameName,profileName);}
    public Uri? GetVerifiedRootBrowserUri()=>verifiedRootId is null?null:new($"https://drive.google.com/drive/folders/{Uri.EscapeDataString(verifiedRootId)}");

    private async Task<GoogleDriveAccountStatus> ResolveExistingRootAsync(long generation,GoogleOAuthClientConfiguration client,GoogleCredentialRecord credential,CancellationToken ct)
    {
        try
        {
            tokens.EnsureCurrent(generation);var identity=await api.GetIdentityAsync(ct);tokens.EnsureCurrent(generation);
            if(identity.AccountId!=credential.AccountId)throw new InvalidDataException("La cuenta activa no coincide con la credencial protegida.");
            credential.DisplayName=string.IsNullOrWhiteSpace(identity.DisplayName)?credential.DisplayName:identity.DisplayName;credential.EmailAddress=string.IsNullOrWhiteSpace(identity.EmailAddress)?credential.EmailAddress:identity.EmailAddress;
            var root=await EnsureRootAsync(generation,client,credential,false,ct);tokens.EnsureCurrent(generation);
            credential.RootFolderId=root.Id;credential.LastVerifiedUtc=DateTimeOffset.UtcNow;await SaveCredentialAsync(generation,credential,ct);
            return Publish(generation,new(GoogleDriveConnectionState.Connected,"Conexión y carpeta remota verificadas.",GoogleDriveRemoteLocator.AccountNamespace(identity.AccountId),credential.DisplayName,ManagedRoot,string.Join(" ",credential.Scopes),credential.LastVerifiedUtc,true,RemoteRootState.Verified,credential.EmailAddress),root.Id);
        }
        catch(Exception ex){return Publish(generation,StatusFrom(ex));}
    }
    private async Task<GoogleDriveItem> EnsureRootAsync(long generation,GoogleOAuthClientConfiguration client,GoogleCredentialRecord credential,bool allowCreate,CancellationToken ct)
    {
        var identity=new Dictionary<string,string>{{"gshType","root"},{"gshApp",AppMarker},{"gshAccount",GoogleDriveRemoteLocator.AccountNamespace(credential.AccountId)}};var properties=new Dictionary<string,string>(identity){{"gshInstallation",client.InstallationId.ToString("N")},{"gshSchema","6"}};if(realSmokeTest)properties["gshTest"]="v0.3.9-real-smoke";
        if(!string.IsNullOrWhiteSpace(credential.RootFolderId)){tokens.EnsureCurrent(generation);var saved=await api.GetAsync(credential.RootFolderId,ct);tokens.EnsureCurrent(generation);if(IsExpectedRoot(saved,identity)){if(saved!.Name==LegacyGameSyncHubCompatibility.DriveManagedRootName)saved=await api.MoveAsync(saved.Id,saved.Parents.FirstOrDefault()??"root",ManagedRoot,saved.AppProperties,ct);return saved!;}}
        tokens.EnsureCurrent(generation);var matches=await api.ListAsync(null,identity,ct);tokens.EnsureCurrent(generation);if(matches.Count>1)throw new GoogleDriveRootException(RemoteRootState.Ambiguous,"Se encontraron varias raíces gestionadas; no se eligió automáticamente.");if(matches.Count==1){var match=matches[0];if(match.Name==LegacyGameSyncHubCompatibility.DriveManagedRootName)match=await api.MoveAsync(match.Id,match.Parents.FirstOrDefault()??"root",ManagedRoot,match.AppProperties,ct);await AuditAsync("GoogleDriveRootRecovered","EnsureRoot","Completed","RootFolderId recuperado mediante appProperties inequívocas.",ct);return match;}if(!allowCreate)throw new GoogleDriveRootException(RemoteRootState.Missing,"No se encontró la carpeta gestionada. Reconecta la cuenta para crear una nueva sin sobrescribir datos.");
        tokens.EnsureCurrent(generation);var root=await api.CreateFolderAsync("root",realSmokeTest?ManagedRoot+" - Real Test":ManagedRoot,properties,ct);tokens.EnsureCurrent(generation);var verified=await api.GetAsync(root.Id,ct);tokens.EnsureCurrent(generation);if(!IsExpectedRoot(verified,identity))throw new InvalidDataException("La raíz creada no pudo verificarse.");await AuditAsync("GoogleDriveRootCreated","EnsureRoot","Completed","Carpeta raíz visible creada y verificada por FileId/appProperties.",ct);return verified!;
    }
    private static bool IsExpectedRoot(GoogleDriveItem? item,IReadOnlyDictionary<string,string> properties)=>item is{Trashed:false,MimeType:"application/vnd.google-apps.folder"}&&properties.All(pair=>item.AppProperties.GetValueOrDefault(pair.Key)==pair.Value);
    private static string Mask(string clientId)=>clientId.Length<=8?"********":clientId[..4]+"…"+clientId[^4..];
    private static GoogleDriveAccountStatus StatusFrom(Exception ex)=>ex switch{GoogleDriveRootException root=>new(GoogleDriveConnectionState.Connected,root.Message,RootState:root.State),GoogleDriveApiException{ErrorCode:SaveSyncErrorCode.AuthenticationRequired or SaveSyncErrorCode.AccessRevoked}=>new(GoogleDriveConnectionState.AccessRevoked,"El acceso requiere volver a iniciar sesión.",RootState:RemoteRootState.Unavailable),HttpRequestException=>new(GoogleDriveConnectionState.Offline,"Google Drive no está disponible temporalmente.",RootState:RemoteRootState.Unavailable),_=>new(GoogleDriveConnectionState.Error,ex.Message,RootState:RemoteRootState.Unavailable)};
    private Task AuditAsync(string type,string operation,string result,string message,CancellationToken ct)=>audit.AppendAsync(new AuditEntry{EventType=type,Operation=operation,Result=result,Message=message,CorrelationId=Guid.NewGuid()},ct);
}
public sealed class GoogleDriveRootException(RemoteRootState state,string message):Exception(message){public RemoteRootState State{get;}=state;}
