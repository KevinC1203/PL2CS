using PL2CS.Core;
using PL2CS.Runtime;

namespace PL2CS.Tests;

/// <summary>Library functions called from transpiled strategy code.</summary>
public class StrategyLibraryTests
{
    private static StrategyContext Run(string src, List<Bar>? bars = null, int mbb = 0)
    {
        var compiled = new RoslynPowerLanguageCompiler().Compile(src);
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics) + "\n" + compiled.CSharp);
        var inst = new Instrument { TickSize = 0.01, PointValue = 1, SpecifiedMaxBarsBack = mbb };
        var ctx = new StrategyContext(inst, bars ?? LibraryCoverageTests.Synthetic(200), null);
        ctx.Run(compiled.Factory(ctx));
        return ctx;
    }

    private static double Last(StrategyContext c, string v) => c.Variable(v)!.History[^1];

    [Fact]
    public void Series_function_skipped_by_an_if_still_runs_every_bar()
    {
        Assert.True(CSharpGenerator.IsLibraryRoute("AdaptiveMovAvg"));
        Assert.True(LibraryManifest.TryGet("AdaptiveMovAvg", out var e) && e.Series);
        var ctx = Run("""
            vars: a(0), b(0);
            if CurrentBar > 30 then a = AdaptiveMovAvg(Close, 10, 2, 30);
            b = AdaptiveMovAvg(Close, 10, 2, 30);
            """, mbb: 10);
        var a = ctx.Variable("a")!.History;
        var b = ctx.Variable("b")!.History;
        for (int k = 30; k < a.Count; k++) Assert.Equal(b[k], a[k], 12);
    }

    [Fact]
    public void Arrays_are_declared_in_strategies_and_passed_to_array_functions()
    {
        var ctx = Run("""
            arrays: a[5](0), m[2, 3](0);
            vars: lo(0), hi(0), avg(0), cell(0);
            a[1] = 5; a[2] = 3; a[3] = 4;
            value1 = SortArray(a, 3, -1);
            lo = a[1]; hi = a[3];
            avg = AverageArray(a, 3);
            m[1, 2] = 7;
            cell = m[1, 2] + m[2, 3];
            """);
        Assert.Equal(3, Last(ctx, "lo"));
        Assert.Equal(5, Last(ctx, "hi"));
        Assert.Equal(4, Last(ctx, "avg"));
        Assert.Equal(7, Last(ctx, "cell"));
    }

    [Fact]
    public void Numericref_outputs_write_strategy_variables()
    {
        var ctx = Run("""
            vars: r(0), g(0), b(0);
            value1 = GetRGBValues(197121, r, g, b);
            """);
        Assert.Equal((1.0, 2.0, 3.0), (Last(ctx, "r"), Last(ctx, "g"), Last(ctx, "b")));
    }

    [Fact]
    public void Indexed_library_call_reads_its_own_history()
    {
        var ctx = Run("""
            vars: now(0), prev(0);
            now = HMA(Close, 9);
            prev = HMA(Close, 9)[1];
            """, mbb: 20);
        var now = ctx.Variable("now")!.History;
        var prev = ctx.Variable("prev")!.History;
        for (int k = 1; k < now.Count; k++) Assert.Equal(now[k - 1], prev[k], 10);
    }

    [Fact]
    public void Offset_call_of_a_bar_count_function_adds_ExecOffset()
    {
        // HighestBar(High, 5)[1] is evaluated one bar back and reported relative to the current bar.
        var ctx = Run("""
            vars: now(0), back(0);
            now = HighestBar(High, 5);
            back = HighestBar(High, 5)[1];
            """, mbb: 10);
        var now = ctx.Variable("now")!.History;
        var back = ctx.Variable("back")!.History;
        for (int k = 1; k < now.Count; k++) Assert.Equal(now[k - 1] + 1, back[k]);
    }

    [Fact]
    public void Crosses_over_with_function_operands_uses_their_previous_values()
    {
        var ctx = Run("""
            vars: f(0), s(0), x(0);
            f = HMA(Close, 4);
            s = HMA(Close, 12);
            if HMA(Close, 4) crosses over HMA(Close, 12) then x = 1 else x = 0;
            """, mbb: 30);
        var f = ctx.Variable("f")!.History;
        var s = ctx.Variable("s")!.History;
        var x = ctx.Variable("x")!.History;
        int crosses = 0;
        for (int k = 1; k < x.Count; k++)
        {
            double want = f[k] > s[k] && f[k - 1] <= s[k - 1] ? 1 : 0;
            Assert.Equal(want, x[k]);
            crosses += (int)want;
        }
        Assert.True(crosses > 0);
    }

    [Fact]
    public void Wrong_argument_count_for_a_library_function_is_a_compile_error()
    {
        var comp = PowerLanguageCompiler.Compile("value1 = HMA(Close);\n");
        Assert.False(comp.Success);
        Assert.Contains(comp.Diagnostics, d => d.Code == "PL0204" && d.Message.Contains("HMA"));
    }

    [Fact]
    public void LTD_and_LD_agree_with_the_generated_LTD_over_several_months()
    {
        var bars = new List<Bar>();
        var t = new DateTime(2024, 1, 2);
        for (int i = 0; i < 160; i++) { bars.Add(new Bar(t, 100, 101, 99, 100, 1)); t = t.AddDays(t.DayOfWeek == DayOfWeek.Friday ? 3 : 1); }
        const string src = "vars: a(0), b(0);\na = LTD(3);\nb = LD(0);\n";
        var port = Run(src, bars);
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { PreferGeneratedLibrary = true });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Contains("F_LTD", compiled.CSharp);
        var ctx = new StrategyContext(new Instrument { TickSize = 0.01, PointValue = 1 }, bars, null);
        ctx.Run(compiled.Factory(ctx));
        Assert.Equal(port.Variable("a")!.History, ctx.Variable("a")!.History);
    }
}
