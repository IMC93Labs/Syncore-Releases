using System.ComponentModel;
using System.Diagnostics;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class StandardUacLaunchTests
{
    [Fact] public void Error740RequestsUacOnlyForTheSameGame()
    {
        var calls=new List<ProcessStartInfo>();
        using var host=Process.GetCurrentProcess();
        var runtime=new RealProcessRuntime(startProcess:info=>
        {calls.Add(info);if(calls.Count==1)throw new Win32Exception(740);return host;});
        var result=runtime.Start(@"C:\Games\Title\Launcher.exe","--story \"same scene\"",@"C:\Games\Title");
        Assert.Equal(host.Id,result.ProcessId);
        Assert.Equal(2,calls.Count);Assert.False(calls[0].UseShellExecute);
        Assert.True(calls[1].UseShellExecute);Assert.Equal("runas",calls[1].Verb);
        Assert.Equal(calls[0].FileName,calls[1].FileName);
        Assert.Equal(calls[0].Arguments,calls[1].Arguments);
        Assert.Equal(calls[0].WorkingDirectory,calls[1].WorkingDirectory);
        Assert.NotEqual(Environment.ProcessPath,calls[1].FileName);
    }

    [Fact] public void OrdinaryLaunchDoesNotRequestElevation()
    {
        var calls=new List<ProcessStartInfo>();using var host=Process.GetCurrentProcess();
        new RealProcessRuntime(startProcess:info=>{calls.Add(info);return host;}).Start("game.exe",null,".");
        var call=Assert.Single(calls);Assert.False(call.UseShellExecute);Assert.Empty(call.Verb);
    }

    [Theory] [InlineData(5)] [InlineData(2)] [InlineData(1223)]
    public void OtherErrorsNeverRequestElevation(int error)
    {
        var count=0;var runtime=new RealProcessRuntime(startProcess:_=>{count++;throw new Win32Exception(error);});
        Assert.Equal(error,Assert.Throws<Win32Exception>(()=>runtime.Start("game.exe",null,".")).NativeErrorCode);
        Assert.Equal(1,count);
    }

    [Fact] public void CancelledUacIsNotRetried()
    {
        var count=0;var runtime=new RealProcessRuntime(startProcess:_=>{throw new Win32Exception(++count==1?740:1223);});
        Assert.Equal(1223,Assert.Throws<Win32Exception>(()=>runtime.Start("game.exe",null,".")).NativeErrorCode);
        Assert.Equal(2,count);
    }

    [Fact] public void RequiredEnvironmentIsNeverDiscardedForShellElevation()
    {
        ProcessStartInfo? captured=null;
        var runtime=new RealProcessRuntime(_=>new Dictionary<string,string>{{"SYNCORE_TEST_SESSION","required"}},info=>
            {captured=info;throw new Win32Exception(740);});
        Assert.Equal(740,Assert.Throws<Win32Exception>(()=>runtime.Start("game.exe",null,".")).NativeErrorCode);
        Assert.NotNull(captured);Assert.False(captured.UseShellExecute);
        Assert.Equal("required",captured.Environment["SYNCORE_TEST_SESSION"]);
    }

    [Fact] public void ShellDocumentsAreNotAutomaticallyElevated()
    {
        var count=0;var runtime=new RealProcessRuntime(startProcess:_=>{count++;throw new Win32Exception(740);});
        Assert.Throws<Win32Exception>(()=>runtime.Start("game.lnk",null,"."));Assert.Equal(1,count);
    }

    [Fact] public void ProcessIdentityUsesActualExecutableAndStartTime()
    {
        using var host=Process.GetCurrentProcess();var snapshot=new RealProcessRuntime().TryGet(host.Id);
        Assert.NotNull(snapshot);Assert.Equal(Environment.ProcessPath,snapshot.ExecutablePath,ignoreCase:true);
        Assert.True(Math.Abs((snapshot.StartUtc-host.StartTime).TotalSeconds)<1);
    }
}
