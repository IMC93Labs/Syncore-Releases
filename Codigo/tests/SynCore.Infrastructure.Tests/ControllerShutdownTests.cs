using System.Diagnostics;
using System.Reflection;
using SynCore.App.Services;
using SynCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerShutdownTests
{
    [Fact]
    public void ResidentHostShutdownCompletesWithBlockedUiSynchronizationContext()
    {
        using var process=Process.Start(new ProcessStartInfo("cmd.exe","/c ping -n 2 127.0.0.1 > nul"){UseShellExecute=false,CreateNoWindow=true})!;
        using var activate=new EventWaitHandle(false,EventResetMode.AutoReset);using var activated=new EventWaitHandle(false,EventResetMode.AutoReset);using var deactivate=new EventWaitHandle(false,EventResetMode.AutoReset);using var deactivated=new EventWaitHandle(false,EventResetMode.AutoReset);using var stop=new EventWaitHandle(false,EventResetMode.ManualReset);using var guide=new EventWaitHandle(false,EventResetMode.AutoReset);using var quick=new EventWaitHandle(false,EventResetMode.AutoReset);
        var session=new WindowsControllerVirtualizationSession(new AppPaths(true,Path.Combine(Path.GetTempPath(),"gsh-shutdown-test")),NullLogger<WindowsControllerVirtualizationSession>.Instance);
        var hostType=typeof(WindowsControllerVirtualizationSession).GetNestedType("HostHelper",BindingFlags.NonPublic)!;
        var host=Activator.CreateInstance(hostType,process,activate,activated,deactivate,deactivated,stop,Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".status"),Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".missing"),guide,quick)!;
        typeof(WindowsControllerVirtualizationSession).GetField("host",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(session,host);
        Exception? error=null;
        var thread=new Thread(()=>{SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());try{session.Dispose();}catch(Exception ex){error=ex;}}){IsBackground=true};
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)),"Shutdown quedó bloqueado esperando una continuación del contexto UI.");
        Assert.Null(error);
    }
}
