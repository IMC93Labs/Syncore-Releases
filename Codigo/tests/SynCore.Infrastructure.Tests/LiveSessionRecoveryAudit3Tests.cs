using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LiveSessionRecoveryAudit3Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-live-session-audit3-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task AgentReconciliationAfterResumeDoesNotSealAStillRunningGame()
    {
        var f=await Create();await RegisterCurrentProcess(f);await File.WriteAllTextAsync(f.Save,"in-game progress");
        var before=await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId);var files=Directory.GetFiles(f.Paths.CloudGamesDirectory,"*",SearchOption.AllDirectories).Order().ToArray();
        var host=new CloudAgentHost(null!,f.Engine,null!,null!,null!,f.Paths,null!);
        var lifecycle=new SystemPowerLifecycleCoordinator([new CloudPowerLifecycleParticipant(host)]);
        Assert.True((await lifecycle.SuspendAsync()).Completed);Assert.True((await lifecycle.ResumeAsync()).Completed);
        Assert.Empty(await f.Engine.RecoverAsync());
        var after=await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId);
        Assert.Equal(CloudEngineState.Playing,after!.State);Assert.Equal(f.Session,after.ActiveSessionId);Assert.Equal(before!.Revision,after.Revision);
        Assert.Equal(files,Directory.GetFiles(f.Paths.CloudGamesDirectory,"*",SearchOption.AllDirectories).Order().ToArray());
        Assert.Equal("in-game progress",await File.ReadAllTextAsync(f.Save));Assert.Empty(await f.Repository.GetIncompleteOperationsAsync());
        Assert.Equal(CloudEngineState.Playing,(await f.Repository.GetSessionAsync(f.Session))!.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReusedPidOrDifferentExecutableDoesNotBlockARealInterruptedSession(bool wrongStart)
    {
        var f=await Create();using var current=Process.GetCurrentProcess();
        var path=wrongStart?current.MainModule!.FileName!:Path.Combine(root,"different-game.exe");
        var started=new DateTimeOffset(current.StartTime)-(wrongStart?TimeSpan.FromMinutes(10):TimeSpan.Zero);
        await f.Engine.UpdateSessionProcessAsync(f.Game,f.Session,"GameSyncHub",path,current.Id,started);
        await File.WriteAllTextAsync(f.Save,"closed-game progress");
        Assert.Contains(await f.Engine.RecoverAsync(),value=>value.Success);
        await AssertSealed(f,"closed-game progress");
    }

    [Fact]
    public async Task AbsentProcessRecoversAndPublishesItsInterruptedSession()
    {
        var f=await Create();await f.Engine.UpdateSessionProcessAsync(f.Game,f.Session,"GameSyncHub",Path.Combine(root,"missing-game.exe"),int.MaxValue,DateTimeOffset.UtcNow.AddHours(-1));
        await File.WriteAllTextAsync(f.Save,"closed-game progress");
        Assert.Contains(await f.Engine.RecoverAsync(),value=>value.Success);
        await AssertSealed(f,"closed-game progress");
    }

    [Fact]
    public async Task NewerDurableProcessIdentityProtectsGameWhenSqliteWriteWasInterrupted()
    {
        var f=await Create();var previous=(await f.Repository.GetSessionAsync(f.Session))!;
        await RegisterCurrentProcess(f);await File.WriteAllTextAsync(f.Save,"still playing");
        await using(var connection=f.Database.CreateConnection())
        {
            await connection.OpenAsync();await using var command=connection.CreateCommand();
            command.CommandText="UPDATE CloudSessionJournals SET Json=$json,Sequence=$sequence,Checksum=$checksum WHERE SessionId=$id";
            command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(previous));command.Parameters.AddWithValue("$sequence",previous.Sequence);command.Parameters.AddWithValue("$checksum",previous.Checksum);command.Parameters.AddWithValue("$id",f.Session.ToString());
            Assert.Equal(1,await command.ExecuteNonQueryAsync());
        }
        Assert.Empty(await f.Engine.RecoverAsync());
        var state=await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId);
        Assert.Equal(CloudEngineState.Playing,state!.State);Assert.Equal(f.Session,state.ActiveSessionId);Assert.Equal("still playing",await File.ReadAllTextAsync(f.Save));
        Assert.Empty(await f.Repository.GetIncompleteOperationsAsync());
    }

    [Fact]
    public async Task OldRecoverySnapshotCannotReplaceTheIdentityOfANewerLiveSession()
    {
        var f=await Create();Guid newer=Guid.Empty;
        var repository=DispatchProxy.Create<ICloudStateRepository,AdvanceSessionRepository>();var proxy=(AdvanceSessionRepository)(object)repository;proxy.Inner=f.Repository;
        proxy.Advance=async()=>
        {
            Assert.True((await f.Engine.CompleteSessionAsync(f.Game,f.Session)).Success);
            Assert.True((await f.Engine.PrepareForPlayLocalAsync(f.Game)).Success);
            newer=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
            using var current=Process.GetCurrentProcess();
            await f.Engine.UpdateSessionProcessAsync(f.Game,newer,"GameSyncHub",current.MainModule!.FileName,current.Id,new DateTimeOffset(current.StartTime));
        };
        var engine=new ResilientCloudEngine(repository,new(f.Paths),new(),new(),f.Remote,f.Paths,new AuditTrailService(f.Paths,f.Database));
        Assert.Empty(await engine.RecoverAsync());Assert.NotEqual(Guid.Empty,newer);Assert.NotEqual(f.Session,newer);
        var state=await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId);
        Assert.Equal(CloudEngineState.Playing,state!.State);Assert.Equal(newer,state.ActiveSessionId);
        Assert.Equal(CloudEngineState.Playing,(await f.Repository.GetSessionAsync(newer))!.State);Assert.Equal("initial",await File.ReadAllTextAsync(f.Save));
        Assert.Empty(await f.Repository.GetIncompleteOperationsAsync());
    }

    public class AdvanceSessionRepository:DispatchProxy
    {
        public ICloudStateRepository Inner=null!;public Func<Task>? Advance;private int lists;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(ICloudStateRepository.GetInterruptedSessionsAsync)&&Interlocked.Increment(ref lists)==2)
                return SnapshotThenAdvance(args?[0] is CancellationToken token?token:default);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
        private async Task<IReadOnlyList<CloudSessionJournal>> SnapshotThenAdvance(CancellationToken ct)
        {var snapshot=await Inner.GetInterruptedSessionsAsync(ct);await Advance!();return snapshot;}
    }

    private static async Task RegisterCurrentProcess(Fixture f)
    {
        using var current=Process.GetCurrentProcess();
        await f.Engine.UpdateSessionProcessAsync(f.Game,f.Session,"GameSyncHub",current.MainModule!.FileName,current.Id,new DateTimeOffset(current.StartTime));
    }

    private static async Task AssertSealed(Fixture f,string content)
    {
        var state=await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId);
        Assert.Equal(CloudEngineState.Synced,state!.State);Assert.Null(state.ActiveSessionId);Assert.False(state.HasLocalChanges);
        Assert.Equal(content,await File.ReadAllTextAsync(f.Save));Assert.Empty(await f.Repository.GetIncompleteOperationsAsync());
        Assert.Equal(2,(await f.Remote.ListCommitsAsync(f.Game)).Count);
    }

    private async Task<Fixture> Create()
    {
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var repository=new CloudStateRepository(db);var game=Guid.NewGuid();var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;
        var save=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(save,"initial");
        await repository.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=active,JunctionRequired=false,Verified=true}]});
        var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(root,"remote"),codec);var engine=new ResilientCloudEngine(repository,new(paths),new(),codec,remote,paths,new AuditTrailService(paths,db));
        var initial=await engine.ProtectInitialAsync(game);Assert.True(initial.Success,initial.Message);
        Assert.True((await engine.PrepareForPlayLocalAsync(game)).Success);
        var session=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        return new(paths,db,repository,engine,remote,game,session,save);
    }

    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,ResilientCloudEngine Engine,FileImmutableCloudStore Remote,Guid Game,Guid Session,string Save);
}
