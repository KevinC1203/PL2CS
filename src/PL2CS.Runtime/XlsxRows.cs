using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace PL2CS.Runtime;

public static class XlsxRows
{
    public static List<List<string>> ReadFirstSheet(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var shared = ReadShared(zip);
        var names = zip.Entries
            .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal))
            .Select(e => e.FullName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        List<List<string>>? fallback = null;
        foreach (var name in names)
        {
            var rows = ReadSheet(zip, shared, name);
            bool trade = rows.Any(r => r.Any(c =>
                c.Contains("交易編號", StringComparison.Ordinal) ||
                c.Equals("Trade #", StringComparison.OrdinalIgnoreCase)));
            if (trade) return rows;
            fallback ??= rows;
        }
        return fallback ?? throw new InvalidDataException("no worksheet");
    }

    private static List<List<string>> ReadSheet(ZipArchive zip, List<string> shared, string name)
    {
        var sheet = zip.GetEntry(name) ?? throw new InvalidDataException(name);
        using var s = sheet.Open();
        var doc = XDocument.Load(s);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rows = new List<List<string>>();
        foreach (var row in doc.Descendants(ns + "row"))
        {
            var cells = new Dictionary<int, string>();
            int max = 0;
            foreach (var c in row.Elements(ns + "c"))
            {
                int col = ColIndex((string?)c.Attribute("r") ?? "A");
                max = Math.Max(max, col);
                string t = (string?)c.Attribute("t") ?? "";
                var v = c.Element(ns + "v")?.Value ?? c.Element(ns + "is")?.Value ?? "";
                if (t == "s" && int.TryParse(v, out var si) && si >= 0 && si < shared.Count) v = shared[si];
                else if (t != "s" && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                    v = num.ToString("R", CultureInfo.InvariantCulture);
                cells[col] = v;
            }
            var list = new List<string>();
            for (int i = 0; i <= max; i++) list.Add(cells.TryGetValue(i, out var val) ? val : "");
            rows.Add(list);
        }
        return rows;
    }

    private static List<string> ReadShared(ZipArchive zip)
    {
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry == null) return [];
        using var s = entry.Open();
        var doc = XDocument.Load(s);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        return doc.Descendants(ns + "si").Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))).ToList();
    }

    private static int ColIndex(string cellRef)
    {
        int n = 0;
        foreach (var ch in cellRef)
        {
            if (char.IsDigit(ch)) break;
            n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return Math.Max(0, n - 1);
    }
}
