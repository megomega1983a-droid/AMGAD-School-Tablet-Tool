using System.IO;
using System.Text;

namespace MegoSuite.Client.Engine.Samsung;

/// <summary>
 /// Mego Suite's own Samsung Download-mode protocol engine (clean-room from the
 /// publicly documented wire format; no Odin binary or third-party code).
 /// Read-only integration copy for AMGAD School Tablet Tool v5: Probe and
 /// ReadPit only. The flash/write paths (file transfer 0x66, FlashPackages,
 /// Exit/Reboot session-close variants) were intentionally excluded from
 /// this copy at compile time; the UI in this tool references Probe only.
 /// Wire format: after the ASCII "ODIN" -> "LOKE" handshake, commands are
 /// fixed 1024-byte bulk packets of little-endian int32 fields:
 /// [command, subcommand, arg0, ...]. Replies are 8 bytes: [command, value].
 /// PIT data itself arrives in 500-byte blocks.
 /// </summary>
/// <summary>
/// Session-close variants of command 0x67, from the publicly documented
/// wire format: the variant is the packet's subcommand field (offset 4),
/// with no further arguments. INTERNAL: only the locked session-end
/// methods below use this; nothing in the UI can reach it. The shutdown
/// variant some write-ups list (0x03) is deliberately not included: it is
/// less consistently documented and has no use here.
/// </summary>
internal enum SamsungSessionEndMode
{
    /// <summary>[0x67, 0x00] — end the session, stay in Download mode.</summary>
    EndSession = 0x00,
    /// <summary>[0x67, 0x01] — end the session and reboot normally.</summary>
    Reboot = 0x01,
    /// <summary>[0x67, 0x02] — end the session and reboot back into Download mode.</summary>
    RebootToDownloadMode = 0x02,
}

public sealed class SamsungDownloadProtocol : IDisposable
{
    private const int PacketSize = 1024;
    private const int PitBlockSize = 500;
    private const int CmdSession = 0x64;
    private const int CmdPit = 0x65;
    private const int CmdFileTransfer = 0x66;
    private const int CmdCloseSession = 0x67;
    private const int FilePartReply = 0x00;
    // Exact handshake bytes: ASCII "ODIN" (4F 44 49 4E), no terminator.
    internal static readonly byte[] OdinBytes = { 0x4F, 0x44, 0x49, 0x4E };
    internal const string SessionRecoveryGuidance =
        "If this keeps timing out the phone is likely stuck in a half-open Download session from a previous attempt (it answers ODIN only once per Download boot): unplug USB, hold Volume Down + Power for ~7 seconds to leave Download mode, re-enter Download mode, reconnect USB, close Odin/other tools, then retry PIT once.";

    // File-transfer geometry from the publicly documented wire format:
    // an image is sent in sequences of up to 30 parts, each part a fixed
    // 128 KiB bulk transfer (last part zero-padded), each part acked by
    // the device with an 8-byte [0x66, partIndex] reply.
    // 1 MiB parts are negotiated with 0x64/0x05 when the device reports a
    // non-zero default packet size; otherwise the 128 KiB default stays.
    private const int DefaultFilePartSize = 131072;
    private const int LargeFilePartSize = 1048576;
    private int _filePartSize = DefaultFilePartSize;
    private int _sequenceMaxParts = 800;

    // A device answers ODIN only once per Download-mode boot. Remember that
    // we already did it, so the next connection resumes without it.
    private static volatile bool _deviceGreeted;

    // Single ownership of the Download device: PIT, Read Info, Exit
    // and Flash sessions in this app can never overlap and fight over
    // COM6 (2.7.4 flash died Win32 5 "port busy" right after PIT).
    private static readonly SemaphoreSlim SessionGate = new(1, 1);
    private bool _handshakeDone;
    private bool _sessionEnded;
    // 2.8.5: keep the read session OPEN and reuse it for repeated
    // PIT/Info/flash in the same run. Ending [0x67,0] after every read
    // while _deviceGreeted stayed true made the next read resume into
    // a dead session (timeout, then ODIN into wrong framing) — the
    // user had to unplug/replug. Cached session = no replug.
    private static SamsungDownloadProtocol? _cached;
    // Set only by Probe (read-only): read DVIF before ODIN.
    private static volatile bool _nextSessionDvif;
    public DvifInfo? Dvif { get; private set; }
    private static DvifInfo? _lastDvif;

    private ISamsungTransport? _transport;
    private bool _disposed;

    public SamsungUsbDevice? Device { get; private set; }
    /// <summary>The COM port in use, when the session runs over serial; otherwise null.</summary>
    public SamsungComPort? ComPort { get; private set; }
    /// <summary>Transport that connected, e.g. "WinUSB VID_04E8 PID_685D" or "COM3 serial (...)".</summary>
    public string TransportDescription { get; private set; } = "";
    public string HandshakeReply { get; private set; } = "";
    public int DeviceType { get; private set; }

    /// <summary>Download-mode devices visible as WinUSB interfaces.</summary>
    public static IReadOnlyList<SamsungUsbDevice> Discover() => WinUsbTransport.Discover();

    /// <summary>Present Samsung Download-mode COM ports (Samsung driver CDC/modem).</summary>
    public static IReadOnlyList<SamsungComPort> DiscoverComPorts() =>
        SamsungComPortDetector.Detect();

    /// <summary>
    /// Every present Samsung Download VID/PID interface (composite
    /// children, driver service, COM name, interface path), ranked.
    /// This is what makes Exit/PIT work when the CDC composite has no
    /// COM port assigned. Opens nothing.
    /// </summary>
    public static IReadOnlyList<SamsungInterfaceCandidate> DiscoverInterfaces() =>
        SamsungInterfaceDetector.Detect();

    /// <summary>Diagnostics from the last auto-transport attempt (candidates + errors).</summary>
    public static string LastTransportDiagnostics { get; private set; } = "";

    // Ordered stage trace of the last connection attempt, with elapsed
    // ms, so one screenshot shows exactly where PIT/Read Info stopped:
    // open -> ODIN sent -> LOKE hex -> session begin reply -> PIT size
    // -> blocks -> end. Reset at the start of every auto-transport run.
    private static readonly List<string> TraceLog = new();
    private static readonly System.Diagnostics.Stopwatch TraceWatch = new();
    public static string LastStageTrace { get; private set; } = "";
    private bool _greetedThisConnection;

    private static void ResetTrace()
    {
        lock (TraceLog) { TraceLog.Clear(); LastStageTrace = ""; }
        TraceWatch.Restart();
    }

    private static void Trace(string stage)
    {
        lock (TraceLog)
        {
            if (TraceLog.Count < 80)
                TraceLog.Add($"[+{TraceWatch.ElapsedMilliseconds}ms] {stage}");
            LastStageTrace = string.Join(" > ", TraceLog);
        }
    }

    /// <summary>True when a Download-mode device is present on WinUSB or COM. Opens nothing.</summary>
    public static bool IsDownloadDevicePresent() =>
        Discover().Count > 0 || DiscoverComPorts().Count > 0;

    /// <summary>Async <see cref="IsDownloadDevicePresent"/> for UI polling.</summary>
    public static async Task<bool> IsDownloadDevicePresentAsync(
        CancellationToken ct = default) =>
        await Task.Run(IsDownloadDevicePresent, ct).ConfigureAwait(false);

    /// <summary>Open the device over WinUSB and run the ODIN/LOKE handshake + session begin.</summary>
    public void Connect(SamsungUsbDevice device)
    {
        var usb = new WinUsbTransport();
        try
        {
            usb.Open(device);
        }
        catch
        {
            usb.Dispose();
            throw;
        }
        Device = device;
        ComPort = null;
        Attach(usb);
        Handshake();
    }

    /// <summary>Open the device over its COM port and run the ODIN/LOKE handshake + session begin.</summary>
    public void ConnectCom(SamsungComPort port)
    {
        var serial = new SerialTransport();
        try
        {
            serial.Open(port);
        }
        catch
        {
            serial.Dispose();
            throw;
        }
        // Device stays populated for existing UI; its path is the port name.
        Device = new SamsungUsbDevice(port.PortName, port.VendorId, port.ProductId);
        ComPort = port;
        Attach(serial);
        Handshake();
    }

    /// <summary>
    /// Open one enumerated interface candidate: by its device-interface
    /// path when it has a serial-like one, otherwise by COM name, then
    /// handshake. <paramref name="preferComName"/> flips the order for
    /// the second attempt on the same candidate.
    /// </summary>
    public void ConnectCandidate(SamsungInterfaceCandidate candidate,
        bool preferComName = false, SerialOptions? options = null)
    {
        var serial = new SerialTransport { Options = options ?? SerialOptions.Default };
        try
        {
            var usePath = !preferComName
                          && candidate.IsSerialLike
                          && !string.IsNullOrEmpty(candidate.DevicePath);
            if (usePath)
                serial.OpenPath(candidate.DevicePath,
                    $"interface {candidate.Display}");
            else if (!string.IsNullOrEmpty(candidate.PortName))
                serial.Open(candidate.PortName, candidate.Description);
            else if (!string.IsNullOrEmpty(candidate.DevicePath))
                serial.OpenPath(candidate.DevicePath,
                    $"interface {candidate.Display}");
            else
                throw new SamsungProtocolException(
                    $"Candidate {candidate.Display} has neither an interface path nor a COM port.");
        }
        catch
        {
            serial.Dispose();
            throw;
        }
        Device = new SamsungUsbDevice(
            string.IsNullOrEmpty(candidate.PortName)
                ? candidate.DevicePath : candidate.PortName,
            candidate.VendorId, candidate.ProductId,
            candidate.InterfaceNumber);
        ComPort = string.IsNullOrEmpty(candidate.PortName)
            ? null
            : new SamsungComPort(candidate.PortName, candidate.Description,
                candidate.VendorId, candidate.ProductId,
                candidate.InstanceId, candidate.DriverService);
        Attach(serial);
        Handshake();
    }

    private void Attach(ISamsungTransport transport)
    {
        _transport?.Dispose();
        _transport = transport;
        TransportDescription = transport.Description;
    }

    private ISamsungTransport Transport =>
        _transport ?? throw new SamsungProtocolException(
            "Not connected to a Download-mode device.");

    private void Handshake()
    {
        if (_deviceGreeted)
        {
            try
            {
                if (_transport is SerialTransport resumed) resumed.PurgeRx();
                // DVIF is a pre-handshake text query. On a resumed
                // connection (same app run, device re-entered Download
                // or previous session ended) 2.7.9 consumed the request
                // without sending it, so the report stayed unavailable
                // even on a fresh Download entry. Ask before resuming
                // the session; best-effort, then purge and resume PIT
                // exactly as before if it does not answer.
                if (_nextSessionDvif) { _nextSessionDvif = false; Dvif = TryReadDvif() ?? _lastDvif; }
                Trace($"resuming greeted session via {TransportDescription} (no ODIN)");
                BeginSessionWithRetry();
                HandshakeReply = "LOKE (resumed)";
                _greetedThisConnection = true;
                _handshakeDone = true;
                return;
            }
            catch (SamsungProtocolException)
            {
                // Phone was probably restarted: greet it again.
                _deviceGreeted = false;
            }
        }

        // Send ODIN exactly once per connection, with NO empty packet
        // during the handshake: 2.5.8 sent a zero-length packet right
        // after ODIN (and after LOKE) and the real SM-M115F stopped
        // answering entirely (ODIN x6, nothing received, every line
        // variant). Empty packets now start only with the session-begin
        // command packet (SendPacket/Command), as before 2.5.8.
        // Re-sending ODIN repeatedly is also harmful: if LOKE was
        // missed the bootloader already expects the 1024-byte session
        // packet, and extra "ODIN" bytes corrupt that framing. So on
        // timeout/garbage we instead try session begin directly — that
        // recovers a device already greeted by a previous attempt.
        // DVIF device record: plain ASCII text command BEFORE the
        // handshake (read-only; model/CSC/AP/FWVER/unique/storage/
        // vendor/disk/DID). Only on the Probe path, never before a
        // flash, and fully best-effort: any failure is traced and the
        // ODIN handshake proceeds exactly as before.
        if (_nextSessionDvif) { _nextSessionDvif = false; Dvif = TryReadDvif() ?? _lastDvif; }
        string? handshakeError = null;
        try
        {
            if (_transport is SerialTransport serial) serial.PurgeRx();
            Trace($"ODIN sent via {TransportDescription}");
            Transport.Write(OdinBytes);
            // Read exactly the 4-byte LOKE: reading more could swallow
            // bytes that belong to the next reply on a fast device.
            var reply = Transport.Read(4, 3000);
            if (reply.Length < 4)
            {
                var more = Transport.ReadExact(4 - reply.Length, 1000);
                reply = reply.Concat(more).ToArray();
            }
            HandshakeReply = Encoding.ASCII.GetString(reply)
                .TrimEnd('\0', ' ', '\r', '\n');
            Trace($"handshake reply '{HandshakeReply}' hex={Convert.ToHexString(reply)}");
            if (!HandshakeReply.StartsWith("LOKE", StringComparison.Ordinal))
                handshakeError = $"unexpected reply '{HandshakeReply}' " +
                    $"hex={Convert.ToHexString(reply)}";
            else
                _greetedThisConnection = true;
        }
        catch (SamsungProtocolException ex)
        {
            handshakeError = ex.Message;
        }
        if (handshakeError != null)
        {
            try
            {
                if (_transport is SerialTransport serial) serial.PurgeRx();
                Trace("no LOKE; trying session begin directly (recovery)");
                BeginSessionWithRetry();
                HandshakeReply = "LOKE (recovered session)";
                _greetedThisConnection = true;
                _deviceGreeted = true;
                _handshakeDone = true;
                return;
            }
            catch (SamsungProtocolException)
            {
                var status = _transport is SerialTransport st
                    ? $" {st.ModemStatus()} settings={st.Options.Label}."
                    : "";
                throw new SamsungProtocolException(
                    $"Handshake timed out over {TransportDescription}: sent ODIN once " +
                    $"(4F 44 49 4E, no empty packet), {handshakeError}." +
                    status + " " + SessionRecoveryGuidance);
            }
        }
        _deviceGreeted = true;
        // Let the bootloader settle after LOKE before the first
        // 1024-byte command packet.
        System.Threading.Thread.Sleep(50);
        BeginSessionWithRetry();
        // Only now is the session usable. Setting this before
        // BeginSession (the old code) blocked WithAutoTransport from
        // falling back to another candidate/variant when the
        // session-begin write failed on the real device (Win32 31).
        _handshakeDone = true;
    }

    /// <summary>
    /// Best-effort DVIF read on a fresh (not yet greeted) connection.
    /// Reads until the reply goes idle; returns null on any failure so
    /// the handshake/PIT flow is never broken by it.
    /// </summary>
    private DvifInfo? TryReadDvif()
    {
        var raw = new List<byte>();
        var chunks = 0;
        try
        {
            if (_transport is SerialTransport serial) serial.PurgeRx();
            // Exact wire bytes from open-source protocol facts: ASCII
            // "DVIF" (44 56 49 46), no terminator and no empty packet,
            // sent before ODIN; the record comes back in one bulk
            // reply (read up to 1024 bytes, then drain briefly in case
            // the serial driver split it).
            Trace("DVIF sent (44 56 49 46, no terminator, read-only)");
            Transport.Write(Encoding.ASCII.GetBytes("DVIF"));
            var first = true;
            while (raw.Count < 8192)
            {
                byte[] chunk;
                try { chunk = Transport.Read(1024, first ? 1200 : 150); }
                catch (SamsungProtocolException) { break; }
                if (chunk.Length == 0) break;
                first = false;
                chunks++;
                raw.AddRange(chunk);
                var textSoFar = Encoding.ASCII.GetString(raw.ToArray());
                if (DvifInfo.Parse(textSoFar) is { Model.Length: > 0, Ver.Length: > 0 })
                    break;
            }
            var text = Encoding.ASCII.GetString(raw.ToArray());
            var info = DvifInfo.Parse(text);
            // Diagnostics without identifiers: length, chunk count,
            // first bytes hex (framing only) and which keys arrived.
            var headHex = raw.Count == 0 ? "-"
                : Convert.ToHexString(raw.Take(Math.Min(16, raw.Count)).ToArray());
            var keys = string.Join(",", DvifInfo.KeysIn(text));
            Trace(info != null
                ? $"DVIF OK: {raw.Count} bytes in {chunks} chunk(s), head={headHex}, keys={keys}, model={info.Model} sales={info.Sales} ver={info.Ver}"
                : $"DVIF no usable reply: {raw.Count} bytes in {chunks} chunk(s), head={headHex}, keys={(keys.Length == 0 ? "-" : keys)}");
            if (info != null) _lastDvif = info;
            return info;
        }
        catch (Exception ex)
        {
            Trace($"DVIF failed (ignored): {raw.Count} bytes in {chunks} chunk(s), {ex.Message}");
            return null;
        }
        finally
        {
            if (_transport is SerialTransport s) s.PurgeRx();
        }
    }

    /// <summary>
    /// Session begin with retries: on the real SM-M115F the ODIN/LOKE
    /// handshake succeeded on COM6 but the 1024-byte begin packet
    /// failed to write (Win32 31) or went unanswered. The device is
    /// still waiting for that first command packet, so resending it
    /// (after an RX-only purge) is safe and does not need a new ODIN.
    /// </summary>
    private void BeginSessionWithRetry()
    {
        SamsungProtocolException? last = null;
        // Some bootloaders take a long time to answer session begin
        // (reference tools warn it can take up to ~2 minutes on some
        // devices); a 4s budget with purge+resend can interrupt a slow
        // begin and corrupt framing. Wait properly first, retry once.
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                Trace($"session begin attempt {attempt} sent [0x64/0x00 arg=5]");
                BeginSession(attempt == 1 ? 8000 : 5000);
                Trace($"session begun, device type/value 0x{DeviceType:X}");
                return;
            }
            catch (SamsungProtocolException ex)
            {
                last = ex;
                Trace($"session begin attempt {attempt} failed: {ex.Message}");
                if (_transport is SerialTransport serial) serial.PurgeRx();
                System.Threading.Thread.Sleep(200);
            }
        }
        var status = _transport is SerialTransport st
            ? $" {st.ModemStatus()} settings={st.Options.Label}."
            : "";
        throw new SamsungProtocolException(
            $"Session begin failed over {TransportDescription} after " +
            $"2 attempts (handshake reply '{HandshakeReply}').{status} " +
            (last?.Message ?? ""), last!);
    }

    private void BeginSession(int timeoutMs = 10000)
    {
        // The reply value is the device's default packet size (0 = fixed).
        DeviceType = Command(CmdSession, 0x00, 0x05, timeoutMs);
        if (_transport is SerialTransport)
        {
            // Real SM-M115F 2.7.2: CACHE committed, PRISM sequence 0
            // (30 x 1 MiB) committed, then the next write died Win32 31.
            // ssudmdm serial cannot sustain 1 MiB parts / 30 MiB commits;
            // keep the documented 128 KiB parts and small sequences.
            _filePartSize = DefaultFilePartSize;
            _sequenceMaxParts = 30;
            Trace("serial transport: keeping 128 KiB parts, 30-part sequences");
            return;
        }
        if (DeviceType == 0) { Trace("packet-size negotiation skipped (value 0)"); return; }
        // Packet-size negotiation is BEST EFFORT: PIT read and Read Info
        // do not need 1 MiB geometry, so a failed/refused negotiation
        // must never kill an otherwise begun session (it previously
        // threw out of BeginSession and PIT was never even requested).
        // Reference behaviour: the negotiation acks with 0; a non-zero
        // ack keeps the 128 KiB default.
        try
        {
            if (Command(CmdSession, 0x05, LargeFilePartSize, timeoutMs) == 0)
            {
                _filePartSize = LargeFilePartSize;
                _sequenceMaxParts = 30;
                Trace("packet size negotiated to 1 MiB");
            }
            else Trace("packet-size negotiation refused; keeping 128 KiB");
        }
        catch (SamsungProtocolException ex)
        {
            Trace($"packet-size negotiation failed (ignored, PIT unaffected): {ex.Message}");
        }
    }

    /// <summary>Close the read-only session ([0x67, 0x00]); best effort.</summary>
    private void TryEndReadSession()
    {
        // Fully best-effort: a session-end hiccup (any exception type,
        // not just protocol) must never turn a complete PIT read into
        // a failure or clear its result in the UI.
        if (_sessionEnded) return;
        _sessionEnded = true;
        // After [0x67,0] the bootloader expects a fresh DVIF/ODIN
        // greeting, NOT a resumed session-begin.
        _deviceGreeted = false;
        try { SendSessionEndPacket(SamsungSessionEndMode.EndSession, ackTimeoutMs: 3000); }
        catch (Exception ex) { Trace($"session end ignored: {ex.Message}"); }
    }

    /// <summary>
    /// Bytes to read for PIT block <paramref name="index"/> of a PIT of
    /// <paramref name="size"/> bytes: 500 for full blocks, only the
    /// remainder for a short final block (12288 -&gt; block 24 = 288).
    /// Pure, so --selfcheck can pin the real-device case.
    /// </summary>
    internal static int PitBlockLength(int size, int index) =>
        Math.Min(PitBlockSize, size - index * PitBlockSize);

    /// <summary>Dump and parse the device PIT. Pure read; nothing is written.</summary>
    public PitTable ReadPit()
    {
        int size;
        Trace("PIT dump request sent [0x65/0x01]");
        try { size = Command(CmdPit, 0x01, 0, 8000); } // dump request -> total PIT size
        catch (SamsungProtocolException ex)
        {
            throw new SamsungProtocolException(
                $"PIT dump request (0x65/0x01) failed over {TransportDescription} " +
                $"(handshake '{HandshakeReply}', device type 0x{DeviceType:X}): {ex.Message}", ex);
        }
        if (size <= 0 || size > 1024 * 1024)
            throw new SamsungProtocolException($"Device reported implausible PIT size: {size}.");

        Trace($"PIT size reply: {size} bytes");
        var data = new byte[size];
        var blocks = (size + PitBlockSize - 1) / PitBlockSize;
        for (var i = 0; i < blocks; i++)
        {
            SendPacket(CmdPit, 0x02, i); // request block i
            // Full blocks are 500 bytes, but the FINAL block carries
            // only the remaining bytes on the real SM-M115F: PIT size
            // 12288 = 24*500 + 288, and reading a padded 500 there
            // timed out at block 25/25 after ~9898 ms waiting for 212
            // bytes the device never sends (2.6.3 screenshot, LOKE and
            // blocks 1-24 already fine). Read exactly the remaining
            // length; ReadExact still accumulates partial arrivals.
            var want = PitBlockLength(size, i);
            byte[] block;
            try { block = Transport.ReadExact(want, 6000); }
            catch (SamsungProtocolException ex)
            {
                Trace($"PIT block {i + 1}/{blocks} FAILED: {ex.Message}");
                throw new SamsungProtocolException(
                    $"PIT block {i + 1}/{blocks} (size {size}) failed over " +
                    $"{TransportDescription}: {ex.Message}", ex);
            }
            Trace($"PIT block {i + 1}/{blocks} received ({want} bytes)");
            Array.Copy(block, 0, data, i * PitBlockSize, want);
            if (want < PitBlockSize)
            {
                // Some bootloaders DO pad the final block to 500.
                // Drain that padding best-effort so the end-transfer
                // ack stays aligned; on a short-final-block device
                // this simply times out quietly (PIT already complete).
                var padLeft = PitBlockSize - want;
                var drained = 0;
                while (drained < padLeft)
                {
                    try
                    {
                        var pad = Transport.Read(padLeft - drained, 120);
                        if (pad.Length == 0) break;
                        drained += pad.Length;
                    }
                    catch (SamsungProtocolException) { break; }
                }
                Trace(drained > 0
                    ? $"final PIT block padding drained ({drained} bytes)"
                    : "final PIT block was short (no padding)");
            }
        }
        // All PIT bytes are in hand. Some bootloaders send a trailing
        // empty packet before expecting end-transfer (Heimdall fact);
        // drain briefly, then end the dump BEST EFFORT: a failed end
        // ack must not throw away a complete PIT read.
        try
        {
            var trailing = Transport.Read(8, 120);
            Trace($"trailing bytes before PIT end: {Convert.ToHexString(trailing)}");
        }
        catch (SamsungProtocolException) { Trace("no trailing packet before PIT end"); }
        try
        {
            Command(CmdPit, 0x03, 0, 3000); // end dump
            Trace("PIT end-dump acked [0x65/0x03]");
        }
        catch (SamsungProtocolException ex)
        {
            Trace($"PIT end-dump failed (ignored, PIT complete): {ex.Message}");
        }
        PitTable table;
        try { table = PitParser.Parse(data); }
        catch (Exception ex)
        {
            Trace($"PIT parse FAILED after complete {data.Length}-byte dump: {ex.Message}");
            throw new SamsungProtocolException(
                $"PIT downloaded complete ({data.Length} bytes) but parsing failed: {ex.Message}", ex);
        }
        Trace($"PIT parse OK: {table.Partitions.Count} partitions");
        return table;
    }

    /// <summary>
    /// Build the 1024-byte session-close packet for <paramref name="mode"/>:
    /// little-endian int32 fields [0x67, mode, 0, ...], zero-padded.
    /// Pure construction (no USB), so --selfcheck can verify the exact
    /// bytes. Unknown variants are refused rather than sent blind.
    /// </summary>
    internal static byte[] BuildSessionEndPacket(SamsungSessionEndMode mode)
    {
        if (!Enum.IsDefined(mode))
            throw new SamsungProtocolException(
                $"Unknown session-end variant 0x{(int)mode:X2}; refusing to build the packet.");
        return BuildPacket(CmdCloseSession, (int)mode);
    }

    /// <summary>
    /// Write one 0x67 session-close packet and read its 8-byte
    /// [0x67, value] ack, returning the ack value. BuildSessionEndPacket
    /// validates the variant; its exact bytes go on the wire, so what
    /// --selfcheck verifies is what is sent. Throws on write failure,
    /// ack timeout/disconnect, or a mismatched reply command.
    /// </summary>
    private int SendSessionEndPacket(SamsungSessionEndMode mode, int ackTimeoutMs)
    {
        WriteSessionEndPacket(mode);
        return ReadSessionEndAck(mode, ackTimeoutMs);
    }

    private void WriteSessionEndPacket(SamsungSessionEndMode mode)
    {
        Transport.Write(BuildSessionEndPacket(mode));
        Transport.SendEmptyPacket();
    }

    private int ReadSessionEndAck(SamsungSessionEndMode mode, int ackTimeoutMs)
    {
        var reply = Transport.ReadExact(8, ackTimeoutMs);
        var replyCmd = BitConverter.ToInt32(reply, 0);
        var value = BitConverter.ToInt32(reply, 4);
        if (replyCmd != CmdCloseSession)
            throw new SamsungProtocolException(
                $"Protocol mismatch over {TransportDescription}: sent command " +
                $"0x{CmdCloseSession:X2}/0x{(int)mode:X2}, device replied " +
                $"0x{replyCmd:X2} value 0x{value:X}.");
        return value;
    }

    /// <summary>
    private static byte[] ReadUpTo(Stream stream, int capacity)
    {
        var buffer = new byte[capacity];
        var filled = 0;
        while (filled < capacity)
        {
            var read = stream.Read(buffer, filled, capacity - filled);
            if (read == 0)
                break;
            filled += read;
        }
        if (filled == capacity)
            return buffer;
        var exact = new byte[filled];
        Array.Copy(buffer, exact, filled);
        return exact;
    }

    /// <summary>
    /// Convenience: discover the Download device, connect (WinUSB first,
    /// COM fallback), optionally read PIT. Read-only.
    /// </summary>
    public static SamsungSessionInfo Probe(bool readPit)
    {
        _nextSessionDvif = true;
        try
        {
            return WithAutoTransport(proto =>
            {
                PitTable? pit;
                try { pit = readPit ? proto.ReadPit() : null; }
                catch
                {
                    // Leave the device in a clean state: a half-open PIT
                    // session poisons the next attempt in the same run.
                    proto.TryEndReadSession();
                    throw;
                }
                // Success: leave session open (cached) for the next read.
                return new SamsungSessionInfo(
                    proto.Device!, proto.HandshakeReply, proto.DeviceType, pit,
                    proto.TransportDescription, proto.Dvif ?? _lastDvif);
            }, retryFreshOnCachedFailure: true);
        }
        finally { _nextSessionDvif = false; }
    }

    /// <summary>
    /// Run <paramref name="action"/> on a connected session. Attempt
    /// order: WinUSB, then every serial-like interface candidate
    /// (ssudmdm/usbser CDC child by interface path, then by COM name),
    /// then plain COM ports. A WinUSB device, its CDC children and its
    /// COM port are the same phone, not several devices. On total
    /// failure the exception lists every candidate seen (kind, MI,
    /// driver service, COM name, path) and the error each attempt got,
    /// so the next failure is diagnosable from the panel alone.
    /// </summary>
    private static T WithAutoTransport<T>(
        Func<SamsungDownloadProtocol, T> action,
        CancellationToken ct = default, bool retryFreshOnCachedFailure = false)
    {
        SessionGate.Wait(ct);
        try { return WithAutoTransportLocked(action, ct, retryFreshOnCachedFailure); }
        finally { SessionGate.Release(); }
    }

    private static void ClearCache()
    {
        _cached?.Dispose();
        _cached = null;
    }

    private static T WithAutoTransportLocked<T>(
        Func<SamsungDownloadProtocol, T> action,
        CancellationToken ct = default, bool retryFreshOnCachedFailure = false)
    {
        ct.ThrowIfCancellationRequested();
        // Reuse the open session (repeated PIT/Info, PIT->flash) with
        // no unplug/replug and no new ODIN.
        if (_cached is { _disposed: false, _sessionEnded: false } cached)
        {
            try
            {
                Trace($"reusing open session via {cached.TransportDescription}");
                var reused = action(cached);
                if (cached._sessionEnded) ClearCache();
                return reused;
            }
            catch (SamsungProtocolException ex)
            {
                Trace($"cached session failed: {ex.Message}");
                cached.TryEndReadSession();
                ClearCache();
                _deviceGreeted = false;
                if (!retryFreshOnCachedFailure) throw;
                Trace("retrying fresh (DVIF + ODIN) after cached failure");
            }
        }
        else if (_cached != null) ClearCache();
        ResetTrace();
        var usbDevices = Discover();
        var comPorts = DiscoverComPorts();
        var candidates = DiscoverInterfaces();
        var serialCandidates = candidates.Where(c => c.IsSerialLike).ToList();
        Trace($"candidates: WinUSB x{usbDevices.Count}, COM x{comPorts.Count}, " +
              $"serial interfaces x{serialCandidates.Count}" +
              (serialCandidates.Count > 0 ? $" best={serialCandidates[0].Display}" : ""));
        LastTransportDiagnostics =
            "Candidates: " + (candidates.Count == 0
                ? "(none)"
                : string.Join("; ", candidates.Select(c => c.DiagnosticsLine)));
        if (usbDevices.Count == 0 && comPorts.Count == 0
            && serialCandidates.Count == 0)
            throw new SamsungProtocolException(
                "No Samsung Download-mode device found on WinUSB, COM or " +
                "any CDC interface (VID 04E8, PID 685D/6860). Put the phone " +
                "in Download mode, connect USB and install the Samsung driver. "
                + LastTransportDiagnostics);
        if (usbDevices.Count > 1)
            throw new SamsungProtocolException(
                $"{usbDevices.Count} Download-mode devices connected; connect exactly one.");

        var errors = new List<string>();
        Exception? lastError = null;

        T? Try(string label, Action<SamsungDownloadProtocol> connect,
            out bool ok)
        {
            ok = false;
            ct.ThrowIfCancellationRequested();
            var proto = new SamsungDownloadProtocol();
            try
            {
                connect(proto);
                var result = action(proto);
                ok = true;
                LastTransportDiagnostics += $" | Connected via {label}.";
                return result;
            }
            catch (SamsungProtocolException ex)
                when (!proto._handshakeDone && !proto._greetedThisConnection)
            {
                // Fall through only when this attempt never greeted the
                // device (open failure / no LOKE). Once LOKE arrived the
                // device state has changed: storming other candidates,
                // paths and line variants with more ODIN/session packets
                // poisons the half-open session and hides the real stage
                // that failed, so that error propagates immediately.
                lastError = ex;
                errors.Add($"{label}: {ex.Message}");
                Trace($"attempt '{label}' failed before greeting: {ex.Message}");
                return default;
            }
            finally
            {
                if (ok && !proto._sessionEnded && !proto._disposed)
                {
                    // Keep session open for the next read/flash.
                    ClearCache();
                    _cached = proto;
                }
                else
                {
                    // Deterministic release before any next attempt
                    // opens the same COM port, plus a short settle so
                    // ssudmdm drops the busy state (Win32 5 in 2.7.4).
                    proto.Dispose();
                    System.Threading.Thread.Sleep(300);
                }
            }
        }

        if (usbDevices.Count == 1 && serialCandidates.Count == 0)
        {
            var r = Try($"WinUSB {usbDevices[0].Display}",
                p => p.Connect(usbDevices[0]), out var ok);
            if (ok) return r!;
        }

        // Interface candidates, best first; each unique open target once.
        var triedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attempts = 0;
        foreach (var candidate in serialCandidates)
        {
            if (attempts >= 4) break;
            // COM name first when Windows assigned one (the path Odin
            // uses); interface path second, and never a MODEM/TAPI
            // path for a port we can already open by name — opening it
            // disturbs the same ssudmdm device object.
            foreach (var preferCom in AttemptModes(candidate))
            {
                var target = preferCom
                    ? "com:" + candidate.PortName
                    : "path:" + candidate.DevicePath;
                if (!triedTargets.Add(target))
                    continue;
                attempts++;
                var label = preferCom
                    ? $"COM {candidate.PortName} ({candidate.Display})"
                    : $"interface {candidate.Display}";
                var r = Try(label,
                    p => p.ConnectCandidate(candidate, preferCom), out var ok);
                if (ok) return r!;
                if (attempts >= 4) break;
            }
        }

        // Line-setting variants on the best candidate: some ssudmdm
        // builds only answer with DTR-only or a different nominal baud.
        if (serialCandidates.Count > 0)
        {
            var best = serialCandidates[0];
            // Baud is nominal on USB CDC, so baud variants only added
            // poisoning attempts; DTR/RTS line variants are the ones
            // that can matter, and only before any greeting.
            foreach (var opt in new[]
            {
                new SerialOptions(115200, Dtr: true, Rts: false),
                new SerialOptions(115200, Dtr: false, Rts: false),
            })
            {
                if (attempts >= 6) break;
                attempts++;
                var preferCom = !string.IsNullOrEmpty(best.PortName);
                var r = Try($"variant {opt.Label} on {best.Display}",
                    p => p.ConnectCandidate(best, preferCom, opt), out var ok);
                if (ok) return r!;
            }
        }

        foreach (var port in comPorts)
        {
            if (!triedTargets.Add("com:" + port.PortName))
                continue;
            var r = Try($"COM serial {port.Display}",
                p => p.ConnectCom(port), out var ok);
            if (ok) return r!;
        }

        if (errors.Count == 0)
            errors.Add("no serial-like interface candidate could be opened");
        LastTransportDiagnostics += " | Errors: " + string.Join(" | ", errors);
        throw new SamsungProtocolException(
            "Could not talk to the Download-mode device. " +
            string.Join(" | ", errors) +
            " || " + LastTransportDiagnostics +
            " Check the Samsung driver and cable, and close Odin or any " +
            "other flashing tool. " + SessionRecoveryGuidance,
            lastError!);
    }

    /// <summary>
    /// Open order for one candidate: true = by COM name, false = by
    /// device-interface path. COM name first when present, then the
    /// device-interface path directly (including MODEM/ModemClass) as
    /// a fallback — on the real device the COM6 open never answered
    /// ODIN, so the path open must still be tried. Pure, for --selfcheck.
    /// </summary>
    internal static bool[] AttemptModes(SamsungInterfaceCandidate candidate)
    {
        var hasCom = !string.IsNullOrEmpty(candidate.PortName);
        var hasPath = !string.IsNullOrEmpty(candidate.DevicePath);
        var pathIsDataPath = candidate.InterfaceKind is "COMPORT" or "Samsung" or "MODEM" or "Ports" or "ModemClass";
        if (hasCom && hasPath && pathIsDataPath) return new[] { true, false };
        if (hasCom) return new[] { true };
        if (hasPath) return new[] { false };
        return Array.Empty<bool>();
    }

    private int Command(int cmd, int sub, int arg0 = 0, int timeoutMs = 10000)
    {
        SendPacket(cmd, sub, arg0);
        var reply = Transport.ReadExact(8, timeoutMs);
        // No empty packet after RECEIVING: the documented empty packet
        // follows packets we SEND. An extra empty transfer after every
        // reply is not part of the reference flow and some bootloaders
        // (samloader's skip_empty_send devices) misbehave with it.
        var replyCmd = BitConverter.ToInt32(reply, 0);
        var value = BitConverter.ToInt32(reply, 4);
        if (replyCmd != cmd)
            throw new SamsungProtocolException(
                $"Protocol mismatch: sent command 0x{cmd:X2}/0x{sub:X2}, " +
                $"device replied 0x{replyCmd:X2} value 0x{value:X}.");
        return value;
    }

    /// <summary>
    /// Pure construction of a fixed 1024-byte command packet:
    /// little-endian int32 fields [cmd, sub, arg0, ...], zero-padded.
    /// Split out from <see cref="SendPacket"/> so packet layouts can be
    /// verified by --selfcheck without a device.
    /// </summary>
    internal static byte[] BuildPacket(int cmd, int sub, params int[] args)
    {
        var packet = new byte[PacketSize];
        BitConverter.GetBytes(cmd).CopyTo(packet, 0);
        BitConverter.GetBytes(sub).CopyTo(packet, 4);
        for (var i = 0; i < args.Length; i++)
            BitConverter.GetBytes(args[i]).CopyTo(packet, 8 + i * 4);
        return packet;
    }

    private void SendPacket(int cmd, int sub, params int[] args)
    {
        Transport.Write(BuildPacket(cmd, sub, args));
        // Empty packet after every standard packet: required by
        // newer bootloaders to process the command (see
        // ISamsungTransport.SendEmptyPacket).
        Transport.SendEmptyPacket();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transport?.Dispose();
    }
}
