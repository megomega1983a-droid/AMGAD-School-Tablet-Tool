using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MegoSuite.Client.Engine.Samsung;

/// <summary>
/// Minimal WinUSB bulk transport written for Mego Suite (no third-party
/// flashing tool, binary or code). Discovers Samsung Download-mode devices
/// (VID 04E8, PID 685D/6860) through SetupAPI and moves raw bulk packets.
/// Only works when the interface is bound to WinUSB; with the stock
/// Samsung driver it usually is not (WinUsb_Initialize fails), which is
/// why the protocol layer falls back to <see cref="SerialTransport"/>.
/// </summary>
public sealed class WinUsbTransport : ISamsungTransport
{
    public string Description { get; private set; } = "WinUSB (not open)";

    public const int SamsungVid = 0x04E8;
    public static readonly int[] DownloadPids = { 0x685D, 0x6860 };

    private SafeFileHandle? _file;
    private IntPtr _winUsb;
    private byte _bulkIn;
    private byte _bulkOut;
    private bool _disposed;

    // ---- discovery -------------------------------------------------------
    public static IReadOnlyList<SamsungUsbDevice> Discover()
    {
        var found = new List<SamsungUsbDevice>();
        if (!OperatingSystem.IsWindows()) return found;
        var guid = GuidDevinterfaceUsbDevice;
        var set = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == InvalidHandle) return found;
        try
        {
            for (uint i = 0; ; i++)
            {
                var iface = new SpDeviceInterfaceData { CbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref iface))
                    break;
                var path = GetDevicePath(set, ref iface);
                if (path == null) continue;
                if (TryParseVidPid(path, out var vid, out var pid)
                    && vid == SamsungVid && DownloadPids.Contains(pid))
                {
                    // Samsung reuses PID 685D for the normal composite
                    // (MTP+ADB+modem) AND Download mode, so identity
                    // matters: carry MI + USB serial so callers can tell
                    // "same phone, normal mode" from a real Download
                    // device. Several interfaces of one phone count once.
                    var device = new SamsungUsbDevice(path, vid, pid,
                        ParseInterfaceNumber(path), ParsePathSerial(path));
                    if (!found.Any(f => device.Serial.Length > 0
                        && string.Equals(f.Serial, device.Serial,
                            StringComparison.OrdinalIgnoreCase)))
                        found.Add(device);
                }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return found;
    }

    internal static int ParseInterfaceNumber(string path)
    {
        var up = path.ToUpperInvariant();
        var i = up.IndexOf("&MI_", StringComparison.Ordinal);
        return i >= 0 && i + 6 <= up.Length
            && int.TryParse(up.AsSpan(i + 4, 2),
                System.Globalization.NumberStyles.HexNumber, null, out var mi)
            ? mi : -1;
    }

    /// <summary>USB serial segment of a device-interface path, or "" when it is a generated instance id.</summary>
    internal static string ParsePathSerial(string path)
    {
        // \\?\usb#vid_04e8&pid_685d&mi_01#R9JN6080LXJ#{guid}
        var parts = path.Split('#');
        if (parts.Length < 3) return "";
        var serial = parts[2].Trim();
        // Generated instance ids look like 6&1A2B3C&0&0000 — not a serial.
        return serial.Length >= 6 && !serial.Contains('&')
            && serial.All(char.IsLetterOrDigit) ? serial : "";
    }

    private static bool TryParseVidPid(string path, out int vid, out int pid)
    {
        vid = pid = 0;
        var up = path.ToUpperInvariant();
        var v = up.IndexOf("VID_", StringComparison.Ordinal);
        var p = up.IndexOf("PID_", StringComparison.Ordinal);
        return v >= 0 && p >= 0 && v + 8 <= up.Length && p + 8 <= up.Length
            && int.TryParse(up.AsSpan(v + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out vid)
            && int.TryParse(up.AsSpan(p + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out pid);
    }

    private static string? GetDevicePath(IntPtr set, ref SpDeviceInterfaceData iface)
    {
        SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out var required, IntPtr.Zero);
        if (required == 0) return null;
        var buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6); // cbSize of detail struct
            if (!SetupDiGetDeviceInterfaceDetail(set, ref iface, buffer, required, out _, IntPtr.Zero))
                return null;
            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    // ---- open / pipes ------------------------------------------------------
    public void Open(SamsungUsbDevice device)
    {
        Description = $"WinUSB {device.Display}";
        _file = CreateFile(device.DevicePath, GenericRead | GenericWrite,
            FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
        if (_file.IsInvalid)
            throw new SamsungProtocolException(
                $"Could not open {device.Display} (Win32 {Marshal.GetLastWin32Error()}). " +
                "Install the Samsung USB driver and close any other flashing tool.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        if (!WinUsbInitialize(_file, out _winUsb))
            throw Fail("WinUsb_Initialize failed; the interface may not be bound to WinUSB (Samsung driver).");
        if (!WinUsbQueryInterfaceSettings(_winUsb, 0, out var ifaceDesc))
            throw Fail("WinUsb_QueryInterfaceSettings failed.");
        for (byte i = 0; i < ifaceDesc.NumEndpoints; i++)
        {
            if (!WinUsbQueryPipe(_winUsb, 0, i, out var pipe)) continue;
            if (pipe.PipeType != UsbdPipeTypeBulk) continue;
            if ((pipe.PipeId & 0x80) != 0) _bulkIn = pipe.PipeId; else _bulkOut = pipe.PipeId;
        }
        if (_bulkIn == 0 || _bulkOut == 0)
            throw new SamsungProtocolException("No bulk in/out endpoints found on the Download interface.");
        SetTimeout(_bulkIn, 10000);
        SetTimeout(_bulkOut, 10000);
    }

    private void SetTimeout(byte pipe, uint ms)
    {
        var value = ms;
        WinUsbSetPipePolicy(_winUsb, pipe, PipeTransferTimeout, 4, ref value);
    }

    public void Write(byte[] data)
    {
        if (!WinUsbWritePipe(_winUsb, _bulkOut, data, (uint)data.Length, out var sent, IntPtr.Zero)
            || sent != data.Length)
            throw Fail($"Bulk write failed ({sent}/{data.Length} bytes).");
    }

    /// <summary>Zero-length bulk packet on the OUT pipe, best effort.</summary>
    public void SendEmptyPacket()
    {
        try
        {
            if (_winUsb != IntPtr.Zero)
                WinUsbWritePipe(_winUsb, _bulkOut, Array.Empty<byte>(), 0,
                    out _, IntPtr.Zero);
        }
        catch { /* empty packet is best effort */ }
    }

    /// <summary>Read up to <paramref name="length"/> bytes; returns what arrived.</summary>
    public byte[] Read(int length) => Read(length, 10000);

    /// <summary>Read up to <paramref name="length"/> bytes within <paramref name="timeoutMs"/>.</summary>
    public byte[] Read(int length, int timeoutMs)
    {
        if (length <= 0)
            return Array.Empty<byte>();
        SetTimeout(_bulkIn, (uint)Math.Max(1, timeoutMs));
        var buffer = new byte[length];
        if (!WinUsbReadPipe(_winUsb, _bulkIn, buffer, (uint)length, out var got, IntPtr.Zero))
            throw Fail($"Bulk read failed on {Description} (timeout or device disconnected).");
        if (got == 0)
            throw new SamsungProtocolException(
                $"Bulk read timed out on {Description} with no reply. " +
                "Is the phone still in Download mode?");
        return buffer[..(int)got];
    }

    /// <summary>Read exactly <paramref name="length"/> bytes, looping over short packets.</summary>
    public byte[] ReadExact(int length) => ReadExact(length, 10000);

    /// <summary>
    /// Read exactly <paramref name="length"/> bytes; <paramref name="timeoutMs"/>
    /// is the total budget across short packets.
    /// </summary>
    public byte[] ReadExact(int length, int timeoutMs)
    {
        var result = new byte[length];
        var offset = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (offset < length)
        {
            var remaining = timeoutMs - (int)watch.ElapsedMilliseconds;
            if (remaining <= 0)
                throw new SamsungProtocolException(
                    $"Bulk read timed out on {Description} after {offset}/{length} bytes.");
            var chunk = Read(length - offset, remaining);
            chunk.CopyTo(result, offset);
            offset += chunk.Length;
        }
        return result;
    }

    private SamsungProtocolException Fail(string message) =>
        new($"{message} (Win32 {Marshal.GetLastWin32Error()})",
            new Win32Exception(Marshal.GetLastWin32Error()));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_winUsb != IntPtr.Zero) WinUsbFree(_winUsb);
        _file?.Dispose();
    }

    // ---- P/Invoke ----------------------------------------------------------
    private static readonly Guid GuidDevinterfaceUsbDevice =
        new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    private static readonly IntPtr InvalidHandle = new(-1);
    private const uint DigcfPresent = 0x02, DigcfDeviceInterface = 0x10;
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x01, FileShareWrite = 0x02;
    private const uint OpenExisting = 3, FileFlagOverlapped = 0x40000000;
    private const uint PipeTransferTimeout = 0x03;
    private const int UsbdPipeTypeBulk = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int CbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct UsbInterfaceDescriptor
    {
        public byte Length, DescriptorType, InterfaceNumber, AlternateSetting;
        public byte NumEndpoints, InterfaceClass, InterfaceSubClass, InterfaceProtocol, InterfaceIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinUsbPipeInformation
    {
        public int PipeType;
        public byte PipeId;
        public ushort MaximumPacketSize;
        public byte Interval;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator,
        IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
        ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData, IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess,
        uint shareMode, IntPtr securityAttributes, uint creationDisposition,
        uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("winusb.dll", SetLastError = true, EntryPoint = "WinUsb_Initialize")]
    private static extern bool WinUsbInitialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true, EntryPoint = "WinUsb_Free")]
    private static extern bool WinUsbFree(IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true, EntryPoint = "WinUsb_QueryInterfaceSettings")]
    private static extern bool WinUsbQueryInterfaceSettings(IntPtr interfaceHandle,
        byte alternateInterfaceNumber, out UsbInterfaceDescriptor usbAltInterfaceDescriptor);

    [DllImport("winusb.dll", SetLastError = true, EntryPoint = "WinUsb_QueryPipe")]
    private static extern bool WinUsbQueryPipe(IntPtr interfaceHandle, byte alternateInterfaceNumber,
        byte pipeIndex, out WinUsbPipeInformation pipeInformation);

    [DllImport("winusb.dll", SetLastError = true, EntryPoint = "WinUsb_SetPipePolicy")]
    private static extern bool WinUsbSetPipePolicy(IntPtr interfaceHandle, byte pipeId,
        uint policyType, uint valueLength, ref uint value);

    [DllImport("winusb.dll", SetLastError = true, EntryPoint = "WinUsb_WritePipe")]
    private static extern bool WinUsbWritePipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer,
        uint bufferLength, out uint lengthTransferred, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true, EntryPoint = "WinUsb_ReadPipe")]
    private static extern bool WinUsbReadPipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer,
        uint bufferLength, out uint lengthTransferred, IntPtr overlapped);
}
