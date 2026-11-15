using SynCore.Core;
using SynCore.App.Services;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ScraperCredentialSyncTests
{
    [Fact]
    public async Task ConsentPublishesPrivateCredentialsAndAnotherPcRestoresOnlyMissingValues()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-scraper-test-"+Guid.NewGuid().ToString("N"));
        try
        {
            var drive=new FakeGoogleDriveApi();
            var remoteRoot=await drive.CreateFolderAsync("drive-root","SYNCORE",new Dictionary<string,string>{{"gshType","root"}});
            var google=new MemoryCredentialStore();
            await google.SaveCredentialAsync(new GoogleCredentialRecord{RootFolderId=remoteRoot.Id,RefreshToken="oauth-must-stay-local"});
            var firstSteam=new MemoryScraperStore("steam-private-value");
            var firstGames=new MemoryScraperStore("games-private-value");
            var first=new ScraperCredentialSyncService(drive,google,new AppPaths(false,Path.Combine(root,"pc-a")),firstSteam,firstGames);
            await first.RestoreMissingAsync();
            Assert.DoesNotContain(drive.Items,item=>item.AppProperties.Values.Any(value=>value.Contains("private-value",StringComparison.Ordinal)));
            await first.SetConsentAsync(true);
            var credentialItem=Assert.Single(drive.Items,item=>item.AppProperties.GetValueOrDefault("gshType")=="private-scraper-credentials");
            Assert.DoesNotContain("oauth-must-stay-local",System.Text.Encoding.UTF8.GetString(await drive.DownloadAsync(credentialItem.Id)));
            Assert.DoesNotContain(drive.Items,item=>item.Name.Contains("private-value",StringComparison.Ordinal));

            var secondSteam=new MemoryScraperStore();
            var secondGames=new MemoryScraperStore();
            var second=new ScraperCredentialSyncService(drive,google,new AppPaths(false,Path.Combine(root,"pc-b")),secondSteam,secondGames);
            await second.SetConsentAsync(true);
            Assert.Equal("steam-private-value",await secondSteam.LoadAsync());
            Assert.Equal("games-private-value",await secondGames.LoadAsync());
            await second.RestoreMissingAsync();
            Assert.Equal("games-private-value",await secondGames.LoadAsync());
        }
        finally { if(Directory.Exists(root))Directory.Delete(root,true); }
    }

    [Fact]
    public async Task ExistingKeysPublishOnConsentAndSecondPcUpdatesVisibleStatusAfterConsent()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-scraper-flow-"+Guid.NewGuid().ToString("N"));
        try
        {
            var drive=new FakeGoogleDriveApi();
            var remoteRoot=await drive.CreateFolderAsync("drive-root","SYNCORE",new Dictionary<string,string>{{"gshType","root"}});
            var google=new MemoryCredentialStore();
            await google.SaveCredentialAsync(new GoogleCredentialRecord{RootFolderId=remoteRoot.Id,RefreshToken="oauth-local-only"});
            var first=new ScraperCredentialSyncService(drive,google,new AppPaths(false,Path.Combine(root,"pc-a")),new MemoryScraperStore("steam-a"),new MemoryScraperStore("games-a"));
            await first.SetConsentAsync(true);
            var remoteItem=Assert.Single(drive.Items,item=>item.AppProperties.GetValueOrDefault("gshType")=="private-scraper-credentials");
            Assert.Contains("steam-a",System.Text.Encoding.UTF8.GetString(await drive.DownloadAsync(remoteItem.Id)));
            var secondSteam=new MemoryScraperStore();var secondGames=new MemoryScraperStore();
            var second=new ScraperCredentialSyncService(drive,google,new AppPaths(false,Path.Combine(root,"pc-b")),secondSteam,secondGames);
            using var http=new HttpClient();
            var settings=new SteamGridDbSettingsViewModel(secondSteam,new SteamGridDbApiClient(http),secondGames,new TheGamesDbApiClient(http),second);
            await settings.InitializeAsync();
            Assert.Equal("No configurado",settings.Status);Assert.Equal("No configurado",settings.TheGamesDbStatus);
            await settings.SetCredentialSyncAsync(true);
            Assert.Equal("Conectado",settings.Status);Assert.Equal("Conectado",settings.TheGamesDbStatus);
            Assert.Equal("steam-a",settings.ApiKey);Assert.Equal("games-a",settings.TheGamesDbApiKey);
            Assert.Equal("steam-a",await secondSteam.LoadAsync());Assert.Equal("games-a",await secondGames.LoadAsync());
            settings.ApiKey="unsaved-local-input";
            await settings.InitializeAsync();
            Assert.Equal("unsaved-local-input",settings.ApiKey);
            Assert.DoesNotContain("oauth-local-only",System.Text.Encoding.UTF8.GetString(await drive.DownloadAsync(remoteItem.Id)));
        }
        finally { if(Directory.Exists(root))Directory.Delete(root,true); }
    }

    [Fact]
    public async Task DifferentLocalCredentialDoesNotOverwriteRemote()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-scraper-conflict-"+Guid.NewGuid().ToString("N"));
        try
        {
            var drive=new FakeGoogleDriveApi();
            var remoteRoot=await drive.CreateFolderAsync("drive-root","SYNCORE",new Dictionary<string,string>{{"gshType","root"}});
            var google=new MemoryCredentialStore();await google.SaveCredentialAsync(new GoogleCredentialRecord{RootFolderId=remoteRoot.Id});
            var first=new ScraperCredentialSyncService(drive,google,new AppPaths(false,Path.Combine(root,"a")),new MemoryScraperStore("first"),new MemoryScraperStore());
            await first.SetConsentAsync(true);
            var second=new ScraperCredentialSyncService(drive,google,new AppPaths(false,Path.Combine(root,"b")),new MemoryScraperStore("different"),new MemoryScraperStore());
            await Assert.ThrowsAsync<InvalidOperationException>(()=>second.SetConsentAsync(true));
            var item=Assert.Single(drive.Items,value=>value.AppProperties.GetValueOrDefault("gshType")=="private-scraper-credentials");
            Assert.Contains("first",System.Text.Encoding.UTF8.GetString(await drive.DownloadAsync(item.Id)));
        }
        finally { if(Directory.Exists(root))Directory.Delete(root,true); }
    }

    [Fact]
    public async Task InterruptedInitialUploadCanBeRetriedWithoutLeakingOAuthCredential()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-scraper-retry-"+Guid.NewGuid().ToString("N"));
        try
        {
            var drive=new FakeGoogleDriveApi();
            var remoteRoot=await drive.CreateFolderAsync("drive-root","SYNCORE",new Dictionary<string,string>{{"gshType","root"}});
            var google=new MemoryCredentialStore();await google.SaveCredentialAsync(new GoogleCredentialRecord{RootFolderId=remoteRoot.Id,RefreshToken="oauth-secret"});
            var service=new ScraperCredentialSyncService(drive,google,new AppPaths(false,Path.Combine(root,"pc")),new MemoryScraperStore("scraper-secret"),new MemoryScraperStore());
            drive.LoseNextUploadResponse=true;
            await Assert.ThrowsAsync<HttpRequestException>(()=>service.SetConsentAsync(true));
            Assert.False(service.HasLocalConsent);
            await service.SetConsentAsync(true);
            var item=Assert.Single(drive.Items,value=>value.AppProperties.GetValueOrDefault("gshType")=="private-scraper-credentials");
            var content=System.Text.Encoding.UTF8.GetString(await drive.DownloadAsync(item.Id));
            Assert.Contains("scraper-secret",content);
            Assert.DoesNotContain("oauth-secret",content);
        }
        finally { if(Directory.Exists(root))Directory.Delete(root,true); }
    }

    private sealed class MemoryScraperStore(string? value=null):ISteamGridDbCredentialStore,ITheGamesDbCredentialStore
    {
        private string? current=value;
        public Task<string?> LoadAsync(CancellationToken ct=default)=>Task.FromResult(current);
        public Task SaveAsync(string key,CancellationToken ct=default){current=key;return Task.CompletedTask;}
        public Task DeleteAsync(CancellationToken ct=default){current=null;return Task.CompletedTask;}
    }
}
