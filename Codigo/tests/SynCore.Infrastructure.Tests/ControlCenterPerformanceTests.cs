using System.Diagnostics;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ControlCenterPerformanceTests
{
    [Theory][InlineData(0,ProcessPriorityClass.Normal)][InlineData(1,ProcessPriorityClass.AboveNormal)][InlineData(2,ProcessPriorityClass.BelowNormal)][InlineData(3,ProcessPriorityClass.High)][InlineData(4,ProcessPriorityClass.Idle)]
    public async Task AdmittedPrioritiesHaveRealReadbackAndRestore(int choice,ProcessPriorityClass expected)
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");var backend=new Backend();var original=backend.Value;var service=new ControlCenterPerformance(backend,path);var start=DateTimeOffset.UtcNow;
        try{await service.ApplyAsync("game-priority",choice,42,start);Assert.Equal(expected,backend.Value);Assert.Equal(choice,service.Selection(42,start).Priority);await service.RefreshAsync(null,null);Assert.Equal(original,backend.Value);}finally{File.Delete(path);}
    }
    [Fact]public async Task ReadsActualSettingsWithoutLeaseAndTracksExternalChanges()
    {
        var backend=new Backend{Power=ControlCenterPerformance.Balanced,Value=ProcessPriorityClass.High};var service=new ControlCenterPerformance(backend,Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json"));var start=DateTimeOffset.UtcNow;
        await service.RefreshAsync(42,start);Assert.Equal((0,3),service.Selection(42,start));Assert.Equal("Alta",service.Labels(42,start).Priority);
        backend.Power=ControlCenterPerformance.Performance;backend.Value=ProcessPriorityClass.Normal;
        await service.RefreshAsync(42,start);Assert.Equal((1,0),service.Selection(42,start));
        await service.RefreshAsync(null,null);Assert.Equal((1,-1),service.Selection(null,null));
    }
    [Fact]public async Task AppliedPriorityRemainsVisibleAndRestoresItsActualOriginal()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");var backend=new Backend{Power=ControlCenterPerformance.Balanced};var service=new ControlCenterPerformance(backend,path);var start=DateTimeOffset.UtcNow;
        try{await service.ApplyAsync("game-priority",1,42,start);await service.RefreshAsync(42,start);Assert.Equal(1,service.Selection(42,start).Priority);await service.RefreshAsync(null,null);Assert.Equal(ProcessPriorityClass.BelowNormal,backend.Value);Assert.False(File.Exists(path));}finally{File.Delete(path);}
    }
    [Fact]public async Task RealWindowsPowerProfilesApplyAndRestoreWhenRequested()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_TEST_LIVE_POWER")!="1")return;
        using var process=Process.Start(new ProcessStartInfo("cmd.exe","/c pause"){CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true})!;
        var backend=new WindowsControlCenterPerformance();var original=backend.PowerScheme();var start=new DateTimeOffset(process.StartTime.ToUniversalTime());var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");var service=new ControlCenterPerformance(backend,path);
        try{await service.ApplyAsync("system-profile",0,process.Id,start);Assert.Equal(ControlCenterPerformance.Balanced,backend.PowerScheme());await service.ApplyAsync("system-profile",1,process.Id,start);Assert.Equal(ControlCenterPerformance.Performance,backend.PowerScheme());await service.RefreshAsync(null,null,true);Assert.Equal(original,backend.PowerScheme());Assert.False(File.Exists(path));}
        finally{backend.PowerScheme(original);File.Delete(path);process.StandardInput.WriteLine();process.WaitForExit(3000);}
    }
    private sealed class Backend:IControlCenterPerformanceBackend
    {
        public bool Writable=true;public bool CanSetPriority(int pid,DateTimeOffset start)=>Writable;
        public bool DenyPriority;public Guid Power=Guid.NewGuid();public ProcessPriorityClass? Value=ProcessPriorityClass.BelowNormal;public Guid PowerScheme()=>Power;public void PowerScheme(Guid value)=>Power=value;
        public ProcessPriorityClass? Priority(int pid,DateTimeOffset start)=>pid==42?Value:null;public void Priority(int pid,DateTimeOffset start,ProcessPriorityClass value){if(DenyPriority)throw new System.ComponentModel.Win32Exception(5);Value=value;}
    }
    [Fact]public async Task ReadOnlyProcessIsReadableAndDoesNotCreateFalseRecoveryJournal()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");var backend=new Backend{Writable=false};var service=new ControlCenterPerformance(backend,path);var start=DateTimeOffset.UtcNow;
        await service.RefreshAsync(42,start);Assert.Equal("Por debajo de normal",service.Labels(42,start).Priority);Assert.False(service.PriorityWritable(42,start));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ApplyAsync("game-priority",1,42,start));Assert.False(File.Exists(path));
        await service.ApplyAsync("system-profile",0,42,start);await service.RefreshAsync(null,null);Assert.False(File.Exists(path));
    }
    [Fact]public async Task RealProtectedGameUsesLimitedQueryWithoutRestorationErrors()
    {
        if(!int.TryParse(Environment.GetEnvironmentVariable("SYNCORE_TEST_GAME_PID"),out var pid))return;
        using var process=Process.GetProcessById(pid);var start=new DateTimeOffset(process.StartTime.ToUniversalTime());var backend=new WindowsControlCenterPerformance();
        Assert.NotNull(backend.Priority(pid,start));Assert.False(backend.CanSetPriority(pid,start));
        var service=new ControlCenterPerformance(backend,Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json"));
        await service.RefreshAsync(pid,start);Assert.NotEqual("Sin lectura disponible",service.Labels(pid,start).Priority);await service.RefreshAsync(null,null);
    }
    [Fact]public async Task JournalRestoresBothSettingsAfterRestartAndKeepsExternalChanges()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");var backend=new Backend();var original=backend.Power;var start=DateTimeOffset.UtcNow;
        try{var service=new ControlCenterPerformance(backend,path);await service.ApplyAsync("system-profile",1,42,start);await service.ApplyAsync("game-priority",1,42,start);Assert.Equal(ControlCenterPerformance.Performance,backend.Power);Assert.Equal(ProcessPriorityClass.AboveNormal,backend.Value);Assert.True(File.Exists(path));
        var recovered=new ControlCenterPerformance(backend,path);await recovered.RefreshAsync(null,null);Assert.Equal(original,backend.Power);Assert.Equal(ProcessPriorityClass.BelowNormal,backend.Value);Assert.False(File.Exists(path));
        await recovered.ApplyAsync("system-profile",0,42,start);var external=Guid.NewGuid();backend.Power=external;await recovered.RefreshAsync(null,null);Assert.Equal(external,backend.Power);
        }finally{File.Delete(path);}
    }
    [Fact]public async Task MissingOrReusedProcessAndRealtimeAreNotModified()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");var backend=new Backend();var service=new ControlCenterPerformance(backend,path);var start=DateTimeOffset.UtcNow;
        try{await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ApplyAsync("game-priority",1,43,start));backend.Value=ProcessPriorityClass.RealTime;await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ApplyAsync("game-priority",1,42,start));Assert.False(File.Exists(path));}finally{File.Delete(path);}
    }
    [Fact]public async Task DeniedBackendNeverReportsRequestedPriorityAsApplied()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");var backend=new Backend{DenyPriority=true};var service=new ControlCenterPerformance(backend,path);var start=DateTimeOffset.UtcNow;
        try{await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(()=>service.ApplyAsync("game-priority",1,42,start));Assert.Equal((-1,-1),service.Selection(42,start));Assert.Equal(ProcessPriorityClass.BelowNormal,backend.Value);Assert.False(File.Exists(path));}
        finally{File.Delete(path);}
    }
    [Fact]public void WindowsPriorityUsesPidAndStartAndRestoresAnIsolatedProcess()
    {
        using var process=Process.Start(new ProcessStartInfo("cmd.exe","/c pause"){CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true})!;
        var backend=new WindowsControlCenterPerformance();var start=new DateTimeOffset(process.StartTime.ToUniversalTime());var original=backend.Priority(process.Id,start);
        try{Assert.Null(backend.Priority(process.Id,start.AddMinutes(-1)));backend.Priority(process.Id,start,ProcessPriorityClass.AboveNormal);Assert.Equal(ProcessPriorityClass.AboveNormal,backend.Priority(process.Id,start));backend.Priority(process.Id,start,ProcessPriorityClass.Normal);Assert.Equal(ProcessPriorityClass.Normal,backend.Priority(process.Id,start));}
        finally{if(original.HasValue)backend.Priority(process.Id,start,original.Value);process.StandardInput.WriteLine();process.WaitForExit(3000);}
    }
}
