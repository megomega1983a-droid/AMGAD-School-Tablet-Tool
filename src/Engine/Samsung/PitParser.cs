using System.Text;

namespace MegoSuite.Client.Engine.Samsung;

/// <summary>
/// Parser for Samsung PIT (Partition Information Table) data.
/// Layout (little-endian): header 28 bytes — magic, entry count, then 5
/// reserved ints; each entry 132 bytes — 9 ints (binary type, device
/// type, identifier, attributes, update attributes, block size/offset,
/// block count, file offset, file size) then three 32-byte ASCII names
/// (partition, flash filename, FOTA filename). Read-only parsing only.
///
/// Two magics are known: the documented 0x12348765 and 0x12349876, seen
/// on Amgad's real device (complete 12288-byte dump, 25/25 blocks,
/// end-dump acked, then "Bad PIT magic 0x12349876"). The variant is
/// accepted only when the rest of the header/entry layout parses
/// sanely (count bounds, exact fit, printable partition names), so a
/// garbage reply still fails — with header diagnostics attached.
/// </summary>
public static class PitParser
{
    public const int Magic = 0x12348765;
    public const int VariantMagic = 0x12349876;
    private const int HeaderSize = 28;
    private const int EntrySize = 132;

    public static PitTable Parse(byte[] data)
    {
        if (data.Length < HeaderSize)
            throw new SamsungProtocolException(
                $"PIT data too short: {data.Length} bytes. {Diagnostics(data)}");
        var magic = BitConverter.ToInt32(data, 0);
        var count = BitConverter.ToInt32(data, 4);
        if (magic is not (Magic or VariantMagic))
            throw new SamsungProtocolException(
                $"Bad PIT magic 0x{magic:X8} (expected 0x{Magic:X8} or " +
                $"0x{VariantMagic:X8}); device reply was not a PIT table. " +
                Diagnostics(data));
        if (count <= 0 || count > 512)
            throw new SamsungProtocolException(
                $"Implausible PIT entry count: {count}. {Diagnostics(data)}");
        var needed = HeaderSize + count * EntrySize;
        if (data.Length < needed)
            throw new SamsungProtocolException(
                $"PIT truncated: header says {count} entries ({needed} bytes) " +
                $"but got {data.Length} bytes. {Diagnostics(data)}");

        var parts = new List<PitPartition>(count);
        for (var i = 0; i < count; i++)
        {
            var o = HeaderSize + i * EntrySize;
            int I(int field) => BitConverter.ToInt32(data, o + field * 4);
            string S(int offset) => Encoding.ASCII.GetString(data, o + offset, 32).TrimEnd('\0', ' ');
            parts.Add(new PitPartition(
                BinaryType: I(0), DeviceType: I(1), Identifier: I(2), Attributes: I(3),
                BlockSizeOrOffset: I(5), BlockCount: I(6),
                Name: S(36), FlashFilename: S(68)));
        }

        // Sanity gate, decisive for the variant magic: a real PIT has
        // printable partition names. Garbage that merely starts with a
        // known magic must not be presented as partitions.
        var printable = parts.Count(x => IsPrintableName(x.Name));
        if (printable == 0 || printable < (count + 1) / 2)
            throw new SamsungProtocolException(
                $"PIT magic 0x{magic:X8} with {count} entries but only " +
                $"{printable} printable partition names; refusing to " +
                $"present this as a PIT table. {Diagnostics(data)}");
        return new PitTable(count, parts, data);
    }

    private static bool IsPrintableName(string name) =>
        name.Length > 0 && name.All(c => c is >= '!' and <= '~');

    /// <summary>Header fields + first bytes, for parse-failure reports.</summary>
    private static string Diagnostics(byte[] data)
    {
        var ints = new List<string>();
        for (var i = 0; i + 4 <= Math.Min(data.Length, HeaderSize); i += 4)
            ints.Add($"0x{BitConverter.ToInt32(data, i):X8}");
        var first = Convert.ToHexString(data.AsSpan(0, Math.Min(data.Length, 32)));
        return $"Header ints: [{string.Join(", ", ints)}]; " +
               $"first {Math.Min(data.Length, 32)} bytes: {first}; " +
               $"total {data.Length} bytes.";
    }
}
