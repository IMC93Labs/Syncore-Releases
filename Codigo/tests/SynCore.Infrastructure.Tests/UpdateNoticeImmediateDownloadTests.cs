using SynCore.App;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class UpdateNoticeImmediateDownloadTests
{
    [Fact] public void NoticeStartsOneDownloadAndPreservesFailureForRetry()=>WpfTestHost.Run(async()=>
    {
        var updater=new FakeUpdater();var vm=new MainViewModel(true,validationUpdater:updater);
        var window=new MainWindow(vm,true);
        var first=window.OpenUpdateAboutAndStartAsync();
        await updater.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsAbout);Assert.True(vm.IsUpdateBusy);Assert.Equal(1,updater.Downloads);
        await window.OpenUpdateAboutAndStartAsync();Assert.Equal(1,updater.Downloads);
        updater.Completion.SetResult(new(false,"Fallo ficticio sin descarga real"));await first;
        Assert.False(vm.IsUpdateBusy);Assert.Contains("Fallo ficticio",vm.UpdateStatus);Assert.True(vm.UpdateAvailable);
        window.Close();
    });
    [Fact] public void PortableBlockIsVisibleBeforeAnyDownloadAndOpensAbout()=>WpfTestHost.Run(async()=>
    {
        var updater=new FakeUpdater{InstallationProblem="Copia de prueba: abre la instalación oficial."};
        var vm=new MainViewModel(true,validationUpdater:updater);await vm.CheckUpdatesFromConsoleAsync();
        vm.CurrentPage="Library";await vm.StartPreparedUpdateFromConsoleAsync();
        Assert.True(vm.IsAbout);Assert.Equal(0,updater.Downloads);Assert.Equal(updater.InstallationProblem,vm.UpdateStatus);
        Assert.Equal(vm.UpdateStatus,vm.Status);Assert.False(vm.IsUpdateBusy);
    });
    [Fact] public void ManualCheckOpensAboutWithoutStartingDownload()=>WpfTestHost.Run(async()=>
    {
        var updater=new FakeUpdater();var vm=new MainViewModel(true,validationUpdater:updater);vm.CurrentPage="Library";
        await (Task)typeof(MainViewModel).GetMethod("CheckUpdatesManualAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(vm,null)!;
        Assert.True(vm.IsAbout);Assert.True(vm.UpdateAvailable);Assert.Equal(0,updater.Downloads);
    });
    private sealed class FakeUpdater:IPublicReleaseUpdater
    {
        public string? InstallationProblem{get;set;}
        public int Downloads;
        public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<UpdateDownloadResult> Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<UpdateCheckResult> CheckAsync(bool manual,CancellationToken ct=default)=>Task.FromResult(UpdateCheckResult.Available(new(1,"9.9.99","stable","test.exe",new string('A',64),DateTimeOffset.UtcNow,"1.1.0"),new("https://example.test/test.exe"),new("https://example.test/release"),"Notas ficticias"));
        public Task<UpdateDownloadResult> DownloadAsync(UpdateCheckResult update,IProgress<double?>? progress=null,CancellationToken ct=default){Downloads++;Entered.TrySetResult();return Completion.Task;}
        public Task<UpdateInstallResult> PrepareInstallAsync(UpdateDownloadResult download,Func<bool> isSafeToClose,CancellationToken ct=default)=>throw new InvalidOperationException("No se debe instalar en esta prueba");
    }
}
