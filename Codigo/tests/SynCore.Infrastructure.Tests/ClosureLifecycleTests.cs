using System.Text.Json;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ClosureLifecycleTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-closure-lifecycle-"+Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public async Task ReadOnlyDiagnosticCheckpointCannotAbortAgentStartupOrShutdown(bool stopping,bool temporary)
    {
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var diagnostics=new InstanceDiagnostics(paths,"isolated","pipe","agent","ui");
        diagnostics.AgentStarted();var before=await File.ReadAllTextAsync(diagnostics.Path);
        var blocked=temporary?diagnostics.Path+".tmp":diagnostics.Path;
        if(temporary)await File.WriteAllTextAsync(blocked,"retained diagnostic evidence");
        File.SetAttributes(blocked,File.GetAttributes(blocked)|FileAttributes.ReadOnly);
        try
        {
            var error=Record.Exception(()=>{if(stopping)diagnostics.AgentStopped();else diagnostics.AgentStarted();});
            Assert.Null(error);Assert.Equal(stopping?0:1,diagnostics.Current.AgentCount);
            Assert.Equal(before,await File.ReadAllTextAsync(diagnostics.Path));
            if(temporary)Assert.Equal("retained diagnostic evidence",await File.ReadAllTextAsync(blocked));
        }
        finally{File.SetAttributes(blocked,File.GetAttributes(blocked)&~FileAttributes.ReadOnly);}
        // A later writable checkpoint converges without resetting the application.
        diagnostics.AgentStopped();
        var persisted=JsonSerializer.Deserialize<InstanceStatus>(await File.ReadAllTextAsync(diagnostics.Path));
        Assert.NotNull(persisted);Assert.Equal(0,persisted.AgentCount);Assert.Equal(0,persisted.TrayIconCount);
    }

    public void Dispose()
    {
        if(!Directory.Exists(root))return;
        foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))
            File.SetAttributes(file,File.GetAttributes(file)&~FileAttributes.ReadOnly);
        Directory.Delete(root,true);
    }
}
