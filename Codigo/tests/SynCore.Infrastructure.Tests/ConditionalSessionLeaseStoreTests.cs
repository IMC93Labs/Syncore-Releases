using System.Reflection;
using System.Net;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConditionalSessionLeaseStoreTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GoogleCasCompletesExactLeaseInPlaceAndConfirmsLostAcknowledgement(bool loseAcknowledgement)
    {
        var f=await Create();f.Proxy.LoseAcknowledgement=loseAcknowledgement;
        Assert.True(await f.Store.TryCompleteLeaseAsync(f.Lease,"published-B"));
        var completed=(await f.Store.ReadLeaseAsync(f.Game))!;
        Assert.Equal("Completed",completed.State);Assert.Equal("published-B",completed.BaseCommitId);Assert.Equal(f.Lease.SessionId,completed.SessionId);Assert.Equal(f.Lease.StartedUtc,completed.StartedUtc);
        Assert.Equal(1,f.Proxy.Writes);Assert.Single(f.Api.Items,item=>item.AppProperties.GetValueOrDefault("gshType")=="session-lease");
        Assert.False(await f.Store.TryCompleteLeaseAsync(f.Lease,"published-B"));Assert.Equal(1,f.Proxy.Writes);
    }

    [Fact]
    public async Task GoogleCasDoesNotRefreshRevisionAfterAnotherPcWins()
    {
        var f=await Create();var foreign=Clone(f.Lease);foreign.SessionId=Guid.NewGuid();foreign.DeviceId=Guid.NewGuid();
        f.Proxy.BeforeWrite=()=>f.Store.WriteLeaseAsync(foreign);
        Assert.False(await f.Store.TryCompleteLeaseAsync(f.Lease,"published-B"));
        Assert.Equal(JsonSerializer.Serialize(foreign),JsonSerializer.Serialize(await f.Store.ReadLeaseAsync(f.Game)));Assert.Equal(1,f.Proxy.Writes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("W/\"weak\"")]
    public async Task GoogleCasRefusesMissingOrWeakRevisionBeforeWriting(string etag)
    {
        var f=await Create();f.Proxy.OverrideEtag=etag;
        Assert.False(await f.Store.TryCompleteLeaseAsync(f.Lease,"published-B"));Assert.Equal(0,f.Proxy.Writes);Assert.Equal("Playing",(await f.Store.ReadLeaseAsync(f.Game))!.State);
    }

    [Fact]
    public async Task GoogleStoreWithoutCasNeverFallsBackToUnconditionalLeaseWrite()
    {
        var api=new FakeGoogleDriveApi();var game=Guid.NewGuid();var store=CloudCasReproductionTests.Store(api,game);var lease=Lease(game);await store.WriteLeaseAsync(lease);
        Assert.False(await store.TryCompleteLeaseAsync(lease,"B"));Assert.Equal("Playing",(await store.ReadLeaseAsync(game))!.State);Assert.Single(api.Items);
    }

    [Theory]
    [InlineData("session")]
    [InlineData("device")]
    [InlineData("body")]
    [InlineData("parent")]
    public async Task GoogleCasRejectsChangedIdentityWithoutWriting(string change)
    {
        var f=await Create();var item=Assert.Single(f.Api.Items);
        if(change=="parent")await f.Api.MoveAsync(item.Id,"foreign-parent",item.Name,item.AppProperties);
        else
        {
            var changed=Clone(f.Lease);if(change=="session")changed.SessionId=Guid.NewGuid();else if(change=="device")changed.DeviceId=Guid.NewGuid();else changed.ExpiresUtc=changed.ExpiresUtc.AddSeconds(1);
            await f.Store.WriteLeaseAsync(changed);
        }
        Assert.False(await f.Store.TryCompleteLeaseAsync(f.Lease,"B"));Assert.Equal(0,f.Proxy.Writes);
    }

    private static SessionLease Lease(Guid game)=>new(){GameId=game,SaveSetId=CloudIdentity.SaveSetId(game),DeviceId=Guid.NewGuid(),SessionId=Guid.NewGuid(),BaseCommitId="A",StartedUtc=DateTimeOffset.UtcNow,ExpiresUtc=DateTimeOffset.UtcNow.AddMinutes(3)};
    private static SessionLease Clone(SessionLease value)=>JsonSerializer.Deserialize<SessionLease>(JsonSerializer.Serialize(value))!;
    private static async Task<(FakeGoogleDriveApi Api,GoogleDriveImmutableCloudStore Store,LeaseApiProxy Proxy,SessionLease Lease,Guid Game)> Create()
    {
        var api=new FakeGoogleDriveApi();var game=Guid.NewGuid();var wrapped=DispatchProxy.Create<ITestApi,LeaseApiProxy>();var proxy=(LeaseApiProxy)(object)wrapped;proxy.Inner=api;var store=CloudCasReproductionTests.Store(wrapped,game);var lease=Lease(game);await store.WriteLeaseAsync(lease);return(api,store,proxy,lease,game);
    }
    public interface ITestApi:IGoogleDriveApi,IGoogleDriveCasApi{}
    public class LeaseApiProxy:DispatchProxy
    {
        public IGoogleDriveApi Inner=null!;public Func<Task>? BeforeWrite;public bool LoseAcknowledgement;public string? OverrideEtag;public int Writes;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IGoogleDriveCasApi.ReadETagAsync))return ReadEtag((string)args![0]!, (CancellationToken)args[1]!);
            if(method.Name==nameof(IGoogleDriveCasApi.WriteConditionalAsync))return Write(args!);
            if(method.Name==nameof(IGoogleDriveCasApi.EnsureStateSlotAsync))throw new NotSupportedException();
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
        private async Task<string> ReadEtag(string id,CancellationToken ct)=>OverrideEtag??(await Inner.GetAsync(id,ct))!.ETag!;
        private async Task Write(object?[] args)
        {
            Writes++;var before=BeforeWrite;BeforeWrite=null;if(before is not null)await before();var id=(string)args[0]!;var content=(byte[])args[1]!;var properties=(IReadOnlyDictionary<string,string>)args[2]!;var etag=(string)args[3]!;var ct=(CancellationToken)args[4]!;
            if((await Inner.GetAsync(id,ct))!.ETag!=etag)throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"Synthetic CAS conflict",HttpStatusCode.PreconditionFailed);
            await Inner.UpdateContentAsync(id,content,"application/json",etag,ct);await Inner.UpdateMetadataAsync(id,properties,ct);
            if(LoseAcknowledgement){LoseAcknowledgement=false;throw new HttpRequestException("Synthetic lost acknowledgement after CAS applied");}
        }
    }
}
