namespace SynCore.App.Services;

internal interface IControllerPowerLifecycleTarget
{
    void PrepareForSystemSuspend();
    void RevalidateAfterSystemResume();
}

internal sealed class ControllerPowerLifecycleParticipant(IGamepadInputProvider gamepad):ISystemPowerLifecycleParticipant
{
    public int SuspendOrder=>100;
    public int ResumeOrder=>100;

    public Task PrepareForSuspendAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();ControllerRuntimeDiagnostics.Write("PowerLifecycle","controller preparing suspend");
        if(gamepad is IControllerPowerLifecycleTarget target)target.PrepareForSystemSuspend();
        ControllerRuntimeDiagnostics.Write("PowerLifecycle","controller suspended/prepared");return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();ControllerRuntimeDiagnostics.Write("PowerLifecycle","controller resume started");
        if(gamepad is IControllerPowerLifecycleTarget target)target.RevalidateAfterSystemResume();
        ControllerRuntimeDiagnostics.Write("PowerLifecycle",gamepad.IsConnected?"controller revalidation requested; hardware available":"controller revalidation requested; hardware unavailable yet");return Task.CompletedTask;
    }
}
