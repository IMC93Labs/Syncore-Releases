using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeferredImmediateParentCasGuardTests
{
 [Fact]public async Task T1_healthy_parent_publishes_once(){var f=new Fixture();var r=await f.Publish();Assert.Equal(ImmediateParentValidation.Valid,r.Validation);Assert.True(r.Published);Assert.Equal(1,f.Cas.Writes);Assert.Equal(new("N+1","N",2),f.Source.State);}
 [Theory][InlineData("corrupt")][InlineData("missing")][InlineData("wrong")][InlineData("package")]public async Task T2_T5_invalid_parent_never_calls_cas(string mode){var f=new Fixture();f.Source.Mode=mode;var r=await f.Publish();Assert.False(r.Published);Assert.Equal(0,f.Cas.Writes);Assert.Equal(new("N","N-1",1),f.Source.State);Assert.True(f.Source.PreparedRevisionExists("N+1"));}
 [Fact]public async Task T6_hook_runs_once_before_validation_and_cas(){var f=new Fixture();var calls=0;var r=await f.Publish(_=>{calls++;Assert.Equal(0,f.Source.ParentReads);Assert.Equal(0,f.Cas.Writes);return Task.CompletedTask;});Assert.True(r.Published);Assert.Equal(1,calls);}
 [Fact]public async Task T7_T8_prepared_survives_then_repair_retries(){var f=new Fixture();f.Source.Mode="corrupt";Assert.False((await f.Publish()).Published);Assert.True(f.Source.PreparedRevisionExists("N+1"));f.Source.Mode="healthy";Assert.True((await f.Publish()).Published);Assert.Equal(1,f.Cas.Writes);}
 [Fact]public async Task T9_stale_etag_preserves_cas_semantics(){var f=new Fixture();f.Cas.Stale=true;await Assert.ThrowsAsync<GoogleDriveApiException>(()=>f.Publish());Assert.Equal(1,f.Cas.Writes);Assert.Equal(new("N","N-1",1),f.Source.State);}
 private sealed class Fixture
 {public Source Source=new();public Cas Cas;public DeferredImmediateParentCasGuard Guard;public Fixture(){Cas=new(Source);Guard=new(Source,Cas,Source.Props);}public async Task<ImmediateParentPublishResult> Publish(Func<CancellationToken,Task>? hook=null){var bytes=JsonSerializer.SerializeToUtf8Bytes(new PreCasState("N+1","N",2));return await Guard.PublishAsync("state","N","N+1",bytes,Source.Props,hook);}}
 private sealed class Source:IDeferredImmediateParentSource
 {public PreCasState State=new("N","N-1",1);public string Mode="healthy";public int ParentReads;public readonly byte[] Package="parent-N"u8.ToArray();public Dictionary<string,string> Props=new(){{"DeferredChaos","true"},{"ProbeId","probe"}};public Task<PreCasState>ReadStateAsync(string id,CancellationToken ct)=>Task.FromResult(State);public Task<PreCasParent?>ReadParentAsync(string revision,CancellationToken ct){ParentReads++;if(Mode=="missing")return Task.FromResult<PreCasParent?>(null);var props=Mode=="corrupt"?new Dictionary<string,string>{{"DeferredChaos","false"}}:Props;return Task.FromResult<PreCasParent?>(new(Mode=="wrong"?"X":revision,Mode=="wrong"?"X":"N-1","pkg",Convert.ToHexString(SHA256.HashData(Package)),Package.Length,props));}public Task<byte[]?>ReadPackageAsync(string id,CancellationToken ct)=>Task.FromResult<byte[]?>(Mode=="package"?[1,2]:Package);public bool PreparedRevisionExists(string revision)=>revision=="N+1";}
 private sealed class Cas(Source source):IGoogleDriveCasApi
 {public int Writes;public bool Stale;public Task<string>ReadETagAsync(string id,CancellationToken ct)=>Task.FromResult("E1");public Task WriteConditionalAsync(string id,byte[] content,IReadOnlyDictionary<string,string> p,string etag,CancellationToken ct){Writes++;if(Stale)throw new GoogleDriveApiException(SaveSyncErrorCode.Conflict,"stale",HttpStatusCode.PreconditionFailed);source.State=JsonSerializer.Deserialize<PreCasState>(content)!;return Task.CompletedTask;}public Task<GoogleDriveItem>EnsureStateSlotAsync(string a,IReadOnlyDictionary<string,string>b,CancellationToken c)=>throw new NotSupportedException();}
}
