using PL2CS.Runtime;

namespace PL2CS.Tests;

/// <summary>
/// Compiler-level checks that used to be pinned by external MultiCharts workbooks.
/// The bars are synthetic. Each test covers one engine behavior: a next-bar stop,
/// a user-specified MaxBarsBack on every series, intrabarpersist across a Data2
/// recalculation, and a calendar-day session exit.
/// </summary>
public class ParityTests
{
    private static readonly RoslynPowerLanguageCompiler Compiler = new();

    [Fact]
    public void Next_bar_stop_enters_and_exits_on_synthetic_bars()
    {
        const string src = """
            if marketposition = 0 and currentbar = 1 then
                buy("Entry") next bar at 110 stop;
            if marketposition = 1 then
                sell("Protect") next bar at 100 stop;
            """;
        var compiled = Compile(src, "StopRoundTrip");
        var t0 = new DateTime(2024, 3, 4, 9, 0, 0);
        var bars = new[]
        {
            new Bar(t0, 100, 100, 100, 100, 1),
            new Bar(t0.AddMinutes(5), 100, 120, 95, 112, 1),
            new Bar(t0.AddMinutes(10), 112, 114, 90, 96, 1),
        };
        var result = compiled.Run(new Instrument { TickSize = 1, PointValue = 1 }, bars);
        var trade = Assert.Single(result.Trades);
        Assert.Equal("Entry", trade.EntrySignal);
        Assert.Equal(bars[1].Time, trade.EntryTime);
        Assert.Equal(110, trade.EntryPrice);
        Assert.Equal("Protect", trade.ExitSignal);
        Assert.Equal(bars[2].Time, trade.ExitTime);
        Assert.Equal(100, trade.ExitPrice);
        Assert.Null(result.OpenTrade);
    }

    [Fact]
    public void Specified_max_bars_back_delays_the_first_order_on_every_series()
    {
        const string src = """
            value1 = Average(close, 20);
            if currentbar = 1 then
                buy("B") next bar at market;
            """;
        var compiled = Compile(src, "Lookback");
        var t0 = new DateTime(2024, 3, 4, 9, 0, 0);
        var d1 = Enumerable.Range(0, 30).Select(i =>
            new Bar(t0.AddMinutes(15 * i), 10 + i, 11 + i, 9 + i, 10 + i, 1)).ToArray();

        // Average(..., 20) would reserve 20 bars. The user value 4 replaces that, and the 50-bar floor.
        var reserved = compiled.Run(
            new Instrument { TickSize = 1, PointValue = 1, MinBarsBack = 50, SpecifiedMaxBarsBack = 4 }, d1);
        var early = reserved.Trades.FirstOrDefault() ?? reserved.OpenTrade;
        Assert.NotNull(early);
        Assert.Equal(d1[5].Time, early!.EntryTime);
        Assert.Equal(d1[5].Open, early.EntryPrice);

        const string floorSrc = """
            if currentbar = 1 and close > close[1] then
                buy("B") next bar at market;
            """;
        var floor = Compile(floorSrc, "Floor").Run(
            new Instrument { TickSize = 1, PointValue = 1, MinBarsBack = 8 }, d1);
        var later = floor.Trades.FirstOrDefault() ?? floor.OpenTrade;
        Assert.NotNull(later);
        Assert.Equal(d1[9].Time, later!.EntryTime);

        const string src2 = """
            value1 = close of data2;
            if marketposition = 0 and value1 > 0 then
                buy("D") next bar at market;
            """;
        var d2 = Enumerable.Range(0, 8).Select(i =>
            new Bar(t0.AddMinutes(56 * i), 10, 11, 9, 10, 1)).ToArray();
        var waited = Compile(src2, "TwoSeries").Run(
            new Instrument { TickSize = 1, PointValue = 1, MinBarsBack = 50, SpecifiedMaxBarsBack = 4 }, d1, d2);
        var entry = waited.Trades.FirstOrDefault() ?? waited.OpenTrade;
        Assert.NotNull(entry);
        // The 4th Data2 bar is t0+168. Data1 index 12 (t0+180) is the first bar that sees it,
        // so the next-bar market order fills on index 13.
        Assert.Equal(d1[13].Time, entry!.EntryTime);
        Assert.Equal(d1[13].Open, entry.EntryPrice);
    }

    [Fact]
    public void Intrabarpersist_survives_a_data2_recalculation()
    {
        const string persist = """
            vars: intrabarpersist kept(0), plain(0);
            if currentbar = 2 and kept = 0 then begin
                plain = 5;
                kept = 1;
            end;
            if currentbar = 2 and kept = 1 and plain = 0 then
                buy("Recalc") next bar at market;
            """;
        const string reset = """
            vars: kept(0), plain(0);
            if currentbar = 2 and kept = 0 then begin
                plain = 5;
                kept = 1;
            end;
            if currentbar = 2 and kept = 1 and plain = 0 then
                buy("Recalc") next bar at market;
            """;
        var t0 = new DateTime(2024, 3, 4, 9, 0, 0);
        var d1 = new[]
        {
            new Bar(t0, 10, 11, 9, 10, 1),
            new Bar(t0.AddMinutes(14), 10, 12, 10, 11, 1),
            new Bar(t0.AddMinutes(28), 11, 13, 11, 12, 1),
        };
        var d2 = new[]
        {
            new Bar(t0.AddMinutes(-30), 10, 10, 10, 10, 1),
            new Bar(t0.AddMinutes(9), 10, 10, 10, 20, 1),
        };
        var inst = new Instrument { TickSize = 1, PointValue = 1, RecalculateOnData2Close = true };

        var kept = Compile(persist, "Persist").Run(inst, d1, d2);
        var trade = kept.Trades.FirstOrDefault() ?? kept.OpenTrade;
        Assert.NotNull(trade);
        Assert.Equal("Recalc", trade!.EntrySignal);
        Assert.Equal(d1[2].Time, trade.EntryTime);
        Assert.Equal(d1[2].Open, trade.EntryPrice);

        var dropped = Compile(reset, "Reset").Run(inst, d1, d2);
        Assert.Empty(dropped.Trades);
        Assert.Null(dropped.OpenTrade);
    }

    [Fact]
    public void Exit_on_close_flattens_on_the_last_bar_of_the_calendar_day()
    {
        const string src = """
            if marketposition = 0 then
                buy("B") next bar at market;
            if marketposition = 1 then
                setexitonclose;
            """;
        var compiled = Compile(src, "SessionExit");
        var bars = new[]
        {
            new Bar(new DateTime(2024, 3, 4, 9, 0, 0), 100, 101, 99, 100, 1),
            new Bar(new DateTime(2024, 3, 4, 13, 45, 0), 100, 106, 100, 104, 1),
            new Bar(new DateTime(2024, 3, 4, 23, 50, 0), 104, 110, 103, 108, 1),
            new Bar(new DateTime(2024, 3, 5, 0, 10, 0), 108, 112, 107, 111, 1),
            new Bar(new DateTime(2024, 3, 5, 9, 0, 0), 111, 113, 110, 112, 1),
        };
        var result = compiled.Run(new Instrument { TickSize = 1, PointValue = 1 }, bars);
        Assert.Equal(2, result.Trades.Count);
        Assert.Null(result.OpenTrade);
        var first = result.Trades[0];
        Assert.Equal("B", first.EntrySignal);
        Assert.Equal(bars[1].Time, first.EntryTime);
        Assert.Equal(100, first.EntryPrice);
        Assert.Equal("End of Day Exit", first.ExitSignal);
        Assert.Equal(bars[2].Time, first.ExitTime);
        Assert.Equal(108, first.ExitPrice);
        var second = result.Trades[1];
        Assert.Equal(bars[4].Time, second.EntryTime);
        Assert.Equal(111, second.EntryPrice);
        Assert.Equal("End of Day Exit", second.ExitSignal);
        Assert.Equal(bars[4].Time, second.ExitTime);
        Assert.Equal(112, second.ExitPrice);
        Assert.DoesNotContain(result.Trades, t => t.ExitTime == bars[3].Time);
    }

    [Fact]
    public void Public_example_compiles()
    {
        var src = File.ReadAllText(FindRepo("examples/ema_cross.el"));
        var compiled = Compiler.Compile(src, new CompileRequest { ClassName = "EmaCross" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
    }

    private static CompiledStrategy Compile(string src, string name)
    {
        var compiled = Compiler.Compile(src, new CompileRequest { ClassName = name });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        return compiled;
    }

    private static string FindRepo(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return path;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(relative);
    }
}
