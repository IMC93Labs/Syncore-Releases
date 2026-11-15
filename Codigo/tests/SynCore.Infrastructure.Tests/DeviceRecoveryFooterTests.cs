using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeviceRecoveryFooterTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmedOperationIsJournaledBeforeWizardCanCloseAndReportsResult(bool success)
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-recovery-ui-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
            var journal=new RemoteRecoveryJournal(paths);var service=new ControlledRecovery();
            var vm=new MainViewModel(true,validationPaths:paths,validationConfigureDevice:service,validationRecoveryJournal:journal);
            var request=NewRequest(root);
            await vm.StartConfirmedDeviceRecoveryAsync(request,"Juego de prueba");
            var stored=await journal.GetAsync(request.OperationId);
            Assert.NotNull(stored);Assert.Equal(RecoveryOperationStage.Planned,stored.Stage);
            Assert.True(vm.IsGameRecoveryInProgress(request.GameId));Assert.True(vm.IsRecoveryFooterVisible);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>vm.StartConfirmedDeviceRecoveryAsync(request,"Juego de prueba"));
            service.Complete(new(success,success?LocalGameConfigurationState.InstalledAndConfigured:LocalGameConfigurationState.LocalConfigurationIncomplete,success?"Correcto":"Fallo sintético",request.OperationId));
            await EventuallyAsync(()=>!vm.IsRecoveryBusy);
            Assert.Contains(success?"¡Partidas restauradas!":"Fallo sintético",vm.RecoveryStatus);
            Assert.Equal(!success,vm.RecoveryHasError);
            Assert.Equal(1,service.Calls);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact] public async Task InterruptedConfirmedJournalResumesSameOperationWithoutDuplicate()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-recovery-resume-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
            var journal=new RemoteRecoveryJournal(paths);var service=new ControlledRecovery();var original=NewRequest(root);
            await journal.SaveAsync(new RecoveryOperation{OperationId=original.OperationId,GameId=original.GameId,DeviceId=paths.CurrentDeviceId,
                Choice=original.Choice,ExecutablePath=original.ExecutablePath,OriginalSavePath=original.SavePath,
                Stage=RecoveryOperationStage.SourcePrepared});
            var vm=new MainViewModel(true,validationPaths:paths,validationConfigureDevice:service,validationRecoveryJournal:journal);
            await vm.StartConfirmedDeviceRecoveryAsync(original with{OperationId=Guid.NewGuid()},"Juego de prueba");
            await EventuallyAsync(()=>service.Calls==1);
            Assert.Equal(original.OperationId,service.LastOperationId);
            service.Complete(new(true,LocalGameConfigurationState.InstalledAndConfigured,"Correcto",original.OperationId));
            await EventuallyAsync(()=>!vm.IsRecoveryBusy);
            Assert.Single(await journal.ListAsync());
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact] public async Task ProgressEventsFollowDurableJournalUpdates()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-progress-journal-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
            var journal=new RemoteRecoveryJournal(paths);
            var operation=new RecoveryOperation{OperationId=Guid.NewGuid(),GameId=Guid.NewGuid(),DeviceId=paths.CurrentDeviceId};
            var observed=new List<RecoveryOperationStage>();
            journal.Changed+=value=>
            {
                Assert.Equal(value.Stage,journal.GetAsync(value.OperationId).GetAwaiter().GetResult()!.Stage);
                observed.Add(value.Stage);
            };
            await journal.SaveAsync(operation);
            operation.Stage=RecoveryOperationStage.RemoteVerified;await journal.SaveAsync(operation);
            operation.Stage=RecoveryOperationStage.SourcePrepared;await journal.SaveAsync(operation);
            Assert.Equal([RecoveryOperationStage.Planned,RecoveryOperationStage.RemoteVerified,RecoveryOperationStage.SourcePrepared],observed);
            Assert.NotNull(await journal.GetAsync(operation.OperationId));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    private static ConfigureThisDeviceRequest NewRequest(string root)=>new(Guid.NewGuid(),Guid.NewGuid(),Path.Combine(root,"Game.exe"),Path.Combine(root,"Saves"),RemoteSaveChoice.Cloud,true,"commit",null,true);
    private static async Task EventuallyAsync(Func<bool> condition)
    {
        for(var i=0;i<100&&!condition();i++)await Task.Delay(30);
        Assert.True(condition());
    }
    private sealed class ControlledRecovery : IConfigureThisDeviceService
    {
        private readonly TaskCompletionSource<ConfigureThisDeviceResult> completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;public Guid LastOperationId;
        public Task<ConfigureThisDeviceInspection> InspectAsync(Guid gameId,string? executablePath=null,string? savePath=null,CancellationToken ct=default)=>throw new NotImplementedException();
        public Task<ConfigureThisDeviceResult> ConfigureAsync(ConfigureThisDeviceRequest request,CancellationToken ct=default)
        {Interlocked.Increment(ref Calls);LastOperationId=request.OperationId;return completion.Task;}
        public void Complete(ConfigureThisDeviceResult result)=>completion.TrySetResult(result);
    }
}
