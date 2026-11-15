using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;

if(args.Length<2)throw new ArgumentException("Uso: <seed-upload|seed-download|crash|recover|journal-seed|journal-crash|journal-verify> <root> [fault]");
var mode=args[0];var root=Path.GetFullPath(args[1]);Directory.CreateDirectory(root);var statePath=Path.Combine(root,"scenario.json");
if(mode=="seed-upload")await SeedUploadAsync();else if(mode=="seed-download")await SeedDownloadAsync();else if(mode=="crash")await CrashAsync(args[2]);else if(mode=="recover")await RecoverAsync();else if(mode=="journal-seed")await JournalSeedAsync();else if(mode=="journal-crash")await JournalCrashAsync(args[2]);else if(mode=="journal-verify")await JournalVerifyAsync();else throw new ArgumentException(mode);

async Task JournalSeedAsync()
{
    var paths=new AppPaths(false,Path.Combine(root,"journal"),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var operation=new CloudSyncOperation{OperationId=Guid.NewGuid(),GameId=Guid.NewGuid(),SaveSetId=Guid.NewGuid(),Stage=CloudOperationStage.Completed,Error="OLD-INTEGRAL"};await new DurableCloudJournalStore(paths).WriteOperationAsync(operation);await File.WriteAllTextAsync(Path.Combine(root,"journal-id.txt"),operation.OperationId.ToString("N"));
}

async Task JournalCrashAsync(string point)
{
    var paths=new AppPaths(false,Path.Combine(root,"journal"));var id=Guid.ParseExact(await File.ReadAllTextAsync(Path.Combine(root,"journal-id.txt")),"N");var operation=await new DurableCloudJournalStore(paths).ReadOperationAsync(id)??throw new InvalidDataException("journal seed missing");operation.Stage=CloudOperationStage.Completed;operation.Error="NEW-INTEGRAL";await new DurableCloudJournalStore(paths,new ExitJournalAt(Enum.Parse<DurableJournalWritePoint>(point))).WriteOperationAsync(operation);throw new InvalidOperationException("El punto de corte durable no fue alcanzado: "+point);
}

async Task JournalVerifyAsync()
{
    var paths=new AppPaths(false,Path.Combine(root,"journal"));var id=Guid.ParseExact(await File.ReadAllTextAsync(Path.Combine(root,"journal-id.txt")),"N");var path=Path.Combine(paths.CloudJournalDirectory,"operations",id.ToString("N")+".json");var json=await File.ReadAllTextAsync(path);var operation=JsonSerializer.Deserialize<CloudSyncOperation>(json)??throw new InvalidDataException("journal vacío");Assert(operation.Error is "OLD-INTEGRAL" or "NEW-INTEGRAL","journal is exact old or new");Assert(operation.Stage==CloudOperationStage.Completed,"journal terminal intact");Console.WriteLine(JsonSerializer.Serialize(new{PASS=true,operation.Error,operation.Sequence}));
}

async Task SeedUploadAsync()
{
    var game=Guid.NewGuid();var device=Guid.NewGuid();var local=Path.Combine(root,"local");var remote=Path.Combine(root,"remote");var fixture=await CreateAsync(local,remote,game,device,"A");Assert((await fixture.Engine.ProtectInitialAsync(game)).Success,"initial upload");var old=(await fixture.Store.ReadStateAsync(game))!;Assert((await fixture.Engine.PrepareForPlayAsync(game)).Success,"prepare B");await WriteVersionAsync(fixture.Active,"B");var session=(await fixture.Repository.GetSaveSetAsync(game,device))!.ActiveSessionId!.Value;await SaveAsync(new(mode,local,remote,fixture.Active,game,device,session,old.CurrentCommitId!,old.CurrentPackageId!,TreeHash(fixture.Active)));
}

async Task SeedDownloadAsync()
{
    var game=Guid.NewGuid();var remote=Path.Combine(root,"remote");var writer=await CreateAsync(Path.Combine(root,"writer"),remote,game,Guid.NewGuid(),"A");Assert((await writer.Engine.ProtectInitialAsync(game)).Success,"publish A");var old=(await writer.Store.ReadStateAsync(game))!;Assert((await writer.Engine.PrepareForPlayAsync(game)).Success,"prepare remote B");await WriteVersionAsync(writer.Active,"B");var writerSession=(await writer.Repository.GetSaveSetAsync(game,writer.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert((await writer.Engine.CompleteSessionAsync(game,writerSession)).Success,"publish B");var device=Guid.NewGuid();var readerLocal=Path.Combine(root,"reader");var reader=await CreateAsync(readerLocal,remote,game,device,"A");var set=(await reader.Repository.GetSaveSetAsync(game,device))!;set.State=CloudEngineState.Synced;set.BaseCommitId=set.CurrentCommitId=old.CurrentCommitId;set.CurrentPackageId=old.CurrentPackageId;set.RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2;set.ResilientActivationVerified=true;await reader.Repository.UpsertSaveSetAsync(set);await SaveAsync(new(mode,readerLocal,remote,reader.Active,game,device,Guid.Empty,old.CurrentCommitId!,old.CurrentPackageId!,VersionHash("B")));
}

async Task CrashAsync(string fault)
{
    var state=await LoadAsync();var paths=new AppPaths(false,state.LocalRoot,deviceIdOverride:state.Device);var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);IImmutableCloudStore store=new FileImmutableCloudStore(state.RemoteRoot,new SavePackageCodec());ICloudFaultInjector injector=new ExitAtFault(fault);
    if(fault.StartsWith("Upload",StringComparison.Ordinal)&&int.TryParse(fault[6..],out var uploadPercent))store=new FractionalCrashStore(store,state.RemoteRoot,uploadPercent,null);
    if(fault.StartsWith("Download",StringComparison.Ordinal)&&int.TryParse(fault[8..],out var downloadPercent))store=new FractionalCrashStore(store,state.RemoteRoot,null,downloadPercent);
    var engine=Engine(paths,db,store,injector);var result=state.SeedMode=="seed-upload"?await engine.CompleteSessionAsync(state.Game,state.Session):await engine.PrepareForPlayAsync(state.Game);throw new InvalidOperationException("El punto de corte no fue alcanzado: "+fault+"; result="+JsonSerializer.Serialize(result));
}

async Task RecoverAsync()
{
    var state=await LoadAsync();var paths=new AppPaths(false,state.LocalRoot,deviceIdOverride:state.Device);var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var store=new FileImmutableCloudStore(state.RemoteRoot,new SavePackageCodec());var results=await Engine(paths,db,store).RecoverAsync();var set=(await repository.GetSaveSetAsync(state.Game,state.Device))!;Assert(results.Any(value=>value.Success)||set.State==CloudEngineState.Synced,"recovery result or already durable terminal state");Assert(set.State==CloudEngineState.Synced,"synced state");Assert(!(await repository.GetIncompleteOperationsAsync()).Any(),"no pending operation");Assert(TreeHash(state.Active)==state.ExpectedBHash,"active is exact B");var current=(await store.ReadStateAsync(state.Game))!;Assert(current.CurrentCommitId==set.CurrentCommitId&&current.CurrentPackageId==set.CurrentPackageId,"local/remote refs");Assert(current.PreviousCommitId==state.OldCommit&&current.PreviousPackageId==state.OldPackage,"previous preserved");await using var package=await store.OpenPackageAsync(state.Game,current.CurrentPackageId!);var temp=Path.Combine(root,"verify.gshpack");await using(var output=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){await package.CopyToAsync(output);}await new SavePackageCodec().ValidateAsync(temp,state.Game,CloudIdentity.SaveSetId(state.Game));Console.WriteLine(JsonSerializer.Serialize(new{PASS=true,state.Game,current.CurrentCommitId,current.CurrentPackageId,ActiveHash=TreeHash(state.Active),Pending=0}));
}

ResilientCloudEngine Engine(AppPaths paths,SqliteDatabase db,IImmutableCloudStore store,ICloudFaultInjector? fault=null)=>new(new CloudStateRepository(db),new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db),fault);
async Task<Fixture> CreateAsync(string local,string remote,Guid game,Guid device,string version){var paths=new AppPaths(false,local,deviceIdOverride:device);var db=new SqliteDatabase(paths);await db.InitializeAsync();var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;await WriteVersionAsync(active,version);var repository=new CloudStateRepository(db);await repository.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=device,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=active,Verified=true}]});var store=new FileImmutableCloudStore(remote,new SavePackageCodec());return new(paths,db,repository,store,Engine(paths,db,store),active);}
async Task WriteVersionAsync(string directory,string version){Directory.CreateDirectory(directory);var profile=Directory.CreateDirectory(Path.Combine(directory,"profile")).FullName;await File.WriteAllTextAsync(Path.Combine(directory,"slot.sav"),version+"-slot");await File.WriteAllTextAsync(Path.Combine(directory,"profile.bin"),version+"-profile");await File.WriteAllTextAsync(Path.Combine(profile,"Player"),version+"-player");await File.WriteAllTextAsync(Path.Combine(profile,"cfg.dat"),version+"-cfg");}
string TreeHash(string directory){var canonical=string.Join("\n",Directory.EnumerateFiles(directory,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).Select(file=>Path.GetRelativePath(directory,file).Replace('\\','/')+"|"+new FileInfo(file).Length+"|"+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))));return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));}
string VersionHash(string version){var directory=Path.Combine(root,"expected-"+Guid.NewGuid().ToString("N"));try{WriteVersionAsync(directory,version).GetAwaiter().GetResult();return TreeHash(directory);}finally{Directory.Delete(directory,true);}}
Task SaveAsync(Scenario value)=>File.WriteAllTextAsync(statePath,JsonSerializer.Serialize(value));async Task<Scenario> LoadAsync()=>JsonSerializer.Deserialize<Scenario>(await File.ReadAllTextAsync(statePath))!;
void Assert(bool value,string message){if(!value)throw new InvalidDataException("CHAOS FAIL: "+message);}

sealed record Scenario(string SeedMode,string LocalRoot,string RemoteRoot,string Active,Guid Game,Guid Device,Guid Session,string OldCommit,string OldPackage,string ExpectedBHash);
sealed record Fixture(AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,FileImmutableCloudStore Store,ResilientCloudEngine Engine,string Active);
sealed class ExitAtFault(string target):ICloudFaultInjector
{
    public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default){if(string.Equals(point.ToString(),target,StringComparison.Ordinal))Terminate();return Task.CompletedTask;}
    public static void Terminate(){Console.WriteLine("SYNCORE_CHAOS_KILL");Console.Out.Flush();Process.GetCurrentProcess().Kill();Thread.Sleep(Timeout.Infinite);}
}
sealed class ExitJournalAt(DurableJournalWritePoint target):IDurableJournalFaultInjector
{
    public Task HitAsync(DurableJournalWritePoint point,string path,CancellationToken ct=default){if(point==target)ExitAtFault.Terminate();return Task.CompletedTask;}
}
sealed class FractionalCrashStore(IImmutableCloudStore inner,string root,int? uploadPercent,int? downloadPercent):IImmutableCloudStore
{
    public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadStateAsync(gameId,ct);public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>inner.ListCommitsAsync(gameId,ct);
    public async Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default){if(uploadPercent is null){await inner.PutPackageAsync(package,ct);return;}var target=Path.Combine(root,"chaos-partial",package.PackageId+".part");Directory.CreateDirectory(Path.GetDirectoryName(target)!);await using var input=File.OpenRead(package.LocalPath);await using var output=File.Create(target);var remaining=Math.Max(1,input.Length*uploadPercent.Value/100);var buffer=new byte[8192];while(remaining>0){var read=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,remaining)),ct);if(read==0)break;await output.WriteAsync(buffer.AsMemory(0,read),ct);remaining-=read;}await output.FlushAsync(ct);ExitAtFault.Terminate();}
    public async Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default){var stream=await inner.OpenPackageAsync(gameId,packageId,ct);return downloadPercent is null?stream:new KillReadStream(stream,downloadPercent.Value);}
    public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>inner.PutCommitAsync(commit,ct);public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>inner.WriteStateAsync(state,ct);public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadLeaseAsync(gameId,ct);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>inner.WriteLeaseAsync(lease,ct);public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default)=>inner.CollectGarbageAsync(gameId,retainedPackageIds,olderThan,ct);
}
sealed class KillReadStream(Stream inner,int percent):Stream
{
    private long readTotal;private readonly long threshold=Math.Max(1,inner.Length*percent/100);public override bool CanRead=>inner.CanRead;public override bool CanSeek=>inner.CanSeek;public override bool CanWrite=>false;public override long Length=>inner.Length;public override long Position{get=>inner.Position;set=>inner.Position=value;}public override void Flush()=>inner.Flush();public override int Read(byte[] buffer,int offset,int count){var read=inner.Read(buffer,offset,count);After(read);return read;}public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default){var read=await inner.ReadAsync(buffer,ct);After(read);return read;}private void After(int count){readTotal+=count;if(readTotal>=threshold)ExitAtFault.Terminate();}public override long Seek(long offset,SeekOrigin origin)=>inner.Seek(offset,origin);public override void SetLength(long value)=>throw new NotSupportedException();public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();protected override void Dispose(bool disposing){if(disposing)inner.Dispose();base.Dispose(disposing);}public override async ValueTask DisposeAsync(){await inner.DisposeAsync();GC.SuppressFinalize(this);}
}
