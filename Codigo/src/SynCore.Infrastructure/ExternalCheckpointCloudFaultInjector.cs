using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

/// <summary>Deterministic process-boundary checkpoint for isolated chaos harnesses only.</summary>
public sealed class ExternalCheckpointCloudFaultInjector(string checkpointDirectory,CloudFaultPoint target):ICloudFaultInjector
{
    public async Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default)
    {
        if(point!=target)return;Directory.CreateDirectory(checkpointDirectory);var reached=Path.Combine(checkpointDirectory,"reached.json");var temp=reached+".tmp";var release=Path.Combine(checkpointDirectory,"release");
        await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(new{Point=point.ToString(),OperationId=operationId,ProcessId=Environment.ProcessId,ReachedUtc=DateTimeOffset.UtcNow}),ct);using(var stream=new FileStream(temp,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){await stream.FlushAsync(ct);stream.Flush(true);}File.Move(temp,reached,true);
        while(!File.Exists(release)){ct.ThrowIfCancellationRequested();await Task.Delay(25,ct);}
    }

    public static ICloudFaultInjector CreateForIsolatedProcess(AppPaths paths)
    {
        var point=Environment.GetEnvironmentVariable("GSH_CLOUD_FAULT_PAUSE");var directory=Environment.GetEnvironmentVariable("GSH_CLOUD_FAULT_DIRECTORY");
        return paths.IsIsolatedTestMode&&!string.IsNullOrWhiteSpace(directory)&&Enum.TryParse<CloudFaultPoint>(point,true,out var target)?new ExternalCheckpointCloudFaultInjector(directory,target):new NoCloudFaultInjector();
    }
}
