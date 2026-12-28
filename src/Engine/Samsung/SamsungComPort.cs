using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MegoSuite.Client.Engine.Samsung;

/// <summary>
/// A present Samsung Download-mode COM port (CDC serial / modem class,
/// VID 04E8, PID 685D/6860). This is the interface the Samsung driver
/// normally binds and the one Odin uses; it exists even when the USB
/// interface is not bound to WinUSB.
/// </summary>
public sealed record SamsungComPort(
    string PortName, string Description, int VendorId, int ProductId,
    string InstanceId, string DriverService)
{
    public string Display =>
        $"{PortName} — {Description} (VID_{VendorId:X4} PID_{ProductId:X4})" +
        (string.IsNullOrEmpty(DriverService) ? "" : $", driver {DriverService}");
}

/// <summary>
/// Finds present Samsung Download-mode COM ports. Two sources, merged and
/// de-duplicated by port name:
///
/// 1. SetupAPI over present USB devices (any device class — the Samsung
///    driver may register the port under Ports or Modems), matching
///    VID_04E8 / PID_685D|6860 in the hardware IDs and reading PortName
///    from the device's "Device Parameters" registry key. Present-only,
///    so no ghost ports.
/// 2. Registry scan of HKLM\SYSTEM\CurrentControlSet\Enum\USB for
///    VID_04E8&amp;PID_685D/6860 keys (including &amp;MI_xx composite
///    interfaces), reading Device Parameters\PortName, cross-checked
///    against HKLM\HARDWARE\DEVICEMAP\SERIALCOMM so stale Enum entries
///    for unplugged phones are filtered out.
///
/// Detection never opens a port and never throws: any failure simply
/// yields fewer (or zero) ports.
/// </summary>
public static class SamsungComPortDetector
{
    private const string DefaultDescription = "Samsung Download serial port";

    /// <summary>All present Samsung Download COM ports, sorted by port number.</summary>
    public static IReadOnlyList<SamsungComPort> Detect()
    {
        if (!OperatingSystem.IsWindows())
            return Array.Empty<SamsungComPort>();
        var candidates = new List<SamsungComPort>();
        candidates.AddRange(DetectViaSetupApi());
        candidates.AddRange(FilterPresent(DetectViaRegistry(), PresentSerialPortNames()));
        // "SAMSUNG Mobile USB Modem" is the AT port of a normally booted
        // phone (same PID 685D composite) — never a Download port.
        // Counting it made a normal ADB phone look like two devices.
        return MergeCandidates(candidates.Where(c => !IsModemDescription(c.Description)));
    }

    internal static bool IsModemDescription(string? description) =>
        description != null
        && description.Contains("Modem", StringComparison.OrdinalIgnoreCase)
        && !description.Contains("CDC", StringComparison.OrdinalIgnoreCase);

    internal static bool IsDownloadVidPid(int vid, int pid) =>
        vid == WinUsbTransport.SamsungVid && WinUsbTransport.DownloadPids.Contains(pid);

    /// <summary>
    /// Parse an Enum\USB key name such as "VID_04E8&amp;PID_685D",
    /// "VID_04E8&amp;PID_6860&amp;MI_00" (composite interface) or a
    /// hardware ID containing the same tokens. <paramref name="mi"/> is
    /// the interface number, or -1 when the key has no &amp;MI_xx part.
    /// </summary>
    internal static bool TryParseUsbKeyName(string? name, out int vid, out int pid, out int mi)
    {
        vid = pid = 0;
        mi = -1;
        if (string.IsNullOrEmpty(name))
            return false;
        var m = Regex.Match(name,
            @"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})(?:&MI_([0-9A-Fa-f]{2}))?",
            RegexOptions.IgnoreCase);
        if (!m.Success)
            return false;
        vid = Convert.ToInt32(m.Groups[1].Value, 16);
        pid = Convert.ToInt32(m.Groups[2].Value, 16);
        if (m.Groups[3].Success)
            mi = Convert.ToInt32(m.Groups[3].Value, 16);
        return true;
    }

    /// <summary>Normalize a registry PortName value to "COMn", or null when it is not a COM port.</summary>
    internal static string? NormalizePortName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var m = Regex.Match(value.Trim(), @"^COM([0-9]+)$", RegexOptions.IgnoreCase);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out var number) || number < 1)
            return null;
        return "COM" + number;
    }

    internal static int PortSortKey(string portName) =>
        NormalizePortName(portName) is { } normalized
            && int.TryParse(normalized.AsSpan(3), out var number)
            ? number
            : int.MaxValue;

    /// <summary>
    /// De-duplicate by port name (the same port can surface via SetupAPI,
    /// a plain Enum key and an &amp;MI_xx key), keeping the first entry —
    /// callers put the most trustworthy source first — then sort by port
    /// number.
    /// </summary>
    internal static IReadOnlyList<SamsungComPort> MergeCandidates(
        IEnumerable<SamsungComPort> candidates)
    {
        var byPort = new Dictionary<string, SamsungComPort>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            var port = NormalizePortName(candidate.PortName);
            if (port == null)
                continue;
            if (!byPort.ContainsKey(port))
                byPort[port] = candidate with { PortName = port };
        }
        return byPort.Values
            .OrderBy(p => PortSortKey(p.PortName))
            .ThenBy(p => p.PortName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Keep only candidates whose port is in the present-ports set (SERIALCOMM).</summary>
    internal static IReadOnlyList<SamsungComPort> FilterPresent(
        IEnumerable<SamsungComPort> candidates, IReadOnlySet<string> presentPorts) =>
        candidates
            .Where(c => NormalizePortName(c.PortName) is { } port
                        && presentPorts.Contains(port))
            .ToList();

    /// <summary>
    /// Tidy a FriendlyName/DeviceDesc for display: resolve the
    /// "@oem12.inf,%desc%;Real Name" indirect form to "Real Name" and
    /// drop a trailing "(COMn)" (the port name is shown separately).
    /// </summary>
    internal static string CleanDescription(string? description, string portName)
    {
        var text = (description ?? "").Trim();
        if (text.StartsWith('@'))
        {
            var semi = text.LastIndexOf(';');
            if (semi >= 0 && semi + 1 < text.Length)
                text = text[(semi + 1)..].Trim();
        }
        var suffix = $"({portName})";
        if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            text = text[..^suffix.Length].TrimEnd();
        return text.Length == 0 ? DefaultDescription : text;
    }

    // ---- source 1: SetupAPI, present USB devices, any class --------------
    private static IReadOnlyList<SamsungComPort> DetectViaSetupApi()
    {
        var found = new List<SamsungComPort>();
        var set = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero,
            DigcfPresent | DigcfAllClasses);
        if (set == InvalidHandle)
            return found;
        try
        {
            for (uint i = 0; ; i++)
            {
                var data = new SpDevInfoData { CbSize = Marshal.SizeOf<SpDevInfoData>() };
                if (!SetupDiEnumDeviceInfo(set, i, ref data))
                    break;
                var hardwareIds = GetProperty(set, ref data, SpdrpHardwareId);
                if (!TryParseUsbKeyName(hardwareIds, out var vid, out var pid, out _)
                    || !IsDownloadVidPid(vid, pid))
                    continue;
                var port = NormalizePortName(ReadPortName(set, ref data))
                           ?? NormalizePortName(ExtractPortName(
                               GetProperty(set, ref data, SpdrpFriendlyName)));
                if (port == null)
                    continue; // a Download interface that is not a serial port
                var friendly = GetProperty(set, ref data, SpdrpFriendlyName);
                var desc = GetProperty(set, ref data, SpdrpDeviceDesc);
                found.Add(new SamsungComPort(
                    port,
                    CleanDescription(
                        string.IsNullOrWhiteSpace(friendly) ? desc : friendly, port),
                    vid, pid,
                    GetInstanceId(set, ref data) ?? "",
                    GetProperty(set, ref data, SpdrpService) ?? ""));
            }
        }
        catch (Exception)
        {
            // Detection must never throw into the UI; return what we have.
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return found;
    }

    private static string? ExtractPortName(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        var m = Regex.Match(text, @"\((COM[0-9]+)\)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? ReadPortName(IntPtr set, ref SpDevInfoData data)
    {
        var key = SetupDiOpenDevRegKey(set, ref data, DicsFlagGlobal, 0, DiregDev, KeyRead);
        if (key == InvalidHandle || key == IntPtr.Zero)
            return null;
        try
        {
            uint size = 0;
            RegQueryValueEx(key, "PortName", IntPtr.Zero, out _, null, ref size);
            if (size == 0 || size > 1024)
                return null;
            var buffer = new byte[size];
            if (RegQueryValueEx(key, "PortName", IntPtr.Zero, out _, buffer, ref size) != 0)
                return null;
            return Encoding.Unicode.GetString(buffer).TrimEnd('\0').Trim();
        }
        finally { RegCloseKey(key); }
    }

    private static string? GetInstanceId(IntPtr set, ref SpDevInfoData data)
    {
        var buffer = new StringBuilder(512);
        return SetupDiGetDeviceInstanceId(set, ref data, buffer,
            (uint)buffer.Capacity, out _)
            ? buffer.ToString()
            : null;
    }

    private static string? GetProperty(IntPtr set, ref SpDevInfoData data, uint property)
    {
        SetupDiGetDeviceRegistryProperty(set, ref data, property, out _, null, 0,
            out var required);
        if (required == 0 || required > 65536)
            return null;
        var buffer = new byte[required];
        if (!SetupDiGetDeviceRegistryProperty(set, ref data, property, out _,
                buffer, required, out _))
            return null;
        // REG_SZ / REG_MULTI_SZ: UTF-16, NUL separated; join multi values.
        var text = Encoding.Unicode.GetString(buffer).TrimEnd('\0');
        return text.Replace('\0', ' ').Trim();
    }

    // ---- source 2: registry Enum\USB, filtered to present ports ----------
    private static IReadOnlyList<SamsungComPort> DetectViaRegistry()
    {
        var found = new List<SamsungComPort>();
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb == null)
                return found;
            foreach (var keyName in usb.GetSubKeyNames())
            {
                if (!TryParseUsbKeyName(keyName, out var vid, out var pid, out _)
                    || !IsDownloadVidPid(vid, pid))
                    continue;
                using var deviceKey = usb.OpenSubKey(keyName);
                if (deviceKey == null)
                    continue;
                foreach (var instance in deviceKey.GetSubKeyNames())
                {
                    using var instanceKey = deviceKey.OpenSubKey(instance);
                    using var parameters = instanceKey?.OpenSubKey("Device Parameters");
                    var port = NormalizePortName(parameters?.GetValue("PortName") as string);
                    if (port == null || instanceKey == null)
                        continue;
                    var friendly = instanceKey.GetValue("FriendlyName") as string;
                    var desc = instanceKey.GetValue("DeviceDesc") as string;
                    found.Add(new SamsungComPort(
                        port,
                        CleanDescription(
                            string.IsNullOrWhiteSpace(friendly) ? desc : friendly, port),
                        vid, pid,
                        $@"USB\{keyName}\{instance}",
                        instanceKey.GetValue("Service") as string ?? ""));
                }
            }
        }
        catch (Exception)
        {
            // No registry access / unexpected shape: SetupAPI result stands.
        }
        return found;
    }

    /// <summary>COM ports Windows currently has started (HARDWARE\DEVICEMAP\SERIALCOMM values).</summary>
    private static IReadOnlySet<string> PresentSerialPortNames()
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var serialComm = Registry.LocalMachine.OpenSubKey(
                @"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (serialComm == null)
                return present;
            foreach (var name in serialComm.GetValueNames())
            {
                if (NormalizePortName(serialComm.GetValue(name) as string) is { } port)
                    present.Add(port);
            }
        }
        catch (Exception)
        {
            // Without SERIALCOMM the registry source is simply filtered out.
        }
        return present;
    }

    // ---- P/Invoke ----------------------------------------------------------
    private static readonly IntPtr InvalidHandle = new(-1);
    private const uint DigcfPresent = 0x02, DigcfAllClasses = 0x04;
    private const uint SpdrpDeviceDesc = 0x00, SpdrpHardwareId = 0x01;
    private const uint SpdrpService = 0x04, SpdrpFriendlyName = 0x0C;
    private const uint DicsFlagGlobal = 0x01, DiregDev = 0x01, KeyRead = 0x20019;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevInfoData
    {
        public int CbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string? enumerator,
        IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex,
        ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData, uint property, out uint propertyRegDataType,
        byte[]? propertyBuffer, uint propertyBufferSize, out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiOpenDevRegKey(IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData, uint scope, uint hwProfile, uint keyType,
        uint samDesired);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInstanceId(IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData, StringBuilder deviceInstanceId,
        uint deviceInstanceIdSize, out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueEx(IntPtr key, string valueName,
        IntPtr reserved, out uint type, byte[]? data, ref uint dataSize);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegCloseKey(IntPtr key);
}
