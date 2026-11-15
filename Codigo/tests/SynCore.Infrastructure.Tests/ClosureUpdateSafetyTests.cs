using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ClosureUpdateSafetyTests
{
    [Fact]
    public async Task ConfirmedDeviceRestoreBlocksUpdateUntilItsLocalOperationEnds()
    {
        var configure=new PausedConfiguration();var vm=ViewModel(configure);
        var ended=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(MainViewModel.IsRecoveryBusy)&&!vm.IsRecoveryBusy)ended.TrySetResult();};
        var request=new ConfigureThisDeviceRequest(Guid.NewGuid(),Guid.NewGuid(),Path.Combine(Path.GetTempPath(),"synthetic-game.exe"),Path.Combine(Path.GetTempPath(),"synthetic-save"),RemoteSaveChoice.Cloud,true);
        await vm.StartConfirmedDeviceRecoveryAsync(request,"Synthetic");
        try
        {
            await configure.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));Assert.True(vm.IsRecoveryBusy);
            Assert.False(Safety(vm).SafeToInstall);
        }
        finally
        {
            configure.Completion.TrySetResult(new(false,LocalGameConfigurationState.NeedsReview,"Synthetic completion",request.OperationId));
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.True(Safety(vm).SafeToInstall);
    }

    [Fact]
    public async Task CoordinatedProtectedSaveRepairBlocksUpdateWhileItsTaskIsPending()
    {
        var vm=ViewModel(new PausedConfiguration());var completion=new TaskCompletionSource<CloudEngineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var method=typeof(MainViewModel).GetMethod("CoordinateRepairAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var task=(Task<CloudEngineResult>)method.Invoke(vm,[Guid.NewGuid(),"Synthetic restore",new Func<Task<CloudEngineResult>>(()=>completion.Task)])!;
        try{Assert.False(task.IsCompleted);Assert.False(Safety(vm).SafeToInstall);}
        finally{completion.TrySetCanceled();try{await task;}catch(OperationCanceledException){}}
        Assert.True(Safety(vm).SafeToInstall);
    }

    private static UpdateShutdownAssessment Safety(MainViewModel vm)=>(UpdateShutdownAssessment)typeof(MainViewModel).GetProperty("UpdateSafety",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(vm)!;
    private static MainViewModel ViewModel(IConfigureThisDeviceService configure)
    {
        // Bypass application startup: invoke production recovery/update methods with
        // in-memory dependencies only, without timers, credentials or profile writes.
        var vm=(MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        Set("paths",new AppPaths(false,Path.Combine(Path.GetTempPath(),"syncore-closure-update-"+Guid.NewGuid().ToString("N")),deviceIdOverride:Guid.NewGuid()));
        Set("transfers",new TransferCenterService());Set("repairCoordinator",new SaveRepairOperationCoordinator());
        Set("configureDevice",configure);Set("recoveryJournal",new MemoryJournal());
        foreach(var property in new[]{"LibraryGames","FavoriteGames","RecentGames"})Set("<"+property+">k__BackingField",new ObservableCollection<LibraryGameItem>());
        return vm;
        void Set(string name,object value)=>typeof(MainViewModel).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(vm,value);
    }
    private sealed class MemoryJournal:IRemoteRecoveryJournal
    {
        public Task<RecoveryOperation?> GetAsync(Guid id,CancellationToken ct=default)=>Task.FromResult<RecoveryOperation?>(null);
        public Task SaveAsync(RecoveryOperation operation,CancellationToken ct=default)=>Task.CompletedTask;
    }
    private sealed class PausedConfiguration:IConfigureThisDeviceService
    {
        public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ConfigureThisDeviceResult> Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ConfigureThisDeviceInspection> InspectAsync(Guid gameId,string? executable=null,string? save=null,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<ConfigureThisDeviceResult> ConfigureAsync(ConfigureThisDeviceRequest request,CancellationToken ct=default){Entered.TrySetResult();return Completion.Task;}
    }
}
