using SynCore.Infrastructure;

namespace SynCore.App.Services;

internal sealed class CloudPowerLifecycleParticipant(CloudAgentHost cloud):ISystemPowerLifecycleParticipant
{
    public int SuspendOrder=>50;
    public int ResumeOrder=>200;

    public Task PrepareForSuspendAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();RuntimeLifecycleDiagnostics.Write("PowerLifecycle","cloud prepare suspend; queue quiesced");cloud.PrepareForSystemSuspend();return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();cloud.ResumeAfterSystemSuspend();RuntimeLifecycleDiagnostics.Write("PowerLifecycle","cloud resume; reconciliation rearmed");return Task.CompletedTask;
    }
}
