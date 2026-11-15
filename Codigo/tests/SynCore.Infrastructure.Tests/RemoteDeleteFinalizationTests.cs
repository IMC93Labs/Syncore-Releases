using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteDeleteFinalizationTests
{
    [Theory]
    [InlineData("anti-uac")]
    [InlineData("metadata")]
    [InlineData("audit")]
    public async Task ConfirmedDeleteSurvivesAuxiliaryFailureAndRestartWithoutAnotherDelete(string failure)
    {
        using var f=new Fixture();f.Failure=failure;
        var vm=f.ViewModel();

        await Execute(vm,f.GameId);

        var pending=await f.Games.GetAsync(f.GameId);
        Assert.NotNull(pending!.RemoteContentDeletedUtc);Assert.True(pending.RemoteDeletePending);
        Assert.False(pending.LibraryStateSyncPending);Assert.NotNull(pending.RemoteDeleteError);
        Assert.True(vm.HasRemoteDeletePending);Assert.Contains("local pendiente",vm.Status);
        Assert.DoesNotContain("Eliminando",vm.RemoteDeletePendingText);
        Assert.Equal(1,f.Deletion.Calls);f.AssertSaveUnchanged();

        f.Failure=null;
        var restarted=f.ViewModel(); // Same durable repository, fresh VM and retry bookkeeping.
        await Invoke(restarted,"RefreshGoogleDriveStatusAsync");
        await Eventually(async()=>!(await f.Games.GetAsync(f.GameId))!.RemoteDeletePending);

        var complete=await f.Games.GetAsync(f.GameId);
        Assert.NotNull(complete!.RemoteContentDeletedUtc);Assert.Null(complete.RemoteDeleteError);
        Assert.False(complete.LibraryStateSyncPending);Assert.Equal(1,f.Deletion.Calls);
        Assert.False(restarted.HasRemoteDeletePending);f.AssertSaveUnchanged();
    }

    [Fact]
    public async Task RepeatedStatusRefreshBacksOffLocalCleanupAndManualRetryStillWorksOffline()
    {
        using var f=new Fixture();await f.ConfirmRemoteDeletion();f.Failure="metadata";
        var vm=f.ViewModel();
        await Invoke(vm,"ResumeConfirmedRemoteDeleteCleanupAsync");
        for(var i=0;i<8;i++)await Invoke(vm,"RefreshGoogleDriveStatusAsync");
        Assert.Equal(1,f.ForgetCalls);Assert.Equal(0,f.Deletion.Calls);
        Assert.True((await f.Games.GetAsync(f.GameId))!.RemoteDeletePending);

        f.Failure=null;
        await Invoke(vm,"RetryRemoteDeleteAsync");

        Assert.Equal(2,f.ForgetCalls);Assert.Equal(0,f.Deletion.Calls);
        Assert.False((await f.Games.GetAsync(f.GameId))!.RemoteDeletePending);f.AssertSaveUnchanged();
    }

    [Fact]
    public async Task StartupAndStatusRefreshNeverStartUnconfirmedDestructivePendingWork()
    {
        using var f=new Fixture();var vm=f.ViewModel();
        await Invoke(vm,"LoadRemoteDeletePendingAsync");
        await Invoke(vm,"RefreshGoogleDriveStatusAsync");
        await Invoke(vm,"ResumeConfirmedRemoteDeleteCleanupAsync");

        Assert.Equal(0,f.Deletion.Calls);Assert.Equal(0,f.ForgetCalls);
        var pending=await f.Games.GetAsync(f.GameId);Assert.True(pending!.RemoteDeletePending);
        Assert.Null(pending.RemoteContentDeletedUtc);f.AssertSaveUnchanged();
    }

    [Fact]
    public async Task AutomaticCleanupRechecksDurableConfirmationBeforeDoingAnyWork()
    {
        using var f=new Fixture();await f.ConfirmRemoteDeletion();var vm=f.ViewModel();
        f.Games.BeforeGet=()=>f.Games.ClearConfirmation();

        await Invoke(vm,"ResumeConfirmedRemoteDeleteCleanupAsync");

        Assert.Equal(0,f.Deletion.Calls);Assert.Equal(0,f.ForgetCalls);
        Assert.Null((await f.Games.GetAsync(f.GameId))!.RemoteContentDeletedUtc);f.AssertSaveUnchanged();
    }

    [Fact]
    public async Task ConcurrentRequestsForTheSameGameDoNotDuplicateRemoteDeletion()
    {
        using var f=new Fixture();var vm=f.ViewModel();
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Deletion.Pause=release.Task;
        var first=Execute(vm,f.GameId);
        try
        {
            await f.Deletion.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Execute(vm,f.GameId);
            Assert.Equal(1,f.Deletion.Calls);
        }
        finally{release.TrySetResult();await first;}
        Assert.False((await f.Games.GetAsync(f.GameId))!.RemoteDeletePending);f.AssertSaveUnchanged();
    }

    [Fact]
    public async Task DatabaseFailureAfterRemoteSuccessDoesNotEscapeOrClaimFinalCompletion()
    {
        using var f=new Fixture();f.Games.FailWrites=true;var vm=f.ViewModel();

        await Execute(vm,f.GameId);

        var saved=await f.Games.GetAsync(f.GameId);
        Assert.True(saved!.RemoteDeletePending);Assert.Null(saved.RemoteContentDeletedUtc);
        Assert.True(vm.HasRemoteDeletePending);Assert.Contains("pendiente",vm.Status);
        Assert.DoesNotContain("Eliminando",vm.RemoteDeletePendingText);
        Assert.Equal(1,f.Deletion.Calls);Assert.Equal(0,f.ForgetCalls);f.AssertSaveUnchanged();
    }

    [Fact]
    public async Task DatabaseReadFailureInRetryHasAnHonestFooterAndDoesNotStartDeletion()
    {
        using var f=new Fixture();var vm=f.ViewModel();f.Games.FailLists=true;
        await Invoke(vm,"RetryRemoteDeleteAsync");
        Assert.True(vm.HasRemoteDeletePending);Assert.Contains("Reintentar",vm.RemoteDeletePendingText);
        Assert.Equal(0,f.Deletion.Calls);f.AssertSaveUnchanged();
    }

    [Fact]
    public async Task MetadataAndPlayTimeChangedDuringRemoteDeleteArePreserved()
    {
        using var f=new Fixture();var vm=f.ViewModel();
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);f.Deletion.Pause=release.Task;
        var work=Execute(vm,f.GameId);
        try
        {
            await f.Deletion.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var latest=(await f.Games.GetAsync(f.GameId))!;latest.Name="New metadata";latest.TrackedPlayTime=TimeSpan.FromHours(7);await f.Games.UpsertAsync(latest);
        }
        finally{release.TrySetResult();await work;}

        var saved=(await f.Games.GetAsync(f.GameId))!;
        Assert.Equal("New metadata",saved.Name);Assert.Equal(TimeSpan.FromHours(7),saved.TrackedPlayTime);
        Assert.False(saved.RemoteDeletePending);Assert.Equal(1,f.Deletion.Calls);f.AssertSaveUnchanged();
    }

    [Fact]
    public async Task ChangedLocalIntentDuringRemoteDeleteIsNotOverwrittenOrCleanedUp()
    {
        using var f=new Fixture();var vm=f.ViewModel();
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);f.Deletion.Pause=release.Task;
        var work=Execute(vm,f.GameId);
        try
        {
            await f.Deletion.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var latest=(await f.Games.GetAsync(f.GameId))!;latest.IsRemovedFromLibrary=false;latest.RemoteDeletePending=false;latest.Name="Restored while waiting";await f.Games.UpsertAsync(latest);
        }
        finally{release.TrySetResult();await work;}

        var saved=(await f.Games.GetAsync(f.GameId))!;
        Assert.False(saved.IsRemovedFromLibrary);Assert.False(saved.RemoteDeletePending);Assert.Null(saved.RemoteContentDeletedUtc);
        Assert.Equal("Restored while waiting",saved.Name);Assert.Equal(0,f.ForgetCalls);
        Assert.Contains("estado local cambió",vm.Status);Assert.False(vm.HasRemoteDeletePending);f.AssertSaveUnchanged();
    }

    private static Task Execute(MainViewModel vm,Guid gameId)
    {
        var method=typeof(MainViewModel).GetMethod("ExecuteRemoteDeleteInBackgroundAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
        // Keep the failure reproduction runnable against the pre-fix one-argument method.
        return(Task)method.Invoke(vm,method.GetParameters().Length==1?[gameId]:[gameId,false])!;
    }
    private static Task Invoke(MainViewModel vm,string name,params object?[] args)=>(Task)typeof(MainViewModel).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(vm,args)!;
    private static async Task Eventually(Func<Task<bool>> condition)
    {
        for(var i=0;i<100;i++){if(await condition())return;await Task.Delay(20);}
        Assert.True(await condition());
    }

    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-delete-final-"+Guid.NewGuid().ToString("N"));
        private readonly string save;
        private readonly string hash;
        public Guid GameId { get; }=Guid.NewGuid();
        public MemoryGames Games { get; }
        public ControlledDeletion Deletion { get; }=new();
        public string? Failure;
        public int ForgetCalls;
        public Fixture()
        {
            Directory.CreateDirectory(root);save=Path.Combine(root,"slot.sav");File.WriteAllText(save,"local progress must remain intact");hash=Hash();
            Games=new(new Game{Id=GameId,Name="Synthetic finalization",IsRemovedFromLibrary=true,RemoteDeletePending=true,LibraryStateSyncPending=true});
        }
        public async Task ConfirmRemoteDeletion()
        {
            var game=(await Games.GetAsync(GameId))!;game.RemoteContentDeletedUtc=DateTimeOffset.UtcNow;game.LibraryStateSyncPending=false;await Games.UpsertAsync(game);
        }
        public MainViewModel ViewModel()
        {
            var vm=new MainViewModel(true,validationPaths:new AppPaths(false,explicitDataRoot:Path.Combine(root,"isolated-vm")));
            Set("games",Games);Set("remoteGameDeletion",Deletion);
            Set("antiUac",new AntiUacService(null!,new EmptyInstallations(),new TaskPlatform(this),null!));
            Set("remoteLibrary",Proxy<IRemoteLibraryService>((method,_)=>method.Name==nameof(IRemoteLibraryService.ForgetDeletedGameAsync)?Forget():throw new NotSupportedException(method.Name)));
            Set("library",Proxy<ILibraryService>((method,_)=>method.Name==nameof(ILibraryService.MarkRemoteContentDeletedAsync)?Mark():throw new NotSupportedException(method.Name)));
            Set("googleDrive",Proxy<IGoogleDriveAccountService>((method,_)=>method.Name==nameof(IGoogleDriveAccountService.GetStatusAsync)?Task.FromResult(new GoogleDriveAccountStatus(GoogleDriveConnectionState.Offline,"Synthetic offline account")):throw new NotSupportedException(method.Name)));
            return vm;
            void Set(string name,object value)=>typeof(MainViewModel).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(vm,value);
        }
        private async Task Forget()
        {
            ForgetCalls++;
            var saved=(await Games.GetAsync(GameId))!;
            Assert.NotNull(saved.RemoteContentDeletedUtc);Assert.True(saved.RemoteDeletePending);
            if(Failure=="metadata")throw new IOException("Synthetic metadata cache locked");
        }
        private async Task Mark()
        {
            var game=(await Games.GetAsync(GameId))!;game.RemoteContentDeletedUtc??=DateTimeOffset.UtcNow;
            game.RemoteDeletePending=false;game.RemoteDeleteError=null;game.LibraryStateSyncPending=false;await Games.UpsertAsync(game);
            if(Failure=="audit")throw new IOException("Synthetic final audit write failed");
        }
        public void AssertSaveUnchanged()=>Assert.Equal(hash,Hash());
        private string Hash()=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(save)));
        public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    private static T Proxy<T>(Func<MethodInfo,object?[]?,object?> handler)where T:class
    {var value=DispatchProxy.Create<T,CallProxy>();((CallProxy)(object)value).Handler=handler;return value;}
    public class CallProxy:DispatchProxy
    {
        public Func<MethodInfo,object?[]?,object?> Handler=null!;
        protected override object? Invoke(MethodInfo? method,object?[]? args)=>Handler(method!,args);
    }
    private sealed class ControlledDeletion:IRemoteGameDeletionService
    {
        public int Calls;
        public Task? Pause;
        public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<RemoteGameDeletionResult> DeleteAsync(Guid gameId,CancellationToken ct=default)
        {Interlocked.Increment(ref Calls);Entered.TrySetResult();if(Pause is not null)await Pause;return new(true,"Synthetic remote delete verified",gameId);}
    }
    private sealed class MemoryGames(Game initial):IGameRepository
    {
        private Game saved=Clone(initial);
        public bool FailWrites,FailLists;
        public Action? BeforeGet;
        public void ClearConfirmation(){saved.RemoteContentDeletedUtc=null;BeforeGet=null;}
        private static Game Clone(Game game)=>JsonSerializer.Deserialize<Game>(JsonSerializer.Serialize(game))!;
        public Task<Game?> GetAsync(Guid id,CancellationToken ct=default){BeforeGet?.Invoke();return Task.FromResult<Game?>(id==saved.Id?Clone(saved):null);}
        public Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken ct=default)=>FailLists?throw new IOException("Synthetic database read unavailable"):Task.FromResult<IReadOnlyList<Game>>([Clone(saved)]);
        public Task UpsertAsync(Game game,CancellationToken ct=default){if(FailWrites)throw new IOException("Synthetic database write unavailable");saved=Clone(game);return Task.CompletedTask;}
        public Task<IReadOnlyList<Game>> QueryAsync(GameQuery query,CancellationToken ct=default)=>GetAllAsync(ct);
        public Task DeleteRecordAsync(Guid id,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<int> CountAsync(CancellationToken ct=default)=>Task.FromResult(1);
    }
    private sealed class EmptyInstallations:IGameInstallationRepository
    {
        public Task<IReadOnlyList<GameInstallation>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameInstallation>>([]);
        public Task<GameInstallation?> GetAsync(Guid gameId,Guid deviceId,CancellationToken ct=default)=>Task.FromResult<GameInstallation?>(null);
        public Task UpsertAsync(GameInstallation value,CancellationToken ct=default)=>Task.CompletedTask;
        public Task RemoveFromDeviceAsync(Guid gameId,Guid deviceId,CancellationToken ct=default)=>Task.CompletedTask;
    }
    private sealed class TaskPlatform(Fixture fixture):IAntiUacTaskPlatform
    {
        public Task DeleteAsync(string taskName,CancellationToken ct=default)=>fixture.Failure=="anti-uac"?throw new IOException("Synthetic task cleanup denied"):Task.CompletedTask;
        public Task<bool> MatchesAsync(AntiUacTaskDefinition definition,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<OperationResult> CreateAsync(AntiUacTaskDefinition definition,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<ProcessSnapshot> RunAsync(AntiUacTaskDefinition definition,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<ProcessSnapshot> RunWithUacAsync(AntiUacTaskDefinition definition,CancellationToken ct=default)=>throw new NotSupportedException();
    }
}
