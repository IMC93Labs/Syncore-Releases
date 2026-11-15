using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed partial class CloudDriveFinalIntegrationTests
{
    [Fact]
    public async Task RealProcessExitAfterUploadRecoversInNewProcess()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_PROCESS_CRASH")!="1")return;
        if(Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE_APPROVED")!="1")throw new InvalidOperationException("Explicit approval required");
        var worker=Path.GetFullPath(Environment.GetEnvironmentVariable("SYNCORE_CRASH_WORKER")??throw new InvalidOperationException("Worker path missing"));Assert.True(File.Exists(worker));
        var output=Root();Directory.CreateDirectory(output);var c=await Connect(output);using var http=c.Http;
        var run=Guid.NewGuid().ToString("N");var game=Guid.NewGuid();GoogleDriveItem? root=null;
        var api=DispatchProxy.Create<IGoogleDriveApi,ScopedApi>();var scope=(ScopedApi)(object)api;scope.Inner=c.Api;scope.RunId=run;scope.ArtifactRoot=output;scope.Meter=c.Meter;
        try
        {
            root=await c.Api.CreateFolderAsync("root","SYNCORE-CLOUD-FINAL-"+run,new Dictionary<string,string>{{"ProbeRunId",run},{"IsSyntheticProbe","true"}});
            var observed=await c.Api.GetAsync(root.Id);Assert.NotNull(observed);Assert.Equal(root.Name,observed!.Name);Assert.Equal(run,observed.AppProperties["ProbeRunId"]);Assert.False(observed.Trashed);
            scope.RootId=root.Id;await Save(output,"remote-root-verified.json",new{root.Id,root.Name,RunId=run});
            var folders=new List<string>();foreach(var name in new[]{"Data","State","Commits","Recovery","Saves"})folders.Add((await api.CreateFolderAsync(root.Id,name,new Dictionary<string,string>())).Id);
            var paths=new AppPaths(false,explicitDataRoot:Path.Combine(output,"device"),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);var codec=new SavePackageCodec();
            var active=Directory.CreateDirectory(Path.Combine(paths.Root,"active")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"seed");
            var credentials=CopyCredentials(c.Credential);credentials.Credential!.RootFolderId=root.Id;credentials.Client=await new GoogleCredentialStore(new AppPaths(false,environmentReader:_=>null)).LoadClientConfigurationAsync();
            var store=new GoogleDriveImmutableCloudStore(api,credentials,codec,paths);var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],folders.Cast<object>().ToArray())!;
            await repo.UpsertSaveSetAsync(new(){GameId=game,Id=CloudIdentity.SaveSetId(game),DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=$@"%APPDATA%\SYNCORE-Crash-Probe-{run}\Save",Verified=true}]});
            var engine=new ResilientCloudEngine(repo,new(paths),new(),codec,store,paths,new AuditTrailService(paths,db));Assert.True((await engine.ProtectInitialAsync(game)).Success);
            Assert.True((await engine.PrepareForPlayLocalAsync(game)).Success);var bytes=new byte[8*1024*1024];new Random(2211).NextBytes(bytes);await File.WriteAllBytesAsync(Path.Combine(active,"slot.sav"),bytes);
            var set=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId))!;var sessionId=set.ActiveSessionId!.Value;var seal=Stopwatch.StartNew();Assert.True((await engine.SealSessionForBackgroundAsync(game,sessionId)).Success);seal.Stop();
            await Save(output,"local-durability.json",new{Seconds=seal.Elapsed.TotalSeconds,Bytes=bytes.Length,RemoteWorkRemains=true});
            async Task<int> Run(string mode)
            {
                var start=new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet","dotnet.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                start.ArgumentList.Add(worker);start.ArgumentList.Add(mode);
                using var process=Process.Start(start)??throw new InvalidOperationException("Worker did not start");
                var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
                // Real credentials travel only through an anonymous pipe, never command-line arguments or files.
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{Profile=paths.Root,Device=paths.CurrentDeviceId,Game=game,Root=root.Id,Run=run,Folders=folders,Credential=credentials.Credential,Client=credentials.Client}));process.StandardInput.Close();
                try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(10));}
                finally{if(!process.HasExited)process.Kill(entireProcessTree:true);}
                var text=await stdout;await stderr;
                if(mode=="crash")Assert.Contains("EXIT_AFTER_REMOTE_UPLOAD",text);else Assert.Contains("RECOVERED_FROM_DURABLE_JOURNAL",text);
                return process.ExitCode;
            }
            Assert.Equal(87,await Run("crash"));Assert.NotEmpty(await repo.GetIncompleteOperationsAsync());
            var recovery=Stopwatch.StartNew();Assert.Equal(0,await Run("recover"));recovery.Stop();Assert.Empty(await repo.GetIncompleteOperationsAsync());
            set=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId))!;var state=(await store.ReadStateAsync(game))!;Assert.Equal(state.CurrentCommitId,set.CurrentCommitId);
            Assert.Null(set.ActiveSessionId);Assert.Equal(CloudEngineState.Synced,(await repo.GetSessionAsync(sessionId))!.State);
            var lease=await store.ReadLeaseAsync(game);Assert.True(lease is null||lease.State=="Completed","The isolated game must not retain a Playing lease after recovery.");
            var download=Path.Combine(output,"remote-readback.gshpack");await using(var input=await store.OpenPackageAsync(game,state.CurrentPackageId!))await using(var file=File.Create(download))await input.CopyToAsync(file);
            var restored=Path.Combine(output,"restored");await codec.ExtractVerifiedAsync(download,restored,game,set.Id);
            var restoredHash=SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(restored,"slot.sav")));
            var localHash=SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(active,"slot.sav")));
            Assert.Equal(SHA256.HashData(bytes),restoredHash);Assert.Equal(SHA256.HashData(bytes),localHash);
            Assert.Equal(2,(await store.ListCommitsAsync(game)).Count);
            await Save(output,"process-crash-result.json",new{Success=true,CrashExit=87,NewProcessRecovered=true,NoPendingOperations=true,LocalSessionTerminal=true,NoStalePlayingLease=true,RecoverySeconds=recovery.Elapsed.TotalSeconds,LocalProtectionSeconds=seal.Elapsed.TotalSeconds,RemoteReadbackSha256Verified=true,OriginalIntact=true,NoDuplicateCommit=true,CredentialsPersisted=false});
        }
        finally
        {
            if(root is not null&&scope.RootId==root.Id){await scope.Cleanup();await Save(output,"cleanup.json",new{Success=true,RootAbsent=true,VerifiedIds=scope.Ids.Count});}
        }
    }
}
