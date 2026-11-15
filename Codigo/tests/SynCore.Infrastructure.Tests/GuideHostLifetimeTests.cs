using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GuideHostLifetimeTests
{
    [Fact] public async Task ReturnWaitsForTheActualDeactivateAcknowledgementAndRollbackJournal()
    {
        using var child=Process.Start(new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true,ArgumentList={"-NoProfile","-NonInteractive","-Command","[Threading.Thread]::Sleep(60000)"}})!;
        var root=Path.Combine(Path.GetTempPath(),"guide-return-"+Guid.NewGuid());Directory.CreateDirectory(root);
        var status=Path.Combine(root,"status.json");var journal=Path.Combine(root,"rollback.json");
        File.WriteAllText(status,"{\"Ready\":true,\"Message\":\"test\",\"State\":\"VirtualizationActive\"}");File.WriteAllText(journal,"{\"Completed\":false}");
        using var session=new WindowsControllerVirtualizationSession(new AppPaths(true,explicitDataRoot:root),NullLogger<WindowsControllerVirtualizationSession>.Instance);
        var events=Enumerable.Range(0,7).Select(_=>new EventWaitHandle(false,EventResetMode.AutoReset)).ToArray();
        var helperType=typeof(WindowsControllerVirtualizationSession).GetNestedType("HostHelper",BindingFlags.NonPublic)!;
        var helper=Activator.CreateInstance(helperType,child,events[0],events[1],events[2],events[3],events[4],status,journal,events[5],events[6]);
        typeof(WindowsControllerVirtualizationSession).GetField("host",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(session,helper);
        try
        {
            var prepare=session.PrepareAsync(Guid.NewGuid());Assert.True(await Task.Run(()=>events[0].WaitOne(3000)));events[1].Set();Assert.True((await prepare).Active);
            var returned=session.WaitForBackendRestoredAsync();Assert.False(returned.IsCompleted);
            var stop=session.StopAsync("GameEndedConfirmed:Completed");Assert.True(await Task.Run(()=>events[2].WaitOne(3000)));Assert.False(returned.IsCompleted);
            events[3].Set();await Task.Delay(120);Assert.False(returned.IsCompleted);
            File.WriteAllText(journal,"{\"Completed\":true}");await stop.WaitAsync(TimeSpan.FromSeconds(3));await returned.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(ControllerHostLifecycleState.HostReady,session.HostState);Assert.False(child.HasExited);Assert.False(events[4].WaitOne(0));
        }
        finally{if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}}
    }

    [Fact] public async Task LeavingConsoleKeepsTheActualHostAndDoesNotSignalStop()
    {
        using var child=Process.Start(new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true,ArgumentList={"-NoProfile","-NonInteractive","-Command","[Threading.Thread]::Sleep(60000)"}})!;
        var paths=new AppPaths(true,explicitDataRoot:Path.Combine(Path.GetTempPath(),"guide-host-"+Guid.NewGuid()));
        using var session=new WindowsControllerVirtualizationSession(paths,NullLogger<WindowsControllerVirtualizationSession>.Instance);
        var events=Enumerable.Range(0,7).Select(_=>new EventWaitHandle(false,EventResetMode.AutoReset)).ToArray();
        var helperType=typeof(WindowsControllerVirtualizationSession).GetNestedType("HostHelper",BindingFlags.NonPublic)!;
        var helper=Activator.CreateInstance(helperType,child,events[0],events[1],events[2],events[3],events[4],"unused-status","unused-journal",events[5],events[6]);
        typeof(WindowsControllerVirtualizationSession).GetField("host",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(session,helper);
        try
        {
            await session.ReleaseHostReadyAsync();
            Assert.False(events[4].WaitOne(0));Assert.False(child.HasExited);Assert.Equal(ControllerHostLifecycleState.HostReady,session.HostState);
            await session.ReleaseHostReadyAsync();Assert.False(events[4].WaitOne(0));Assert.False(child.HasExited);
        }
        finally{if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}}
    }
}
