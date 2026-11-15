using System.Runtime.Versioning;

namespace SynCore.Infrastructure;

[SupportedOSPlatform("windows")]
public sealed class WindowsSoyoRgbOutput : IRgbLightingOutput
{
    public Task ApplyAsync(SoyoRgbFrame frame, CancellationToken cancellationToken)
        => Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var devices = WindowsRgbHidTransport.Enumerate();
            if (devices.Count != 1) throw new InvalidOperationException("Barra SOYO no encontrada o identidad ambigua.");
            await using var transport = WindowsRgbHidTransport.Open(devices[0]);
            // Only channel 2 was confirmed to be the front strip on the examined hardware.
            await new SoyoRgbController(transport, 2).ApplyAsync(frame, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
}
