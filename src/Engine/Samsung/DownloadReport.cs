using System.Text;
using System.Text.RegularExpressions;

namespace MegoSuite.Client.Engine.Samsung;

/// <summary>
/// Full read-only Download-mode report builder (2.7.6). Pure formatting:
/// everything shown was actually read (USB descriptors, handshake/session,
/// PIT) or is labelled with its source (USB serial, last MTP/ADB read,
/// manual confirmation). The Odin protocol exposes no model/serial/IMEI/
/// firmware version, so those stay "unavailable" unless a labelled source
/// provided them — never invented. PIT hints are inferences from partition
/// names/sizes and are labelled as hints, with sizes estimated at
/// 512 bytes/block (the PIT block unit on Samsung devices).
/// </summary>
/// <summary>
/// Bootloader device record returned by the plain-ASCII "DVIF" text
/// command sent before the ODIN handshake in Download mode (the same
/// read-only record shop tools display: model, sales CSC, AP build,
/// FWVER, unique number, storage capacity/vendor/part, DID). Every
/// field is exactly what the device returned; missing stays empty.
/// </summary>
public sealed record DvifInfo(
    string Model, string Sales, string Ver, string Fwver, string Unique,
    string Capa, string Vendor, string Product, string Did,
    string Prov, string TmuTemp, string NadTemp)
{
    public bool HasAny => Model.Length + Sales.Length + Ver.Length
        + Unique.Length + Did.Length > 0;

    /// <summary>Keys present in a DVIF reply, for stage diagnostics. Pure.</summary>
    public static IReadOnlyList<string> KeysIn(string text) =>
        Regex.Matches(text ?? "", @"([A-Z][A-Z0-9_]{1,15})\s*[:=]")
            .Select(m => m.Groups[1].Value.ToUpperInvariant())
            .Distinct().ToList();

    /// <summary>
    /// Parse a DVIF record. Real bootloaders answer either
    /// "KEY: value" lines or the compact "@#KEY=value;KEY=value;"
    /// form (2.7.9 only accepted the colon form, so a real reply
    /// parsed to nothing). Pure.
    /// </summary>
    public static DvifInfo? Parse(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(text ?? "",
                     @"([A-Z][A-Z0-9_]{1,15})\s*[:=]\s*([^\r\n,;]+)"))
        {
            var key = m.Groups[1].Value.ToUpperInvariant();
            var value = m.Groups[2].Value.Trim().Trim('"');
            if (value.Length > 0 && value.Length <= 64 && !map.ContainsKey(key))
                map[key] = value;
        }
        string G(string k) => map.TryGetValue(k, out var v) ? v : "";
        var info = new DvifInfo(G("MODEL"), G("SALES"), G("VER"), G("FWVER"),
            G("UN"), G("CAPA"), G("VENDOR"), G("PRODUCT"), G("DID"),
            G("PROV"), G("TMU_TEMP"), G("NAD_TEMP"));
        return info.HasAny ? info : null;
    }
}

public static class DownloadReport
{
    public sealed record Input(
        bool Arabic,
        string? Detected,
        string? Model,          // already source-labelled by caller, or null
        string? Serial,         // already source-labelled by caller, or null
        string? ManualModel,
        string? Port,
        string? VidPid,
        string? Driver,
        string? Description,
        string Handshake,
        int? DeviceType,
        PitTable? Pit,
        DvifInfo? Dvif = null);

    public static string Build(Input i)
    {
        var ar = i.Arabic;
        string V(string? v) => string.IsNullOrWhiteSpace(v)
            ? (ar ? "غير متاح" : "unavailable") : v.Trim();
        var sb = new StringBuilder();
        void Line(string arText, string enText) =>
            sb.AppendLine(ar ? arText : enText);

        // 2.8.5: device info FIRST (DVIF, SamFw-style), no preamble.
        // Detected/description/device-type/handshake chatter removed;
        // port + serial + PIT follow in one compact block.
        var d = i.Dvif;
        string D(string? v) => V(string.IsNullOrWhiteSpace(v) ? null : v);
        var dvifModel = string.IsNullOrWhiteSpace(d?.Model) ? null : d!.Model.Trim();
        var model = dvifModel
            ?? (i.Model != null && i.Model.Contains("Composite Device",
                  StringComparison.OrdinalIgnoreCase) ? null : i.Model);
        var bit = d != null ? SamsungAtInfo.DeriveBinary(d.Ver) : "";
        Line($"الموديل: {V(model)}", $"Model: {V(model)}");
        Line($"CSC: {D(d?.Sales)}   •   إصدار AP: {D(d?.Ver)}",
             $"CSC: {D(d?.Sales)}   •   AP version: {D(d?.Ver)}");
        Line($"Bit: {D(bit)}   •   FWVER: {D(d?.Fwver)}   •   التخزين: {D(d?.Capa)}",
             $"Bit: {D(bit)}   •   FWVER: {D(d?.Fwver)}   •   Storage: {D(d?.Capa)}");
        Line($"الرقم الفريد: {D(d?.Unique)}", $"Unique number: {D(d?.Unique)}");
        Line($"الشركة: {D(d?.Vendor)}   •   القرص: {D(d?.Product)}   •   DID: {D(d?.Did)}",
             $"Vendor: {D(d?.Vendor)}   •   Disk: {D(d?.Product)}   •   DID: {D(d?.Did)}");
        if (!string.IsNullOrWhiteSpace(d?.Prov) || !string.IsNullOrWhiteSpace(d?.TmuTemp))
            Line($"PROV: {D(d?.Prov)}   •   TMU_TEMP: {D(d?.TmuTemp)}",
                 $"PROV: {D(d?.Prov)}   •   TMU_TEMP: {D(d?.TmuTemp)}");
        if (d is { Model.Length: > 0, Sales.Length: > 0 })
            Line($"الفيرموير: samfw.com/firmware/{d.Model}/{d.Sales}",
                 $"Firmware: samfw.com/firmware/{d.Model}/{d.Sales}");
        if (d == null)
            Line("DVIF ما ردتش — ادخل Download من جديد ودوس «قراءة معلومات Download» أول حاجة.",
                 "DVIF did not answer — re-enter Download and press “Read Download info” first.");
        if (!string.IsNullOrWhiteSpace(i.ManualModel))
            Line($"الموديل المؤكد يدويًا: {i.ManualModel!.Trim()} (تأكيد من المستخدم)",
                 $"Manually confirmed model: {i.ManualModel!.Trim()} (user-confirmed)");
        Line($"السيريال: {V(i.Serial)}   •   المنفذ: {V(i.Port)}   •   USB: {V(i.VidPid)}   •   التعريف: {V(i.Driver)}",
             $"Serial: {V(i.Serial)}   •   Port: {V(i.Port)}   •   USB: {V(i.VidPid)}   •   Driver: {V(i.Driver)}");
        Line("غير متاح من Download: IMEI، FRP/KG، البطارية (بتتقرا والجهاز شغال).",
             "Unavailable from Download: IMEI, FRP/KG, battery (read while booted).");
        if (i.Pit == null)
        {
            Line("PIT: لسه ما اتقرتش — دوس «قراءة معلومات Download» عشان تتقرا مع التقرير.",
                 "PIT: not read yet — press “Read Download info” to read it with the report.");
            return sb.ToString().TrimEnd();
        }

        var parts = i.Pit.Partitions;
        Line($"PIT: اتقرت ✅ {parts.Count} بارتيشن ({i.Pit.Raw.Length} بايت)",
             $"PIT: read ✅ {parts.Count} partitions ({i.Pit.Raw.Length} bytes)");

        foreach (var hint in Hints(parts, ar))
            sb.AppendLine("• " + hint);

        // 2.8.2: no per-partition list here — it duplicated the PIT
        // view. The full partition table lives in "Read PIT" only;
        // this report keeps the count + layout hints above.
        Line("قائمة البارتيشنز الكاملة في «قراءة PIT» — مش مكررة هنا.",
             "Full partition list is in “Read PIT” — not duplicated here.");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Estimated partition size at 512 bytes/block, humanised.</summary>
    internal static string Size(long blocks)
    {
        if (blocks <= 0) return "0 B";
        double bytes = blocks * 512.0;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var u = 0;
        while (bytes >= 1024 && u < units.Length - 1) { bytes /= 1024; u++; }
        return u == 0 ? $"{bytes:0} B" : $"{bytes:0.##} {units[u]}";
    }

    /// <summary>Firmware/layout hints inferred from PIT names — labelled hints.</summary>
    internal static List<string> Hints(IReadOnlyList<PitPartition> parts, bool ar)
    {
        var names = new HashSet<string>(
            parts.Select(p => p.Name.ToUpperInvariant()), StringComparer.Ordinal);
        bool Has(params string[] n) => n.Any(names.Contains);
        var hints = new List<string>();
        void Add(string a, string e) => hints.Add(ar ? a : e);

        var totalBlocks = parts.Sum(p => (long)Math.Max(0, p.BlockCount));
        Add($"إجمالي حجم البارتيشنز التقديري: {Size(totalBlocks)} (تقدير على أساس بلوك 512 بايت)",
            $"Estimated total partition size: {Size(totalBlocks)} (512-byte block estimate)");
        var userdata = parts.FirstOrDefault(p =>
            p.Name.Equals("USERDATA", StringComparison.OrdinalIgnoreCase));
        if (userdata != null)
            Add($"حجم USERDATA التقديري: {Size(userdata.BlockCount)}",
                $"Estimated USERDATA size: {Size(userdata.BlockCount)}");
        if (Has("SUPER"))
            Add("فيه بارتيشن SUPER: الجهاز بيستخدم Dynamic Partitions (أندرويد حديث)",
                "SUPER partition present: dynamic partitions (modern Android)");
        if (parts.Any(p => p.Name.EndsWith("_A", StringComparison.OrdinalIgnoreCase)
                        || p.Name.EndsWith("_B", StringComparison.OrdinalIgnoreCase)))
            Add("فيه بارتيشنز A/B: تحديثات سلسة (Seamless) مدعومة",
                "A/B partitions present: seamless updates supported");
        if (Has("PRISM", "OPTICS"))
            Add("فيه PRISM/OPTICS: ملف CSC بيكتب بارتيشنز المنطقة/المشغّل",
                "PRISM/OPTICS present: CSC writes region/carrier partitions");
        if (Has("VBMETA", "VBMETABAK"))
            Add("فيه VBMETA: التحقق من الإقلاع AVB مفعّل في التخطيط",
                "VBMETA present: AVB verified boot in the layout");
        if (Has("SBL1", "RPM", "TZ", "MODEMST1", "APNHLOS"))
            Add("أسماء البارتيشنز بتشير لمعالج Qualcomm (SBL1/RPM/TZ)",
                "Partition names suggest a Qualcomm chipset (SBL1/RPM/TZ)");
        else if (Has("EL3_MON", "BOOTLOADER", "EFS", "CP_DEBUG"))
            Add("أسماء البارتيشنز بتشير لمعالج Exynos",
                "Partition names suggest an Exynos chipset");
        if (Has("PARAM", "UP_PARAM"))
            Add("فيه PARAM: إعدادات شاشة Download/الإقلاع موجودة في التخطيط",
                "PARAM present: boot/Download-screen settings in the layout");
        var modem = parts.Where(p => p.DeviceType == 1).Select(p => p.Name).ToList();
        if (modem.Count > 0)
            Add($"بارتيشنز المودم (CP): {string.Join(", ", modem)}",
                $"Modem (CP) partitions: {string.Join(", ", modem)}");
        return hints;
    }

    public static string SelfCheck()
    {
        if (Size(0) != "0 B" || Size(2048) != "1 MB" || Size(2097152) != "1 GB")
            throw new InvalidOperationException("DownloadReport size estimate");
        var pit = new PitTable(3, new List<PitPartition>
        {
            new(0, 0, 1, 0, 0, 2048, "SBL1", "sbl1.mbn"),
            new(0, 0, 2, 0, 0, 2097152, "USERDATA", "userdata.img"),
            new(0, 1, 3, 0, 0, 1024, "MODEMST1", "modemst1.bin"),
        }, new byte[28 + 3 * 132]);
        var report = Build(new Input(true, "COM6", null, "R58M123ABCD (من USB)",
            "SM-M115F", "COM6", "VID_04E8 PID_685D", "ssudmdm", "Samsung",
            "نجحت ✅", 0x30000, pit));
        foreach (var needle in new[]
                 { "غير متاح", "SM-M115F", "3 بارتيشن", "USERDATA", "Qualcomm", "IMEI",
                   "مش مكررة هنا" })
            if (!report.Contains(needle))
                throw new InvalidOperationException("DownloadReport missing: " + needle);
        // 2.8.2: partition table must NOT be duplicated in the report.
        if (report.Contains("sbl1.mbn") || report.Contains("— id 1 —"))
            throw new InvalidOperationException("DownloadReport duplicates PIT list");
        var dvif = DvifInfo.Parse(
            "DVIF\r\nCAPA: 32\r\nDID: 0000752891EC\r\nFWVER: 1\r\n" +
            "MODEL: SM-M115F\r\nPRODUCT: GD6BMB\r\nPROV: PASS\r\n" +
            "SALES: EGY\r\nUN: H0000000000000000000\r\nVENDOR: SAMSUNG\r\n" +
            "VER: M115FXXS5CWK3\r\n");
        if (dvif == null || dvif.Model != "SM-M115F" || dvif.Sales != "EGY"
            || dvif.Capa != "32" || SamsungAtInfo.DeriveBinary(dvif.Ver) != "5")
            throw new InvalidOperationException("DownloadReport DVIF parse");
        // Compact wire form real bootloaders use: @#KEY=value;...;
        var dvifEq = DvifInfo.Parse(
            "@#CAPA=32;DID=0000752891EC;FWVER=1;MODEL=SM-M115F;" +
            "PRODUCT=GD6BMB;PROV=PASS;SALES=EGY;UN=H0000000000000000000;" +
            "VENDOR=SAMSUNG;VER=M115FXXS5CWK3;");
        if (dvifEq == null || dvifEq.Model != "SM-M115F" || dvifEq.Sales != "EGY"
            || dvifEq.Ver != "M115FXXS5CWK3" || dvifEq.Capa != "32"
            || !DvifInfo.KeysIn("@#MODEL=SM-M115F;VER=X;").Contains("MODEL"))
            throw new InvalidOperationException("DownloadReport DVIF equals parse");
        var withDvif = Build(new Input(false, "COM6", null, null, null,
            "COM6", "VID_04E8 PID_685D", "ssudmdm", "Samsung", "OK",
            0x30000, pit, dvif));
        foreach (var needle in new[]
                 { "SM-M115F", "EGY", "M115FXXS5CWK3", "Bit: 5", "FWVER: 1",
                   "Storage: 32", "SAMSUNG", "GD6BMB", "samfw.com/firmware/SM-M115F/EGY" })
            if (!withDvif.Contains(needle))
                throw new InvalidOperationException("DownloadReport DVIF missing: " + needle);
        // 2.8.5: top model line prefers DVIF over the USB composite name.
        var composite = Build(new Input(true, "WinUSB",
            "SAMSUNG Mobile USB CDC Composite Device", null, null,
            "COM6", "VID_04E8 PID_685D", "ssudmdm", "Samsung", "نجحت ✅",
            0x30000, pit, dvif));
        if (!composite.Contains("الموديل: SM-M115F")
            || composite.Contains("Composite Device"))
            throw new InvalidOperationException("DownloadReport DVIF model preference");
        var compositeNoDvif = Build(new Input(false, "WinUSB",
            "SAMSUNG Mobile USB CDC Composite Device", null, null,
            "COM6", null, null, null, "OK", 0x30000, pit));
        if (!compositeNoDvif.Contains("Model: unavailable")
            || compositeNoDvif.Contains("Composite Device"))
            throw new InvalidOperationException("DownloadReport composite not a model");
        if (!composite.StartsWith("الموديل: SM-M115F")
            || composite.Contains("الجهاز المكتشف") || composite.Contains("المصافحة"))
            throw new InvalidOperationException("DownloadReport device info not first");
        var noPit = Build(new Input(false, null, null, null, null, null, null,
            null, null, "not tried", null, null));
        if (!noPit.Contains("not read yet") || !noPit.Contains("unavailable"))
            throw new InvalidOperationException("DownloadReport no-PIT honesty");
        return "download report selfcheck ok";
    }
}
