using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

[SupportedOSPlatform("windows")]
public sealed class Rc1PhysicalAcceptanceTests:IDisposable
{
    private readonly string temp=Path.Combine(Path.GetTempPath(),"syncore-rc1-"+Guid.NewGuid().ToString("N"));
    public Rc1PhysicalAcceptanceTests()=>Directory.CreateDirectory(temp);
    public void Dispose(){if(Directory.Exists(temp))Directory.Delete(temp,true);}

    [Fact]
    public void ProductionOsdRegistrationResolvesRealProvider()
    {
        var services=SynCore.App.App.AddProductionOsdTelemetry(new ServiceCollection());
        using var provider=services.BuildServiceProvider(new ServiceProviderOptions{ValidateOnBuild=true,ValidateScopes=true});
        using var telemetry=provider.GetRequiredService<IOsdTelemetryProvider>();
        Assert.IsType<RealOsdTelemetryProvider>(telemetry);
    }

    [Fact]
    public void FatalStartupDialogIsAutonomousSynCoreAndRenderable()
    {
        WpfTestHost.Run(() =>
        {
            Assert.Null(SynCore.App.App.WindowTheme);
            var dialog=FatalStartupDialogWindow.Create(new InvalidOperationException("fallo temprano"));
            dialog.Show();dialog.UpdateLayout();
            Assert.Contains("SYNCORE",dialog.Title);
            Assert.Contains("SYNCORE no pudo iniciar",((System.Windows.Controls.TextBlock)dialog.FindName("MessageText")).Text);
            Assert.DoesNotContain("Game Sync Hub",dialog.Title+((System.Windows.Controls.TextBlock)dialog.FindName("MessageText")).Text);
            Assert.NotNull(dialog.Icon);
            var background=(SolidColorBrush)((System.Windows.Controls.Button)dialog.FindName("CloseButton")).Background;
            Assert.Equal(Color.FromRgb(0xB7,0xF5,0x2A),background.Color);
            dialog.Close();Assert.False(dialog.IsVisible);
        });
    }

    [Fact] public async Task LegacyRootIsRenamedInPlaceWithIdentityChildrenMetadataAndParentPreserved()
    {
        var f=await DriveFixture.CreateAsync(temp,"legacy","Game Sync Hub Server",persistRoot:true,parent:"shared-parent",withChildren:true);
        var before=f.Api.Items.ToDictionary(value=>value.Id,value=>(value.Parents.ToArray(),value.AppProperties.ToDictionary(pair=>pair.Key,pair=>pair.Value)));
        var status=await f.Service.GetStatusAsync();var migrated=Assert.Single(f.Api.Items,value=>value.AppProperties.GetValueOrDefault("gshType")=="root");
        Assert.Equal(RemoteRootState.Verified,status.RootState);Assert.Equal(f.Root!.Id,migrated.Id);Assert.Equal("SynCore Server",migrated.Name);Assert.Equal(["shared-parent"],migrated.Parents);
        Assert.All(f.Api.Items,value=>{Assert.Equal(before[value.Id].Item1,value.Parents);Assert.Equal(before[value.Id].Item2,value.AppProperties);});
        Assert.Equal(3,f.Api.Items.Count);Assert.Single(f.Api.Items,value=>value.AppProperties.GetValueOrDefault("gshGame")=="game-id");Assert.Single(f.Api.Items,value=>value.AppProperties.GetValueOrDefault("gshSchema")=="12");
    }

    [Fact] public async Task CurrentRootIsNoOp()
    {
        var f=await DriveFixture.CreateAsync(temp,"current","SynCore Server",persistRoot:true);var version=f.Root!.Version;await f.Service.GetStatusAsync();Assert.Equal(version,(await f.Api.GetAsync(f.Root.Id))!.Version);Assert.Single(f.Api.Items);
    }

    [Fact] public async Task NewAccountCreatesCurrentRoot()
    {
        var f=await DriveFixture.CreateAsync(temp,"new",null,persistRoot:false,connect:true);var status=await f.Service.ConnectAsync();Assert.Equal(RemoteRootState.Verified,status.RootState);Assert.Equal("SynCore Server",Assert.Single(f.Api.Items).Name);
    }

    [Fact] public async Task RootIsAdoptedByMetadataWhenPersistedIdIsMissing()
    {
        var f=await DriveFixture.CreateAsync(temp,"adopt","Game Sync Hub Server",persistRoot:false);await f.Service.GetStatusAsync();Assert.Equal(f.Root!.Id,f.Store.Credential!.RootFolderId);Assert.Equal("SynCore Server",(await f.Api.GetAsync(f.Root.Id))!.Name);Assert.Single(f.Api.Items);
    }

    [Fact] public async Task DualRootIsSafeAndNonDestructive()
    {
        var f=await DriveFixture.CreateAsync(temp,"dual","Game Sync Hub Server",persistRoot:false);await f.Api.CreateFolderAsync("root","SynCore Server",f.Properties);var ids=f.Api.Items.Select(value=>value.Id).Order().ToArray();var status=await f.Service.GetStatusAsync();Assert.Equal(RemoteRootState.Ambiguous,status.RootState);Assert.Equal(ids,f.Api.Items.Select(value=>value.Id).Order());Assert.Equal(2,f.Api.Items.Count);
    }

    [Fact] public async Task RenameFailureDoesNotDeleteOrDuplicate()
    {
        var f=await DriveFixture.CreateAsync(temp,"failure","Game Sync Hub Server",persistRoot:true);f.Api.FailMoveNumber=1;var status=await f.Service.GetStatusAsync();Assert.Equal(RemoteRootState.Unavailable,status.RootState);Assert.Equal("Game Sync Hub Server",Assert.Single(f.Api.Items).Name);Assert.Equal(f.Root!.Id,Assert.Single(f.Api.Items).Id);
    }

    [Fact] public async Task NextStartupReusesMigratedRoot()
    {
        var f=await DriveFixture.CreateAsync(temp,"restart","Game Sync Hub Server",persistRoot:true);await f.Service.GetStatusAsync();var count=f.Api.Items.Count;var second=f.NewService();var status=await second.GetStatusAsync();Assert.Equal(RemoteRootState.Verified,status.RootState);Assert.Equal(count,f.Api.Items.Count);Assert.Equal(f.Root!.Id,f.Store.Credential!.RootFolderId);Assert.Equal("SynCore Server",Assert.Single(f.Api.Items).Name);
    }

    [Fact] public void PersistentPathsDoNotDependOnInstallDirectory()
    {
        var local=Path.Combine(temp,"local-app-data");var one=new AppPaths(false,local,deviceIdOverride:Guid.Parse("11111111-1111-1111-1111-111111111111"));var two=new AppPaths(false,local,deviceIdOverride:one.CurrentDeviceId);
        Assert.Equal(one.DatabasePath,two.DatabasePath);Assert.Equal(one.SyncMetadataDirectory,two.SyncMetadataDirectory);Assert.Equal(one.CloudJournalDirectory,two.CloudJournalDirectory);Assert.Equal(one.RecoveryDirectory,two.RecoveryDirectory);Assert.Equal(one.GoogleCredentialsDirectory,two.GoogleCredentialsDirectory);Assert.Equal(one.CurrentDeviceId,two.CurrentDeviceId);
        Assert.DoesNotContain("Program Files",string.Join('|',one.DatabasePath,one.SyncMetadataDirectory,one.CloudJournalDirectory,one.RecoveryDirectory,one.GoogleCredentialsDirectory),StringComparison.OrdinalIgnoreCase);
    }

    private sealed record DriveFixture(FakeGoogleDriveApi Api,MemoryCredentialStore Store,GoogleDriveAccountService Service,GoogleDriveItem? Root,IReadOnlyDictionary<string,string> Properties,Func<GoogleDriveAccountService> NewService)
    {
        internal static async Task<DriveFixture> CreateAsync(string temp,string name,string? rootName,bool persistRoot,bool connect=false,string parent="root",bool withChildren=false)
        {
            var paths=new AppPaths(false,Path.Combine(temp,name));var db=new SqliteDatabase(paths);await db.InitializeAsync();var audit=new AuditTrailService(paths,db);var store=new MemoryCredentialStore();var client=new GoogleOAuthClientConfiguration{ClientId="client",ClientSecret="secret",AuthorizationEndpoint="https://accounts.google.com/o/oauth2/v2/auth",TokenEndpoint="https://oauth2.googleapis.com/token"};await store.SaveClientConfigurationAsync(client);
            var props=new Dictionary<string,string>{{"gshType","root"},{"gshApp","game-sync-hub"},{"gshAccount",GoogleDriveRemoteLocator.AccountNamespace("fake-account")},{"gshInstallation",client.InstallationId.ToString("N")},{"gshSchema","6"}};var api=new FakeGoogleDriveApi();GoogleDriveItem? root=null;if(rootName is not null)root=await api.CreateFolderAsync(parent,rootName,props);if(withChildren){await api.CreateFolderAsync(root!.Id,"Juegos",new Dictionary<string,string>{{"gshType","games"},{"gshGame","game-id"}});await api.CreateFolderAsync(root.Id,"Sistema - no tocar",new Dictionary<string,string>{{"gshType","system"},{"gshSchema","12"}});}
            if(!connect)await store.SaveCredentialAsync(new(){ClientId=client.ClientId,RefreshToken="refresh",AccountId="fake-account",RootFolderId=persistRoot?root?.Id:null,Scopes=[GoogleOAuthService.DriveFileScope]});
            GoogleDriveAccountService Build(){var handler=new OAuthHandler();var browser=new CallbackBrowser(false);handler.Browser=browser;var oauth=new GoogleOAuthService(new HttpClient(handler),browser,GoogleApiEndpoints.Official,TimeSpan.FromSeconds(2));return new(store,new GoogleOAuthClientImporter(),oauth,new GoogleAccessTokenProvider(store,oauth,audit),api,audit);}
            return new(api,store,Build(),root,props,Build);
        }
    }
}
