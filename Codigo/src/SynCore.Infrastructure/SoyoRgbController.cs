namespace SynCore.Infrastructure;

// Independently encoded from observed HID reports in the SOYO build. No OpenRGB code/binary dependency.
// Optional backend, restricted to the examined board and HID collection.
public enum SoyoRgbEffect : byte
{
    Off = 0x10,
    Static = 0x11,
    Breathing = 0x12,
    Cycling = 0x14,
    Random = 0x15,
    Rainbow = 0x1A,
    // Manufacturer effect modes, decoded statically; geometry still needs physical confirmation.
    Wave = 0x17,
    Spring = 0x18,
    Water = 0x19
}

public sealed record SoyoRgbFrame(SoyoRgbEffect Effect, byte Red, byte Green, byte Blue,
    byte Brightness = 96, byte Speed = 128);

public interface IRgbReportWriter
{
    ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken cancellationToken);
}

public static class SoyoRgbDevicePolicy
{
    // VID/PID is shared by unrelated boards: also require the examined DMI model and HID collection.
    public static bool Matches(string board, string product, ushort vendor, ushort device,
        ushort usagePage, ushort usage, ushort reportLength)
        => board.Trim().Equals("SOYO SY-Eternal B650 ITX", StringComparison.OrdinalIgnoreCase)
           && product.Equals("LED Dongle", StringComparison.Ordinal)
           && vendor == 0x0416 && device == 0x0125 && usagePage == 1 && usage == 0 && reportLength == 8;
}

public sealed class SoyoRgbController
{
    private readonly IRgbReportWriter writer;
    private readonly byte channel;
    private readonly SemaphoreSlim gate = new(1, 1);

    public SoyoRgbController(IRgbReportWriter writer, byte channel)
    {
        this.writer = writer ?? throw new ArgumentNullException(nameof(writer));
        if (channel is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channel));
        this.channel = channel;
    }

    public static byte[] Encode(byte channel, SoyoRgbFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (channel is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channel));
        if (!Enum.IsDefined(frame.Effect)) throw new ArgumentOutOfRangeException(nameof(frame));
        // Restore the initial sender: preserve colour, brightness and speed for every mode.
        return [3, channel, (byte)frame.Effect, frame.Red, frame.Green, frame.Blue,
            frame.Brightness, (byte)(255 - frame.Speed)];
    }

    public async Task ApplyAsync(SoyoRgbFrame frame, CancellationToken cancellationToken = default)
    {
        var report = Encode(channel, frame);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // One bounded write, no retry: an interrupted HID write may already have reached the controller.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await writer.WriteAsync(report, timeout.Token).ConfigureAwait(false);
            // The original controller spaces writes by 10 ms; do not block the UI thread.
            await Task.Delay(10, timeout.Token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
