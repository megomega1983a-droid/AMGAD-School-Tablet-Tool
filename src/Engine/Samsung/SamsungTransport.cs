namespace MegoSuite.Client.Engine.Samsung;

/// <summary>
/// Byte transport under the Samsung Download protocol. Two implementations:
/// <see cref="WinUsbTransport"/> (bulk pipes, needs the interface bound to
/// WinUSB) and <see cref="SerialTransport"/> (the CDC/modem COM port the
/// Samsung driver exposes in Download mode, which is what Odin talks to).
/// The protocol layer tries WinUSB first and falls back to COM, so both
/// must offer the same read/write contract:
///
/// - <see cref="Write"/> sends all bytes or throws
///   <see cref="SamsungProtocolException"/>.
/// - <see cref="Read(int)"/> returns whatever arrived (possibly fewer
///   bytes than asked, e.g. the 4-byte "LOKE" reply) and throws on
///   timeout/disconnect instead of returning an empty array.
/// - <see cref="ReadExact(int)"/> loops over short reads until the full
///   count arrived or the timeout budget is exhausted.
/// </summary>
internal interface ISamsungTransport : IDisposable
{
    /// <summary>Human-readable transport name for diagnostics, e.g. "WinUSB VID_04E8 PID_685D" or "COM3 serial".</summary>
    string Description { get; }

    void Write(byte[] data);

    /// <summary>
    /// Send a zero-length bulk packet (empty transfer), best effort.
    /// The Download bootloader expects an empty packet after every
    /// standard packet sent and after every packet received (the
    /// long-standing Heimdall/samloader behaviour); without it newer
    /// bootloaders can leave the next command unanswered, which is
    /// what the real SM-M115F did at the PIT stage on COM6. Failure
    /// is ignored: some drivers reject empty writes yet still move
    /// the real packets.
    /// </summary>
    void SendEmptyPacket();

    /// <summary>Read up to <paramref name="length"/> bytes with the default timeout.</summary>
    byte[] Read(int length);

    /// <summary>Read up to <paramref name="length"/> bytes, giving up after <paramref name="timeoutMs"/>.</summary>
    byte[] Read(int length, int timeoutMs);

    /// <summary>Read exactly <paramref name="length"/> bytes with the default timeout.</summary>
    byte[] ReadExact(int length);

    /// <summary>
    /// Read exactly <paramref name="length"/> bytes; <paramref name="timeoutMs"/>
    /// is the total budget across all short reads, not per chunk.
    /// </summary>
    byte[] ReadExact(int length, int timeoutMs);
}
