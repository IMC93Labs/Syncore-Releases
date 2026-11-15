using System.Reflection;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CloudLockRecoveryAuditTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-lock-audit-"+Guid.NewGuid().ToString("N"));
    private static readonly MethodInfo AcquireMethod=typeof(ResilientCloudEngine).GetMethod("AcquireLockAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;

    [Fact]
    public async Task Shutdown_before_acquisition_does_not_create_or_leak_a_lock()
    {
        var (engine,paths)=Fixture();var id=Guid.NewGuid();engine.RequestShutdown();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>AcquireAsync(engine,id));
        Assert.False(File.Exists(FileFor(paths,id)));Assert.False(Directory.Exists(paths.CloudLockDirectory));
    }

    [Fact]
    public async Task Cancellation_during_initialization_closes_the_owned_handle()
    {
        var (engine,paths)=Fixture();var id=Guid.NewGuid();using var cancellation=new CancellationTokenSource();FileStream? owned=null;
        engine.LockInitializationCheckpoint=(stream,_)=>{owned=stream;cancellation.Cancel();return Task.CompletedTask;};
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>AcquireAsync(engine,id,cancellation.Token));
        Assert.NotNull(owned);Assert.False(owned!.CanRead);Assert.False(File.Exists(FileFor(paths,id)));
        engine.LockInitializationCheckpoint=null;await using var next=await AcquireAsync(engine,id);Assert.True(File.Exists(FileFor(paths,id)));
    }

    [Fact]
    public async Task Initialization_IO_failure_is_propagated_without_retrying_its_own_lock()
    {
        var (engine,paths)=Fixture();var id=Guid.NewGuid();FileStream? owned=null;var calls=0;var failure=new IOException("Synthetic lock write failure");
        engine.LockInitializationCheckpoint=(stream,_)=>{owned=stream;calls++;return Task.FromException(failure);};
        var observed=await Assert.ThrowsAsync<IOException>(()=>AcquireAsync(engine,id).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Same(failure,observed);Assert.Equal(1,calls);Assert.False(owned!.CanRead);Assert.False(File.Exists(FileFor(paths,id)));
        engine.LockInitializationCheckpoint=null;await using var next=await AcquireAsync(engine,id);
    }

    [Fact]
    public async Task Cancelling_a_waiter_preserves_the_other_owners_lock()
    {
        var (engine,paths)=Fixture();var id=Guid.NewGuid();Directory.CreateDirectory(paths.CloudLockDirectory);var file=FileFor(paths,id);await File.WriteAllTextAsync(file,"other owner");
        using(var owner=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            using var cancellation=new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>AcquireAsync(engine,id,cancellation.Token).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(File.Exists(file));Assert.True(owner.CanRead);
        }
        Assert.Equal("other owner",await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Legacy_stale_lock_is_reclaimed_and_release_cannot_delete_a_later_owner()
    {
        var (engine,paths)=Fixture();var id=Guid.NewGuid();Directory.CreateDirectory(paths.CloudLockDirectory);var file=FileFor(paths,id);await File.WriteAllTextAsync(file,"stale process");
        var first=await AcquireAsync(engine,id);Assert.True(File.Exists(file));await first.DisposeAsync();Assert.False(File.Exists(file));
        await using var second=await AcquireAsync(engine,id);await first.DisposeAsync();Assert.True(File.Exists(file));
        Assert.Throws<IOException>(()=>{using var unexpected=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None);});
    }

    [Fact]
    public async Task File_in_place_of_lock_directory_fails_without_a_retry_loop()
    {
        var (engine,paths)=Fixture();Directory.CreateDirectory(Path.GetDirectoryName(paths.CloudLockDirectory)!);await File.WriteAllTextAsync(paths.CloudLockDirectory,"preserve me");
        await Assert.ThrowsAnyAsync<IOException>(()=>AcquireAsync(engine,Guid.NewGuid()).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("preserve me",await File.ReadAllTextAsync(paths.CloudLockDirectory));
    }

    private (ResilientCloudEngine Engine,AppPaths Paths) Fixture()
    {
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());var database=new SqliteDatabase(paths);var codec=new SavePackageCodec();
        return(new(new CloudStateRepository(database),new(paths),new(),codec,new FileImmutableCloudStore(Path.Combine(root,"remote"),codec),paths,new AuditTrailService(paths,database)),paths);
    }
    private static string FileFor(AppPaths paths,Guid id)=>Path.Combine(paths.CloudLockDirectory,id.ToString("N")+".lock");
    private static async Task<IAsyncDisposable> AcquireAsync(ResilientCloudEngine engine,Guid id,CancellationToken ct=default)
    {
        var task=(Task)AcquireMethod.Invoke(engine,[id,".lock",ct])!;await task;
        return Assert.IsAssignableFrom<IAsyncDisposable>(task.GetType().GetProperty("Result")!.GetValue(task));
    }
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
}
