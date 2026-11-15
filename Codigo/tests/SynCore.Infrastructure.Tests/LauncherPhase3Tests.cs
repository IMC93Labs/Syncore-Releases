using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed partial class LauncherPhase3Tests:IDisposable
{
    private readonly string temp=Path.Combine(Path.GetTempPath(),"GameSyncHubLauncherTests",Guid.NewGuid().ToString("N"));
    public void Dispose(){for(var attempt=0;attempt<20&&Directory.Exists(temp);attempt++){SqliteConnection.ClearAllPools();GC.Collect();GC.WaitForPendingFinalizers();try{Directory.Delete(temp,true);return;}catch(IOException)when(attempt<19){Thread.Sleep(50);}}}

    [Fact] public async Task ExePreparationRequiresTrustAndChangesRevokeIt()
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Confianza");var first=await context.Launcher.PrepareAsync(pair.Game,pair.Installation);Assert.True(first.Success);Assert.True(first.RequiresConfirmation);Assert.Equal(pair.Installation.ExecutablePath,first.ResolvedExecutable);Assert.Equal("--safe",first.Arguments);Assert.Equal(pair.Installation.WorkingDirectory,first.WorkingDirectory);await context.Launcher.CancelAsync(pair.Game);Assert.Null(pair.Installation.LaunchTrustSignature);
        await context.Launcher.ConfirmAsync(pair.Installation,first);var trusted=await context.Launcher.PrepareAsync(pair.Game,pair.Installation);Assert.False(trusted.RequiresConfirmation);pair.Installation.Arguments="--changed";Assert.True((await context.Launcher.PrepareAsync(pair.Game,pair.Installation)).RequiresConfirmation);Assert.Null(pair.Installation.LaunchTrustSignature);pair.Installation.Arguments="--safe";Assert.True((await context.Launcher.PrepareAsync(pair.Game,pair.Installation)).RequiresConfirmation);await context.Launcher.ConfirmAsync(pair.Installation,await context.Launcher.PrepareAsync(pair.Game,pair.Installation));var alternateDirectory=Path.Combine(temp,"alternate");Directory.CreateDirectory(alternateDirectory);pair.Installation.WorkingDirectory=alternateDirectory;Assert.True((await context.Launcher.PrepareAsync(pair.Game,pair.Installation)).RequiresConfirmation);Assert.Null(pair.Installation.LaunchTrustSignature);await context.Launcher.ConfirmAsync(pair.Installation,await context.Launcher.PrepareAsync(pair.Game,pair.Installation));var alternateExecutable=Path.Combine(alternateDirectory,"alternate-game.exe");File.Copy(TestExecutable(),alternateExecutable);pair.Installation.ExecutablePath=alternateExecutable;Assert.True((await context.Launcher.PrepareAsync(pair.Game,pair.Installation)).RequiresConfirmation);Assert.Null(pair.Installation.LaunchTrustSignature);
        var events=await context.Audit.ReadAsync();Assert.Contains(events,value=>value.EventType=="GameLaunchConfirmed");Assert.Contains(events,value=>value.EventType=="GameLaunchCancelled");
    }

    [Fact] public async Task RecoveredInstallationWithSpacesInExecutableNameCanBePreparedAndTracked()
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Juego recuperado");
        var executable=Path.Combine(temp,"Synthetic Space Game.exe");Directory.CreateDirectory(temp);File.Copy(TestExecutable(),executable);
        pair.Game.MainProcessName="Synthetic Space Game";pair.Installation.LaunchPath=executable;
        pair.Installation.ResolvedExecutablePath=executable;pair.Installation.ExecutablePath=executable;
        pair.Installation.WorkingDirectory=temp;pair.Installation.MainProcessName="Synthetic Space Game";
        await context.Games.UpsertAsync(pair.Game);await context.Installations.UpsertAsync(pair.Installation);
        var restored=(await context.Installations.GetAsync(pair.Game.Id,context.Paths.CurrentDeviceId))!;
        Assert.Equal(executable,restored.LaunchPath);Assert.Equal(executable,restored.ResolvedExecutablePath);
        var prepared=await context.Launcher.PrepareAsync(pair.Game,restored);
        Assert.True(prepared.Success,prepared.Message);Assert.Equal("Synthetic Space Game",prepared.ExpectedProcess);
        Assert.Equal(0,context.Runtime.StartCount);
        await context.Launcher.ConfirmAsync(restored,prepared);
        var launched=await context.Launcher.LaunchAsync(pair.Game,restored);Assert.True(launched.Success,launched.Message);
        Assert.Equal(1,context.Runtime.StartCount);await context.Launcher.PrepareForShutdownAsync();
        restored.MainProcessName="invalid\nprocess";
        Assert.Equal(GameLaunchErrorCode.InvalidExecutable,(await context.Launcher.PrepareAsync(pair.Game,restored)).ErrorCode);
    }

    [Fact] public async Task ShortcutResolutionAndBrokenShortcutAreControlled()
    {
        var target=TestExecutable();var shortcut=new FakeShortcutInspector(new(true,Path.Combine(temp,"game.lnk"),target,"--lnk",Path.GetDirectoryName(target),null,null,LaunchTargetKind.Executable,false,[]));var context=await CreateAsync(shortcut);var pair=await AddGameAsync(context,"LNK",shortcutPath:Path.Combine(temp,"game.lnk"));var prepared=await context.Launcher.PrepareAsync(pair.Game,pair.Installation);Assert.True(prepared.Success);Assert.Equal(target,prepared.ResolvedExecutable);Assert.Equal("--safe",prepared.Arguments);await context.Launcher.ConfirmAsync(pair.Installation,prepared);Assert.True((await context.Launcher.LaunchAsync(pair.Game,pair.Installation)).Success);await context.Launcher.PrepareForShutdownAsync();
        shortcut.Result=new(false,pair.Installation.ShortcutPath!,null,null,null,null,null,LaunchTargetKind.Shortcut,true,["roto"]);var broken=await context.Launcher.PrepareAsync(pair.Game,pair.Installation);Assert.False(broken.Success);Assert.Equal(GameLaunchErrorCode.BrokenShortcut,broken.ErrorCode);
    }

    [Fact] public async Task MissingBlockedAndInvalidTargetsNeverStart()
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Bloqueos");pair.Installation.ExecutablePath=Path.Combine(temp,"missing.exe");Assert.Equal(GameLaunchErrorCode.MissingExecutable,(await context.Launcher.PrepareAsync(pair.Game,pair.Installation)).ErrorCode);pair.Installation.ExecutablePath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"cmd.exe");var blocked=await context.Launcher.PrepareAsync(pair.Game,pair.Installation);Assert.Equal(GameLaunchErrorCode.BlockedPath,blocked.ErrorCode);pair.Installation.ExecutablePath=TestExecutable();pair.Installation.Arguments="bad\nargument";Assert.Equal(GameLaunchErrorCode.InvalidArguments,(await context.Launcher.PrepareAsync(pair.Game,pair.Installation)).ErrorCode);pair.Installation.Arguments=null;pair.Installation.WorkingDirectory=Path.Combine(temp,"missing-directory");Assert.Equal(GameLaunchErrorCode.MissingWorkingDirectory,(await context.Launcher.PrepareAsync(pair.Game,pair.Installation)).ErrorCode);Assert.Equal(0,context.Runtime.StartCount);
    }

    [Fact] public async Task LaunchRunsCompletesAndAppliesPlayTimeExactlyOnce()
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Sesión");await TrustAsync(context,pair);var result=await context.Launcher.LaunchAsync(pair.Game,pair.Installation);Assert.True(result.Success);var running=Assert.Single(await context.Sessions.GetOpenAsync(context.Paths.CurrentDeviceId));Assert.Equal(GameSessionStatus.Running,running.Status);context.Runtime.End(running.TrackedProcessId!.Value);var completed=await WaitForAsync(async()=> (await context.Sessions.GetAsync(running.Id)) is {EndUtc:not null} value?value:null);Assert.Equal(GameSessionStatus.Completed,completed.Status);Assert.True(completed.Duration>TimeSpan.Zero);Assert.True(completed.PlayTimeApplied);var updated=await context.Games.GetAsync(pair.Game.Id);Assert.Equal(completed.Duration,updated!.TrackedPlayTime);await context.Launcher.RecoverAsync();Assert.Equal(completed.Duration,(await context.Games.GetAsync(pair.Game.Id))!.TrackedPlayTime);Assert.Contains(await context.Audit.ReadAsync(),value=>value.EventType=="GameSessionCompleted");
    }

    [Fact] public async Task ConcurrentAndExistingLaunchesProduceOneSession()
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Doble");await TrustAsync(context,pair);var results=await Task.WhenAll(context.Launcher.LaunchAsync(pair.Game,pair.Installation),context.Launcher.LaunchAsync(pair.Game,pair.Installation));Assert.Single(results,value=>value.Success);Assert.Single(results,value=>value.ErrorCode==GameLaunchErrorCode.AlreadyRunning);var again=await context.Launcher.LaunchAsync(pair.Game,pair.Installation);Assert.Equal(GameLaunchErrorCode.AlreadyRunning,again.ErrorCode);var open=Assert.Single(await context.Sessions.GetOpenAsync(context.Paths.CurrentDeviceId));Assert.Contains(await context.Audit.ReadAsync(),value=>value.EventType=="DuplicateGameLaunchPrevented");await context.Launcher.PrepareForShutdownAsync();var interrupted=await context.Sessions.GetAsync(open.Id);Assert.Equal(GameSessionStatus.Interrupted,interrupted!.Status);Assert.Null(interrupted.EndUtc);
    }

    [Fact] public async Task CancelledWindowsUacDoesNotStartOrCountASession()
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"UAC cancelado");await TrustAsync(context,pair);
        context.Runtime.StartErrorCode=1223;
        var result=await context.Launcher.LaunchAsync(pair.Game,pair.Installation);
        Assert.False(result.Success);Assert.Equal(GameLaunchErrorCode.Cancelled,result.ErrorCode);
        Assert.Empty(await context.Sessions.GetAllAsync());Assert.Null(context.Launcher.ActiveSession);
        Assert.Equal(TimeSpan.Zero,(await context.Games.GetAsync(pair.Game.Id))!.TrackedPlayTime);
        Assert.Contains(await context.Audit.ReadAsync(),entry=>entry.EventType=="GameLaunchCancelled"&&entry.Operation=="WindowsUac");
    }

    [Fact] public async Task ImmediateExitFailsWithoutCountingTime()
    {
        var context=await CreateAsync();context.Runtime.ExitOnStart=true;var pair=await AddGameAsync(context,"Fallo");await TrustAsync(context,pair);var result=await context.Launcher.LaunchAsync(pair.Game,pair.Installation);Assert.False(result.Success);Assert.Equal(GameLaunchErrorCode.ExitedImmediately,result.ErrorCode);Assert.Equal(TimeSpan.Zero,(await context.Games.GetAsync(pair.Game.Id))!.TrackedPlayTime);Assert.Equal(GameSessionStatus.LaunchFailed,Assert.Single(await context.Sessions.GetAllAsync()).Status);
    }

    [Fact] public async Task WrapperHandsOffToExpectedProcess()
    {
        var context=await CreateAsync();context.Runtime.ExitOnStart=true;context.Runtime.Replacement=new(900,"realgame",DateTimeOffset.UtcNow,null);var pair=await AddGameAsync(context,"Handoff");pair.Game.MainProcessName="realgame";pair.Installation.MainProcessName="realgame";await context.Games.UpsertAsync(pair.Game);await context.Installations.UpsertAsync(pair.Installation);await TrustAsync(context,pair);var result=await context.Launcher.LaunchAsync(pair.Game,pair.Installation);Assert.True(result.Success);var running=Assert.Single(await context.Sessions.GetOpenAsync(context.Paths.CurrentDeviceId));Assert.Equal(900,running.TrackedProcessId);Assert.Equal("realgame",running.DetectedProcess);Assert.Contains(await context.Audit.ReadAsync(),value=>value.EventType=="GameProcessHandoff");await context.Launcher.PrepareForShutdownAsync();
    }

    [Fact] public async Task WrapperThatStaysAliveStillHandsOffToChild()
    {
        var context=await CreateAsync();context.Runtime.Replacement=new(901,"realgame",DateTimeOffset.UtcNow,null);var pair=await AddGameAsync(context,"Wrapper persistente");pair.Game.MainProcessName="realgame";pair.Installation.MainProcessName="realgame";await context.Games.UpsertAsync(pair.Game);await context.Installations.UpsertAsync(pair.Installation);await TrustAsync(context,pair);Assert.True((await context.Launcher.LaunchAsync(pair.Game,pair.Installation)).Success);var handed=await WaitForAsync(async()=> (await context.Sessions.GetActiveAsync(pair.Game.Id,context.Paths.CurrentDeviceId)) is {TrackedProcessId:901} value?value:null);Assert.Equal("realgame",handed.DetectedProcess);await WaitForAsync(async()=>(await context.Audit.ReadAsync()).Any(value=>value.EventType=="GameProcessHandoff")?new object():null);await context.Launcher.PrepareForShutdownAsync();
    }

    [Fact] public async Task UnrealBootstrapWithExpectedNameHandsOffWhileStillAlive()
    {
        var context=await CreateAsync();var folder=Directory.CreateDirectory(Path.Combine(temp,"unreal-handoff")).FullName;
        var bootstrap=Path.Combine(folder,"SyntheticGame.exe");
        var childDirectory=Directory.CreateDirectory(Path.Combine(folder,"SyntheticGame","Binaries","Win64")).FullName;
        var renderer=Path.Combine(childDirectory,"SyntheticGame-Win64-Shipping.exe");
        File.Copy(TestExecutable(),bootstrap);File.Copy(TestExecutable(),renderer);
        var pair=await AddGameAsync(context,"Unreal bootstrap");
        pair.Game.MainProcessName="SyntheticGame";pair.Installation.MainProcessName="SyntheticGame";
        pair.Installation.LaunchPath=bootstrap;pair.Installation.ResolvedExecutablePath=bootstrap;
        pair.Installation.ExecutablePath=bootstrap;pair.Installation.WorkingDirectory=folder;
        await context.Games.UpsertAsync(pair.Game);await context.Installations.UpsertAsync(pair.Installation);
        await TrustAsync(context,pair);
        context.Runtime.StartProcessName="SyntheticGame";
        var result=await context.Launcher.LaunchAsync(pair.Game,pair.Installation);Assert.True(result.Success);
        var initial=Assert.Single(await context.Sessions.GetOpenAsync(context.Paths.CurrentDeviceId));
        // Match the expected bootstrap name: this previously disabled handoff detection altogether.
        context.Runtime.Add(new(initial.TrackedProcessId!.Value,"SyntheticGame",initial.TrackedProcessStartUtc!.Value,bootstrap));
        Assert.Equal("SyntheticGame",initial.DetectedProcess);
        context.Runtime.RequiredKnownExecutable=renderer;
        context.Runtime.Replacement=new(903,"SyntheticGame-Win64-Shipping",DateTimeOffset.UtcNow,renderer);
        var handed=await WaitForAsync(async()=> (await context.Sessions.GetActiveAsync(pair.Game.Id,context.Paths.CurrentDeviceId)) is {TrackedProcessId:903} value?value:null);
        Assert.Equal("SyntheticGame-Win64-Shipping",handed.DetectedProcess);
        Assert.NotNull(context.Runtime.TryGet(result.LaunchedProcessId!.Value));
        Assert.Empty(pair.Installation.KnownExecutables);
        await context.Launcher.PrepareForShutdownAsync();
    }

    [Fact] public async Task AntiUacSchedulerHandsOffFromGenericLauncherToSiblingGameExecutable()
    {
        var context=await CreateAsync();var folder=Directory.CreateDirectory(Path.Combine(temp,"anti-uac-handoff")).FullName;var launcher=Path.Combine(folder,"Launcher.exe");var gameExe=Path.Combine(folder,"RDR2.exe");File.Copy(TestExecutable(),launcher);File.Copy(TestExecutable(),gameExe);var pair=await AddGameAsync(context,"Red Dead Redemption 2");pair.Game.ExecutablePath=launcher;pair.Game.MainProcessName="Launcher";pair.Installation.LaunchPath=launcher;pair.Installation.ResolvedExecutablePath=launcher;pair.Installation.ExecutablePath=launcher;pair.Installation.WorkingDirectory=folder;pair.Installation.MainProcessName="Launcher";await context.Games.UpsertAsync(pair.Game);await context.Installations.UpsertAsync(pair.Installation);context.Runtime.ExitOnStart=true;context.Runtime.RequiredKnownExecutable=gameExe;context.Runtime.Replacement=new(902,"RDR2",DateTimeOffset.UtcNow,gameExe);await TrustAsync(context,pair);var result=await context.Launcher.LaunchAsync(pair.Game,pair.Installation);Assert.True(result.Success);var running=Assert.Single(await context.Sessions.GetOpenAsync(context.Paths.CurrentDeviceId));Assert.Equal(902,running.TrackedProcessId);Assert.Equal("RDR2",running.DetectedProcess);await context.Launcher.PrepareForShutdownAsync();
    }

    [Fact] public void ElevatedProcessWithoutReadablePathRequiresAnExactAuthorizedExecutableName()
    {
        var method=typeof(RealProcessRuntime).GetMethod("MatchesExactKnownName",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;var known=new[]{Path.Combine(temp,"RDR2.exe")};Assert.True((bool)method.Invoke(null,["RDR2",known])!);Assert.False((bool)method.Invoke(null,["other",known])!);
    }

    [Fact] public async Task RecoveryUsesPidAndStartTimeAndInterruptsReusedPid()
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Recuperación");var start=DateTimeOffset.UtcNow-TimeSpan.FromMinutes(2);var alive=new GameSession{GameId=pair.Game.Id,GameInstallationId=pair.Installation.Id,DeviceId=context.Paths.CurrentDeviceId,StartUtc=start,LastHeartbeatUtc=DateTimeOffset.UtcNow-TimeSpan.FromSeconds(5),Duration=TimeSpan.FromMinutes(1),TrackedProcessId=700,TrackedProcessStartUtc=start,Status=GameSessionStatus.Running};await context.Sessions.UpsertAsync(alive);context.Runtime.Add(new(700,"recover",start,null));Assert.Single(await context.Launcher.RecoverAsync());Assert.Single(await context.Launcher.RecoverAsync());Assert.Equal(GameSessionStatus.Recovered,(await context.Sessions.GetAsync(alive.Id))!.Status);Assert.Single(await context.Audit.ReadAsync(),value=>value.EventType=="GameSessionHeartbeatRecovered");await context.Launcher.PrepareForShutdownAsync();
        var other=await AddGameAsync(context,"PID reutilizado");var stale=new GameSession{GameId=other.Game.Id,GameInstallationId=other.Installation.Id,DeviceId=context.Paths.CurrentDeviceId,StartUtc=start,LastHeartbeatUtc=start+TimeSpan.FromSeconds(30),Duration=TimeSpan.FromSeconds(30),TrackedProcessId=701,TrackedProcessStartUtc=start,Status=GameSessionStatus.Running};await context.Sessions.UpsertAsync(stale);context.Runtime.Add(new(701,"other",start+TimeSpan.FromHours(1),null));await context.Launcher.RecoverAsync();var interrupted=await context.Sessions.GetAsync(stale.Id);Assert.Equal(GameSessionStatus.Interrupted,interrupted!.Status);Assert.NotNull(interrupted.EndUtc);
    }

    [Fact] public async Task MigrationFourCreatesBackupColumnsAndIndexesIdempotently()
    {
        var paths=new AppPaths(false,Path.Combine(temp,"migration"));paths.EnsureDirectories();var legacy=new GameSession{GameId=Guid.NewGuid(),GameInstallationId=Guid.NewGuid(),DeviceId=paths.CurrentDeviceId,StartUtc=DateTimeOffset.UtcNow-TimeSpan.FromMinutes(3),LastHeartbeatUtc=DateTimeOffset.UtcNow-TimeSpan.FromSeconds(10),TrackedProcessId=412,TrackedProcessStartUtc=DateTimeOffset.UtcNow-TimeSpan.FromMinutes(3),Status=GameSessionStatus.Running};
        await using(var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=paths.DatabasePath,Mode=SqliteOpenMode.ReadWriteCreate,Pooling=false}.ToString())){await connection.OpenAsync();var command=connection.CreateCommand();command.CommandText="CREATE TABLE SchemaMigrations(Version INTEGER PRIMARY KEY,AppliedUtc TEXT NOT NULL);INSERT INTO SchemaMigrations VALUES(1,'x');INSERT INTO SchemaMigrations VALUES(2,'x');INSERT INTO SchemaMigrations VALUES(3,'x');CREATE TABLE GameSessions(Id TEXT PRIMARY KEY,GameId TEXT NOT NULL,Json TEXT NOT NULL);CREATE TABLE SaveProfiles(Id TEXT PRIMARY KEY,GameId TEXT NULL,DeviceId TEXT NULL,NormalizedPath TEXT COLLATE NOCASE NULL,CreatedUtc TEXT NULL,ModifiedUtc TEXT NULL,Json TEXT NOT NULL);INSERT INTO GameSessions(Id,GameId,Json) VALUES($id,$game,$json);";command.Parameters.AddWithValue("$id",legacy.Id.ToString());command.Parameters.AddWithValue("$game",legacy.GameId.ToString());command.Parameters.AddWithValue("$json",System.Text.Json.JsonSerializer.Serialize(legacy));await command.ExecuteNonQueryAsync();}
        var database=new SqliteDatabase(paths);await database.InitializeAsync();Assert.NotNull(database.LastPreMigrationBackupPath);Assert.Contains("pre_v0.3.0",database.LastPreMigrationBackupPath!);var preserved=await new GameSessionRepository(database).GetAsync(legacy.Id);Assert.NotNull(preserved);Assert.Equal(legacy.GameId,preserved!.GameId);Assert.Equal(legacy.TrackedProcessId,preserved.TrackedProcessId);Assert.Equal(GameSessionStatus.Running,preserved.Status);await using(var connection=database.CreateConnection()){await connection.OpenAsync();Assert.Equal(10,await ScalarAsync(connection,"SELECT MAX(Version) FROM SchemaMigrations"));Assert.Equal(1,await ScalarAsync(connection,"SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='UX_GameSessions_ActiveGameDevice'"));Assert.Equal(8,await ScalarAsync(connection,"SELECT COUNT(*) FROM pragma_table_info('GameSessions') WHERE name IN ('InstallationId','DeviceId','Status','StartUtc','EndUtc','LastHeartbeatUtc','TrackedProcessId','TrackedProcessStartUtc')"));}await database.InitializeAsync();Assert.Null(database.LastPreMigrationBackupPath);
    }

    [Fact] public async Task DemoLauncherNeverStartsARealProcessAndKeepsDataIsolated()
    {
        var baseRoot=Path.Combine(temp,"modes");var normalPaths=new AppPaths(false,baseRoot);var demoPaths=new AppPaths(true,baseRoot);var normalDb=new SqliteDatabase(normalPaths);var demoDb=new SqliteDatabase(demoPaths);await normalDb.InitializeAsync();await demoDb.InitializeAsync();var demoGames=new GameRepository(demoDb);var demoInstallations=new GameInstallationRepository(demoDb);var demoSessions=new GameSessionRepository(demoDb);var audit=new AuditTrailService(demoPaths,demoDb);var launcher=new DemoGameLauncherService(demoInstallations,demoSessions,audit,demoPaths);var game=new Game{Name="Demo ficticio"};await demoGames.UpsertAsync(game);var installation=new GameInstallation{GameId=game.Id,DeviceId=demoPaths.CurrentDeviceId,IsInstalled=true,LaunchUri="demo://game"};await demoInstallations.UpsertAsync(installation);var result=await launcher.LaunchAsync(game,installation);Assert.True(result.Success);Assert.Null(result.LaunchedProcessId);Assert.Empty(await new GameSessionRepository(normalDb).GetAllAsync());Assert.Single(await demoSessions.GetOpenAsync(demoPaths.CurrentDeviceId));await launcher.PrepareForShutdownAsync();
    }

    private async Task<Context> CreateAsync(IShortcutInspectionService? shortcut=null){var paths=new AppPaths(false,Path.Combine(temp,Guid.NewGuid().ToString("N")));var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var installations=new GameInstallationRepository(db);var sessions=new GameSessionRepository(db);var audit=new AuditTrailService(paths,db);var runtime=new FakeRuntime();var launcher=new GameLauncherService(games,installations,sessions,shortcut??new FakeShortcutInspector(new(false,"",null,null,null,null,null,LaunchTargetKind.Shortcut,true,[])),new ExecutableInspectionService(paths),audit,runtime,paths,timing:new(TimeSpan.FromMilliseconds(40),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(15)));return new(paths,games,installations,sessions,audit,runtime,launcher);}
    private static async Task<(Game Game,GameInstallation Installation)> AddGameAsync(Context context,string name,string? shortcutPath=null){var executable=TestExecutable();if(shortcutPath is not null){Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);await File.WriteAllBytesAsync(shortcutPath,[]);}var game=new Game{Name=name,ExecutablePath=shortcutPath is null?executable:null,ShortcutPath=shortcutPath,Arguments="--safe",WorkingDirectory=Path.GetDirectoryName(executable),MainProcessName="gameprocess",IsInstalled=true};var installation=new GameInstallation{GameId=game.Id,DeviceId=context.Paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=shortcutPath is null?executable:null,ShortcutPath=shortcutPath,Arguments="--safe",WorkingDirectory=Path.GetDirectoryName(executable),MainProcessName="gameprocess",ExecutableExists=true,ShortcutExists=shortcutPath is not null};await context.Games.UpsertAsync(game);await context.Installations.UpsertAsync(installation);return(game,installation);}
    private static async Task TrustAsync(Context context,(Game Game,GameInstallation Installation) pair){var prep=await context.Launcher.PrepareAsync(pair.Game,pair.Installation);Assert.True(prep.Success);await context.Launcher.ConfirmAsync(pair.Installation,prep);}
    private static string TestExecutable()=>Environment.ProcessPath??throw new InvalidOperationException("No process path");
    private static async Task<T> WaitForAsync<T>(Func<Task<T?>> read)where T:class{var until=DateTime.UtcNow+TimeSpan.FromSeconds(2);while(DateTime.UtcNow<until){var value=await read();if(value is not null)return value;await Task.Delay(10);}throw new TimeoutException();}
    private static async Task<int> ScalarAsync(SqliteConnection connection,string sql){var command=connection.CreateCommand();command.CommandText=sql;return Convert.ToInt32(await command.ExecuteScalarAsync());}
    private sealed record Context(AppPaths Paths,GameRepository Games,GameInstallationRepository Installations,GameSessionRepository Sessions,AuditTrailService Audit,FakeRuntime Runtime,GameLauncherService Launcher);
    private sealed class FakeShortcutInspector(ShortcutInspectionResult result):IShortcutInspectionService{public ShortcutInspectionResult Result{get;set;}=result;public Task<ShortcutInspectionResult> InspectAsync(string path,CancellationToken ct=default)=>Task.FromResult(Result with{ShortcutPath=path});}
    private sealed class FakeRuntime:IProcessRuntime
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int,ProcessSnapshot> alive=[];public Action? Reading;private int next=100;public string StartProcessName{get;set;}="wrapper";public bool ExitOnStart{get;set;}public ProcessSnapshot? Replacement{get;set;}public string? RequiredKnownExecutable{get;set;}public int StartCount{get;private set;}public int StartErrorCode{get;set;}public ProcessSnapshot Start(string executable,string? arguments,string workingDirectory){StartCount++;if(StartErrorCode!=0)throw new System.ComponentModel.Win32Exception(StartErrorCode);var value=new ProcessSnapshot(next++,StartProcessName,DateTimeOffset.UtcNow,executable);if(!ExitOnStart)alive[value.ProcessId]=value;return value;}public ProcessSnapshot? TryGet(int processId){Reading?.Invoke();return alive.GetValueOrDefault(processId);}public IReadOnlyList<ProcessSnapshot> FindCandidates(ProcessDetectionQuery query){Reading?.Invoke();if(query.NotBeforeUtc==DateTimeOffset.MinValue)return [];if(Replacement is null||RequiredKnownExecutable is not null&&!query.KnownExecutables.Contains(RequiredKnownExecutable,StringComparer.OrdinalIgnoreCase))return [];alive[Replacement.ProcessId]=Replacement;return[Replacement];}public void End(int processId)=>alive.TryRemove(processId,out _);public void Add(ProcessSnapshot value)=>alive[value.ProcessId]=value;
    }
}
