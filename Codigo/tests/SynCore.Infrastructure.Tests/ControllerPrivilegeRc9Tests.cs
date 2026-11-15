using SynCore.ControllerVirtualization.Shared;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerPrivilegeRc9Tests
{
    [Theory]
    [InlineData(ControllerPrivilegeOperation.Presence,false)]
    [InlineData(ControllerPrivilegeOperation.Forwarding,false)]
    [InlineData(ControllerPrivilegeOperation.Rumble,false)]
    [InlineData(ControllerPrivilegeOperation.HidHideConfiguration,false)]
    [InlineData(ControllerPrivilegeOperation.CreateVirtualDevice,true)]
    [InlineData(ControllerPrivilegeOperation.RemoveVirtualDevice,true)]
    [InlineData(ControllerPrivilegeOperation.PnpRecovery,true)]
    public void InstalledDriverDoesNotRemovePnPPrivilegeRequirement(ControllerPrivilegeOperation operation,bool privileged)=>Assert.Equal(privileged,ControllerVirtualizationPrivilegePolicy.RequiresAdministrator(operation));

    [Theory]
    [InlineData("SynCore.ControllerVirtualization.exe")]
    [InlineData("dotnet.exe")]
    public void ActualRuntimeStartDecisionNeverUsesElevation(string executable)
    {
        for(int game=0;game<3;game++)
        {
            var start=ControllerVirtualizationPrivilegePolicy.RuntimeStart(executable,"C:\\Synthetic");
            Assert.Equal(executable,start.FileName);Assert.False(start.UseShellExecute);Assert.Empty(start.Verb);Assert.True(start.CreateNoWindow);Assert.Equal("C:\\Synthetic",start.WorkingDirectory);
        }
    }
    [Fact]public void UnknownPrivilegeOperationIsRejected()=>Assert.Throws<ArgumentOutOfRangeException>(()=>ControllerVirtualizationPrivilegePolicy.RequiresAdministrator((ControllerPrivilegeOperation)int.MaxValue));
    [Theory]
    [InlineData(@"ROOT\VID_045E&PID_028E&IG_00\0000",true)]
    [InlineData(@"SWD\HIDMAESTRO\synthetic_0000",true)]
    [InlineData(@"HID\VID_045E&PID_028E&IG_00\synthetic",true)]
    [InlineData(@"hid\vid_045e&pid_028e&ig_00\synthetic",true)]
    [InlineData(@"USB\VID_045E&PID_028E\physical",false)]
    [InlineData(@"HID\VID_045E&PID_0B20&IG_00\physical",false)]
    [InlineData(@"ROOT\OTHER\0000",false)]
    [InlineData(@"C:\arbitrary.exe",false)]
    public void RecoveryAcceptsOnlyFixedProfileNodesFromProtectedJournal(string instance,bool allowed)=>Assert.Equal(allowed,ControllerVirtualizationPrivilegePolicy.IsFixedXbox360Instance(instance));
}
