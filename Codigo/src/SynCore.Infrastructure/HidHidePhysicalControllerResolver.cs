using System.Text.RegularExpressions;

namespace SynCore.ControllerVirtualization.Shared;

internal sealed record HidHidePhysicalEndpoint(string InstancePath, string ContainerPath, ushort VendorId, ushort ProductId);

internal static partial class HidHidePhysicalControllerResolver
{
    private const ushort MicrosoftVendorId = 0x045E;
    private const ushort AdapterGameInputProductId = 0x02E6;
    private const ushort AdapterHidProductId = 0x02EA;

    public static HidHidePhysicalEndpoint Resolve(ushort gameInputVendorId, ushort gameInputProductId, IReadOnlyList<HidHidePhysicalEndpoint> candidates)
    {
        var exact = candidates.Where(candidate => candidate.VendorId == gameInputVendorId && candidate.ProductId == gameInputProductId).ToArray();
        if (exact.Length == 1)
            return exact[0];
        if (exact.Length > 1)
            throw Ambiguous();

        if (gameInputVendorId == MicrosoftVendorId && gameInputProductId == AdapterGameInputProductId)
        {
            var adapter = candidates.Where(candidate => candidate.VendorId == MicrosoftVendorId && candidate.ProductId == AdapterHidProductId).ToArray();
            var sameAncestry = adapter.Where(candidate => ContainsVidPid(candidate.ContainerPath, MicrosoftVendorId, AdapterGameInputProductId)).ToArray();
            if (sameAncestry.Length == 1)
                return sameAncestry[0];
            if (sameAncestry.Length > 1 || adapter.Length > 1)
                throw Ambiguous();
            if (adapter.Length == 1)
                return adapter[0];
        }

        throw new InvalidOperationException(candidates.Count == 0 ? "HidHide no detecta ningún mando físico activo." : "Ningún endpoint HidHide corresponde a la identidad física confirmada por GameInput.");
    }

    public static bool TryReadVidPid(string instancePath, string containerPath, out ushort vendorId, out ushort productId)
    {
        foreach (string path in new[] { instancePath, containerPath })
        {
            var match = VidPidRegex().Match(path);
            if (match.Success && ushort.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out vendorId) && ushort.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.HexNumber, null, out productId))
                return true;
        }
        vendorId = productId = 0;
        return false;
    }

    private static bool ContainsVidPid(string path, ushort vendorId, ushort productId) =>
        path.Contains($"VID_{vendorId:X4}&PID_{productId:X4}", StringComparison.OrdinalIgnoreCase);

    private static InvalidOperationException Ambiguous() => new("Hay varios endpoints físicos igualmente válidos; aislamiento cancelado.");

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VidPidRegex();
}
