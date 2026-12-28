using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MegoSuite.Client.Engine.Samsung;

/// <summary>
/// Win32 serial transport for the Samsung Download-mode COM port, written
/// for Mego Suite with plain CreateFile/ReadFile/WriteFile P/Invoke (the
/// project takes no System.IO.Ports package). This is the transport Odin
/// uses: the Samsung driver binds the Download interface as a CDC/modem
/// COM port, so it works even when WinUsb_Initialize fails because the
/// interface is not bound to WinUSB.
///
/// Settings are the usual Samsung CDC ones: 115200 8N1 (baud is nominal on
/// USB CDC), no flow control, DTR and RTS asserted. Reads use
/// COMMTIMEOUTS with a short inter-byte interval so short replies (the
/// 4-byte "LOKE") return promptly while <see cref="ReadExact(int)"/>
/// still loops over partial arrivals for PIT blocks.
/// </summary>
/// <summary>Line settings for one serial attempt (baud/DTR/RTS variants).</summary>
public readonly record struct SerialOptions(int BaudRate = 115200, bool Dtr = true, bool Rts = true)
{
    public static readonly SerialOptions Default = new();
    public string Label => $"{BaudRate} 8N1 DTR={(Dtr ? "on" : "off")} RTS={(Rts ? "on" : "off")}";
}

public sealed class SerialTransport : ISamsungTransport
{
    public SerialOptions Options { get; set; } = SerialOptions.Default;

    internal const int DefaultTimeoutMs = 10000;
    private const int ReadIntervalMs = 100;
    // A command packet must go out as ONE WriteFile: the bootloader
    // frames by USB transfer, and splitting a 1024-byte packet into
    // 512+512 transfers (2.5.3) left the PIT command unanswered on
    // the real SM-M115F even though ODIN/LOKE and session begin got
    // through. The Win32 31 failure that motivated chunking was on
    // the old non-overlapped open; writes are overlapped now. The
    // 512-byte chunking stays only as a fallback if a single write
    // is rejected before any byte is sent.
    internal const int WriteChunkSize = 512;
    // Purge with CLEAR only: PURGE_TXABORT/RXABORT can leave the
    // ssudmdm pipe in an error state where the next write fails.
    internal const uint PurgeFlags = PurgeTxClear | PurgeRxClear;

    private SafeFileHandle? _file;
    private bool _disposed;
    private bool _overlapped;
    private bool _commConfigured;

    // ssudmdm can keep the COM port "busy" (Win32 5) for a short while
    // after our own previous session (PIT/Read Info) closed its handle,
    // and a just-closed Odin/other tool releases slowly too. Retrying
    // the OPEN (no bytes sent yet) is always safe; 2.7.4 failed the
    // flash instantly on Win32 5 right after a successful PIT read in
    // the same app run.
    internal const int OpenRetryAttempts = 12;
    internal const int OpenRetryDelayMs = 500;
    internal static bool IsBusyError(int error) => error is 5 or 32;

    private SafeFileHandle OpenWithRetry(string path, uint shareMode, out int error)
    {
        for (var attempt = 1; ; attempt++)
        {
            var file = CreateFile(path, GenericRead | GenericWrite,
                shareMode, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
            if (!file.IsInvalid) { error = 0; return file; }
            error = Marshal.GetLastWin32Error();
            file.Dispose();
            if (!IsBusyError(error) || attempt >= OpenRetryAttempts)
                return file; // invalid; caller reports `error`
            System.Threading.Thread.Sleep(OpenRetryDelayMs);
        }
    }

    public string PortName { get; private set; } = "";
    public string Description { get; private set; } = "COM serial (not open)";

    public void Open(SamsungComPort port) => Open(port.PortName, port.Description);

    /// <summary>
    /// Open a device-interface path directly (COMPORT/MODEM/Samsung
    /// interface symlink of the CDC child), overlapped. This reaches the
    /// ssudmdm/usbser driver object even when Windows assigned no COM
    /// port name — the exact failure seen on a real SM-M115F in
    /// Download mode ("CDC Composite" present, no COM port).
    /// Comm-state setup is best-effort here: some modem drivers reject
    /// DCB changes yet still move bytes, and overlapped waits enforce
    /// the timeouts either way.
    /// </summary>
    public void OpenPath(string devicePath, string description)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
            throw new SamsungProtocolException("Empty device interface path.");
        PortName = "";
        Description = description;
        _overlapped = true;
        _file = OpenWithRetry(devicePath, 0, out var error);
        if (_file.IsInvalid)
        {
            _file.Dispose();
            // Some drivers demand shared access on the interface symlink.
            _file = OpenWithRetry(devicePath,
                FileShareRead | FileShareWrite, out var error2);
            if (_file.IsInvalid)
            {
                _file.Dispose();
                _file = null;
                throw new SamsungProtocolException(
                    $"Could not open {Description} path {devicePath} " +
                    $"(Win32 {error}, shared retry Win32 {error2}). " +
                    (error == 5 || error2 == 5
                        ? "The interface is busy — close Odin or any other flashing tool and retry."
                        : "Check the Samsung USB driver and cable, then retry."),
                    new Win32Exception(error2));
            }
        }
        Configure(bestEffort: true);
    }

    public void Open(string portName) => Open(portName, null);

    public void Open(string portName, string? description)
    {
        var normalized = SamsungComPortDetector.NormalizePortName(portName)
            ?? throw new SamsungProtocolException($"'{portName}' is not a COM port name.");
        PortName = normalized;
        Description = string.IsNullOrWhiteSpace(description)
            ? $"{normalized} serial"
            : $"{normalized} serial ({description})";

        // \\.\COMn form works for COM10 and above too. Exclusive access:
        // a serial port held by Odin/another tool must fail loudly here
        // instead of interleaving bytes with it. Overlapped, like the
        // interface-path open: non-overlapped writes to ssudmdm failed
        // with Win32 31 on the 1024-byte session-begin packet after the
        // ODIN/LOKE handshake had already succeeded on COM6.
        _overlapped = true;
        _file = OpenWithRetry($@"\\.\{normalized}", 0, out var error);
        if (_file.IsInvalid)
        {
            _file.Dispose();
            _file = null;
            throw new SamsungProtocolException(
                $"Could not open {Description} (Win32 {error}) after " +
                $"{OpenRetryAttempts} open retries. " +
                (IsBusyError(error)
                    ? "The port stayed busy — close Odin/any other flashing tool (and any second Mego Suite window), then retry."
                    : "Check the Samsung USB driver and cable, then retry."),
                new Win32Exception(error));
        }

        // Best-effort comm-state: if ssudmdm rejects a DCB change the
        // port can still move bytes, and overlapped waits enforce the
        // timeouts. _commConfigured is reported in diagnostics.
        Configure(bestEffort: true);
    }

    private void Configure(bool bestEffort)
    {
        var handle = _file!;
        SetupComm(handle, 16384, 16384); // RX/TX queues; best effort
        if (!GetCommState(handle, out var dcb))
        {
            if (bestEffort) { _commConfigured = false; return; }
            throw Fail($"GetCommState failed on {Description}.");
        }
        dcb.DcbLength = (uint)Marshal.SizeOf<Dcb>();
        dcb.BaudRate = (uint)Options.BaudRate;
        dcb.Flags = BuildDcbFlags(Options.Dtr, Options.Rts);
        dcb.ByteSize = 8;
        dcb.Parity = 0;   // NOPARITY
        dcb.StopBits = 0; // ONESTOPBIT
        if (dcb.XonLim == 0) dcb.XonLim = 2048;
        if (dcb.XoffLim == 0) dcb.XoffLim = 512;
        if (dcb.XonChar == 0) dcb.XonChar = 0x11;
        if (dcb.XoffChar == 0) dcb.XoffChar = 0x13;
        if (!SetCommState(handle, ref dcb))
        {
            if (!bestEffort)
                throw Fail($"SetCommState failed on {Description}; the Samsung driver rejected 115200 8N1 with DTR/RTS on.");
            _commConfigured = false;
            return;
        }
        _commConfigured = true;
        SetTimeouts(DefaultTimeoutMs);
        // Assert DTR/RTS explicitly as well as via the DCB; some CDC
        // drivers only honour the escape. Failure is not fatal.
        EscapeCommFunction(handle, Options.Dtr ? SetDtr : ClrDtr);
        EscapeCommFunction(handle, Options.Rts ? SetRts : ClrRts);
        // Let DTR/RTS and any SET_LINE_CODING settle before handshaking.
        System.Threading.Thread.Sleep(50);
        // Drop anything stale from a previous session before handshaking.
        PurgeComm(handle, PurgeFlags);
        ClearCommError(handle, out _, IntPtr.Zero);
    }

    /// <summary>
    /// DCB flag word: fBinary, fDtrControl=ENABLE, fRtsControl=ENABLE;
    /// no hardware/software flow control, no parity/error/null handling.
    /// Pure, so --selfcheck can verify the exact bits.
    /// </summary>
    internal static uint BuildDcbFlags() => BuildDcbFlags(dtr: true, rts: true);

    internal static uint BuildDcbFlags(bool dtr, bool rts) =>
        (1u << 0)   // fBinary
        | (dtr ? (1u << 4) : 0u)   // fDtrControl = ENABLE (01 in bits 4-5)
        | (rts ? (1u << 12) : 0u); // fRtsControl = ENABLE (01 in bits 12-13)

    /// <summary>
    /// COMMTIMEOUTS for one read budget: a short inter-byte interval so a
    /// short reply returns as soon as the device stops sending, plus a
    /// total cap so a silent device can never hang the UI. Pure, so
    /// --selfcheck can verify it.
    /// </summary>
    internal static CommTimeouts BuildTimeouts(int readTotalMs) => new()
    {
        ReadIntervalTimeout = ReadIntervalMs,
        ReadTotalTimeoutMultiplier = 0,
        ReadTotalTimeoutConstant = (uint)Math.Max(1, readTotalMs),
        WriteTotalTimeoutMultiplier = 0,
        WriteTotalTimeoutConstant = DefaultTimeoutMs,
    };

    private void SetTimeouts(int readTotalMs)
    {
        if (!_commConfigured)
            return; // overlapped waits enforce the budget instead
        var timeouts = BuildTimeouts(readTotalMs);
        if (!SetCommTimeouts(_file!, ref timeouts) && !_overlapped)
            throw Fail($"SetCommTimeouts failed on {Description}.");
    }

    private SafeFileHandle Handle =>
        !_disposed && _file is { IsInvalid: false } file
            ? file
            : throw new SamsungProtocolException(
                $"Serial port {PortName} is not open.");

    public void Write(byte[] data)
    {
        var handle = Handle;
        if (data.Length == 0) { SendEmptyPacket(); return; }
        if (_overlapped)
        {
            // One overlapped WriteFile for the whole packet/buffer so
            // the USB transfer framing matches what the bootloader
            // expects (see WriteChunkSize note). NO chunked resend on
            // failure: if any of the packet reached the device,
            // resending it in 512-byte pieces corrupts the framing of
            // a bootloader that is already waiting for the next stage.
            var offset = 0;
            while (offset < data.Length)
            {
                // Large file parts get a long wait: the device may be
                // busy committing the previous sequence to flash
                // (2.7.2 died here with Win32 31 after PRISM seq 0).
                var sent = OverlappedIo(handle, data[offset..],
                    write: true, data.Length > 1024 ? 120000 : DefaultTimeoutMs);
                if (sent == 0)
                    throw new SamsungProtocolException(
                        $"Serial write timed out on {Description} ({offset}/{data.Length} bytes sent).");
                offset += sent;
            }
            return;
        }
        var done = 0;
        while (done < data.Length)
        {
            var take = Math.Min(WriteChunkSize, data.Length - done);
            var chunk = data[done..(done + take)];
            if (_overlapped)
            {
                var sent = OverlappedIo(handle, chunk, write: true, DefaultTimeoutMs);
                if (sent == 0)
                    throw new SamsungProtocolException(
                        $"Serial write timed out on {Description} ({done}/{data.Length} bytes sent).");
                done += sent;
                continue;
            }
            if (!WriteFile(handle, chunk, (uint)chunk.Length, out var written, IntPtr.Zero))
                throw Fail($"Serial write failed on {Description} ({done}/{data.Length} bytes sent).");
            if (written == 0)
                throw new SamsungProtocolException(
                    $"Serial write timed out on {Description} ({done}/{data.Length} bytes sent).");
            done += (int)written;
        }
        // No FlushFileBuffers: overlapped completion already means the
        // driver accepted the bytes, and flushing ssudmdm can stall or
        // error the pipe before the device reply arrives.
    }

    /// <summary>
    /// Zero-length write (empty bulk packet), best effort: ssudmdm
    /// turns it into the empty transfer the bootloader expects after
    /// each standard packet. Errors are swallowed on purpose.
    /// </summary>
    public void SendEmptyPacket()
    {
        try
        {
            var handle = Handle;
            if (_overlapped)
                OverlappedIo(handle, Array.Empty<byte>(), write: true, 1000);
            else
                WriteFile(handle, Array.Empty<byte>(), 0, out _, IntPtr.Zero);
        }
        catch { /* empty packet is best effort */ }
    }

    public byte[] Read(int length) => Read(length, DefaultTimeoutMs);

    public byte[] Read(int length, int timeoutMs)
    {
        var handle = Handle;
        if (length <= 0)
            return Array.Empty<byte>();
        SetTimeouts(timeoutMs);
        var buffer = new byte[length];
        if (_overlapped)
        {
            var read = OverlappedIo(handle, buffer, write: false, timeoutMs);
            if (read == 0)
                throw new SamsungProtocolException(
                    $"Serial read timed out on {Description} after {timeoutMs} ms with no reply. " +
                    "Is the phone still in Download mode?");
            return buffer[..read];
        }
        if (!ReadFile(handle, buffer, (uint)length, out var got, IntPtr.Zero))
            throw Fail($"Serial read failed on {Description} (device disconnected?).");
        if (got == 0)
            throw new SamsungProtocolException(
                $"Serial read timed out on {Description} after {timeoutMs} ms with no reply. " +
                "Is the phone still in Download mode?");
        return buffer[..(int)got];
    }

    public byte[] ReadExact(int length) => ReadExact(length, DefaultTimeoutMs);

    public byte[] ReadExact(int length, int timeoutMs)
    {
        var result = new byte[length];
        var offset = 0;
        var watch = Stopwatch.StartNew();
        while (offset < length)
        {
            var remaining = timeoutMs - (int)watch.ElapsedMilliseconds;
            if (remaining <= 0)
                throw new SamsungProtocolException(
                    $"Serial read timed out on {Description} after {offset}/{length} bytes.");
            var chunk = Read(length - offset, remaining);
            chunk.CopyTo(result, offset);
            offset += chunk.Length;
        }
        return result;
    }

    private SamsungProtocolException Fail(string message)
    {
        var error = Marshal.GetLastWin32Error();
        return new SamsungProtocolException(
            $"{message} (Win32 {error})", new Win32Exception(error));
    }

    /// <summary>Drop queued RX/TX bytes (stale replies) before a retry.</summary>
    public void Purge()
    {
        try { PurgeComm(Handle, PurgeFlags); } catch { }
        try { ClearCommError(Handle, out _, IntPtr.Zero); } catch { }
    }

    /// <summary>Drop only queued RX bytes; never abort a pending TX.</summary>
    public void PurgeRx()
    {
        try { PurgeComm(Handle, PurgeRxClear); } catch { }
        try { ClearCommError(Handle, out _, IntPtr.Zero); } catch { }
    }

    /// <summary>Modem status lines for diagnostics (CTS/DSR/DCD/RI).</summary>
    public string ModemStatus()
    {
        try
        {
            if (!GetCommModemStatus(Handle, out var st)) return "modem-status unavailable";
            return $"CTS={(st & 0x10) != 0} DSR={(st & 0x20) != 0} RI={(st & 0x40) != 0} DCD={(st & 0x80) != 0} commConfigured={_commConfigured} overlapped={_overlapped}";
        }
        catch { return "modem-status unavailable"; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Cancel any pending overlapped I/O first so the driver
        // releases the port immediately instead of holding it busy
        // (Win32 5) for the next session in this same app run.
        try { if (_file is { IsInvalid: false } f) CancelIoEx(f, IntPtr.Zero); }
        catch { }
        _file?.Dispose();
        _file = null;
    }

    /// <summary>
    /// One overlapped ReadFile/WriteFile with a hard wait budget.
    /// Returns bytes transferred (0 = timed out with nothing, after
    /// cancelling the pending I/O); throws on a real I/O error.
    /// The buffer is pinned for the whole pending operation.
    /// </summary>
    private int OverlappedIo(SafeFileHandle handle, byte[] buffer, bool write, int timeoutMs)
    {
        var evt = CreateEvent(IntPtr.Zero, true, false, null);
        if (evt == IntPtr.Zero)
            throw Fail($"CreateEvent failed on {Description}.");
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var ov = new NativeOverlapped { EventHandle = evt };
            bool started = write
                ? WriteFile(handle, buffer, (uint)buffer.Length, out var done, ref ov)
                : ReadFile(handle, buffer, (uint)buffer.Length, out done, ref ov);
            if (started)
                return (int)done;
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorIoPending)
                throw new SamsungProtocolException(
                    $"Serial {(write ? "write" : "read")} failed on {Description} (Win32 {error}).",
                    new Win32Exception(error));
            var wait = WaitForSingleObject(evt, (uint)Math.Max(1, timeoutMs));
            if (wait != WaitObject0)
            {
                CancelIoEx(handle, ref ov);
                // Block until the cancel really lands: the buffer must stay
                // pinned while the driver owns it. Keep any partial bytes.
                var done2 = GetOverlappedResult(handle, ref ov, out var partial, true);
                if (wait == WaitTimeout
                    && (done2 || Marshal.GetLastWin32Error() == ErrorOperationAborted))
                    return (int)partial;
                throw Fail($"Serial {(write ? "write" : "read")} wait failed on {Description} ({buffer.Length} bytes).");
            }
            if (!GetOverlappedResult(handle, ref ov, out var transferred, false))
            {
                var err = Marshal.GetLastWin32Error();
                if (err == ErrorOperationAborted)
                    return 0;
                throw new SamsungProtocolException(
                    $"Serial {(write ? "write" : "read")} failed on {Description} (Win32 {err}).",
                    new Win32Exception(err));
            }
            return (int)transferred;
        }
        finally
        {
            pin.Free();
            CloseHandle(evt);
        }
    }

    // ---- P/Invoke ----------------------------------------------------------
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x01, FileShareWrite = 0x02;
    private const uint OpenExisting = 3, FileFlagOverlapped = 0x40000000;
    private const int ErrorIoPending = 997, ErrorOperationAborted = 995;
    private const uint WaitObject0 = 0, WaitTimeout = 0x102;
    private const uint PurgeTxAbort = 0x0001, PurgeRxAbort = 0x0002;
    private const uint PurgeTxClear = 0x0004, PurgeRxClear = 0x0008;
    private const uint SetRts = 3, ClrRts = 4, SetDtr = 5, ClrDtr = 6;

    [StructLayout(LayoutKind.Sequential)]
    internal struct CommTimeouts
    {
        public uint ReadIntervalTimeout;
        public uint ReadTotalTimeoutMultiplier;
        public uint ReadTotalTimeoutConstant;
        public uint WriteTotalTimeoutMultiplier;
        public uint WriteTotalTimeoutConstant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint DcbLength;
        public uint BaudRate;
        public uint Flags;
        public ushort Reserved;
        public ushort XonLim;
        public ushort XoffLim;
        public byte ByteSize;
        public byte Parity;
        public byte StopBits;
        public byte XonChar;
        public byte XoffChar;
        public byte ErrorChar;
        public byte EofChar;
        public byte EvtChar;
        public ushort Reserved1;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess,
        uint shareMode, IntPtr securityAttributes, uint creationDisposition,
        uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle file, byte[] buffer,
        uint bytesToRead, out uint bytesRead, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle file, byte[] buffer,
        uint bytesToWrite, out uint bytesWritten, IntPtr overlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOverlapped
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public uint Offset;
        public uint OffsetHigh;
        public IntPtr EventHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle file, byte[] buffer,
        uint bytesToRead, out uint bytesRead, ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle file, byte[] buffer,
        uint bytesToWrite, out uint bytesWritten, ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateEvent(IntPtr attributes, bool manualReset,
        bool initialState, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(SafeFileHandle file,
        ref NativeOverlapped overlapped, out uint bytesTransferred, bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle file,
        ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle file,
        IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle file, out Dcb dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle file, ref Dcb dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle file,
        ref CommTimeouts timeouts);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetupComm(SafeFileHandle file, uint inQueue, uint outQueue);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PurgeComm(SafeFileHandle file, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool EscapeCommFunction(SafeFileHandle file, uint function);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushFileBuffers(SafeFileHandle file);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommModemStatus(SafeFileHandle file, out uint status);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ClearCommError(SafeFileHandle file, out uint errors,
        IntPtr stat);
}
