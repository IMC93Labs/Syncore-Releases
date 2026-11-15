using System.Collections;
using System.Reflection;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CloudHistoryConcurrencyTests
{
    [Fact]
    public async Task ProductionHistoryIsBoundedOrderedAndRejectsWrongCommitIdentity()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-history-concurrency-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var fake=new FakeGoogleDriveApi();var game=Guid.NewGuid();var saveSet=CloudIdentity.SaveSetId(game);
            for(var i=0;i<9;i++)
            {
                var path=Path.Combine(root,$"{i}.json");
                await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new RemoteCommit{GameId=game,SaveSetId=saveSet,CommitId=$"commit-{i}",PackageId=$"package-{i}"}));
                await fake.UploadAsync(new(Guid.NewGuid(),"commits",$"{i}.json",path,"application/json",new Dictionary<string,string>{{"gshType","commit"},{"gshGame",game.ToString("N")},{"gshSaveSet",saveSet.ToString("N")},{"gshSchema","12"},{"gshCommit",$"commit-{i}"},{"gshParent","initial"},{"gshPackage",$"package-{i}"}}));
            }
            var api=DispatchProxy.Create<IGoogleDriveApi,DelayedDownloads>();var probe=(DelayedDownloads)(object)api;probe.Inner=fake;
            var store=new GoogleDriveImmutableCloudStore(api,null!,new SavePackageCodec(),new AppPaths(false,root));
            var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
            ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],new object[]{"data","state","commits","recovery","saves"})!;
            var commits=await store.ListCommitsAsync(game);
            Assert.Equal(Enumerable.Range(0,9).Select(i=>$"commit-{i}"),commits.Select(c=>c.CommitId));
            Assert.InRange(probe.Maximum,2,4);Assert.Equal(0,probe.Active);
            var item=fake.Items.First(i=>i.AppProperties.GetValueOrDefault("gshCommit")=="commit-8");
            await fake.UpdateContentAsync(item.Id,JsonSerializer.SerializeToUtf8Bytes(new RemoteCommit{GameId=game,CommitId="different"}),"application/json",null);
            await Assert.ThrowsAsync<InvalidDataException>(()=>store.ListCommitsAsync(game));
            Assert.Equal(0,probe.Active);
        }
        finally{Directory.Delete(root,true);}
    }

    public class DelayedDownloads:DispatchProxy
    {
        public IGoogleDriveApi Inner=null!;
        public int Active,Maximum;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IGoogleDriveApi.DownloadAsync))return Download((string)args![0]!, (CancellationToken)args[1]!);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException e)when(e.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
        }
        private async Task<byte[]> Download(string id,CancellationToken ct)
        {
            var count=Interlocked.Increment(ref Active);
            int previous;do{previous=Maximum;if(previous>=count)break;}while(Interlocked.CompareExchange(ref Maximum,count,previous)!=previous);
            try{await Task.Delay(30,ct);Task<byte[]> download;lock(Inner){download=Inner.DownloadAsync(id,ct);}return await download;}finally{Interlocked.Decrement(ref Active);}
        }
    }
}
