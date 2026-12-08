using PL2CS.Core;
using PL2CS.Runtime;

namespace PL2CS.Tests;

/// <summary>
/// Golden tests for the ported MultiCharts functions. A PowerLanguage probe is transpiled and run on
/// synthetic bars with a user-specified MaxBarsBack (so CurrentBar 1 is mid-data, which is where
/// seeding rules matter). Every probe variable is compared bar by bar with <see cref="McReference"/>.
/// </summary>
public class FunctionGoldenTests
{
    private const int Mbb = 40;

    internal static List<Bar> Bars(int n = 360, int seed = 7)
    {
        var bars = new List<Bar>();
        uint s = (uint)seed;
        double NextU() { s = s * 1664525 + 1013904223; return (s >> 8) / (double)(1 << 24); }
        double px = 1000;
        var t = new DateTime(2026, 3, 2, 8, 45, 0);
        for (int i = 0; i < n; i++)
        {
            double o = px;
            double c = Math.Round((o + (NextU() - 0.5) * 12) * 2) / 2;
            if (i % 17 == 5) c = o;                      // unchanged close
            double h = Math.Max(o, c) + Math.Round(NextU() * 6) / 2;
            double l = Math.Min(o, c) - Math.Round(NextU() * 6) / 2;
            if (i % 29 == 11) { h = o; l = o; c = o; }    // flat bar (zero range)
            bars.Add(new Bar(t, o, h, l, c, 100 + Math.Floor(NextU() * 900)));
            px = c;
            t = t.AddMinutes(15);
            if (t.Hour == 13 && t.Minute == 45) t = t.Date.AddDays(t.DayOfWeek == DayOfWeek.Friday ? 3 : 1).AddHours(8).AddMinutes(45);
        }
        return bars;
    }

    /// <summary>The probe is tools/golden/golden_export.el minus its MultiCharts-only print blocks.</summary>
    internal static string Probe => GoldenProbe.Strip(File.ReadAllText(GoldenFile()));

    internal static string GoldenFile([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "tools", "golden", "golden_export.el"));

    private static (StrategyContext ctx, McReference r) RunProbe()
    {
        var compiled = new RoslynPowerLanguageCompiler().Compile(Probe, new CompileRequest { ClassName = "Probe" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics) + "\n" + compiled.CSharp);
        var bars = Bars();
        var ctx = new StrategyContext(new Instrument { TickSize = 0.5, PointValue = 1, SpecifiedMaxBarsBack = Mbb }, bars, null);
        ctx.Run(compiled.Factory(ctx));
        Assert.Equal(Mbb, ctx.FirstCalculatedIndex); // MaxBarsBack N: CurrentBar 1 is the (N+1)th bar
        return (ctx, new McReference(bars, ctx.FirstCalculatedIndex));
    }

    private static void Same(StrategyContext ctx, McReference r, string name, double[] expected, double tol = 0)
    {
        var v = ctx.Variable(name);
        Assert.NotNull(v);
        var got = v!.History;
        Assert.Equal(r.N - r.F, got.Count);
        for (int k = 0; k < got.Count; k++)
        {
            double e = expected[r.F + k], g = got[k];
            double d = Math.Abs(e - g);
            Assert.True(d <= tol * Math.Max(1, Math.Abs(e)), $"{name} at CurrentBar {k + 1}: expected {e:R}, got {g:R}");
        }
    }

    [Fact]
    public void Ported_functions_match_the_reference_bar_by_bar()
    {
        var (ctx, r) = RunProbe();
        double[] C = r.C, H = r.H, L = r.L, V = r.V;
        Same(ctx, r, "pxa", r.XAverage(C, 10, 2.0 / 11));
        Same(ctx, r, "pxao", r.XAverage(C, 10, 1.0 / 10));
        Same(ctx, r, "psma", r.Smoothed(C, 9));
        Same(ctx, r, "prsi", r.Rsi(C, 14));
        var x12 = r.XAverage(C, 12, 2.0 / 13); var x26 = r.XAverage(C, 26, 2.0 / 27);
        Same(ctx, r, "pmacd", r.Map(i => x12[i] - x26[i]));
        Same(ctx, r, "ptrix", r.Trix(C, 9));
        Same(ctx, r, "pcum", r.Cum(V));
        Same(ctx, r, "pobv", r.Obv());
        Same(ctx, r, "pad", r.AccumDist());
        var sfc = r.SumFC(C, 10);
        Same(ctx, r, "psfc", sfc);
        Same(ctx, r, "pafc", r.Map(i => sfc[i] / 10));
        var s5 = r.SumFC(C, 5); var s20 = r.SumFC(C, 20);
        Same(ctx, r, "ppo", r.Map(i => s5[i] / 5 - s20[i] / 20));
        Same(ctx, r, "phi", r.Map(i => McReference.Hi(H, i, 7)));
        Same(ctx, r, "plo", r.Map(i => McReference.Lo(L, i, 7)));
        Same(ctx, r, "phfc", r.Map(i => McReference.Hi(H, i, 7)));
        Same(ctx, r, "plfc", r.Map(i => McReference.Lo(L, i, 7)));
        Same(ctx, r, "pmom", r.Map(i => C[i] - C[i - 5]));
        Same(ctx, r, "proc", r.Map(i => C[i - 5] != 0 ? (C[i] / C[i - 5] - 1) * 100 : 0));
        Same(ctx, r, "plrv", r.Map(i => r.LinReg(C, i, 8, 0).value));
        Same(ctx, r, "plrs", r.Map(i => r.LinReg(C, i, 8, 0).slope));
        var hlc = r.Map(i => 0).Select((_, i) => H[i] + L[i] + C[i]).ToArray();
        Same(ctx, r, "pcci", r.Map(i =>
        {
            double a = McReference.Avg(hlc, i, 14), dv = 0;
            for (int k = 0; k < 14; k++) dv += Math.Abs(hlc[i - k] - a);
            dv /= 14;
            return dv == 0 ? 0 : (hlc[i] - a) / (.015 * dv);
        }));
        Same(ctx, r, "pavd", r.Map(i => { double a = McReference.Avg(C, i, 10), s = 0; for (int k = 0; k < 10; k++) s += Math.Abs(C[i - k] - a); return s / 10; }));
        Same(ctx, r, "ppr", r.Map(i => { double hi = McReference.Hi(H, i, 14), sp = hi - McReference.Lo(L, i, 14); return sp != 0 ? 100 - (hi - C[i]) / sp * 100 : 0; }));
        Same(ctx, r, "pwa", r.Map(i => { double s = 0; for (int k = 0; k < 6; k++) s += (6 - k) * C[i - k]; return s / 21; }));
        Same(ctx, r, "pta", r.Map(i => { double s = 0; for (int k = 0; k < 4; k++) s += McReference.Avg(C, i - k, 4); return s / 4; }));
        Same(ctx, r, "phb", r.Map(i => { double m = H[i]; int b = 0; for (int k = 1; k < 9; k++) if (H[i - k] > m) { m = H[i - k]; b = k; } return b; }));
        Same(ctx, r, "plb", r.Map(i => { double m = L[i]; int b = 0; for (int k = 1; k < 9; k++) if (L[i - k] < m) { m = L[i - k]; b = k; } return b; }));
        var fk = r.FastK(14, out _, out _);
        Same(ctx, r, "pfk", r.Map(i => fk[i]));
        var (efd, esd) = r.StochExp(14, 3, 3);
        Same(ctx, r, "pfd", efd);
        Same(ctx, r, "psk", efd);
        Same(ctx, r, "psd", esd);
        var fdo = r.FastDOrig(14, 3);
        Same(ctx, r, "pfdo", fdo);
        Same(ctx, r, "psdo", r.Map(i => (fdo[i] + fdo[i - 1] + fdo[i - 2]) / 3), 1e-12);
        Same(ctx, r, "pfdc", r.Map(i => (fk[i] + fk[i - 1] + fk[i - 2]) / 3));
        Same(ctx, r, "pskc", r.Map(i => (fk[i] + fk[i - 1] + fk[i - 2]) / 3));
        Same(ctx, r, "psdc", r.Map(i =>
        {
            double s = 0;
            for (int k = 0; k < 3; k++) s += (fk[i - k] + fk[i - k - 1] + fk[i - k - 2]) / 3;
            return s / 3;
        }));
        var (o1d, o1s) = r.StochOrig(14, 3, 3);
        Same(ctx, r, "pk1", r.Map(i => fk[i]));
        Same(ctx, r, "pd1", o1d);
        Same(ctx, r, "pk1s", o1d);
        Same(ctx, r, "pd1s", o1s);
        Same(ctx, r, "pk2", r.Map(i => fk[i]));
        Same(ctx, r, "pd2", efd);
        Same(ctx, r, "pd2s", esd);
        var dir = r.Dir(14);
        Same(ctx, r, "padx", dir.adx);
        Same(ctx, r, "padxr", dir.adxr);
        Same(ctx, r, "pdmi", dir.dmi);
        Same(ctx, r, "pdp", dir.plus);
        Same(ctx, r, "pdm", dir.minus);
        var sar = r.Sar(0.02, 0.2);
        Same(ctx, r, "pop", sar.op);
        Same(ctx, r, "ppos", sar.pos);
        Same(ctx, r, "phd0", r.Daily(0, 'H'));
        Same(ctx, r, "phd1", r.Daily(1, 'H'));
        Same(ctx, r, "pld2", r.Daily(2, 'L'));
        Same(ctx, r, "pod1", r.Daily(1, 'O'));
        Same(ctx, r, "pcd3", r.Daily(3, 'C'));
        var chg = r.Map(i => C[i] - C[i - 1]);
        Same(ctx, r, "pxv", r.XAverage(chg, 5, 2.0 / 6));
        var co = r.Map(i => C[i] - r.O[i]);
        Same(ctx, r, "pavgx", r.Map(i => i - 4 < r.F ? double.NaN : McReference.Avg(co, i, 5)).Select((x, i) => double.IsNaN(x) && i >= r.F ? Partial(co, i, 5, r.F) : x).ToArray());
        Same(ctx, r, "psum", r.Map(i => McReference.Sum(C, i, 6)));
        Same(ctx, r, "psds", r.Map(i =>
        {
            double a = McReference.Avg(C, i, 10), s = 0;
            for (int k = 0; k < 10; k++) s += (C[i - k] - a) * (C[i - k] - a);
            double v = s / 9;
            return v > 0 ? Math.Sqrt(v) : 0;
        }));
        Same(ctx, r, "pxall", r.XAverage(H, 6, 2.0 / 7));
    }

    // An expression input exists from CurrentBar 1; earlier bars repeat the first recorded value.
    private static double Partial(double[] x, int i, int len, int first)
    {
        double s = 0;
        for (int k = 0; k < len; k++) s += x[Math.Max(first, i - k)];
        return s / len;
    }

    [Fact]
    public void Golden_csv_comparison_reports_matches_and_mismatches()
    {
        var (ctx, r) = RunProbe();
        var bars = Bars();
        string[] names = ["pxa", "prsi", "padx", "pop"];
        var sb = new System.Text.StringBuilder("Date,Time,CurrentBar," + string.Join(",", names) + "\n");
        for (int k = 0; k < r.N - r.F; k++)
        {
            var t = bars[r.F + k].Time;
            sb.Append($"{(t.Year - 1900) * 10000 + t.Month * 100 + t.Day},{t.Hour * 100 + t.Minute},{k + 1}");
            foreach (var n in names)
            {
                double v = ctx.Variable(n)!.History[k];
                if (n == "padx" && k == 50) v += 0.001;
                sb.Append(',').Append(v.ToString("F10", System.Globalization.CultureInfo.InvariantCulture));
            }
            sb.Append('\n');
        }
        var report = GoldenProbe.Compare(ctx, bars, sb.ToString());
        Assert.Empty(report.Alignment);
        Assert.Single(report.Mismatches);
        Assert.Equal(("padx", 51), (report.Mismatches[0].Column, report.Mismatches[0].CurrentBar));
    }

    [Fact]
    public void A_series_function_inside_a_condition_still_advances_on_every_bar()
    {
        var (ctx, r) = RunProbe();
        var all = ctx.Variable("pxall")!.History;
        var cond = ctx.Variable("pxcond")!.History;
        for (int k = 0; k < all.Count; k++)
            if ((k + 1) % 3 == 0) Assert.Equal(all[k], cond[k]);
    }

    [Fact]
    public void Fast_calculation_variants_equal_their_full_versions()
    {
        var (ctx, r) = RunProbe();
        var hi = ctx.Variable("phi")!.History; var hfc = ctx.Variable("phfc")!.History;
        var lo = ctx.Variable("plo")!.History; var lfc = ctx.Variable("plfc")!.History;
        for (int k = 0; k < hi.Count; k++)
        {
            Assert.Equal(hi[k], hfc[k]);
            Assert.Equal(lo[k], lfc[k]);
        }
        var afc = ctx.Variable("pafc")!.History;
        for (int k = 0; k < afc.Count; k++)
            Assert.Equal(McReference.Avg(r.C, r.F + k, 10), afc[k], 9);
    }

    [Fact]
    public void Rsi_hand_trace_with_length_two()
    {
        // Closes 10, 12, 11, 13, 13 with MaxBarsBack 2: CurrentBar 1 is index 2 (close 11).
        // CB1: net = (11 - 10) / 2 = 0.5; tot = (|11-12| + |12-10|) / 2 = 1.5; RSI = 50 (1 + 1/3) = 66.666…
        // CB2: chg 2: net = 0.5 + 0.5 (2 - 0.5) = 1.25; tot = 1.5 + 0.5 (2 - 1.5) = 1.75; RSI = 50 (1 + 1.25/1.75)
        // CB3: chg 0: net = 0.625; tot = 0.875; RSI = 50 (1 + 0.625/0.875)
        var closes = new[] { 10.0, 12, 11, 13, 13 };
        var bars = closes.Select((c, i) => new Bar(new DateTime(2026, 1, 5, 9, 0, 0).AddMinutes(5 * i), c, c, c, c, 1)).ToList();
        var compiled = new RoslynPowerLanguageCompiler().Compile("vars: r(0); r = RSI(Close, 2);", new CompileRequest { ClassName = "R2" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        var ctx = new StrategyContext(new Instrument { SpecifiedMaxBarsBack = 2 }, bars, null);
        ctx.Run(compiled.Factory(ctx));
        var h = ctx.Variable("r")!.History;
        Assert.Equal(3, h.Count);
        Assert.Equal(50 * (1 + 0.5 / 1.5), h[0], 12);
        Assert.Equal(50 * (1 + 1.25 / 1.75), h[1], 12);
        Assert.Equal(50 * (1 + 0.625 / 0.875), h[2], 12);
    }

    [Fact]
    public void Daily_values_start_on_the_first_calculated_bar_and_unseen_days_are_minus_one()
    {
        // Day 1 has three bars; MaxBarsBack 1 makes its second bar CurrentBar 1, so day 1's
        // high is the high of bars 2..3 only (MultiCharts never sees the reserved bar).
        var bars = new List<Bar>
        {
            new(new DateTime(2026, 1, 5, 9, 0, 0), 100, 150, 90, 100, 1),
            new(new DateTime(2026, 1, 5, 9, 5, 0), 100, 110, 95, 105, 1),
            new(new DateTime(2026, 1, 5, 9, 10, 0), 105, 120, 99, 118, 1),
            new(new DateTime(2026, 1, 6, 9, 0, 0), 118, 125, 117, 121, 1),
        };
        const string src = "vars: a(0), b(0), c2(0), d(0); a = HighD(1); b = LowD(0); c2 = HighD(2); d = CloseD2(1);";
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "Days" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        var ctx = new StrategyContext(new Instrument { SpecifiedMaxBarsBack = 1 }, bars, null);
        ctx.Run(compiled.Factory(ctx));
        Assert.Equal(new[] { -1.0, -1, 120 }, ctx.Variable("a")!.History);
        Assert.Equal(new[] { 95.0, 95, 117 }, ctx.Variable("b")!.History);
        Assert.Equal(new[] { -1.0, -1, -1 }, ctx.Variable("c2")!.History);
        Assert.Equal(new[] { -1.0, -1, 118 }, ctx.Variable("d")!.History);
    }

    [Fact]
    public void Reserved_word_math_and_dates()
    {
        const string src = """
            vars: a(0), b(0), c3(0), d(0), e(0), f(0), g(0), h(0), k(0);
            a = Round(2.345, 2); b = Round(-2.5, 0); c3 = Square(3) + SquareRoot(16);
            d = Sign(-4); e = Year(Date); f = DayOfMonth(Date); g = DayOfWeek(Date);
            h = TypicalPrice; k = ArcTangent(1);
            """;
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "Natives" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.DoesNotContain("Unsupported(", compiled.CSharp);
        var bars = new[] { new Bar(new DateTime(2026, 7, 8, 9, 0, 0), 1, 3, 1, 2, 1) };
        var ctx = new StrategyContext(new Instrument(), bars, null);
        ctx.Run(compiled.Factory(ctx));
        double V(string n) => ctx.Variable(n)!.History[0];
        Assert.Equal(2.35, V("a"), 12);
        Assert.Equal(-3, V("b"));
        Assert.Equal(13, V("c3"));
        Assert.Equal(-1, V("d"));
        Assert.Equal(126, V("e"));
        Assert.Equal(8, V("f"));
        Assert.Equal(3, V("g")); // 2026-07-08 is a Wednesday
        Assert.Equal(2, V("h"), 12);
        Assert.Equal(45, V("k"), 12);
    }

    [Fact]
    public void Every_registered_builtin_name_compiles_to_an_implementation()
    {
        // Arity per name for the core table; the ported table carries its own.
        var core = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["average"] = 2, ["avg"] = 2, ["stddev"] = 2, ["standarddev"] = 3, ["avgtruerange"] = 1, ["atr"] = 1,
            ["highest"] = 2, ["lowest"] = 2, ["keltnerchannel"] = 3, ["maxlist"] = 2, ["minlist"] = 2, ["iff"] = 3,
            ["mod"] = 2, ["month"] = 1, ["highd"] = 1, ["lowd"] = 1, ["closed"] = 1, ["opend"] = 1,
            ["exitstoday"] = 1, ["positionprofit"] = 1, ["openpositionprofit"] = -1, ["abs"] = 1, ["intportion"] = 1,
            ["summation"] = 2, ["xaverage"] = 2, ["truerange"] = -1, ["marketposition"] = -1, ["entryprice"] = 1,
            ["currentbar"] = -1, ["currentdate"] = -1, ["bollingerband"] = 3, ["absvalue"] = 1, ["totaltrades"] = -1,
            ["barssinceentry"] = -1, ["barssinceexit"] = 1, ["entriestoday"] = 1,
            ["exitdate"] = 1, ["entrydate"] = -1, ["getusername"] = -1, ["currentcontracts"] = -1,
            ["bigpointvalue"] = -1, ["pricescale"] = -1, ["minmove"] = -1, ["highd2"] = 1, ["lowd2"] = 1, ["opend2"] = 1,
            ["ld"] = 1, ["ltd"] = 1, ["ifflogic"] = 3,
            ["getappinfo"] = 1, ["plot1"] = 2, ["plot2"] = 2, ["plot3"] = 2, ["plot4"] = 2, ["plot"] = 2,
            ["print"] = 1, ["alert"] = 1, ["arw_new"] = 4, ["arw_newself"] = 4, ["tl_new"] = 4,
            ["text_new"] = 4, ["rectangle_new"] = 4, ["setcustomfitnessvalue"] = 1,
            ["aiapplicationtype"] = -1, ["airealtimecalc"] = -1, ["aioptimizing"] = -1,
            ["aihighestdispvalue"] = -1, ["ailowestdispvalue"] = -1, ["airightdispdatetime"] = -1,
            ["aileftdispdatetime"] = -1, ["aiplatform"] = -1, ["aibacktesting"] = -1, ["aistrategyauto"] = -1,
            ["aiintrabarorder"] = -1, ["aimacroenabled"] = -1, ["aispacetoright"] = -1, ["aibarspacing"] = -1,
        };
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "setstoploss", "setprofittarget", "setstopposition", "setstopcontract", "setexitonclose",
            "ohlcperiodsago", "ohlcperiodsago2", "getusername",
            "plot1", "plot2", "plot3", "plot4", "plot", "print", "alert",
            "arw_new", "arw_newself", "tl_new", "text_new", "rectangle_new", "setcustomfitnessvalue" };
        var lines = new List<string> { "vars: z0(0), z1(0), z2(0), z3(0), z4(0), z5(0), z6(0);" };
        foreach (var name in Builtins.Names)
        {
            if (skip.Contains(name)) continue;
            string call;
            if (Builtins.Sigs.TryGetValue(name, out var sig) && !Builtins.Core.Contains(name))
            {
                if (sig.Kinds.Length == 0) call = name;
                else
                {
                    int r = 0;
                    call = name + "(" + string.Join(", ", sig.Kinds.Select(k => k switch { 'S' => "Close", 'R' => "z" + (r++), _ => "3" })) + ")";
                }
            }
            else
            {
                Assert.True(core.TryGetValue(name, out int arity), $"test table lacks '{name}'");
                call = arity < 0 ? name : name + "(" + string.Join(", ", Enumerable.Repeat(name.StartsWith("ma") || name.StartsWith("mi") || name.StartsWith("iff") ? "1" : "Close", arity)) + ")";
                if (name.Equals("iff", StringComparison.OrdinalIgnoreCase) || name.Equals("ifflogic", StringComparison.OrdinalIgnoreCase)) call = name + "(Close > Open, 1, 2)";
                if (name is "average" or "avg" or "stddev" or "highest" or "lowest" or "summation" or "xaverage") call = name + "(Close, 3)";
                if (name is "standarddev" or "bollingerband" or "keltnerchannel") call = name + "(Close, 3, 1)";
            }
            lines.Add($"Value1 = {call};");
        }
        var src = string.Join("\n", lines);
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "AllNames" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics) + "\n" + src);
        Assert.DoesNotContain("Unsupported(", compiled.CSharp);
        Assert.DoesNotContain("Undefined(", compiled.CSharp);
        var ctx = new StrategyContext(new Instrument(), Bars(80), null);
        ctx.Run(compiled.Factory(ctx));
    }

    [Fact]
    public void Wrong_argument_count_and_non_variable_outputs_are_compile_errors()
    {
        var c = new RoslynPowerLanguageCompiler();
        var a = c.Compile("Value1 = RSI(Close);", new CompileRequest { ClassName = "BadArity" });
        Assert.False(a.Success);
        Assert.Contains(a.Diagnostics, d => d.ToString().Contains("PL0204"));
        var b = c.Compile("Value1 = Extremes(Close, 5, 1, 3, 4);", new CompileRequest { ClassName = "BadRef" });
        Assert.False(b.Success);
        Assert.Contains(b.Diagnostics, d => d.ToString().Contains("PL0205"));
    }

    [Fact]
    public void XAverage_is_incremental()
    {
        // 50k bars with an XAverage on every bar: an O(N^2) rescan would take minutes.
        var bars = Bars(50_000);
        var compiled = new RoslynPowerLanguageCompiler().Compile("vars: x(0); x = XAverage(Close, 20) + RSI(Close, 14) + ADX(14);", new CompileRequest { ClassName = "Speed" });
        Assert.True(compiled.Success);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ctx = new StrategyContext(new Instrument(), bars, null);
        ctx.Run(compiled.Factory(ctx));
        Assert.True(sw.Elapsed.TotalSeconds < 20, $"took {sw.Elapsed}");
    }

    [Fact]
    public void Ld_is_an_alias_of_Ltd_last_weekday_of_month_minus_business_days()
    {
        // Semantics (LD is LTD): last weekday of the current month, then daysAgo
        // weekdays earlier. February is always 28 days (leap-year 29 is not used as the seed).
        const string src = """
            vars: a(0), b(0), c(0), d(0), e(0), f(0), g(0);
            a = LD(0); b = LD(1); c = LTD(0); d = LTD(3); e = LD(-5); f = LD(0.9); g = LTD(2.9);
            """;
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "LdLtd" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.DoesNotContain("Unsupported(", compiled.CSharp);
        Assert.Contains("LastTradingDate", compiled.CSharp);

        double[] Run(DateTime t)
        {
            var bars = new[] { new Bar(t, 1, 1, 1, 1, 1) };
            var ctx = new StrategyContext(new Instrument(), bars, null);
            ctx.Run(compiled.Factory(ctx));
            return new[] { "a", "b", "c", "d", "e", "f", "g" }.Select(n => ctx.Variable(n)!.History[0]).ToArray();
        }

        // 2026-12-04: Dec 31 is Thursday. LD(0)=1261231, LD(1)=1261230, LTD(3)=1261228 (Mon).
        // Negative and 0.9 daysAgo do not walk; 2.9 walks twice (count=1,2) to 1261229.
        var dec = Run(new DateTime(2026, 12, 4, 9, 0, 0));
        Assert.Equal(new double[] { 1261231, 1261230, 1261231, 1261228, 1261231, 1261231, 1261229 }, dec);

        // 2026-02-10: Feb 28 is Saturday, so the seed is Friday the 27th.
        var feb = Run(new DateTime(2026, 2, 10, 9, 0, 0));
        Assert.Equal(1260227, feb[0]);
        Assert.Equal(1260226, feb[1]);
        Assert.Equal(feb[0], feb[2]); // LD(0) == LTD(0)

        // Leap year 2024: last day used is Feb 28 (Wednesday), not the 29th.
        var leap = Run(new DateTime(2024, 2, 15, 9, 0, 0));
        Assert.Equal(1240228, leap[0]);
        Assert.Equal(1240227, leap[1]);

        // Aug 31 2025 is Sunday → last weekday is Friday the 29th; one step is the 28th.
        var aug = Run(new DateTime(2025, 8, 15, 9, 0, 0));
        Assert.Equal(1250829, aug[0]);
        Assert.Equal(1250828, aug[1]);

        // Nov 30 2026 is Monday; one weekday back is Friday the 27th.
        var nov = Run(new DateTime(2026, 11, 2, 9, 0, 0));
        Assert.Equal(1261130, nov[0]);
        Assert.Equal(1261127, nov[1]);

        // Crossing into the previous month: Feb 2026 last weekday is the 27th; 20 weekdays back is Jan 30.
        const string cross = "vars: x(0); x = LD(20);";
        var cx = new RoslynPowerLanguageCompiler().Compile(cross, new CompileRequest { ClassName = "LdCross" });
        Assert.True(cx.Success, string.Join("\n", cx.Diagnostics));
        var ctx = new StrategyContext(new Instrument(), new[] { new Bar(new DateTime(2026, 2, 10, 9, 0, 0), 1, 1, 1, 1, 1) }, null);
        ctx.Run(cx.Factory(ctx));
        Assert.Equal(1260130, ctx.Variable("x")!.History[0]);
    }

}
