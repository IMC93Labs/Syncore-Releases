using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SynCore.Infrastructure;

public sealed record RgbHidDevice(string Path, string Product, ushort VendorId, ushort ProductId,
    ushort UsagePage, ushort Usage, ushort OutputReportLength);

[SupportedOSPlatform("windows")]
public sealed class WindowsRgbHidTransport : IRgbReportWriter, IAsyncDisposable
{
    private readonly FileStream stream;
    private readonly int reportLength;

    private WindowsRgbHidTransport(FileStream stream, int reportLength)
        => (this.stream, this.reportLength) = (stream, reportLength);

    public static string ReadBoardIdentity()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return $"{key?.GetValue("BaseBoardManufacturer")} {key?.GetValue("BaseBoardProduct")}".Trim();
    }

    public static bool IsValidatedBoardFamily(string board)
        => board.Contains("SOYO", StringComparison.OrdinalIgnoreCase)
           && board.Contains("B650", StringComparison.OrdinalIgnoreCase)
           && board.Contains("ITX", StringComparison.OrdinalIgnoreCase);

    // Query access only: enumeration sends no lighting commands and does not scan SMBus/I2C.
    public static IReadOnlyList<RgbHidDevice> Enumerate()
    {
        HidD_GetHidGuid(out var hidGuid);
        var devices = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, 0x12);
        if (devices == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var found = new List<RgbHidDevice>();
        try
        {
            for (uint index = 0; ; index++)
            {
                var info = new InterfaceData { Size = Marshal.SizeOf<InterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(devices, IntPtr.Zero, ref hidGuid, index, ref info))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == 259) break;
                    throw new Win32Exception(error);
                }
                SetupDiGetDeviceInterfaceDetail(devices, ref info, IntPtr.Zero, 0, out var needed, IntPtr.Zero);
                if (needed is < 8 or > 65536) continue;
                var buffer = Marshal.AllocHGlobal((int)needed);
                try
                {
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(devices, ref info, buffer, needed, out _, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(buffer + 4);
                    if (path is null || !path.Contains("vid_0416&pid_0125", StringComparison.OrdinalIgnoreCase)) continue;
                    using var handle = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (handle.IsInvalid) continue;
                    var attributes = new Attributes { Size = Marshal.SizeOf<Attributes>() };
                    if (!HidD_GetAttributes(handle, ref attributes) || attributes.Vendor != 0x0416 || attributes.Product != 0x0125) continue;
                    if (!HidD_GetPreparsedData(handle, out var data)) continue;
                    try
                    {
                        if (HidP_GetCaps(data, out var caps) != 0x00110000) continue;
                        var product = new StringBuilder(128);
                        HidD_GetProductString(handle, product, 256);
                        found.Add(new(path, product.ToString(), attributes.Vendor, attributes.Product,
                            caps.UsagePage, caps.Usage, caps.OutputReportByteLength));
                    }
                    finally { HidD_FreePreparsedData(data); }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(devices); }
        return found;
    }

    public static WindowsRgbHidTransport Open(RgbHidDevice selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (!IsValidatedBoardFamily(ReadBoardIdentity()))
            throw new InvalidOperationException("La placa no corresponde a la familia SOYO B650 ITX examinada.");
        var current = Enumerate();
        // Refuse ambiguous shared VID/PIDs or stale device paths.
        if (current.Count != 1 || current[0] != selected)
            throw new InvalidOperationException("Identidad HID ambigua o modificada; no se enviarán órdenes.");
        if (!SoyoRgbDevicePolicy.Matches(ReadBoardIdentity(), selected.Product, selected.VendorId,
            selected.ProductId, selected.UsagePage, selected.Usage, selected.OutputReportLength))
            throw new InvalidOperationException("El dispositivo no coincide con el hardware probado.");
        EnsureOpenRgbIsClosed();
        var handle = CreateFile(selected.Path, 0x40000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (handle.IsInvalid) { handle.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        try { return new(new FileStream(handle, FileAccess.Write, selected.OutputReportLength, true), selected.OutputReportLength); }
        catch { handle.Dispose(); throw; }
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken cancellationToken)
    {
        EnsureOpenRgbIsClosed();
        if (report.Length != 8 || report.Span[0] != 3 || report.Span[1] is not (1 or 2)
            || !Enum.IsDefined((SoyoRgbEffect)report.Span[2]))
            throw new InvalidOperationException("Informe RGB fuera del protocolo permitido.");
        var padded = new byte[reportLength];
        report.CopyTo(padded);
        await stream.WriteAsync(padded, cancellationToken).ConfigureAwait(false);
        // USB completion confirms delivery only, not the colour observed on the physical LEDs.
    }

    public ValueTask DisposeAsync() => stream.DisposeAsync();

    private static void EnsureOpenRgbIsClosed()
    {
        var processes = Process.GetProcessesByName("OpenRGB");
        try
        {
            if (processes.Length > 0) throw new InvalidOperationException("OpenRGB está abierto; se suspende el control RGB de SYNCORE.");
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct InterfaceData { public int Size; public Guid Class; public int Flags; public UIntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct Attributes { public int Size; public ushort Vendor, Product, Version; }
    [StructLayout(LayoutKind.Sequential)] private struct Caps
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort LinkCollectionNodes, InputButtonCaps, InputValueCaps, InputDataIndices,
            OutputButtonCaps, OutputValueCaps, OutputDataIndices, FeatureButtonCaps, FeatureValueCaps, FeatureDataIndices;
    }
    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_GetAttributes(SafeFileHandle h, ref Attributes attributes);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out Caps caps);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder value, int length);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string? enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devices, IntPtr device, ref Guid guid, uint index, ref InterfaceData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devices, ref InterfaceData data, IntPtr detail, uint size, out uint required, IntPtr device);
    [DllImport("setupapi.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
}
