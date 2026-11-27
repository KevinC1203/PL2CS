namespace PL2CS.Runtime;

/// <summary>Reads a MultiCharts trade-list workbook without taking a dependency on a third-party Excel package at runtime of the library. The CLI uses a tiny xlsx reader.</summary>
public static class TradeWorkbook
{
    public sealed class Expected
    {
        public List<Trade> Closed { get; } = [];
        public Trade? Open { get; set; }
    }

    public static Expected Load(string path, bool openPosition)
    {
        var exp = new Expected();
        var rows = XlsxRows.ReadFirstSheet(path);
        int start = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Any(c => c.Contains("交易編號", StringComparison.Ordinal) || c.Equals("Trade #", StringComparison.OrdinalIgnoreCase)))
            {
                start = i + 1;
                break;
            }
        }
        foreach (var row in rows.Skip(start))
        {
            if (row.Count == 0) continue;
            if (!string.IsNullOrEmpty(row[0]) && !string.IsNullOrWhiteSpace(Cell(row, 4)))
            {
                var t = new Trade
                {
                    EntrySignal = Cell(row, 3),
                    EntryTime = Stamp(row, 4, 5),
                    EntryPrice = Num(row, 6),
                    Quantity = (int)Num(row, 7),
                    Direction = Cell(row, 2).Contains("Short", StringComparison.OrdinalIgnoreCase) ? -1 : 1
                };
                if (exp.Closed.Count > 0 && exp.Closed[^1].ExitTime == null && exp.Open == null)
                {
                    // previous was unfinished; shouldn't happen
                }
                exp.Closed.Add(t);
            }
            else if (row.Count > 6 && exp.Closed.Count > 0 && !string.IsNullOrWhiteSpace(Cell(row, 4)))
            {
                var cur = exp.Closed[^1];
                cur.ExitSignal = Cell(row, 3);
                cur.ExitTime = Stamp(row, 4, 5);
                cur.ExitPrice = Num(row, 6);
                cur.Profit = cur.Direction > 0
                    ? (cur.ExitPrice - cur.EntryPrice) * 200 * cur.Quantity
                    : (cur.EntryPrice - cur.ExitPrice) * 200 * cur.Quantity;
            }
        }
        if (openPosition && exp.Closed.Count > 0 &&
            string.Equals(exp.Closed[^1].ExitSignal, "open", StringComparison.OrdinalIgnoreCase))
        {
            exp.Open = exp.Closed[^1];
            exp.Closed.RemoveAt(exp.Closed.Count - 1);
        }
        return exp;
    }

    private static string Cell(List<string> row, int i) => i < row.Count ? row[i] : "";
    private static double Num(List<string> row, int i) =>
        double.TryParse(Cell(row, i), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static DateTime Stamp(List<string> row, int dateCol, int timeCol)
    {
        var d = AsDate(Cell(row, dateCol));
        var t = AsDate(Cell(row, timeCol));
        return d.Date + t.TimeOfDay;
    }

    private static DateTime AsDate(string s)
    {
        if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var serial))
            return DateTime.FromOADate(serial);
        return DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    }
}
