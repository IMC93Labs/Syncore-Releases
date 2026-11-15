using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record GoogleApiEndpoints(Uri Authorization,Uri Token,Uri Revocation,Uri DriveApi,Uri DriveUpload,bool IsTest)
{
    public static GoogleApiEndpoints Official { get; }=new(new("https://accounts.google.com/o/oauth2/v2/auth"),new("https://oauth2.googleapis.com/token"),new("https://oauth2.googleapis.com/revoke"),new("https://www.googleapis.com/drive/v3/"),new("https://www.googleapis.com/upload/drive/v3/"),false);
    public static GoogleApiEndpoints ForTest(Uri baseUri,AppPaths paths)
    {
        if(!paths.IsIsolatedTestMode||!baseUri.IsLoopback||baseUri.Scheme!="http")throw new InvalidOperationException("Los endpoints falsos solo se admiten en modo de pruebas aislado y sobre loopback.");
        return new(new(baseUri,"authorize"),new(baseUri,"token"),new(baseUri,"revoke"),new(baseUri,"drive/v3/"),new(baseUri,"upload/drive/v3/"),true);
    }
}

public sealed class GoogleOAuthClientImporter
{
    private const int MaximumBytes=64*1024;
    private static readonly HashSet<string> RootFields=["installed"];
    private static readonly HashSet<string> InstalledFields=["client_id","project_id","auth_uri","token_uri","auth_provider_x509_cert_url","client_secret","redirect_uris"];
    private static readonly HashSet<string> OfficialAuthorizationEndpoints=["https://accounts.google.com/o/oauth2/auth","https://accounts.google.com/o/oauth2/v2/auth"];
    private const string OfficialTokenEndpoint="https://oauth2.googleapis.com/token";

    public async Task<GoogleOAuthClientConfiguration> ImportAsync(string jsonPath,GoogleOAuthClientConfiguration? existing=null,CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(jsonPath)||!Path.IsPathFullyQualified(jsonPath))throw new InvalidDataException("La configuración OAuth debe seleccionarse mediante una ruta absoluta.");
        var full=Path.GetFullPath(jsonPath);var info=new FileInfo(full);if(!info.Exists)throw new FileNotFoundException("No existe el JSON OAuth seleccionado.",full);if(info.Length is <=0 or >MaximumBytes)throw new InvalidDataException("El JSON OAuth tiene un tamaño no permitido.");
        await using var stream=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read);using var document=await JsonDocument.ParseAsync(stream,new JsonDocumentOptions{AllowTrailingCommas=false,CommentHandling=JsonCommentHandling.Disallow},ct);var root=document.RootElement;if(root.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("El JSON OAuth debe contener un objeto.");
        RejectUnexpected(root,RootFields,"raíz");if(!root.TryGetProperty("installed",out var installed)||installed.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Se requiere un cliente OAuth de tipo Desktop App (installed).");RejectUnexpected(installed,InstalledFields,"installed");
        var clientId=RequiredString(installed,"client_id");var authorization=RequiredString(installed,"auth_uri");var token=RequiredString(installed,"token_uri");if(!OfficialAuthorizationEndpoints.Contains(authorization)||token!=OfficialTokenEndpoint)throw new InvalidDataException("Los endpoints OAuth no son los oficiales esperados de Google.");
        if(!Uri.TryCreate(authorization,UriKind.Absolute,out var authUri)||authUri.Scheme!=Uri.UriSchemeHttps||!Uri.TryCreate(token,UriKind.Absolute,out var tokenUri)||tokenUri.Scheme!=Uri.UriSchemeHttps)throw new InvalidDataException("Los endpoints OAuth deben usar HTTPS.");
        if(installed.TryGetProperty("redirect_uris",out var redirects)&&(redirects.ValueKind!=JsonValueKind.Array||redirects.EnumerateArray().Any(value=>value.ValueKind!=JsonValueKind.String)))throw new InvalidDataException("redirect_uris no tiene el formato oficial esperado.");
        return new(){InstallationId=existing?.InstallationId??Guid.NewGuid(),ClientId=clientId,ClientSecret=OptionalString(installed,"client_secret"),AuthorizationEndpoint=authorization,TokenEndpoint=token,ImportedUtc=DateTimeOffset.UtcNow};
    }

    private static string RequiredString(JsonElement value,string name)=>OptionalString(value,name)??throw new InvalidDataException($"Falta {name} en la configuración OAuth.");
    private static string? OptionalString(JsonElement value,string name)=>value.TryGetProperty(name,out var property)&&property.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(property.GetString())?property.GetString():null;
    private static void RejectUnexpected(JsonElement value,HashSet<string> allowed,string section){var unexpected=value.EnumerateObject().Select(item=>item.Name).Where(name=>!allowed.Contains(name)).ToArray();if(unexpected.Length>0)throw new InvalidDataException($"La sección {section} contiene campos no admitidos: {string.Join(", ",unexpected)}.");}
}

[SupportedOSPlatform("windows")]
public sealed class DpapiFileProtector(string purpose)
{
    private readonly byte[] entropy=SHA256.HashData(Encoding.UTF8.GetBytes(LegacyGameSyncHubCompatibility.DpapiEntropyPrefix+"|"+purpose+"|v1"));
    public byte[] Protect(ReadOnlySpan<byte> value)=>ProtectedData.Protect(value.ToArray(),entropy,DataProtectionScope.CurrentUser);
    public byte[] Unprotect(ReadOnlySpan<byte> value)=>ProtectedData.Unprotect(value.ToArray(),entropy,DataProtectionScope.CurrentUser);
}

[SupportedOSPlatform("windows")]
public sealed class GoogleCredentialStore(AppPaths paths):IGoogleCredentialStore
{
    private static readonly JsonSerializerOptions JsonOptions=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    private readonly DpapiFileProtector clientProtector=new("google-oauth-client");private readonly DpapiFileProtector credentialProtector=new("google-refresh-credential");
    private string ClientFile=>Path.Combine(paths.GoogleCredentialsDirectory,"oauth-client.dat");private string CredentialFile=>Path.Combine(paths.GoogleCredentialsDirectory,"account.dat");
    public Task SaveClientConfigurationAsync(GoogleOAuthClientConfiguration value,CancellationToken ct=default)=>SaveAsync(ClientFile,value,clientProtector,ct);
    public async Task<GoogleOAuthClientConfiguration?> LoadClientConfigurationAsync(CancellationToken ct=default)
        =>await LoadAsync<GoogleOAuthClientConfiguration>(ClientFile,clientProtector,ct)??BuiltInGoogleOAuthConfiguration.Load();
    public Task DeleteClientConfigurationAsync(CancellationToken ct=default)=>DeleteAsync(ClientFile,ct);
    public Task SaveCredentialAsync(GoogleCredentialRecord value,CancellationToken ct=default)=>SaveAsync(CredentialFile,value,credentialProtector,ct);
    public Task<GoogleCredentialRecord?> LoadCredentialAsync(CancellationToken ct=default)=>LoadAsync<GoogleCredentialRecord>(CredentialFile,credentialProtector,ct);
    public Task DeleteCredentialAsync(CancellationToken ct=default)=>DeleteAsync(CredentialFile,ct);

    private static async Task SaveAsync<T>(string file,T value,DpapiFileProtector protector,CancellationToken ct){Directory.CreateDirectory(Path.GetDirectoryName(file)!);var clear=JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions);try{var encrypted=protector.Protect(clear);var temp=file+".tmp-"+Guid.NewGuid().ToString("N");await File.WriteAllBytesAsync(temp,encrypted,ct);File.Move(temp,file,true);CryptographicOperations.ZeroMemory(encrypted);}finally{CryptographicOperations.ZeroMemory(clear);}}
    private static async Task<T?> LoadAsync<T>(string file,DpapiFileProtector protector,CancellationToken ct){if(!File.Exists(file))return default;var encrypted=await File.ReadAllBytesAsync(file,ct);var clear=protector.Unprotect(encrypted);try{return JsonSerializer.Deserialize<T>(clear,JsonOptions)??throw new InvalidDataException("La credencial protegida está vacía.");}finally{CryptographicOperations.ZeroMemory(clear);CryptographicOperations.ZeroMemory(encrypted);}}
    private static Task DeleteAsync(string file,CancellationToken ct){ct.ThrowIfCancellationRequested();if(File.Exists(file))File.Delete(file);return Task.CompletedTask;}
}

internal static class BuiltInGoogleOAuthConfiguration
{
    private const string ResourceName="SynCore.Infrastructure.BuiltInGoogleOAuth.bin";
    public static GoogleOAuthClientConfiguration? Load()
    {
        using var stream=typeof(BuiltInGoogleOAuthConfiguration).Assembly.GetManifestResourceStream(ResourceName);
        if(stream is null)return null;
        using var memory=new MemoryStream();stream.CopyTo(memory);var input=memory.ToArray();
        if(input.Length<29)throw new InvalidDataException("La configuración integrada no es válida.");
        var clear=new byte[input.Length-28];var key=SHA256.HashData(Encoding.UTF8.GetBytes(LegacyGameSyncHubCompatibility.DpapiEntropyPrefix+"|built-in-oauth|v1"));
        try
        {
            using var aes=new AesGcm(key,16);aes.Decrypt(input.AsSpan(0,12),input.AsSpan(28),input.AsSpan(12,16),clear);
            return JsonSerializer.Deserialize<GoogleOAuthClientConfiguration>(clear,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase})??throw new InvalidDataException("La configuración integrada está vacía.");
        }
        finally{CryptographicOperations.ZeroMemory(clear);CryptographicOperations.ZeroMemory(input);CryptographicOperations.ZeroMemory(key);}
    }
}

public static class GoogleOAuthPkce
{
    public static string CreateVerifier()=>Base64Url(RandomNumberGenerator.GetBytes(64));
    public static string CreateChallenge(string verifier)=>Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    public static string CreateState()=>Base64Url(RandomNumberGenerator.GetBytes(32));
    private static string Base64Url(ReadOnlySpan<byte> value)=>Convert.ToBase64String(value).TrimEnd('=').Replace('+','-').Replace('/','_');
}

public interface IExternalBrowserLauncher { Task OpenAsync(Uri uri,CancellationToken ct=default); }
public sealed class SystemExternalBrowserLauncher:IExternalBrowserLauncher
{
    public Task OpenAsync(Uri uri,CancellationToken ct=default){ct.ThrowIfCancellationRequested();Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});return Task.CompletedTask;}
}

public sealed record GoogleAuthorizationSession(string AccessToken,string RefreshToken,DateTimeOffset ExpiresUtc,IReadOnlyList<string> Scopes);

public interface IOAuthApplicationActivator{Task ActivateAsync(CancellationToken ct=default);}

public sealed class GoogleOAuthService(HttpClient http,IExternalBrowserLauncher browser,GoogleApiEndpoints endpoints,TimeSpan? timeout=null,IOAuthApplicationActivator? applicationActivator=null)
{
    public const string DriveFileScope="https://www.googleapis.com/auth/drive.file";
    public const string DriveScope="https://www.googleapis.com/auth/drive";
    private readonly TimeSpan callbackTimeout=timeout??TimeSpan.FromMinutes(3);

    public Task<GoogleAuthorizationSession> AuthorizeAsync(GoogleOAuthClientConfiguration client,CancellationToken ct=default)=>AuthorizeCoreAsync(client,DriveScope,ct);
    public Task<GoogleAuthorizationSession> AuthorizeWithFullDriveAccessAsync(GoogleOAuthClientConfiguration client,CancellationToken ct=default)=>AuthorizeCoreAsync(client,DriveScope,ct);

    private async Task<GoogleAuthorizationSession> AuthorizeCoreAsync(GoogleOAuthClientConfiguration client,string requestedScope,CancellationToken ct)
    {
        var verifier=GoogleOAuthPkce.CreateVerifier();var challenge=GoogleOAuthPkce.CreateChallenge(verifier);var state=GoogleOAuthPkce.CreateState();var listener=new TcpListener(IPAddress.Loopback,0);var returnListenerOwned=false;listener.Start(1);var port=((IPEndPoint)listener.LocalEndpoint).Port;var callbackPath="/oauth2callback/"+GoogleOAuthPkce.CreateState()+"/";var returnPath="/oauth2return/"+GoogleOAuthPkce.CreateState()+"/";var redirect=new Uri($"http://127.0.0.1:{port}{callbackPath}");
        var query=new Dictionary<string,string>{{"client_id",client.ClientId},{"redirect_uri",redirect.AbsoluteUri},{"response_type","code"},{"scope",requestedScope},{"code_challenge",challenge},{"code_challenge_method","S256"},{"state",state},{"access_type","offline"},{"prompt","consent"}};if(requestedScope==DriveScope)query["include_granted_scopes"]="true";var authorization=new UriBuilder(endpoints.IsTest?endpoints.Authorization:new Uri(client.AuthorizationEndpoint)){Query=Form(query)}.Uri;
        try
        {
            await browser.OpenAsync(authorization,ct);using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct);linked.CancelAfter(callbackTimeout);using var socket=await listener.AcceptTcpClientAsync(linked.Token);var stream=socket.GetStream();var uri=await ReadRequestAsync(stream,callbackPath,linked.Token);
            try
            {
                var callback=ParseQuery(uri.Query);if(callback.TryGetValue("error",out var error))throw new OperationCanceledException(error=="access_denied"?"El usuario denegó la autorización.":"Google devolvió un error de autorización controlado.",null,ct);if(!callback.TryGetValue("state",out var returnedState)||!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state),Encoding.UTF8.GetBytes(returnedState)))throw new InvalidDataException("El parámetro state del callback no coincide.");if(!callback.TryGetValue("code",out var code)||string.IsNullOrWhiteSpace(code))throw new InvalidDataException("El callback OAuth no contiene un código válido.");
                var values=new Dictionary<string,string>{{"client_id",client.ClientId},{"code",code},{"code_verifier",verifier},{"redirect_uri",redirect.AbsoluteUri},{"grant_type","authorization_code"}};if(!string.IsNullOrWhiteSpace(client.ClientSecret))values["client_secret"]=client.ClientSecret;using var response=await http.PostAsync(endpoints.IsTest?endpoints.Token:new Uri(client.TokenEndpoint),new FormUrlEncodedContent(values),ct);var token=await ReadTokenAsync(response,ct,requestedScope);if(string.IsNullOrWhiteSpace(token.RefreshToken))throw new InvalidDataException("Google no emitió refresh token; la cuenta no quedó conectada.");
                await WriteHtmlAsync(stream,SuccessPage($"http://127.0.0.1:{port}{returnPath}"),linked.Token);returnListenerOwned=true;_ = ListenForApplicationReturnAsync(listener,returnPath);return token;
            }
            catch
            {
                await WriteHtmlAsync(stream,"<!doctype html><html><head><meta charset='utf-8'><title>SYNCORE</title></head><body><h2>No se ha completado la conexión</h2><p>Vuelve a SYNCORE para intentarlo de nuevo.</p></body></html>",CancellationToken.None);throw;
            }
        }
        catch(OperationCanceledException ex)when(!ct.IsCancellationRequested&&ex.CancellationToken!=ct){throw new TimeoutException("La autorización OAuth agotó el tiempo de espera.");}
        finally{if(!returnListenerOwned)listener.Stop();CryptographicOperations.ZeroMemory(Encoding.UTF8.GetBytes(verifier));}
    }

    public async Task<GoogleAuthorizationSession> RefreshAsync(GoogleOAuthClientConfiguration client,string refreshToken,CancellationToken ct=default)
    {
        var values=new Dictionary<string,string>{{"client_id",client.ClientId},{"refresh_token",refreshToken},{"grant_type","refresh_token"}};if(!string.IsNullOrWhiteSpace(client.ClientSecret))values["client_secret"]=client.ClientSecret;using var response=await http.PostAsync(endpoints.IsTest?endpoints.Token:new Uri(client.TokenEndpoint),new FormUrlEncodedContent(values),ct);var token=await ReadTokenAsync(response,ct);return token with{RefreshToken=refreshToken};
    }

    public async Task RevokeAsync(string refreshToken,CancellationToken ct=default){using var response=await http.PostAsync(endpoints.Revocation,new FormUrlEncodedContent(new Dictionary<string,string>{{"token",refreshToken}}),ct);if(!response.IsSuccessStatusCode)throw new HttpRequestException("Google no confirmó la revocación.",null,response.StatusCode);}

    private static async Task<GoogleAuthorizationSession> ReadTokenAsync(HttpResponseMessage response,CancellationToken ct,string? requestedScope=null)
    {
        if(!response.IsSuccessStatusCode)throw new HttpRequestException(response.StatusCode==HttpStatusCode.BadRequest?"Credenciales OAuth inválidas o acceso revocado.":"El endpoint OAuth no está disponible.",null,response.StatusCode);
        using var document=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));var root=document.RootElement;
        var access=root.TryGetProperty("access_token",out var accessValue)?accessValue.GetString():null;if(string.IsNullOrWhiteSpace(access))throw new InvalidDataException("La respuesta OAuth no contiene access token.");
        var refresh=root.TryGetProperty("refresh_token",out var refreshValue)?refreshValue.GetString()??"":"";
        var seconds=root.TryGetProperty("expires_in",out var expires)&&expires.TryGetInt32(out var parsed)?parsed:3600;
        var scopeText=requestedScope??DriveFileScope;
        if(root.TryGetProperty("scope",out var scope))
        {
            if(scope.ValueKind!=JsonValueKind.String)throw new InvalidDataException("La respuesta OAuth contiene scopes inválidos.");
            scopeText=scope.GetString()!;
        }
        var scopes=scopeText.Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        // Refresh keeps legacy connections usable; interactive connections require the requested full scope.
        if(scopes.Length==0||scopes.Any(value=>value!=DriveFileScope&&(value!=DriveScope||requestedScope==DriveFileScope)))throw new InvalidDataException("Google concedió scopes no admitidos para esta conexión.");
        if(requestedScope is not null&&!scopes.Contains(requestedScope,StringComparer.Ordinal))throw new InvalidDataException("Google no concedió el permiso de Drive solicitado.");
        return new(access,refresh,DateTimeOffset.UtcNow.AddSeconds(Math.Max(60,seconds-30)),scopes);
    }
    private static string Form(IEnumerable<KeyValuePair<string,string>> values)=>string.Join("&",values.Select(value=>$"{Uri.EscapeDataString(value.Key)}={Uri.EscapeDataString(value.Value)}"));
    private async Task ListenForApplicationReturnAsync(TcpListener listener,string expectedPath)
    {
        using var timeout=new CancellationTokenSource(callbackTimeout);
        try
        {
            while(!timeout.IsCancellationRequested)
            {
                using var socket=await listener.AcceptTcpClientAsync(timeout.Token);var stream=socket.GetStream();
                try{await ReadRequestAsync(stream,expectedPath,timeout.Token);}
                catch(InvalidDataException){await WriteStatusAsync(stream,"404 Not Found",timeout.Token);continue;}
                await WriteHtmlAsync(stream,ReturnPage(),timeout.Token);if(applicationActivator is not null)await applicationActivator.ActivateAsync(timeout.Token);break;
            }
        }
        catch(OperationCanceledException){}
        catch(Exception){}
        finally{listener.Stop();}
    }
    private static async Task<Uri> ReadRequestAsync(NetworkStream stream,string expectedPath,CancellationToken ct){using var reader=new StreamReader(stream,Encoding.ASCII,false,4096,true);var request=await reader.ReadLineAsync(ct)??throw new InvalidDataException("Callback OAuth vacío.");var parts=request.Split(' ');if(parts.Length<2||parts[0]!="GET")throw new InvalidDataException("Método de callback OAuth no válido.");var uri=new Uri("http://127.0.0.1"+parts[1]);if(uri.AbsolutePath!=expectedPath)throw new InvalidDataException("Ruta de callback OAuth inesperada.");while(!string.IsNullOrEmpty(await reader.ReadLineAsync(ct))){}return uri;}
    private static async Task WriteHtmlAsync(NetworkStream stream,string body,CancellationToken ct){var bytes=Encoding.UTF8.GetBytes(body);var headers=Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");await stream.WriteAsync(headers,ct);await stream.WriteAsync(bytes,ct);await stream.FlushAsync(ct);}
    private static async Task WriteStatusAsync(NetworkStream stream,string status,CancellationToken ct){var response=Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");await stream.WriteAsync(response,ct);await stream.FlushAsync(ct);}
    private static string SuccessPage(string returnUri)=>$"<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width'><link rel='icon' href='data:,'><title>SYNCORE</title><style>body{{font-family:Segoe UI,sans-serif;background:#08111f;color:#fff;margin:0;display:grid;place-items:center;min-height:100vh}}.card{{max-width:480px;padding:28px;text-align:center}}.button{{display:inline-block;padding:11px 17px;border-radius:9px;background:#62d8f5;color:#08111f;font-weight:700;text-decoration:none}}.hint{{opacity:.75;font-size:13px}}</style></head><body><main class='card'><h2>Todo listo</h2><p>Tu cuenta de Google Drive ya está configurada en SYNCORE.</p><p>Pulsa el botón para volver a la aplicación.</p><a class='button' rel='nofollow' href='{returnUri}'>Abrir SYNCORE</a><p class='hint'>Chrome permanecerá abierto; puedes cerrar esta pestaña cuando quieras.</p></main></body></html>";
    private static string ReturnPage()=>"<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width'><title>SYNCORE</title><style>body{font-family:Segoe UI,sans-serif;background:#08111f;color:#fff;margin:0;display:grid;place-items:center;min-height:100vh}.card{max-width:480px;padding:28px;text-align:center}.hint{opacity:.75;font-size:13px}</style></head><body><main class='card'><h2>SYNCORE está abierto</h2><p>Ya puedes continuar en la aplicación.</p><p class='hint'>Puedes cerrar esta pestaña cuando quieras.</p></main></body></html>";
    private static Dictionary<string,string> ParseQuery(string query)=>query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries).Select(value=>value.Split('=',2)).ToDictionary(value=>Uri.UnescapeDataString(value[0]),value=>value.Length>1?Uri.UnescapeDataString(value[1].Replace('+',' ')):"",StringComparer.Ordinal);
}

public sealed class GoogleAccessTokenProvider(IGoogleCredentialStore store,GoogleOAuthService oauth,IAuditTrailService? audit=null)
{
    private readonly SemaphoreSlim gate=new(1,1);
    private string? accessToken;private DateTimeOffset expiresUtc;private long generation;private bool canRefresh=true;
    internal object SessionSync{get;}=new();
    internal long Generation{get{lock(SessionSync)return generation;}}
    internal bool CanUseCredential{get{lock(SessionSync)return canRefresh;}}
    internal void EnsureCurrent(long expected){lock(SessionSync)if(expected!=generation)throw new OperationCanceledException("La sesión OAuth fue sustituida.");}
    internal void InvalidateRejectedToken(long expected,string rejected)
    {
        lock(SessionSync){EnsureCurrent(expected);if(accessToken==rejected){accessToken=null;expiresUtc=default;}}
    }
    internal long BeginSession(){lock(SessionSync){generation++;accessToken=null;expiresUtc=default;canRefresh=false;return generation;}}
    public void SetTransient(string token,DateTimeOffset expires){lock(SessionSync){BeginSession();SetTransient(generation,token,expires);}}
    internal void SetTransient(long expected,string token,DateTimeOffset expires){lock(SessionSync){EnsureCurrent(expected);accessToken=token;expiresUtc=expires;canRefresh=true;}}
    public async Task<string> GetAsync(CancellationToken ct=default)
    {
        // Capture before the refresh gate: queued requests belong to their original session too.
        var expected=Generation;
        lock(SessionSync){EnsureCurrent(expected);if(!canRefresh)throw new GoogleDriveApiException(SaveSyncErrorCode.AuthenticationRequired,"Google Drive requiere iniciar sesión.",HttpStatusCode.Unauthorized);if(!string.IsNullOrWhiteSpace(accessToken)&&expiresUtc>DateTimeOffset.UtcNow.AddSeconds(20))return accessToken;}
        await gate.WaitAsync(ct);
        try
        {
            lock(SessionSync){EnsureCurrent(expected);if(!canRefresh)throw new GoogleDriveApiException(SaveSyncErrorCode.AuthenticationRequired,"Google Drive requiere iniciar sesión.",HttpStatusCode.Unauthorized);if(!string.IsNullOrWhiteSpace(accessToken)&&expiresUtc>DateTimeOffset.UtcNow.AddSeconds(20))return accessToken;}
            var client=await store.LoadClientConfigurationAsync(ct)??throw new InvalidOperationException("Configuración OAuth no importada.");
            var credential=await store.LoadCredentialAsync(ct)??throw new InvalidOperationException("Google Drive requiere iniciar sesión.");
            EnsureCurrent(expected);
            GoogleAuthorizationSession refreshed;
            try{refreshed=await oauth.RefreshAsync(client,credential.RefreshToken,ct);}
            catch(HttpRequestException ex)when(ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                lock(SessionSync){EnsureCurrent(expected);canRefresh=false;accessToken=null;expiresUtc=default;}
                throw new GoogleDriveApiException(SaveSyncErrorCode.AuthenticationRequired,"Google Drive requiere reconectar la cuenta; las partidas locales se conservan.",HttpStatusCode.Unauthorized);
            }
            SetTransient(expected,refreshed.AccessToken,refreshed.ExpiresUtc);
            if(audit is not null)await audit.AppendAsync(new AuditEntry{EventType="GoogleTokenRefreshed",Operation="GoogleOAuthRefresh",Result="Completed",Message="Access token renovado sin persistirlo ni registrarlo.",CorrelationId=Guid.NewGuid()},ct);
            lock(SessionSync){EnsureCurrent(expected);return refreshed.AccessToken;}
        }
        finally{gate.Release();}
    }
    public void Clear()=>BeginSession();
}

public sealed class DemoGoogleDriveAccountService:IGoogleDriveAccountService
{
    private GoogleDriveAccountStatus status=new(GoogleDriveConnectionState.ConfigurationImported,"DEMO: configuración OAuth ficticia; no se abrirá Google.");
    public Task<GoogleOAuthImportResult> ImportDesktopConfigurationAsync(string absoluteJsonPath,CancellationToken ct=default)=>Task.FromResult(new GoogleOAuthImportResult(true,"DEMO: importación simulada.","demo…demo"));
    public Task<GoogleDriveAccountStatus> GetStatusAsync(CancellationToken ct=default)=>Task.FromResult(status);
    public Task<GoogleDriveAccountStatus> ConnectAsync(CancellationToken ct=default){status=new(GoogleDriveConnectionState.Connected,"DEMO: cuenta y raíz simuladas.","demo-account","Cuenta Demo","SYNCORE (Demo)",GoogleOAuthService.DriveFileScope,DateTimeOffset.UtcNow,false);return Task.FromResult(status);}
    public Task<GoogleDriveAccountStatus> TestConnectionAsync(CancellationToken ct=default)=>Task.FromResult(status);
    public Task DisconnectAsync(CancellationToken ct=default){status=new(GoogleDriveConnectionState.ConfigurationImported,"DEMO: desconexión simulada.");return Task.CompletedTask;}
    public Task<GoogleDriveAccountStatus> RevokeAsync(CancellationToken ct=default){status=new(GoogleDriveConnectionState.AccessRevoked,"DEMO: revocación simulada.");return Task.FromResult(status);}
    public Task ForgetConfigurationAsync(CancellationToken ct=default){status=new(GoogleDriveConnectionState.NotConfigured,"DEMO: configuración ficticia olvidada.");return Task.CompletedTask;}
    public Task<string> GetProfileRemoteLocatorAsync(Guid profileId,CancellationToken ct=default)=>Task.FromResult($"DEMO://GoogleDrive/{profileId:N}");
    public Task<string> GetProfileRemoteLocatorAsync(Guid profileId,Guid gameId,string gameName,string profileName,CancellationToken ct=default)=>Task.FromResult($"DEMO://GoogleDrive/{profileId:N}?game={gameId:N}&gameName={Uri.EscapeDataString(gameName)}&profileName={Uri.EscapeDataString(profileName)}");
    public Uri? GetVerifiedRootBrowserUri()=>null;
}

// Local-only adapter for the repair-recording mode. It exposes the same
// connected-account contract as Drive while all durable cloud operations use
// the isolated FileImmutableCloudStore selected by the application.
public sealed class FileBackedGoogleDriveAccountService(string root):IGoogleDriveAccountService
{
    private GoogleDriveAccountStatus Status()=>new(GoogleDriveConnectionState.Connected,"Almacenamiento cloud simulado conectado.","repair-simulation","FakeDrive (simulación)",LegacyGameSyncHubCompatibility.DriveManagedRootName,GoogleOAuthService.DriveFileScope,DateTimeOffset.UtcNow,true,RemoteRootState.Verified,"fake-drive@simulation.local");
    public Task<GoogleOAuthImportResult> ImportDesktopConfigurationAsync(string absoluteJsonPath,CancellationToken ct=default)=>Task.FromResult(new GoogleOAuthImportResult(true,"Configuración cloud simulada disponible.","fake-drive@simulation.local"));
    public Task<GoogleDriveAccountStatus> GetStatusAsync(CancellationToken ct=default)=>Task.FromResult(Status());
    public Task<GoogleDriveAccountStatus> ConnectAsync(CancellationToken ct=default)=>Task.FromResult(Status());
    public Task<GoogleDriveAccountStatus> TestConnectionAsync(CancellationToken ct=default)=>Task.FromResult(Status());
    public Task DisconnectAsync(CancellationToken ct=default)=>Task.CompletedTask;
    public Task<GoogleDriveAccountStatus> RevokeAsync(CancellationToken ct=default)=>Task.FromResult(Status());
    public Task ForgetConfigurationAsync(CancellationToken ct=default)=>Task.CompletedTask;
    public Task<string> GetProfileRemoteLocatorAsync(Guid profileId,CancellationToken ct=default)=>Task.FromResult(Path.Combine(root,"Profiles",profileId.ToString("N")));
    public Task<string> GetProfileRemoteLocatorAsync(Guid profileId,Guid gameId,string gameName,string profileName,CancellationToken ct=default)=>Task.FromResult(Path.Combine(root,"Profiles",gameId.ToString("N"),profileId.ToString("N")));
    public Uri? GetVerifiedRootBrowserUri()=>new Uri(Path.EndsInDirectorySeparator(root)?root:root+Path.DirectorySeparatorChar);
}
