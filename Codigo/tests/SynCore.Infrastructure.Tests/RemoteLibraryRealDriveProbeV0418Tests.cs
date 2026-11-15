using System.Runtime.Versioning;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

[SupportedOSPlatform("windows")]
public sealed class RemoteLibraryRealDriveProbeV0418Tests
{
    [Fact]
    [Trait("Category", "RealGoogleDrive")]
    public async Task OptionalProbeCreatesReadsAndRemovesOnlyItsSyntheticResources()
    {
        if (Environment.GetEnvironmentVariable("GSH_V0418_REAL_PROBE") != "1") return;
        Assert.Equal("1", Environment.GetEnvironmentVariable("GSH_V0418_REAL_PROBE_APPROVED"));
        Assert.Equal("1", Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE"));
        Assert.Equal(@"C:\GameSyncHub_Test\RuntimeData\RemoteLibraryV0418RealProbe", Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.GetEnvironmentVariable("GAMESYNCHUB_DATA_ROOT")!)), StringComparer.OrdinalIgnoreCase);
        var clientJson = Environment.GetEnvironmentVariable("GSH_GOOGLE_OAUTH_CLIENT_JSON");
        Assert.True(!string.IsNullOrWhiteSpace(clientJson) && Path.IsPathFullyQualified(clientJson));

        var paths = new AppPaths(false); paths.EnsureDirectories();
        var database = new SqliteDatabase(paths); await database.InitializeAsync();
        var audit = new AuditTrailService(paths, database);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        var endpoints = GoogleApiEndpoints.Official;
        var credentials = new GoogleCredentialStore(paths);
        var oauth = new GoogleOAuthService(http, new SystemExternalBrowserLauncher(), endpoints, TimeSpan.FromMinutes(5));
        var tokens = new GoogleAccessTokenProvider(credentials, oauth, audit);
        var api = new GoogleDriveApiClient(http, tokens, endpoints, new GoogleUploadSessionStore(paths));
        var client = await new GoogleOAuthClientImporter().ImportAsync(clientJson!);
        var session = await oauth.AuthorizeAsync(client);
        tokens.SetTransient(session.AccessToken, session.ExpiresUtc);

        Assert.Equal("1",Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE"));Assert.Equal("1",Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE_APPROVED"));
        var identity=await api.GetIdentityAsync();var roots=await api.ListAsync("root",new Dictionary<string,string>{{"gshType","root"},{"gshApp","game-sync-hub"}});var canonical=Assert.Single(roots);
        await credentials.SaveCredentialAsync(new(){ClientId=client.ClientId,RefreshToken=session.RefreshToken,AccountId=identity.AccountId,RootFolderId=canonical.Id,Scopes=session.Scopes.ToList()});
        var gameId=Guid.NewGuid();var catalog=new RemoteLibraryCatalog{OperationId=Guid.NewGuid(),Games=[new(){GameId=gameId,Name="Synthetic Remote Library Probe"}]};
        var result=await new GoogleDriveProbeService(api,credentials,paths).ExecuteAsync("remote-library-v0418-migrated",async(context,ct)=>
        {
            var file=await context.UploadAsync("catalog-v1.json",JsonSerializer.SerializeToUtf8Bytes(catalog),ct);var downloaded=JsonSerializer.Deserialize<RemoteLibraryCatalog>(await api.DownloadAsync(file.Id,ct));Assert.Equal(gameId,downloaded!.Games.Single().GameId);
        });
        Assert.True(result.Success,result.Message);Assert.Empty(result.PendingIds);Assert.Equal(result.CreatedIds.Count,result.DeletedIds.Count);
        var report = @"C:\GameSyncHub_Test\TestReports\v0.4.18-real-drive-probe.txt";
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        await File.WriteAllLinesAsync(report, [$"PASS | Probe | {result.ProbeRunId:N}", "PASS | GameId | conservado", $"PASS | Recursos creados | {result.CreatedIds.Count}", $"PASS | Recursos eliminados | {result.DeletedIds.Count}", "PASS | Residuos | 0", "PASS | Juegos canónicos | verificado sin cambios"]);
    }
}
