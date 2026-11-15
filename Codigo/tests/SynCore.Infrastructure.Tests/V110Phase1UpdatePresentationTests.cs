using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class V110Phase1UpdatePresentationTests
{
    [Fact]
    public async Task Installed1013AndLatest1015IsDeliveredToLibraryAutomatically()
    {
        var manifest=new UpdateManifest(1,"1.0.15","stable","GameSyncHub.exe",new string('A',64),DateTimeOffset.UtcNow,"1.0.0",NotesEn:"Stable update",NotesEs:"Actualización estable");
        var available=UpdateCheckResult.Available(manifest,new("https://example.test/v1.0.15/GameSyncHub.exe"),new("https://example.test/v1.0.15"),"Actualización estable");
        var updater=new FakeUpdater(available);var check=new StartupUpdateCheckCoordinator(updater);var prompt=new StartupUpdatePromptCoordinator();

        Assert.True(SemanticVersion.TryParse("1.0.13",out var installed));Assert.True(SemanticVersion.TryParse(manifest.Version,out var latest));Assert.True(latest.CompareTo(installed)>0);
        prompt.Queue(await check.CheckOnceAsync());

        Assert.False(prompt.TryTake(false,true,false,out _));
        Assert.True(prompt.TryTake(true,true,false,out var shown));
        Assert.Same(available,shown);Assert.Equal(1,updater.CheckCalls);
    }

    [Fact]
    public void UpdateResultDeliveryIsIndependentFromLibraryRecoveryAndRetriedWhenLibraryReturns()
    {
        var main=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","MainWindow.xaml.cs"));

        Assert.Contains("_=ObserveStartupUpdateCheckAsync(updateCheck)",main);
        Assert.DoesNotContain("startupUpdatePrompt.Queue(await updateCheck)",main);
        Assert.Contains("initialLibraryReady&&ViewModel.IsLibrary",main);
        Assert.Contains("!OwnedWindows.Cast<Window>().Any(value=>value.IsVisible)",main);
        Assert.Contains("LibraryConsoleButton.Focus();TryShowStartupUpdatePrompt()",main);
    }

    private sealed class FakeUpdater(UpdateCheckResult result):IPublicReleaseUpdater
    {
        public int CheckCalls{get;private set;}
        public Task<UpdateCheckResult> CheckAsync(bool manual,CancellationToken ct=default){CheckCalls++;return Task.FromResult(result);}
        public Task<UpdateDownloadResult> DownloadAsync(UpdateCheckResult update,IProgress<double?>? progress=null,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<UpdateInstallResult> PrepareInstallAsync(UpdateDownloadResult download,Func<bool> isSafeToClose,CancellationToken ct=default)=>throw new NotSupportedException();
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
