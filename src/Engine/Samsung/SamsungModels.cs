namespace MegoSuite.Client.Engine.Samsung;

/// <summary>A Samsung device found on USB in Download mode (read-only discovery).</summary>
public sealed record SamsungUsbDevice(
    string DevicePath, int VendorId, int ProductId,
    int InterfaceNumber = -1, string Serial = "")
{
    public string Display => $"VID_{VendorId:X4} PID_{ProductId:X4}"
        + (InterfaceNumber >= 0 ? $" MI_{InterfaceNumber:D2}" : "")
        + (Serial.Length > 0 ? $" ({Serial})" : "");
}

/// <summary>One partition entry parsed from a PIT table.</summary>
public sealed record PitPartition(
    int BinaryType, int DeviceType, int Identifier, int Attributes,
    int BlockSizeOrOffset, int BlockCount, string Name, string FlashFilename)
{
    public override string ToString() =>
        $"{Name}  •  id {Identifier}  •  blocks {BlockCount}  •  {FlashFilename}";
}

/// <summary>Parsed PIT table (header + partitions).</summary>
public sealed record PitTable(int EntryCount, IReadOnlyList<PitPartition> Partitions, byte[] Raw);

/// <summary>
/// Result of a read-only Download-mode session.
/// <see cref="TransportDescription"/> names the transport that actually
/// worked ("WinUSB VID_04E8 PID_685D" or "COM3 serial (...)"); when the
/// session ran over COM, <see cref="Device"/>'s path is the port name.
/// </summary>
public sealed record SamsungSessionInfo(
    SamsungUsbDevice Device, string HandshakeReply, int DeviceType, PitTable? Pit,
    string TransportDescription = "", DvifInfo? Dvif = null);

public sealed class SamsungProtocolException : Exception
{
    public SamsungProtocolException(string message) : base(message) { }
    public SamsungProtocolException(string message, Exception inner) : base(message, inner) { }
}
