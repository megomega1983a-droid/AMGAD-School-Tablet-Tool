using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace MegoSuite.Client.Engine.Samsung;

/// <summary>
/// One present Samsung VID_04E8 / PID_685D|6860 device interface, as
/// enumerated through SetupAPI: a composite child (MI_00, &amp;Modem,
/// &amp;Serial, ...) with the driver service bound to it, its COM port
/// name when it has one, and the device-interface path Windows exposes
/// for it. In Download mode the phone is a CDC composite whose serial
/// child is bound to ssudmdm/usbser; that child is often named
/// "SAMSUNG Mobile USB Modem" and may have NO COM port assigned (or one
/// our older COM-only detection filtered out as a normal-mode AT port),
/// which is why Exit/PIT used to fail with "no COM port present" while
/// detection clearly saw the CDC composite. Opening the interface path
/// directly reaches the same driver object Odin reaches through COM.
/// </summary>
public sealed record SamsungInterfaceCandidate(
    string DevicePath, string InstanceId, string Description,
    string DriverService, int VendorId, int ProductId,
    int InterfaceNumber, string PortName, string InterfaceKind)
{
    /// <summary>Short label for the diagnostics panel / log.</summary>
    public string Display =>
        $"{InterfaceKind} MI_{(InterfaceNumber >= 0 ? InterfaceNumber.ToString("D2") : "??")} " +
        $"{Description}" +
        (string.IsNullOrEmpty(DriverService) ? "" : $" [{DriverService}]") +
        (string.IsNullOrEmpty(PortName) ? "" : $" {PortName}") +
        $" VID_{VendorId:X4} PID_{ProductId:X4}";

    /// <summary>Full diagnostics line, including the exact path tried.</summary>
    public string DiagnosticsLine =>
        Display + (string.IsNullOrEmpty(DevicePath) ? "" : $" path={DevicePath}") +
        (string.IsNullOrEmpty(InstanceId) ? "" : $" id={InstanceId}");

    /// <summary>
    /// True for interfaces that can carry the serial-like Download
    /// protocol: bound to a serial/modem driver (ssudmdm, ssudser,
    /// usbser, ...) or exposed through the COMPORT/MODEM interface
    /// classes. ADB (ssudadb), MTP (ssudmtp/WUDF) and WinUSB interfaces
    /// are never opened as serial.
    /// </summary>
    public bool IsSerialLike => SamsungInterfaceDetector.IsSerialLike(this);

    /// <summary>Ranking score; higher is tried earlier. Pure, for --selfcheck.</summary>
    public int Score => SamsungInterfaceDetector.Score(this);
}

/// <summary>
/// Enumerates every present Samsung Download VID/PID interface so the
/// protocol layer can try them in a sensible order and report exactly
/// what was seen. Sources, merged and de-duplicated:
///
/// 1. SetupAPI present USB devices (all classes) — composite parent and
///    every MI_xx / &amp;Modem / &amp;Serial child — with device-interface
///    paths for GUID_DEVINTERFACE_COMPORT, GUID_DEVINTERFACE_MODEM,
///    the Samsung custom interface and GUID_DEVINTERFACE_USB_DEVICE.
/// 2. SetupAPI present devices in the Ports and Modem setup classes
///    (a COM assignment our USB walk may have missed).
/// 3. HKLM\HARDWARE\DEVICEMAP\SERIALCOMM entries backed by a Samsung
///    serial driver (\Device\ssudmdmNNNN etc.), for a COM port that
///    exists even when no interface path surfaced.
///
/// Enumeration opens nothing and never throws.
/// </summary>
public static class SamsungInterfaceDetector
{
    private static readonly (Guid Guid, string Kind)[] InterfaceClasses =
    {
        (new Guid("86E0D1E0-8089-11D0-9CE4-08003E301F73"), "COMPORT"),
        (new Guid("2C7089AA-2E0E-11D1-B114-00C04FC2AAE4"), "MODEM"),
        // Samsung's own interface class seen on ssudmdm children.
        (new Guid("FBB0F8A2-CA27-4CB8-8831-E020DEA1CAF9"), "Samsung"),
        (new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED"), "USB"),
    };

    private static readonly Guid PortsClassGuid =
        new("4D36E978-E325-11CE-BFC1-08002BE10318");
    private static readonly Guid ModemClassGuid =
        new("4D36E96D-E325-11CE-BFC1-08002BE10318");

    private static readonly string[] SerialServices =
        { "ssudmdm", "ssudser", "usbser", "ssudserial", "samsungserial" };
    private static readonly string[] NonSerialServices =
        { "ssudadb", "ssudmtp", "winusb", "wudf", "wpd", "usbccgp", "ssudbus" };

    public static IReadOnlyList<SamsungInterfaceCandidate> Detect()
    {
        if (!OperatingSystem.IsWindows())
            return Array.Empty<SamsungInterfaceCandidate>();
        var found = new List<SamsungInterfaceCandidate>();
        try { found.AddRange(EnumerateUsb()); } catch (Exception ex) { OpLog.Write("samsung-iface", "USB enum failed: " + ex.Message); }
        try { found.AddRange(EnumerateClass(PortsClassGuid)); } catch (Exception ex) { OpLog.Write("samsung-iface", "Ports enum failed: " + ex.Message); }
        try { found.AddRange(EnumerateClass(ModemClassGuid)); } catch (Exception ex) { OpLog.Write("samsung-iface", "Modem enum failed: " + ex.Message); }
        try { found.AddRange(SerialCommCandidates()); } catch (Exception ex) { OpLog.Write("samsung-iface", "SERIALCOMM enum failed: " + ex.Message); }
        return RankCandidates(found);
    }

    internal static bool IsSerialLike(SamsungInterfaceCandidate c)
    {
        var service = c.DriverService.ToLowerInvariant();
        if (NonSerialServices.Any(s => service.Contains(s)))
            return false;
        if (SerialServices.Any(s => service.Contains(s)))
            return true;
        return c.InterfaceKind is "COMPORT" or "MODEM" or "Samsung"
               or "Ports" or "ModemClass" or "SERIALCOMM";
    }

    internal static int Score(SamsungInterfaceCandidate c)
    {
        var service = c.DriverService.ToLowerInvariant();
        var score = 0;
        if (service.Contains("ssudmdm")) score += 120;
        else if (service.Contains("ssudser") || service.Contains("usbser")) score += 110;
        else if (SerialServices.Any(s => service.Contains(s))) score += 100;
        score += c.InterfaceKind switch
        {
            "COMPORT" => 50,
            "MODEM" => 45,
            "Samsung" => 40,
            "Ports" or "ModemClass" => 35,
            "SERIALCOMM" => 20,
            _ => 0, // raw USB_DEVICE path (composite parent etc.)
        };
        if (!string.IsNullOrEmpty(c.PortName)) score += 15;
        if (c.InterfaceNumber == 0) score += 5;
        var desc = c.Description;
        if (desc.Contains("CDC", StringComparison.OrdinalIgnoreCase)) score += 5;
        if (desc.Contains("Serial", StringComparison.OrdinalIgnoreCase)) score += 5;
        if (NonSerialServices.Any(s => service.Contains(s))) score -= 200;
        return score;
    }

    /// <summary>
    /// De-duplicate (same path, or same instance+kind+port) and sort by
    /// score, best first. Pure, for --selfcheck.
    /// </summary>
    internal static IReadOnlyList<SamsungInterfaceCandidate> RankCandidates(
        IEnumerable<SamsungInterfaceCandidate> candidates)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = new List<SamsungInterfaceCandidate>();
        foreach (var c in candidates)
        {
            var key = !string.IsNullOrEmpty(c.DevicePath)
                ? "path:" + c.DevicePath
                : $"inst:{c.InstanceId}|{c.InterfaceKind}|{c.PortName}";
            if (seen.Add(key))
                unique.Add(c);
        }
        return unique
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.InterfaceNumber < 0 ? 99 : c.InterfaceNumber)
            .ThenBy(c => c.Display, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ---- SetupAPI walks ----------------------------------------------------
    // DIGCF_DEVICEINTERFACE is required or SetupDiEnumDeviceInterfaces
    // returns no interface paths at all (real-device log: every
    // candidate had an instance id but no path, so the direct
    // interface-path open could never be tried).
    private static IReadOnlyList<SamsungInterfaceCandidate> EnumerateUsb()
    {
        var set = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero,
            DigcfPresent | DigcfAllClasses | DigcfDeviceInterface);
        return set == InvalidHandle
            ? Array.Empty<SamsungInterfaceCandidate>()
            : Collect(set, "USB");
    }

    private static IReadOnlyList<SamsungInterfaceCandidate> EnumerateClass(Guid classGuid)
    {
        var kind = classGuid == PortsClassGuid ? "Ports" : "ModemClass";
        var set = SetupDiGetClassDevs(ref classGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        return set == InvalidHandle
            ? Array.Empty<SamsungInterfaceCandidate>()
            : Collect(set, kind);
    }

    private static IReadOnlyList<SamsungInterfaceCandidate> Collect(
        IntPtr set, string sourceKind)
    {
        var found = new List<SamsungInterfaceCandidate>();
        try
        {
            for (uint i = 0; ; i++)
            {
                var data = new SpDevInfoData { CbSize = Marshal.SizeOf<SpDevInfoData>() };
                if (!SetupDiEnumDeviceInfo(set, i, ref data))
                    break;
                var hardwareIds = GetProperty(set, ref data, SpdrpHardwareId);
                var instanceId = GetInstanceId(set, ref data) ?? "";
                if (!SamsungComPortDetector.TryParseUsbKeyName(
                        hardwareIds, out var vid, out var pid, out var mi)
                    && !SamsungComPortDetector.TryParseUsbKeyName(
                        instanceId, out vid, out pid, out mi))
                    continue;
                if (!SamsungComPortDetector.IsDownloadVidPid(vid, pid))
                    continue;
                if (mi < 0)
                    mi = WinUsbTransport.ParseInterfaceNumber(instanceId);
                var friendly = GetProperty(set, ref data, SpdrpFriendlyName);
                var desc = GetProperty(set, ref data, SpdrpDeviceDesc);
                var port = SamsungComPortDetector.NormalizePortName(
                               ReadPortName(set, ref data))
                           ?? SamsungComPortDetector.NormalizePortName(
                               ExtractPortName(friendly)) ?? "";
                var description = SamsungComPortDetector.CleanDescription(
                    string.IsNullOrWhiteSpace(friendly) ? desc : friendly,
                    port.Length > 0 ? port : "COM0");
                var service = GetProperty(set, ref data, SpdrpService) ?? "";

                var paths = InterfacePaths(set, ref data);
                if (paths.Count == 0)
                {
                    // No interface symlink: still a candidate when it owns
                    // a COM name (open via \\.\COMn) or for diagnostics.
                    found.Add(new SamsungInterfaceCandidate(
                        "", instanceId, description, service,
                        vid, pid, mi, port, sourceKind));
                    continue;
                }
                foreach (var (path, kind) in paths)
                    found.Add(new SamsungInterfaceCandidate(
                        path, instanceId, description, service,
                        vid, pid, mi, port, kind));
            }
        }
        catch (Exception)
        {
            // Enumeration must never throw into the UI/protocol layer.
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return found;
    }

    private static List<(string Path, string Kind)> InterfacePaths(
        IntPtr set, ref SpDevInfoData data)
    {
        var paths = new List<(string, string)>();
        foreach (var (guid, kind) in InterfaceClasses)
        {
            var classGuid = guid;
            for (uint i = 0; ; i++)
            {
                var iface = new SpDeviceInterfaceData
                {
                    CbSize = Marshal.SizeOf<SpDeviceInterfaceData>(),
                };
                if (!SetupDiEnumDeviceInterfaces(set, ref data, ref classGuid, i, ref iface))
                    break;
                var path = GetDevicePath(set, ref iface);
                if (!string.IsNullOrEmpty(path))
                    paths.Add((path, kind));
            }
        }
        return paths;
    }

    // ---- SERIALCOMM ---------------------------------------------------------
    private static IReadOnlyList<SamsungInterfaceCandidate> SerialCommCandidates()
    {
        var found = new List<SamsungInterfaceCandidate>();
        using var serialComm = Registry.LocalMachine.OpenSubKey(
            @"HARDWARE\DEVICEMAP\SERIALCOMM");
        if (serialComm == null)
            return found;
        foreach (var name in serialComm.GetValueNames())
        {
            // e.g. \Device\ssudmdm0000 -> COM5. Only Samsung serial
            // drivers: a random COM port is not a Download candidate.
            var lower = name.ToLowerInvariant();
            if (!lower.Contains("ssud") && !lower.Contains("samsung"))
                continue;
            var port = SamsungComPortDetector.NormalizePortName(
                serialComm.GetValue(name) as string);
            if (port == null)
                continue;
            found.Add(new SamsungInterfaceCandidate(
                "", name, "Samsung serial (SERIALCOMM)", "ssudmdm",
                WinUsbTransport.SamsungVid, WinUsbTransport.DownloadPids[0],
                -1, port, "SERIALCOMM"));
        }
        return found;
    }

    // ---- helpers (mirrors of the COM detector's, kept local) ----------------
    private static string? ExtractPortName(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        var m = System.Text.RegularExpressions.Regex.Match(
            text, @"\((COM[0-9]+)\)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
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
        var text = Encoding.Unicode.GetString(buffer).TrimEnd('\0');
        return text.Replace('\0', ' ').Trim();
    }

    private static string? GetDevicePath(IntPtr set, ref SpDeviceInterfaceData iface)
    {
        SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out var required,
            IntPtr.Zero);
        if (required == 0) return null;
        var buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetail(set, ref iface, buffer, required,
                    out _, IntPtr.Zero))
                return null;
            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    // ---- P/Invoke ------------------------------------------------------------
    private static readonly IntPtr InvalidHandle = new(-1);
    private const uint DigcfPresent = 0x02, DigcfAllClasses = 0x04, DigcfDeviceInterface = 0x10;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int CbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string? enumerator,
        IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator,
        IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex,
        ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData, ref Guid interfaceClassGuid,
        uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData, IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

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
