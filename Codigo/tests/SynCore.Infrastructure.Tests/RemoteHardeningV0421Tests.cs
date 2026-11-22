using System.Net;
using SynCore.Core;
using SynCore.Infrastructure;
using System.Windows;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteHardeningV0421Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v0421-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ProbeUsesIsolatedRootTracksMetadataAndLeavesZeroResidue()
    {
        var fixture=await CreateAsync("success");var before=GamesFingerprint(fixture.Api,fixture.Games.Id);IReadOnlyDictionary<string,string>? properties=null;
        var result=await fixture.Service.ExecuteAsync("validator-v0421",async(context,ct)=>{var folder=await context.CreateFolderAsync("payload",ct);properties=folder.AppProperties;await context.UploadAsync("probe.bin",new byte[]{1,2,3},ct);});
        Assert.True(result.Success,result.Message);Assert.NotEmpty(result.CreatedIds);Assert.Equal(result.CreatedIds.Count,result.DeletedIds.Count);Assert.Empty(result.PendingIds);Assert.Equal("true",properties!["IsSyntheticProbe"]);Assert.NotEmpty(properties["ProbeRunId"]);Assert.Equal("validator-v0421",properties["TestRunId"]);Assert.Equal(before,GamesFingerprint(fixture.Api,fixture.Games.Id));Assert.DoesNotContain(fixture.Api.Items,value=>value.Name.StartsWith("PROBE_GSH_",StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("exception")]
    [InlineData("cancellation")]
    public async Task FailedOrCancelledProbeStillCleansByExactId(string mode)
    {
        var fixture=await CreateAsync(mode);var before=GamesFingerprint(fixture.Api,fixture.Games.Id);
        var result=await fixture.Service.ExecuteAsync("validator-v0421",async(context,ct)=>{await context.CreateFolderAsync("temporary",ct);if(mode=="cancellation")throw new OperationCanceledException();throw new IOException("fallo simulado");});
        Assert.False(result.Success);Assert.Empty(result.PendingIds);Assert.Equal(result.CreatedIds.Count,result.DeletedIds.Count);Assert.Equal(before,GamesFingerprint(fixture.Api,fixture.Games.Id));
    }

    [Fact]
    public async Task PartialCleanupFailsAndNextRunRecoversJournal()
    {
        var fixture=await CreateAsync("partial");
        var result=await fixture.Service.ExecuteAsync("validator-v0421",async(context,ct)=>{await context.CreateFolderAsync("pending",ct);fixture.Api.NextError=new GoogleDriveApiException(SaveSyncErrorCode.ProviderUnavailable,"desconexión",HttpStatusCode.ServiceUnavailable);});
        Assert.False(result.Success);Assert.NotEmpty(result.PendingIds);Assert.All(result.PendingIds,id=>Assert.NotNull(fixture.Api.Items.SingleOrDefault(value=>value.Id==id)));
        var recovered=Assert.Single(await fixture.Service.RecoverInterruptedAsync());Assert.True(recovered.Success);Assert.Empty(recovered.PendingIds);Assert.All(result.PendingIds,id=>Assert.DoesNotContain(fixture.Api.Items,value=>value.Id==id));
    }

    [Fact]
    public async Task RemoteReadsForUnknownGameNeverCreateCanonicalFolder()
    {
        var fixture=await CreateAsync("readonly");var before=GamesFingerprint(fixture.Api,fixture.Games.Id);var store=new GoogleDriveImmutableCloudStore(fixture.Api,fixture.Credentials,new SavePackageCodec(),fixture.Paths);
        Assert.Null(await store.ReadStateAsync(Guid.NewGuid()));Assert.Empty(await store.ListCommitsAsync(Guid.NewGuid()));Assert.Equal(before,GamesFingerprint(fixture.Api,fixture.Games.Id));
    }

    [Fact]
    public async Task FailedRealGameStructureCreationLeavesNoGhostFolder()
    {
        var fixture=await CreateAsync("failed-create");var gameId=Guid.NewGuid();fixture.Api.FailMutationNumber=3;var store=new GoogleDriveImmutableCloudStore(fixture.Api,fixture.Credentials,new SavePackageCodec(),fixture.Paths);
        await Assert.ThrowsAsync<HttpRequestException>(()=>store.WriteStateAsync(new RemoteCloudState{GameId=gameId,SaveSetId=CloudIdentity.SaveSetId(gameId),OperationId=Guid.NewGuid()}));
        Assert.DoesNotContain(fixture.Api.Items,value=>value.Parents.Contains(fixture.Games.Id)&&value.AppProperties.GetValueOrDefault("gshGame")==gameId.ToString("N"));
    }

    [Fact]
    public void OnboardingAndConnectedSettingsExposeCorrectState()
    {
        var app=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/SynCore.App"));var wizard=File.ReadAllText(Path.Combine(app,"FirstRunWindow.xaml"));var main=File.ReadAllText(Path.Combine(app,"MainWindow.xaml"));
        Assert.Contains("HeaderLogo",wizard);Assert.Contains("avatar-tile-logo.png",wizard);Assert.Contains("RenderOptions.BitmapScalingMode=\"HighQuality\"",wizard);Assert.NotNull(Application.GetResourceStream(new Uri("/SynCore;component/Assets/Branding/avatar-tile-logo.png",UriKind.Relative)));Assert.Contains("IsGoogleDriveConnected",main);Assert.Contains("x:Name=\"ConnectDriveButton\" Content=\"{Binding GoogleDriveConnectText}\"",main);Assert.Contains("\"Conectar\"",File.ReadAllText(Path.Combine(app,"MainViewModel.cs")));Assert.Contains("Value=\"Collapsed\"",main);
    }

    private async Task<Fixture> CreateAsync(string name)
    {
        var paths=new AppPaths(false,Path.Combine(root,name));var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var remote=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});var games=await api.CreateFolderAsync(remote.Id,"Juegos",new Dictionary<string,string>{{"gshType","games"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=remote.Id,Scopes=[GoogleOAuthService.DriveFileScope]});return new(paths,api,credentials,games,new GoogleDriveProbeService(api,credentials,paths));
    }
    private static string GamesFingerprint(FakeGoogleDriveApi api,string gamesId)=>string.Join("|",api.Items.Where(value=>value.Parents.Contains(gamesId)).OrderBy(value=>value.Id).Select(value=>value.Id+":"+value.ETag));
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    private sealed record Fixture(AppPaths Paths,FakeGoogleDriveApi Api,MemoryCredentialStore Credentials,GoogleDriveItem Games,GoogleDriveProbeService Service);
}
