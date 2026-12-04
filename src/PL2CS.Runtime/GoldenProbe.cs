using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PL2CS.Runtime;

/// <summary>
/// Compares a probe's per-bar variable values with the CSV that tools/golden/golden_export.el prints in
/// MultiCharts (header: Date,Time,CurrentBar,Open,High,Low,Close,Volume,var1,var2,...).
/// </summary>
public static class GoldenProbe
{
    private static readonly Regex Block = new(@"\{GOLDEN-PRINT-BEGIN\}.*?\{GOLDEN-PRINT-END\}", RegexOptions.Singleline | RegexOptions.IgnoreCase);

    /// <summary>Removes the MultiCharts-only file-output blocks, leaving the probe PL2CS runs.</summary>
    public static string Strip(string source) => Block.Replace(source, "");

    public sealed record Mismatch(int CurrentBar, string Column, double Expected, double Actual);

    public sealed class Report
    {
        public int Rows { get; init; }
        public int Columns { get; init; }
        public List<string> MissingColumns { get; } = [];
        public List<Mismatch> Mismatches { get; } = [];
        public List<string> Alignment { get; } = [];
        public bool Ok => Mismatches.Count == 0 && Alignment.Count == 0 && MissingColumns.Count == 0;

        public override string ToString()
        {
            var sb = new StringBuilder($"rows {Rows}, columns {Columns}, mismatches {Mismatches.Count}");
            foreach (var a in Alignment.Take(5)) sb.Append("\n  alignment: ").Append(a);
            foreach (var m in MissingColumns) sb.Append("\n  no PL2CS variable for column ").Append(m);
            foreach (var g in Mismatches.GroupBy(m => m.Column))
            {
                var f = g.First();
                sb.Append($"\n  {g.Key}: {g.Count()} bars differ; first at CurrentBar {f.CurrentBar}: MC {f.Expected:R} vs PL2CS {f.Actual:R}");
            }
            return sb.ToString();
        }
    }

    private static readonly string[] Fixed = ["date", "time", "currentbar", "open", "high", "low", "close", "volume"];

    /// <summary>
    /// Compares every non-fixed column with the variable of the same name. A value matches when
    /// |MC - PL2CS| &lt;= absTol + relTol * |MC| (MC prints 10 decimals).
    /// </summary>
    public static Report Compare(StrategyContext ctx, IReadOnlyList<Bar> bars, string csvText, double absTol = 2e-10, double relTol = 1e-9)
    {
        var lines = csvText.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var header = lines[0].Split(',').Select(h => h.Trim()).ToArray();
        int cb = Array.FindIndex(header, h => h.Equals("CurrentBar", StringComparison.OrdinalIgnoreCase));
        int di = Array.FindIndex(header, h => h.Equals("Date", StringComparison.OrdinalIgnoreCase));
        int ti = Array.FindIndex(header, h => h.Equals("Time", StringComparison.OrdinalIgnoreCase));
        if (cb < 0) throw new InvalidOperationException("golden CSV needs a CurrentBar column");
        var cols = new List<(int idx, string name, NumVar v)>();
        var report = new Report { Rows = lines.Length - 1, Columns = header.Length };
        for (int c = 0; c < header.Length; c++)
        {
            if (Fixed.Contains(header[c].ToLowerInvariant())) continue;
            var v = ctx.Variable(header[c]);
            if (v == null) report.MissingColumns.Add(header[c]); else cols.Add((c, header[c], v));
        }
        int first = ctx.FirstCalculatedIndex;
        foreach (var line in lines.Skip(1))
        {
            var f = line.Split(',');
            if (f.Length < header.Length) continue;
            int bar = (int)double.Parse(f[cb], CultureInfo.InvariantCulture);
            int k = bar - 1;
            int abs = first + k;
            if (abs < 0 || abs >= bars.Count) { report.Alignment.Add($"CurrentBar {bar} is outside the PL2CS run"); continue; }
            if (di >= 0 && ti >= 0)
            {
                var t = bars[abs].Time;
                double d = (t.Year - 1900) * 10000 + t.Month * 100 + t.Day, hm = t.Hour * 100 + t.Minute;
                if (Num(f[di]) != d || Num(f[ti]) != hm)
                    report.Alignment.Add($"CurrentBar {bar}: MC {f[di]} {f[ti]} vs PL2CS {t:yyyy-MM-dd HH:mm} (check --maxbarsback and the exported bars)");
            }
            foreach (var (idx, name, v) in cols)
            {
                double e = Num(f[idx]);
                double a = k < v.History.Count ? v.History[k] : double.NaN;
                if (!(Math.Abs(e - a) <= absTol + relTol * Math.Abs(e))) report.Mismatches.Add(new Mismatch(bar, name, e, a));
            }
        }
        return report;
    }

    private static double Num(string s) => double.Parse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
}
