using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GoogleDriveConcurrencyT1Tests
{
    [Fact]
    public async Task StructureCacheSupportsTwentyConcurrentReadWriteRemoveCycles()
    {
        var store=new GoogleDriveImmutableCloudStore(null!,null!,null!,null!);
        var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.Instance|BindingFlags.NonPublic)!;
        Assert.Equal(typeof(ConcurrentDictionary<,>),field.FieldType.GetGenericTypeDefinition());
        var cache=(IDictionary)field.GetValue(store)!;
        var structureType=field.FieldType.GetGenericArguments()[1];
        var structure=Activator.CreateInstance(structureType,"data","state","commits","recovery","saves")!;
        var failures=new ConcurrentQueue<Exception>();

        for(var cycle=0;cycle<20;cycle++)
        {
            var keys=Enumerable.Range(0,8).Select(_=>Guid.NewGuid()).ToArray();
            await Task.WhenAll(Enumerable.Range(0,16).Select(worker=>Task.Run(()=>
            {
                try
                {
                    for(var index=0;index<200;index++)
                    {
                        var key=keys[(worker+index)%keys.Length];
                        cache[key]=structure;
                        _=cache[key];
                        cache.Remove(key);
                    }
                }
                catch(Exception ex){failures.Enqueue(ex);}
            })));
        }

        Assert.Empty(failures);
    }
}
