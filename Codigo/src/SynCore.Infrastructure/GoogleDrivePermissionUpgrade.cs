using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public interface IGoogleDrivePermissionUpgradeService
{
    Task<GoogleDriveAccountStatus> UpgradePermissionsAsync(CancellationToken ct = default);
}

// Candidate authorization is verified without replacing the live token provider.
public interface IGoogleDriveAuthorizationValidationApi
{
    Task<GoogleDriveIdentity> VerifyAuthorizationIdentityAsync(string accessToken, CancellationToken ct = default);
    Task<GoogleDriveItem?> VerifyAuthorizationRootAsync(string fileId, string accessToken, CancellationToken ct = default);
}

public sealed partial class GoogleDriveAccountService : IGoogleDrivePermissionUpgradeService
{
    private readonly SemaphoreSlim permissionUpgradeCommitGate = new(1, 1);
    private long permissionUpgradeRevision;

    public Task<GoogleDriveAccountStatus> UpgradePermissionsAsync(CancellationToken ct = default) => UpgradePermissionsCoreAsync(ct);

    private async Task<GoogleDriveAccountStatus> UpgradePermissionsCoreAsync(CancellationToken ct, long? expectedGeneration = null, long? expectedRevision = null)
    {
        long generation = -1, revision = -1;
        try
        {
            // Serialize revision changes with the short durable commit, never with OAuth or HTTP.
            await permissionUpgradeCommitGate.WaitAsync(ct);
            try
            {
                lock (tokens.SessionSync)
                {
                    if (expectedGeneration is long requestedGeneration && expectedRevision is long requestedRevision)
                    {
                        EnsurePermissionUpgradeCurrent(requestedGeneration, requestedRevision);
                        generation = requestedGeneration;
                        revision = requestedRevision;
                    }
                    else
                    {
                        generation = tokens.Generation;
                        revision = ++permissionUpgradeRevision;
                    }
                }
            }
            finally { permissionUpgradeCommitGate.Release(); }

            if (api is not IGoogleDriveAuthorizationValidationApi validation)
                throw new InvalidDataException("El proveedor no permite comprobar una autorización independiente.");
            var previous = await store.LoadCredentialAsync(ct);
            EnsurePermissionUpgradeCurrent(generation, revision);
            if (previous is null || string.IsNullOrWhiteSpace(previous.AccountId) || string.IsNullOrWhiteSpace(previous.RootFolderId))
                throw new InvalidDataException("Se necesita una cuenta conectada y una raíz ya verificada.");
            var candidate = CopyCredentialForPermissionUpgrade(previous);
            var client = await store.LoadClientConfigurationAsync(ct) ?? throw new InvalidDataException("No está disponible la configuración OAuth.");
            EnsurePermissionUpgradeCurrent(generation, revision);
            if (client.ClientId != previous.ClientId)
                throw new InvalidDataException("La configuración OAuth no coincide con la conexión anterior.");

            await AuditAsync("GooglePermissionUpgradeStarted", "UpgradePermissions", "Started",
                "Ampliación de permisos solicitada explícitamente; la conexión anterior se conserva durante la autorización.", ct);
            EnsurePermissionUpgradeCurrent(generation, revision);
            var authorization = await oauth.AuthorizeWithFullDriveAccessAsync(client, ct);
            EnsurePermissionUpgradeCurrent(generation, revision);
            if (string.IsNullOrWhiteSpace(authorization.AccessToken) || string.IsNullOrWhiteSpace(authorization.RefreshToken)
                || !authorization.Scopes.Contains(GoogleOAuthService.DriveScope, StringComparer.Ordinal)
                || authorization.Scopes.Any(scope => scope != GoogleOAuthService.DriveScope && scope != GoogleOAuthService.DriveFileScope)
                || authorization.ExpiresUtc <= DateTimeOffset.UtcNow.AddSeconds(20))
                throw new InvalidDataException("Google no confirmó la autorización completa y renovable solicitada.");

            var identity = await validation.VerifyAuthorizationIdentityAsync(authorization.AccessToken, ct);
            EnsurePermissionUpgradeCurrent(generation, revision);
            if (identity.AccountId != candidate.AccountId)
                throw new InvalidDataException("La nueva autorización pertenece a otra cuenta.");
            var root = await validation.VerifyAuthorizationRootAsync(candidate.RootFolderId!, authorization.AccessToken, ct);
            EnsurePermissionUpgradeCurrent(generation, revision);
            if (root is not { Trashed: false, MimeType: "application/vnd.google-apps.folder" }
                || root.Id != candidate.RootFolderId
                || root.AppProperties.GetValueOrDefault("gshType") != "root"
                || root.AppProperties.GetValueOrDefault("gshApp") != AppMarker
                || root.AppProperties.GetValueOrDefault("gshAccount") != GoogleDriveRemoteLocator.AccountNamespace(candidate.AccountId))
                throw new InvalidDataException("La nueva autorización no confirmó la misma raíz gestionada.");

            candidate.RefreshToken = authorization.RefreshToken;
            candidate.Scopes = authorization.Scopes.ToList();
            candidate.AuthorizedUtc = DateTimeOffset.UtcNow;
            candidate.LastVerifiedUtc = DateTimeOffset.UtcNow;
            candidate.DisplayName = identity.DisplayName ?? candidate.DisplayName;
            candidate.EmailAddress = identity.EmailAddress ?? candidate.EmailAddress;

            await permissionUpgradeCommitGate.WaitAsync(ct);
            try
            {
                await credentialGate.WaitAsync(ct);
                try
                {
                    EnsurePermissionUpgradeCurrent(generation, revision);
                    ct.ThrowIfCancellationRequested();
                    // Keep the durable gate until activation: an old TestConnection save
                    // queued behind this commit must see the new generation before writing.
                    await store.SaveCredentialAsync(candidate, ct);
                    lock (tokens.SessionSync)
                    {
                        EnsurePermissionUpgradeCurrent(generation, revision);
                        var committedGeneration = tokens.BeginSession();
                        tokens.SetTransient(committedGeneration, authorization.AccessToken, authorization.ExpiresUtc);
                        Publish(committedGeneration, new(GoogleDriveConnectionState.Connected,
                            "Permisos ampliados; la misma cuenta y carpeta de SYNCORE siguen conectadas.",
                            GoogleDriveRemoteLocator.AccountNamespace(candidate.AccountId), candidate.DisplayName, ManagedRoot,
                            string.Join(" ", candidate.Scopes), candidate.LastVerifiedUtc, true, RemoteRootState.Verified,
                            candidate.EmailAddress), root.Id);
                    }
                }
                finally { credentialGate.Release(); }
            }
            finally { permissionUpgradeCommitGate.Release(); }

            await AuditPermissionUpgradeResultAsync("Completed");
            return CurrentStatus;
        }
        catch (OperationCanceledException)
        {
            await AuditPermissionUpgradeResultAsync("Cancelled");
            return PermissionUpgradeUnchangedStatus(generation, revision,
                "Ampliación cancelada. La conexión anterior se conserva.");
        }
        catch (Exception)
        {
            await AuditPermissionUpgradeResultAsync("Failed");
            return PermissionUpgradeUnchangedStatus(generation, revision,
                "No se completó la ampliación de permisos. La conexión anterior se conserva.");
        }
    }

    private void EnsurePermissionUpgradeCurrent(long generation, long revision)
    {
        lock (tokens.SessionSync)
        {
            tokens.EnsureCurrent(generation);
            if (revision != permissionUpgradeRevision)
                throw new OperationCanceledException("La solicitud de ampliación fue sustituida.");
        }
    }

    private GoogleDriveAccountStatus PermissionUpgradeUnchangedStatus(long generation, long revision, string message)
    {
        lock (tokens.SessionSync)
            return generation == tokens.Generation && revision == permissionUpgradeRevision
                ? CurrentStatus with { Message = message } : CurrentStatus;
    }

    private async Task AuditPermissionUpgradeResultAsync(string result)
    {
        try
        {
            await AuditAsync("GooglePermissionUpgradeFinished", "UpgradePermissions", result,
                "La ampliación solo sustituye la credencial después de verificar la misma cuenta y raíz.", CancellationToken.None);
        }
        catch (Exception) { /* Audit availability cannot undo a completed, verified credential commit. */ }
    }

    private static GoogleCredentialRecord CopyCredentialForPermissionUpgrade(GoogleCredentialRecord value) => new()
    {
        FormatVersion = value.FormatVersion, RefreshToken = value.RefreshToken, ClientId = value.ClientId,
        AccountId = value.AccountId, DisplayName = value.DisplayName, EmailAddress = value.EmailAddress,
        RootFolderId = value.RootFolderId, Scopes = value.Scopes.ToList(), AuthorizedUtc = value.AuthorizedUtc,
        LastVerifiedUtc = value.LastVerifiedUtc
    };
}

public sealed partial class GoogleDriveApiClient : IGoogleDriveAuthorizationValidationApi
{
    public async Task<GoogleDriveIdentity> VerifyAuthorizationIdentityAsync(string accessToken, CancellationToken ct = default)
    {
        using var response = await SendAuthorizationValidationAsync("about?fields=user(displayName,permissionId,emailAddress)", accessToken, false, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        var user = document.RootElement.GetProperty("user");
        var account = user.GetProperty("permissionId").GetString();
        if (string.IsNullOrWhiteSpace(account)) throw new InvalidDataException("Drive no confirmó una identidad estable.");
        return new(account, user.TryGetProperty("displayName", out var name) ? name.GetString() : null,
            user.TryGetProperty("emailAddress", out var email) ? email.GetString() : null);
    }

    public async Task<GoogleDriveItem?> VerifyAuthorizationRootAsync(string fileId, string accessToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fileId)) throw new InvalidDataException("No existe una raíz anterior que verificar.");
        using var response = await SendAuthorizationValidationAsync("files/" + Uri.EscapeDataString(fileId)
            + "?fields=" + Uri.EscapeDataString(Fields), accessToken, true, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        return ParseItem(document.RootElement, response.Headers.ETag?.Tag);
    }

    private async Task<HttpResponseMessage> SendAuthorizationValidationAsync(string resource, string accessToken, bool allowMissing, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(accessToken)) throw new InvalidDataException("No existe una autorización candidata.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoints.DriveApi, resource));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode || allowMissing && response.StatusCode == HttpStatusCode.NotFound) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw Map(status);
    }
}
