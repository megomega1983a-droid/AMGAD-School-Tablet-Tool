using System.Text.RegularExpressions;

namespace MegoSuite.Client.Engine;

/// <summary>
/// Minimal adapter for the Download engine in this read-only integration.
/// Only the binary-derivation helper is ported from the full MegoSuite
/// SamsungAtInfo (which also parses AT-command replies for MTP mode);
/// that parser is intentionally not included here because the Download
/// report path needs only DeriveBinary. Behaviour copied verbatim from
/// the full version: trim, uppercase, first matching compiled pattern.
/// </summary>
public static class SamsungAtInfo
{
    private static readonly Regex[] BinaryPatterns =
    {
        new(@"^[A-Z]\d{3}[A-Z]?[A-Z]{2}[US]([0-9A-Z])[A-Z][A-Z0-9]{2}\d$",
            RegexOptions.Compiled),
        new(@"^[A-Z]\d{3}[A-Z]\d[A-Z]{2}[US]([0-9A-Z])[A-Z][A-Z0-9]{2}\d$",
            RegexOptions.Compiled),
        new(@"^[A-Z]\d{3}[A-Z]?[A-Z]{3}([0-9A-Z])[A-Z][A-Z0-9]{2}\d$",
            RegexOptions.Compiled),
    };

    internal static string DeriveBinary(string version)
    {
        var v = (version ?? "").Trim().ToUpperInvariant();
        foreach (var pattern in BinaryPatterns)
        {
            var m = pattern.Match(v);
            if (m.Success) return m.Groups[1].Value;
        }
        return "";
    }
}
