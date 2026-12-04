using PL2CS.Runtime;
using PL2CS.Runtime.Lib;
using PL2CS.Runtime.Lib.Generated;

namespace PL2CS.Tests;

/// <summary>Reference-value tests of the generated library, one group per function family.</summary>
public class LibraryFamilyTests
{
    /// <summary>Bars with the given closes (open = previous close, high/low around them), 5-minute spacing.</summary>
    internal static List<Bar> FromCloses(params double[] closes)
    {
        var bars = new List<Bar>();
        var t = new DateTime(2024, 1, 2, 9, 0, 0);
        for (int i = 0; i < closes.Length; i++)
        {
            double c = closes[i], o = i == 0 ? c : closes[i - 1];
            bars.Add(new Bar(t.AddMinutes(5 * i), o, Math.Max(o, c) + 1, Math.Min(o, c) - 1, c, 100 + i));
        }
        return bars;
    }

    /// <summary>Runs a function once per bar (every bar is calculated) and returns its values.</summary>
    internal static double[] Run(List<Bar> bars, Func<LibHost, Func<double>> make, int mbb = 0)
    {
        var host = new BarsHost(bars, null, mbb);
        var call = make(host);
        var v = new double[bars.Count];
        for (int i = 0; i < bars.Count; i++)
            v[i] = host.Step(i) ? call() : double.NaN;
        return v;
    }

    internal static double Once(Func<LibHost, Func<double>> make) => Run(FromCloses(100), make)[0];

    // ------------------------------------------------------------------ options

    private static double N(double x) => 0.5 * (1 + Erf(x / Math.Sqrt(2)));
    private static double Erf(double x)
    {
        // Abramowitz-Stegun 7.1.26 is too coarse for 1e-6; use a series/continued fraction via Math functions.
        double t = 1 / (1 + 0.5 * Math.Abs(x));
        double y = 1 - t * Math.Exp(-x * x - 1.26551223 + t * (1.00002368 + t * (0.37409196 + t * (0.09678418 + t * (-0.18628806 +
            t * (0.27886807 + t * (-1.13520398 + t * (1.48851587 + t * (-0.82215223 + t * 0.17087277)))))))));
        return x >= 0 ? y : -y;
    }

    [Fact]
    public void Options_black_scholes_price_and_greeks_match_the_closed_form()
    {
        // 365 days, strike 100, asset 100, rate 5%, volatility 20%.
        double s = 100, k = 100, r = 0.05, v = 0.2, tt = 1;
        double d1 = (Math.Log(s / k) + (r + v * v / 2) * tt) / (v * Math.Sqrt(tt)), d2 = d1 - v * Math.Sqrt(tt);
        double call = s * N(d1) - k * Math.Exp(-r * tt) * N(d2);
        double put = k * Math.Exp(-r * tt) * N(-d2) - s * N(-d1);
        Assert.Equal(10.4506, call, 3);
        double bsCall = Once(h => { var f = new F_BlackScholes(h); return () => f.Call(365, 100, 100, 5, 20, W.Call); });
        double bsPut = Once(h => { var f = new F_BlackScholes(h); return () => f.Call(365, 100, 100, 5, 20, W.Put); });
        Assert.Equal(call, bsCall, 5);
        Assert.Equal(put, bsPut, 4); // MultiCharts uses a polynomial normal CDF and 1/365 = 0.002739726027
        double delta = Once(h => { var f = new F_Delta(h); return () => f.Call(365, 100, 100, 5, 20, W.Call); });
        Assert.Equal(N(d1), delta, 5);
        double gamma = Once(h => { var f = new F_Gamma(h); return () => f.Call(365, 100, 100, 5, 20, W.Call); });
        Assert.Equal(Math.Exp(-d1 * d1 / 2) / Math.Sqrt(2 * Math.PI) / (s * v * Math.Sqrt(tt)), gamma, 6);
        // Put-call parity holds for the generated prices.
        Assert.Equal(bsCall - bsPut, s - k * Math.Exp(-r * tt), 4);
    }

    // ------------------------------------------------------------------ statistics

    private static readonly double[] X = [10, 12, 9, 15, 11, 14, 13, 8, 16, 12];

    private static double Mean(IList<double> a) => a.Average();
    private static double SdS(IList<double> a) { double m = Mean(a); return Math.Sqrt(a.Sum(x => (x - m) * (x - m)) / (a.Count - 1)); }

    [Fact]
    public void Statistics_match_their_textbook_definitions()
    {
        var bars = FromCloses(X);
        int n = 5;
        var window = X.Skip(X.Length - n).ToArray(); // last 5 closes
        double Last(Func<LibHost, Func<double>> make) => Run(bars, make)[^1];

        Assert.Equal(SdS(window), Last(h => { var f = new F_StdDevS(h); return () => f.Call(h.S(PF.Close), n); }), 9);
        double m = Mean(window);
        double pop = Math.Sqrt(window.Sum(x => (x - m) * (x - m)) / n);
        Assert.Equal(pop, Last(h => { var f = new F_StdDev(h); return () => f.Call(h.S(PF.Close), n); }), 9);
        // Excel-style sample skewness and excess kurtosis.
        double s = SdS(window);
        double skew = n / (double)((n - 1) * (n - 2)) * window.Sum(x => Math.Pow((x - m) / s, 3));
        Assert.Equal(skew, Last(h => { var f = new F_Skew(h); return () => f.Call(h.S(PF.Close), n); }), 9);
        double kurt = n * (n + 1.0) / ((n - 1.0) * (n - 2) * (n - 3)) * window.Sum(x => Math.Pow((x - m) / s, 4)) - 3.0 * (n - 1) * (n - 1) / ((n - 2.0) * (n - 3));
        Assert.Equal(kurt, Last(h => { var f = new F_Kurtosis(h); return () => f.Call(h.S(PF.Close), n); }), 9);

        var sorted = window.OrderBy(x => x).ToArray();
        Assert.Equal(sorted[2], Last(h => { var f = new F_Median(h); return () => f.Call(h.S(PF.Close), n); }), 9);
        Assert.Equal(sorted[^1], Last(h => { var f = new F_Highest(h); return () => f.Call(h.S(PF.Close), n); }), 9);
        Assert.Equal(sorted[^2], Last(h => { var f = new F_NthHighest(h); return () => f.Call(2, h.S(PF.Close), n); }), 9);
        Assert.Equal(n / window.Sum(x => 1 / x), Last(h => { var f = new F_HarmonicMean(h); return () => f.Call(h.S(PF.Close), n); }), 9);

        // Pearson correlation (CoefficientR) of close with open (= previous close).
        var opens = bars.Skip(bars.Count - n).Select(b => b.Open).ToArray();
        double mo = opens.Average();
        double cov = window.Zip(opens, (a, b) => (a - m) * (b - mo)).Sum();
        double corr = cov / Math.Sqrt(window.Sum(a => (a - m) * (a - m)) * opens.Sum(b => (b - mo) * (b - mo)));
        Assert.Equal(corr, Last(h => { var f = new F_CoefficientR(h); return () => f.Call(h.S(PF.Close), h.S(PF.Open), n); }), 9);
        // MultiCharts' Correlation is a direction-agreement score: 2 * (bars moving the same way) / Len - 1.
        int agree = 0;
        for (int k = 0; k < n; k++)
        {
            int i = X.Length - 1 - k;
            bool cu = X[i] >= X[i - 1], ou = bars[i].Open >= bars[i - 1].Open;
            if (cu == ou) agree++;
        }
        Assert.Equal(2.0 * agree / n - 1, Last(h => { var f = new F_Correlation(h); return () => f.Call(h.S(PF.Close), h.S(PF.Open), n); }), 9);
    }

    [Fact]
    public void Linear_regression_of_a_straight_line_is_exact()
    {
        var bars = FromCloses(Enumerable.Range(0, 20).Select(i => 50 + 2.5 * i).ToArray());
        double Last(Func<LibHost, Func<double>> make) => Run(bars, make)[^1];
        Assert.Equal(2.5, Last(h => { var f = new F_LinearRegSlope(h); return () => f.Call(h.S(PF.Close), 8); }), 9);
        Assert.Equal(bars[^1].Close, Last(h => { var f = new F_LinearRegValue(h); return () => f.Call(h.S(PF.Close), 8, 0); }), 9);
        Assert.Equal(bars[^1].Close + 2.5 * 3, Last(h => { var f = new F_LinearRegValue(h); return () => f.Call(h.S(PF.Close), 8, -3); }), 9);
        Assert.Equal(1.0, Last(h => { var f = new F_RSquare(h); return () => f.Call(h.S(PF.Close), h.S(PF.Open), 8); }), 9);
    }

    // ------------------------------------------------------------------ arrays

    [Fact]
    public void Array_sorts_and_reductions_use_one_based_elements()
    {
        var a = new PLArray(0, 10);
        double[] vals = [7, 3, 9, 1, 5];
        for (int i = 0; i < vals.Length; i++) a.Set(vals[i], i + 1);
        a.Set(-99, 0); // element 0 is not part of the data
        Once(h => { var f = new F_SortArray(h); return () => f.Call(a, 5, -1); });
        Assert.Equal(new double[] { 1, 3, 5, 7, 9 }, Enumerable.Range(1, 5).Select(i => a.Get(i)));
        Once(h => { var f = new F_SortArray(h); return () => f.Call(a, 5, 1); });
        Assert.Equal(new double[] { 9, 7, 5, 3, 1 }, Enumerable.Range(1, 5).Select(i => a.Get(i)));
        Assert.Equal(-99, a.Get(0));
        Assert.Equal(5.0, Once(h => { var f = new F_AverageArray(h); return () => f.Call(a, 5); }), 9);
        Assert.Equal(25.0, Once(h => { var f = new F_SummationArray(h); return () => f.Call(a, 5); }), 9);
        Assert.Equal(9.0, Once(h => { var f = new F_HighestArray(h); return () => f.Call(a, 5); }), 9);
        Assert.Equal(1.0, Once(h => { var f = new F_LowestArray(h); return () => f.Call(a, 5); }), 9);
        Assert.Equal(5.0, Once(h => { var f = new F_MedianArray(h); return () => f.Call(a, 5); }), 9);

        var heap = new PLArray(0, 10);
        double[] hv = [4, 8, 2, 6, 10, 1];
        for (int i = 0; i < hv.Length; i++) heap.Set(hv[i], i + 1);
        Assert.Equal(1.0, Once(h => { var f = new F_SortHeapArray(h); return () => f.Call(heap, 6, 1) ? 1 : 0; }));
        var got = Enumerable.Range(1, 6).Select(i => heap.Get(i)).ToArray();
        Assert.True(got.SequenceEqual(hv.OrderBy(x => x)) || got.SequenceEqual(hv.OrderByDescending(x => x)), string.Join(",", got));
    }

    [Fact]
    public void Array_access_out_of_bounds_is_a_runtime_error()
    {
        var a = new PLArray(0, 3);
        var ex = Assert.Throws<PLRuntimeException>(() => Once(h => { var f = new F_AverageArray(h); return () => f.Call(a, 10); }));
        Assert.Contains("Array bounds", ex.Message);
    }

    // ------------------------------------------------------------------ dates and times

    [Fact]
    public void Dates_and_times_use_easylanguage_formats()
    {
        Assert.Equal(1080101, Once(h => { var f = new F_ELDate(h); return () => f.Call(1, 1, 2008); }));
        Assert.Equal(1240229, Once(h => { var f = new F_ELDate(h); return () => f.Call(2, 29, 2024); }));
        Assert.Equal(39448, W.DateToJulian(1080101));
        Assert.Equal(1080101, W.JulianToDate(39448));
        Assert.Equal(1080201, Once(h => { var f = new F_CalcDate(h); return () => f.Call(1080131, 1); }));
        Assert.Equal(1071231, Once(h => { var f = new F_CalcDate(h); return () => f.Call(1080101, -1); }));
        Assert.Equal(1515, Once(h => { var f = new F_CalcTime(h); return () => f.Call(1430, 45); }));
        Assert.Equal(870, Once(h => { var f = new F_TimeToMinutes(h); return () => f.Call(1430); }), 9);
        Assert.Equal(1430, Once(h => { var f = new F_MinutesToTime(h); return () => f.Call(870); }));
        // Bars are on 2024-01-02; the next third Friday (series 1) is 2024-01-19, 17 days later.
        Assert.Equal(17, Once(h => { var f = new F_Next3rdFriday(h); return () => f.Call(1); }));
    }

    [Fact]
    public void LTD_from_the_library_agrees_with_the_phase1_port()
    {
        // The engine's LD/LTD port: last weekday of the bar's month, then daysAgo weekdays earlier.
        var bars = FromCloses(Enumerable.Repeat(100.0, 3).ToArray());
        var lib = Run(bars, h => { var f = new F_LTD(h); return () => f.Call(new ConstSeries(0)); });
        Assert.Equal(1240131, lib[^1]);
    }

    // ------------------------------------------------------------------ math

    [Fact]
    public void Combinatorics_and_transforms()
    {
        Assert.Equal(120, Once(h => { var f = new F_Factorial(h); return () => f.Call(5); }));
        Assert.Equal(10, Once(h => { var f = new F_Combination(h); return () => f.Call(5, 2); }));
        Assert.Equal(20, Once(h => { var f = new F_Permutation(h); return () => f.Call(5, 2); }));
        Assert.Equal(6, Run(FromCloses(1), h => { var f = new F_GCD(h); return () => f.Call(new ConstSeries(12), new ConstSeries(18)); })[0]);
        Assert.Equal(0.5 * Math.Log(3), Once(h => { var f = new F_Fisher(h); return () => f.Call(0.5); }), 9);
        // NormSCDensity is the standard normal cumulative distribution.
        Assert.Equal(0.5, Once(h => { var f = new F_NormSCDensity(h); return () => f.Call(0); }), 7);
        Assert.Equal(N(1), Once(h => { var f = new F_NormSCDensity(h); return () => f.Call(1); }), 6);
        var r = new BoxRef(0); var g = new BoxRef(0); var b = new BoxRef(0);
        Once(h => { var f = new F_GetRGBValues(h); return () => f.Call(W.RGB(10, 20, 30), r, g, b); });
        Assert.Equal((10.0, 20.0, 30.0), (r.Value, g.Value, b.Value));
    }

    // ------------------------------------------------------------------ candlesticks, swings, conditions

    [Fact]
    public void Candlestick_doji_and_engulfing()
    {
        var t = new DateTime(2024, 1, 2, 9, 0, 0);
        var bars = new List<Bar>();
        for (int i = 0; i < 11; i++) bars.Add(new Bar(t.AddMinutes(5 * i), 100 - 2 * i, 101 - 2 * i, 97 - 2 * i, 98 - 2 * i, 100)); // falling, black bodies of 2
        bars.Add(new Bar(t.AddMinutes(55), 78, 79, 76, 77, 100));      // small black body
        bars.Add(new Bar(t.AddMinutes(60), 76.9, 80, 76, 79, 100));    // white body engulfing it
        bars.Add(new Bar(t.AddMinutes(65), 79, 81, 77, 79.01, 100));   // doji
        var doji = Run(bars, h => { var f = new F_C_Doji(h); return () => f.Call(5); });
        Assert.Equal(1, doji[^1]);
        Assert.Equal(0, doji[^2]);
        var bull = new BoxRef(0); var bear = new BoxRef(0);
        var be = Run(bars, h => { var f = new F_C_BullEng_BearEng(h); return () => { f.Call(5, bull, bear); return bull.Value; }; });
        Assert.Equal(1, be[^2]);
    }

    [Fact]
    public void Swing_high_finds_the_pivot_and_its_bar()
    {
        var bars = FromCloses(10, 11, 12, 15, 12, 11, 10, 9);
        var v = Run(bars, h => { var f = new F_SwingHigh(h); return () => f.Call(1, h.S(PF.Close), 2, 7); });
        var at = Run(bars, h => { var f = new F_SwingHighBar(h); return () => f.Call(1, h.S(PF.Close), 2, 7); });
        Assert.Equal(15, v[^1]);
        Assert.Equal(4, at[^1]);
        Assert.Equal(-1, Run(FromCloses(1, 2, 3, 4, 5, 6), h => { var f = new F_SwingHigh(h); return () => f.Call(1, h.S(PF.Close), 2, 5); })[^1]);
    }

    [Fact]
    public void Condition_counters_look_back_over_the_window()
    {
        var bars = FromCloses(10, 11, 10, 12, 13, 12);
        var up = new BArgBuf();
        var cnt = Run(bars, h => { var f = new F_CountIf(h); return () => f.Call(up.Set(h, h.P(PF.Close) > h.P(PF.Open)), 4); });
        Assert.Equal(2, cnt[^1]); // last 4 bars: 10 (down), 12 (up), 13 (up), 12 (down)
        var up2 = new BArgBuf();
        var mro = Run(bars, h => { var f = new F_MRO(h); return () => f.Call(up2.Set(h, h.P(PF.Close) > h.P(PF.Open)), 5, 1); });
        Assert.Equal(1, mro[^1]);
    }

    // ------------------------------------------------------------------ series-function engine

    [Fact]
    public void Recalculating_a_bar_rolls_series_state_back()
    {
        var bars = FromCloses(Enumerable.Range(0, 30).Select(i => 100 + Math.Sin(i) * 5).ToArray());
        var straight = Run(bars, h => { var f = new F_XAverageOrig(h); return () => f.Call(h.S(PF.Close), 6); });
        var host = new BarsHost(bars);
        var f2 = new F_XAverageOrig(host);
        for (int i = 0; i < bars.Count; i++)
        {
            host.Step(i);
            f2.Call(host.S(PF.Close), 6);
            host.Repass();                 // same bar again (an intrabar recalculation)
            Assert.Equal(straight[i], f2.Call(host.S(PF.Close), 6), 12);
        }
    }

    [Fact]
    public void Each_call_site_keeps_its_own_state()
    {
        var bars = FromCloses(Enumerable.Range(0, 30).Select(i => 100.0 + i % 7).ToArray());
        var host = new BarsHost(bars);
        var a = new F_XAverageOrig(host);
        var b = new F_XAverageOrig(host);
        var single = Run(bars, h => { var f = new F_XAverageOrig(h); return () => f.Call(h.S(PF.Close), 5); });
        for (int i = 0; i < bars.Count; i++)
        {
            host.Step(i);
            Assert.Equal(single[i], a.Call(host.S(PF.Close), 5), 12);
            b.Call(host.S(PF.Open), 9); // a second site with other inputs does not disturb the first
        }
    }

    // ------------------------------------------------------------------ backtest defaults and stubs

    [Fact]
    public void Non_backtest_functions_return_documented_defaults_or_raise()
    {
        Assert.Equal(100, Once(h => { var f = new F_CurrentAsk(h); return () => f.Call(); }));
        Assert.Equal(100, Once(h => { var f = new F_CurrentBid(h); return () => f.Call(); }));
        Assert.Equal(0, Once(h => { var f = new F_TL_Exist(h); return () => f.Call(1) ? 1 : 0; }));
        Assert.Equal(0, Once(h => { var f = new F_GetNumAccounts(h); return () => f.Call(); }));
        var ex = Assert.Throws<PLRuntimeException>(() => Once(h => { var f = new F_GetBDAccountEquity(h); return () => f.Call("acct"); }));
        Assert.Contains("not implemented", ex.Message);
    }
}
