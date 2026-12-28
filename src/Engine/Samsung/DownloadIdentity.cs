namespace MegoSuite.Client.Engine.Samsung;

/// <summary>
/// Best-effort device identity in Download mode. The Odin protocol exposes
/// neither model nor serial, and the ssudmdm COM port speaks Odin (not AT)
/// in Download, so no AT query is ever sent there. What Windows does know
/// is the USB serial descriptor: the parent instance id looks like
/// USB\VID_04E8&amp;PID_685D\&lt;serial&gt;. Composite children instead end in a
/// generated id containing '&amp;' (e.g. 6&amp;1a2b&amp;0&amp;0000), which is rejected.
/// </summary>
public static class DownloadIdentity
{
    public static string? UsbSerial(IEnumerable<string?> instanceIds)
    {
        foreach (var id in instanceIds)
        {
            var serial = Parse(id);
            if (serial != null) return serial;
        }
        return null;
    }

    internal static string? Parse(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return null;
        var tail = instanceId.Trim().Split('\\').LastOrDefault()?.Trim() ?? "";
        // A bare serial passed directly (SamsungUsbDevice.Serial).
        if (!instanceId.Contains('\\')) tail = instanceId.Trim();
        if (tail.Length is < 8 or > 24) return null;
        if (tail.Contains('&') || tail.Contains(' ')) return null;
        if (!tail.All(char.IsAsciiLetterOrDigit)) return null;
        // Generated instance ids are hex-ish short segments; real Samsung
        // serials mix letters and digits (e.g. R58M...). Require both.
        if (!tail.Any(char.IsAsciiLetter) || !tail.Any(char.IsAsciiDigit)) return null;
        return tail;
    }

    public static string SelfCheck()
    {
        if (Parse(@"USB\VID_04E8&PID_685D\R58M123ABCD") != "R58M123ABCD")
            throw new InvalidOperationException("DownloadIdentity parent serial");
        if (Parse(@"USB\VID_04E8&PID_685D&MI_00\6&1a2b3c&0&0000") != null)
            throw new InvalidOperationException("DownloadIdentity generated id rejected");
        if (Parse("R58M123ABCD") != "R58M123ABCD")
            throw new InvalidOperationException("DownloadIdentity bare serial");
        if (Parse("") != null || Parse(null) != null)
            throw new InvalidOperationException("DownloadIdentity empty");
        return "download identity selfcheck ok";
    }
}
