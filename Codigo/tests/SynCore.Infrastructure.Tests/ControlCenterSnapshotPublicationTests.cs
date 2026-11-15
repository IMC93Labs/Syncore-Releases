using System.Text.Json;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ControlCenterSnapshotPublicationTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-cc-snapshot-"+Guid.NewGuid().ToString("N"));
    public ControlCenterSnapshotPublicationTests()=>Directory.CreateDirectory(root);
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    [Fact]public void ReaderDenyingDeleteReproducesMoveFailureButCannotCrashPublisherAndNextTickRecovers()
    {
        var file=Path.Combine(root,"quick.json");File.WriteAllText(file,"{\"Version\":1}");
        using(var reader=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var oldTemporary=file+".old.tmp";File.WriteAllText(oldTemporary,"{}");
            var failure=Record.Exception(()=>File.Move(oldTemporary,file,true));Assert.True(failure is IOException or UnauthorizedAccessException);File.Delete(oldTemporary);
            Assert.False(WindowsControllerVirtualizationSession.TryPublishSnapshot(file,new{Version=2},out var error));Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.Equal("{\"Version\":1}",File.ReadAllText(file));Assert.Empty(Directory.GetFiles(root,"*.tmp"));
        }
        Assert.True(WindowsControllerVirtualizationSession.TryPublishSnapshot(file,new{Version=2},out var next));Assert.Null(next);
        Assert.Equal(2,JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("Version").GetInt32());
    }
    [Fact]public void PersistentReadOnlyTargetIsNotOverwrittenAndFailureRemainsObservable()
    {
        var file=Path.Combine(root,"controllers.json");File.WriteAllText(file,"[]");File.SetAttributes(file,FileAttributes.ReadOnly);
        try{Assert.False(WindowsControllerVirtualizationSession.TryPublishSnapshot(file,new[]{"controller"},out var error));Assert.IsType<UnauthorizedAccessException>(error);Assert.Equal("[]",File.ReadAllText(file));Assert.Empty(Directory.GetFiles(root,"*.tmp"));}
        finally{File.SetAttributes(file,FileAttributes.Normal);}
    }
    [Fact]public async Task ConcurrentSnapshotsAlwaysRemainWholeAndNeverShareATemporaryFile()
    {
        var file=Path.Combine(root,"quick.json");var payload=new string('X',2048);
        await Task.WhenAll(Enumerable.Range(0,64).Select(index=>Task.Run(()=>WindowsControllerVirtualizationSession.TryPublishSnapshot(file,new{Version=index,Payload=payload},out _))));
        using var json=JsonDocument.Parse(File.ReadAllText(file));Assert.Equal(payload,json.RootElement.GetProperty("Payload").GetString());Assert.InRange(json.RootElement.GetProperty("Version").GetInt32(),0,63);Assert.Empty(Directory.GetFiles(root,"*.tmp"));
    }
}
