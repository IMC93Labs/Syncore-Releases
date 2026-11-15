using SynCore.ControllerVirtualization.Shared;

namespace SynCore.ControllerBroker;

internal sealed record DeviceJournal(Guid SessionId,int OwnerPid,long OwnerStartTicks,string[] InstanceIds,bool Completed,int WorkerPid=0,long WorkerStartTicks=0,string[]? BeforeInstances=null)
{
    // Persisted before creation: also recovers a worker crash before its ready message.
    internal string[] RecoveryInstances(string[] current)=>BeforeInstances is null?InstanceIds:
        InstanceIds.Union(current.Where(ControllerVirtualizationPrivilegePolicy.IsFixedXbox360Instance).Except(BeforeInstances,StringComparer.OrdinalIgnoreCase),StringComparer.OrdinalIgnoreCase).ToArray();
}
