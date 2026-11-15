using System.Text.Json;
using System.Collections;
using System.Reflection;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveCasPrimitiveProbeTests
{
    [Fact]
    public async Task OptInProductionStoreCasChaosOnRealDrive()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_CAS_STORE_PROBE")!="1")return;
        var root=Environment.GetEnvironmentVariable("SYNCORE_BENCHMARK_ROOT")!;var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();
        var credentials=new GoogleCredentialStore(new AppPaths(false));using var http=new HttpClient();var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official)),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));
        var checks=new List<string>();
        var result=await new GoogleDriveProbeService(api,credentials,paths).ExecuteAsync("CAS-production-chaos",async(context,ct)=>
        {
            var folders=new List<string>();foreach(var name in new[]{"Data","State","Commits","Recovery","Saves"})folders.Add((await context.CreateFolderAsync(name,ct)).Id);
            var game=Guid.NewGuid();
            GoogleDriveImmutableCloudStore Store(IGoogleDriveApi transport)
            {
                var store=new GoogleDriveImmutableCloudStore(transport,credentials,new SavePackageCodec(),paths);var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
                ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],folders.Cast<object>().ToArray())!;return store;
            }
            var a=Store(api);var b=Store(api);
            var initialA=CloudCasReproductionTests.State(game,"initial-A",null,1);var initialB=CloudCasReproductionTests.State(game,"initial-B",null,1);
            var first=await Task.WhenAll(Record.ExceptionAsync(()=>a.WriteStateAsync(initialA,ct)),Record.ExceptionAsync(()=>b.WriteStateAsync(initialB,ct)));Assert.Single(first,e=>e is null);
            Assert.Single(await api.ListAsync(folders[1],new Dictionary<string,string>{{"gshType","cloud-state"}},ct));checks.Add("initial-single-slot");
            var n=(await a.ReadStateAsync(game,ct))!;
            RemoteCloudState Next(string name,RemoteCloudState prior){var next=CloudCasReproductionTests.State(game,name,prior.CurrentCommitId,prior.Sequence+1);next.Revision=prior.Revision;return next;}
            var nextB=Next("B",n);await b.WriteStateAsync(nextB,ct);
            await Assert.ThrowsAsync<GoogleDriveApiException>(()=>a.WriteStateAsync(Next("stale-A",n),ct));Assert.Equal("B",(await a.ReadStateAsync(game,ct))!.CurrentCommitId);checks.Add("stale-base-rejected");
            var shared=(await a.ReadStateAsync(game,ct))!;var left=Next("left",shared);var right=Next("right",shared);
            var raced=await Task.WhenAll(Record.ExceptionAsync(()=>a.WriteStateAsync(left,ct)),Record.ExceptionAsync(()=>b.WriteStateAsync(right,ct)));Assert.Single(raced,e=>e is null);Assert.Single(raced,e=>e is GoogleDriveApiException);checks.Add("simultaneous-one-winner");
            var wrapped=DispatchProxy.Create<ITestCasApi,CasTransportProxy>();var proxy=(CasTransportProxy)(object)wrapped;proxy.Inner=api;var intercepted=Store(wrapped);
            var prior=(await a.ReadStateAsync(game,ct))!;var winner=Next("inside-B",prior);proxy.BeforeWrite=()=>b.WriteStateAsync(winner,ct);
            await Assert.ThrowsAsync<GoogleDriveApiException>(()=>intercepted.WriteStateAsync(Next("inside-A",prior),ct));Assert.Equal("inside-B",(await a.ReadStateAsync(game,ct))!.CurrentCommitId);checks.Add("race-after-check-before-write");
            prior=(await a.ReadStateAsync(game,ct))!;var lost=Next("lost-response",prior);proxy.LoseResponse=true;await intercepted.WriteStateAsync(lost,ct);checks.Add("lost-response-confirmed-idempotently");
            await Store(api).WriteStateAsync(lost,ct);Assert.Equal("lost-response",(await b.ReadStateAsync(game,ct))!.CurrentCommitId);checks.Add("restart-and-same-operation-retry");
            foreach(var name in new[]{"A-normal","B-normal","A-normal-again"}){prior=(await a.ReadStateAsync(game,ct))!;await b.WriteStateAsync(Next(name,prior),ct);}checks.Add("A-B-A-state-chain");
            prior=(await a.ReadStateAsync(game,ct))!;await api.UpdateContentAsync(prior.Revision!.FileId,"broken{"u8.ToArray(),"application/json",null,ct);
            await Assert.ThrowsAsync<JsonException>(()=>a.WriteStateAsync(Next("must-not-promote",prior),ct));checks.Add("corrupt-state-not-promoted");
        });
        await File.WriteAllTextAsync(Path.Combine(root,"chaos-checks.json"),JsonSerializer.Serialize(checks,new JsonSerializerOptions{WriteIndented=true}));await File.WriteAllTextAsync(Path.Combine(root,"probe-result.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));Assert.True(result.Success,result.Message);
    }

    public interface ITestCasApi:IGoogleDriveApi,IGoogleDriveCasApi { }
    public class CasTransportProxy:DispatchProxy
    {
        public GoogleDriveApiClient Inner=null!;public Func<Task>? BeforeWrite;public bool LoseResponse;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IGoogleDriveCasApi.WriteConditionalAsync))return Write(args!);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException e)when(e.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
        }
        private async Task Write(object?[] args)
        {
            var before=BeforeWrite;BeforeWrite=null;if(before is not null)await before();
            await Inner.WriteConditionalAsync((string)args[0]!, (byte[])args[1]!, (IReadOnlyDictionary<string,string>)args[2]!, (string)args[3]!, (CancellationToken)args[4]!);
            if(LoseResponse){LoseResponse=false;throw new HttpRequestException("Synthetic lost CAS response");}
        }
    }

    [Fact]
    public async Task OptInRealDriveConditionalWriteCapability()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_CAS_PROBE")!="1")return;
        var root=Environment.GetEnvironmentVariable("SYNCORE_BENCHMARK_ROOT")??throw new InvalidOperationException("Explicit isolated root required");
        var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();
        var credentials=new GoogleCredentialStore(new AppPaths(false));using var http=new HttpClient();
        var tokens=new GoogleAccessTokenProvider(credentials,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official));
        var api=new GoogleDriveApiClient(http,tokens,GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));
        var result=await new GoogleDriveProbeService(api,credentials,paths).ExecuteAsync("CAS-capability-20260915",async(context,ct)=>
        {
            var file=await context.UploadAsync("synthetic-state.json","N"u8.ToArray(),ct);
            var observed=(await api.GetAsync(file.Id,ct))!;
            await api.UpdateContentAsync(file.Id,"B"u8.ToArray(),"application/json",null,ct);
            string? error=null;try{await api.UpdateContentAsync(file.Id,"A"u8.ToArray(),"application/json",observed.ETag??"\"deliberately-invalid-etag\"",ct);}catch(GoogleDriveApiException e){error=e.StatusCode.ToString();}
            var current=System.Text.Encoding.UTF8.GetString(await api.DownloadAsync(file.Id,ct));
            using var get=new HttpRequestMessage(HttpMethod.Get,"https://www.googleapis.com/drive/v2/files/"+Uri.EscapeDataString(file.Id)+"?fields=id,etag");get.Headers.Authorization=new("Bearer",await tokens.GetAsync(ct));
            using var read=await http.SendAsync(get,ct);read.EnsureSuccessStatusCode();using var metadata=JsonDocument.Parse(await read.Content.ReadAsStringAsync(ct));
            var v2Etag=metadata.RootElement.TryGetProperty("etag",out var tag)?tag.GetString():read.Headers.ETag?.Tag;
            await api.UpdateContentAsync(file.Id,"B2"u8.ToArray(),"application/json",null,ct);
            using var patch=new HttpRequestMessage(HttpMethod.Put,"https://www.googleapis.com/upload/drive/v2/files/"+Uri.EscapeDataString(file.Id)+"?uploadType=media"){Content=new ByteArrayContent("A2"u8.ToArray())};patch.Content.Headers.ContentType=new("application/json");patch.Headers.Authorization=new("Bearer",await tokens.GetAsync(ct));patch.Headers.TryAddWithoutValidation("If-Match",v2Etag??"\"deliberately-invalid-etag\"");
            using var updated=await http.SendAsync(patch,ct);var v2Current=System.Text.Encoding.UTF8.GetString(await api.DownloadAsync(file.Id,ct));
            await File.WriteAllTextAsync(Path.Combine(root,"capability.json"),JsonSerializer.Serialize(new{etagAvailable=!string.IsNullOrWhiteSpace(observed.ETag),error,current,staleWriteRejected=error=="PreconditionFailed"&&current=="B",v2EtagAvailable=!string.IsNullOrWhiteSpace(v2Etag),v2Status=(int)updated.StatusCode,v2Current},new JsonSerializerOptions{WriteIndented=true}),ct);
        });
        await File.WriteAllTextAsync(Path.Combine(root,"probe-result.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));Assert.True(result.Success,result.Message);
    }
}
