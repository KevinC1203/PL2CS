using System.Globalization;

namespace PL2CS.Runtime;

/// <summary>
/// A numericseries argument: a bar series, a declared variable (its committed history), or the
/// value of an arbitrary expression recorded per bar at its call site.
/// </summary>
public readonly struct Input
{
    internal readonly byte Kind; // 0 price, 1 variable, 2 call-site buffer
    internal readonly SeriesRef Price;
    internal readonly NumVar? Var;
    internal readonly int Shift;
    internal readonly int Site;

    private Input(byte kind, SeriesRef price, NumVar? v, int shift, int site)
    {
        Kind = kind; Price = price; Var = v; Shift = shift; Site = site;
    }

    public static implicit operator Input(SeriesRef s) => new(0, s, null, 0, 0);
    public static Input OfVariable(NumVar v, int shift) => new(1, default, v, shift, 0);
    public static Input OfBuffer(int site) => new(2, default, null, 0, site);

    internal bool IsPrice => Kind == 0;
    internal int Stream => Kind == 0 ? Math.Max(1, Price.Stream) : 1;
    internal string Key => Kind switch
    {
        0 => $"P{(int)Price.Slot}.{Price.Stream}.{Price.Shift}",
        1 => $"V{Var!.Id}.{Shift}",
        _ => $"B{Site}"
    };
}

/// <summary>
/// Built-in functions ported from the semantics of MultiCharts' own PowerLanguage function
/// library. Series functions (those that read their own previous values) keep one state per
/// distinct (function, inputs, parameters) and, like MultiCharts, are evaluated on every
/// calculated bar starting with the function's CurrentBar 1, which is the first calculated bar
/// of the study. Re-running a bar (Data2 recalculation) recomputes that bar from the previous one.
/// </summary>
public sealed partial class StrategyContext
{
    private readonly Dictionary<int, List<double>> _buffers = new();
    private readonly Dictionary<string, Lanes> _series = new();

    private sealed class Lanes
    {
        public int First = -1;
        public int Last = -1;
        private readonly List<double>[] _l;
        public Lanes(int n)
        {
            _l = new List<double>[n];
            for (int i = 0; i < n; i++) _l[i] = [];
        }
        /// <summary>Value of lane at absolute index j; 0 (the declared initial value) outside the computed range.</summary>
        public double Get(int lane, int j)
        {
            int k = j - First;
            var list = _l[lane];
            return First < 0 || k < 0 || k >= list.Count ? 0 : list[k];
        }
        public void Set(int lane, int j, double v)
        {
            int k = j - First;
            var list = _l[lane];
            while (list.Count <= k) list.Add(0);
            list[k] = v;
        }
    }

    // ---------------------------------------------------------------- inputs

    public Input VarSeries(NumVar v, int shift) => Input.OfVariable(v, shift);

    /// <summary>Records <paramref name="value"/> as this call site's series value on the current bar.</summary>
    public Input Buffer(int site, double value)
    {
        if (!_buffers.TryGetValue(site, out var list)) _buffers[site] = list = [];
        if (_i >= 0)
        {
            while (list.Count <= _i) list.Add(double.NaN);
            list[_i] = value;
        }
        return Input.OfBuffer(site);
    }

    /// <summary>Input value at absolute index <paramref name="j"/> of its own stream.</summary>
    private double In(in Input x, int j)
    {
        switch (x.Kind)
        {
            case 0:
                return ReadAbs(x.Price.Slot, x.Price.Stream, j - x.Price.Shift);
            case 1:
            {
                int idx = j - x.Shift;
                if (idx >= _i) return x.Var!.Value;
                if (_firstCalc < 0) return x.Var!.Value;
                return x.Var!.Committed(idx - _firstCalc);
            }
            default:
            {
                // An expression input is known on the bars where its call site ran. A bar the call
                // did not reach repeats the last recorded value.
                if (!_buffers.TryGetValue(x.Site, out var list)) return 0;
                int idx = Math.Min(j, list.Count - 1);
                for (; idx >= 0; idx--)
                    if (!double.IsNaN(list[idx])) return list[idx];
                return 0;
            }
        }
    }

    private int Cur(in Input x) => IndexOf(x.Stream);

    private int FirstIndex(int stream)
    {
        if (_firstCalc < 0) return 0;
        if (stream <= 1) return _firstCalc;
        return _firstCalc < _d2At.Count ? Math.Max(0, _d2At[_firstCalc]) : 0;
    }

    /// <summary>
    /// Runs a series function up to the current bar of <paramref name="stream"/>. Bars the call did
    /// not reach are calculated first (MultiCharts calculates a series function on every bar), and
    /// the current bar is always recalculated from the previous one.
    /// </summary>
    private Lanes RunSeries(string key, int lanes, int stream, Action<Lanes, int, int> step)
    {
        if (!_series.TryGetValue(key, out var f)) _series[key] = f = new Lanes(lanes);
        int cur = IndexOf(stream);
        if (cur < 0) return f;
        if (f.First < 0) f.First = Math.Min(FirstIndex(stream), cur);
        int from = f.Last >= cur ? cur : Math.Max(f.Last + 1, f.First);
        for (int j = from; j <= cur; j++)
        {
            step(f, j, j - f.First + 1);
            if (j > f.Last) f.Last = j;
        }
        return f;
    }

    private static string K(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static void SameStream(in Input a, in Input b, string fn)
    {
        if (a.Stream != b.Stream)
            throw new NotSupportedException($"PL0202 {fn}: inputs from different data streams are not supported.");
    }

    // ---------------------------------------------------------------- loop helpers (MultiCharts source semantics)

    // `for Value1 = 0 to Len - 1` runs while Value1 <= Len - 1.
    private double SumAt(in Input x, int j, double len)
    {
        double s = 0;
        for (int v = 0; v <= len - 1; v++) s += In(x, j - v);
        return s;
    }

    private double AverageAt(in Input x, int j, double len) => len == 0 ? 0 : SumAt(x, j, len) / len;

    private double ExtremeAt(in Input x, int j, double len, int hiLo, out int bar)
    {
        double best = In(x, j);
        bar = 0;
        for (int v = 1; v <= len - 1; v++)
        {
            double p = In(x, j - v);
            if ((hiLo == 1 && p > best) || (hiLo == -1 && p < best))
            {
                best = p;
                bar = v;
            }
        }
        return best;
    }

    private double VariancePsAt(in Input x, int j, double len, double dataType)
    {
        double div = dataType == 1 ? len : len - 1;
        if (div <= 0) return 0;
        double mean = AverageAt(x, j, len);
        double acc = 0;
        for (int v = 0; v <= len - 1; v++)
        {
            double d = In(x, j - v) - mean;
            acc += d * d;
        }
        return acc / div;
    }

    private Bar B1(int j) => j >= 0 && j < _d1.Count ? _d1[j] : default;

    // ---------------------------------------------------------------- generic-input forms of the verified built-ins

    public double Average(Input x, double length) => x.IsPrice ? Average(x.Price, length) : AverageAt(x, Cur(x), length);
    public double Summation(Input x, double length) => x.IsPrice ? Summation(x.Price, length) : SumAt(x, Cur(x), length);
    public double Highest(Input x, double length) => x.IsPrice ? Highest(x.Price, length) : ExtremeAt(x, Cur(x), length, 1, out _);
    public double Lowest(Input x, double length) => x.IsPrice ? Lowest(x.Price, length) : ExtremeAt(x, Cur(x), length, -1, out _);

    public double StdDev(Input x, double length, double dataType = 1)
    {
        if (x.IsPrice) return StdDev(x.Price, length, dataType);
        double v = VariancePsAt(x, Cur(x), length, dataType);
        return v > 0 ? Math.Sqrt(v) : 0;
    }

    public double BollingerBand(Input x, double length, double deviations) =>
        x.IsPrice ? BollingerBand(x.Price, length, deviations) : Average(x, length) + deviations * StdDev(x, length, 1);

    public double KeltnerChannel(Input x, double length, double factor) =>
        x.IsPrice ? KeltnerChannel(x.Price, length, factor) : Average(x, length) + factor * AvgTrueRange(length);

    // ---------------------------------------------------------------- moving averages

    /// <summary>XAverage: Price on the function's CurrentBar 1, then prev + 2/(Len+1)·(Price − prev).</summary>
    public double XAverage(Input x, double length)
    {
        double a = 2 / (length + 1);
        var f = RunSeries("XA|" + x.Key + "|" + K(length), 1, x.Stream, (f, j, cb) =>
        {
            double px = In(x, j);
            f.Set(0, j, cb == 1 ? px : f.Get(0, j - 1) + a * (px - f.Get(0, j - 1)));
        });
        return f.Get(0, Cur(x));
    }

    /// <summary>XAverageOrig: as XAverage with a factor of 1/Len.</summary>
    public double XAverageOrig(Input x, double length)
    {
        double a = 1 / length;
        var f = RunSeries("XAO|" + x.Key + "|" + K(length), 1, x.Stream, (f, j, cb) =>
        {
            double px = In(x, j);
            f.Set(0, j, cb == 1 ? px : f.Get(0, j - 1) + a * (px - f.Get(0, j - 1)));
        });
        return f.Get(0, Cur(x));
    }

    /// <summary>SmoothedAverage: Average on CurrentBar 1, then (Summation(Price, Len + 1) − prev) / Len, as MultiCharts writes it.</summary>
    public double SmoothedAverage(Input x, double length)
    {
        var f = RunSeries("SMA|" + x.Key + "|" + K(length), 1, x.Stream, (f, j, cb) =>
        {
            f.Set(0, j, cb == 1 ? AverageAt(x, j, length) : (SumAt(x, j, length + 1) - f.Get(0, j - 1)) / length);
        });
        return f.Get(0, Cur(x));
    }

    /// <summary>SummationFC: a full sum on CurrentBar 1, then prev + Price − Price[Len].</summary>
    public double SummationFC(Input x, double length)
    {
        var f = RunSeries("SFC|" + x.Key + "|" + K(length), 1, x.Stream, (f, j, cb) =>
        {
            if (cb == 1) f.Set(0, j, SumAt(x, j, length));
            else f.Set(0, j, f.Get(0, j - 1) + In(x, j) - In(x, j - (int)length));
        });
        return f.Get(0, Cur(x));
    }

    public double AverageFC(Input x, double length) => SummationFC(x, length) / length;

    public double PriceOscillator(Input x, double fast, double slow) => AverageFC(x, fast) - AverageFC(x, slow);

    public double MACD(Input x, double fast, double slow) => XAverage(x, fast) - XAverage(x, slow);

    public double WAverage(Input x, double length)
    {
        int j = Cur(x);
        double s = 0;
        for (int v = 0; v <= length - 1; v++) s += (length - v) * In(x, j - v);
        return s / ((length + 1) * length * .5);
    }

    public double TriAverage(Input x, double length)
    {
        double n = Math.Ceiling((length + 1) * .5);
        int j = Cur(x);
        if (n == 0) return 0;
        double s = 0;
        for (int v = 0; v <= n - 1; v++) s += AverageAt(x, j - v, n);
        return s / n;
    }

    /// <summary>TRIX: 10000 × the one-bar change of a triple XAverage of Log(Price); 0 on CurrentBar 1.</summary>
    public double TRIX(Input x, double length)
    {
        double a = 2 / (length + 1);
        var f = RunSeries("TRIX|" + x.Key + "|" + K(length), 4, x.Stream, (f, j, cb) =>
        {
            double p = Math.Log(In(x, j));
            double x1 = cb == 1 ? p : f.Get(0, j - 1) + a * (p - f.Get(0, j - 1));
            double x2 = cb == 1 ? x1 : f.Get(1, j - 1) + a * (x1 - f.Get(1, j - 1));
            double x3 = cb == 1 ? x2 : f.Get(2, j - 1) + a * (x2 - f.Get(2, j - 1));
            f.Set(0, j, x1); f.Set(1, j, x2); f.Set(2, j, x3);
            f.Set(3, j, cb > 1 ? (x3 - f.Get(2, j - 1)) * 10000 : f.Get(3, j - 1));
        });
        return f.Get(3, Cur(x));
    }

    // ---------------------------------------------------------------- cumulative

    public double Cum(Input x)
    {
        var f = RunSeries("CUM|" + x.Key, 1, x.Stream, (f, j, cb) => f.Set(0, j, f.Get(0, j - 1) + In(x, j)));
        return f.Get(0, Cur(x));
    }

    /// <summary>
    /// OBV adds Volume on daily and longer bars and Ticks on intraday bars. The bar files carry one
    /// volume column, which is used for both.
    /// </summary>
    public double OBV()
    {
        var f = RunSeries("OBV", 1, 1, (f, j, cb) =>
        {
            var b = B1(j);
            double pc = B1(j - 1).Close;
            double prev = f.Get(0, j - 1);
            f.Set(0, j, b.Close > pc ? prev + b.Volume : b.Close < pc ? prev - b.Volume : prev);
        });
        return f.Get(0, _i);
    }

    public double AccumDist(Input vol)
    {
        var f = RunSeries("AD|" + vol.Key, 1, 1, (f, j, cb) =>
        {
            var b = B1(j);
            double range = b.High - b.Low;
            double add = range > 0 ? (b.Close - b.Open) / range * In(vol, j) : 0;
            f.Set(0, j, f.Get(0, j - 1) + add);
        });
        return f.Get(0, _i);
    }

    // ---------------------------------------------------------------- momentum

    public double Momentum(Input x, double length)
    {
        int j = Cur(x);
        return In(x, j) - In(x, j - (int)length);
    }

    public double RateOfChange(Input x, double length)
    {
        int j = Cur(x);
        double old = In(x, j - (int)length);
        return old != 0 ? (In(x, j) / old - 1) * 100 : 0;
    }

    /// <summary>RSI as MultiCharts computes it: seeded on CurrentBar 1 from Price[Len] and an Average of |ΔPrice|, then 1/Len smoothing.</summary>
    public double RSI(Input x, double length)
    {
        double a = 1 / length;
        var f = RunSeries("RSI|" + x.Key + "|" + K(length), 2, x.Stream, (f, j, cb) =>
        {
            double net, tot;
            if (cb == 1)
            {
                net = (In(x, j) - In(x, j - (int)length)) / length;
                double s = 0;
                for (int v = 0; v <= length - 1; v++) s += Math.Abs(In(x, j - v) - In(x, j - v - 1));
                tot = length == 0 ? 0 : s / length;
            }
            else
            {
                double chg = In(x, j) - In(x, j - 1);
                net = f.Get(0, j - 1) + a * (chg - f.Get(0, j - 1));
                tot = f.Get(1, j - 1) + a * (Math.Abs(chg) - f.Get(1, j - 1));
            }
            f.Set(0, j, net);
            f.Set(1, j, tot);
        });
        int c = Cur(x);
        double tot1 = f.Get(1, c);
        double ratio = tot1 != 0 ? f.Get(0, c) / tot1 : 0;
        return 50 * (ratio + 1);
    }

    public double CCI(double length)
    {
        // MultiCharts averages H + L + C (not the typical price); the factor of 3 cancels.
        int j = _i;
        double hlc(int k) { var b = B1(k); return b.High + b.Low + b.Close; }
        double avg = 0;
        for (int v = 0; v <= length - 1; v++) avg += hlc(j - v);
        avg = length == 0 ? 0 : avg / length;
        double dev = 0;
        for (int v = 0; v <= length - 1; v++) dev += Math.Abs(hlc(j - v) - avg);
        dev /= length;
        return dev == 0 ? 0 : (hlc(j) - avg) / (.015 * dev);
    }

    public double AvgDeviation(Input x, double length)
    {
        int j = Cur(x);
        double avg = AverageAt(x, j, length);
        double s = 0;
        for (int v = 0; v <= length - 1; v++) s += Math.Abs(In(x, j - v) - avg);
        return s / length;
    }

    public double PercentR(double length)
    {
        Input h = new SeriesRef(PriceSlot.High, 1, 0), l = new SeriesRef(PriceSlot.Low, 1, 0);
        double hi = ExtremeAt(h, _i, length, 1, out _);
        double span = hi - ExtremeAt(l, _i, length, -1, out _);
        return span != 0 ? 100 - ((hi - Close) / span) * 100 : 0;
    }

    // ---------------------------------------------------------------- extremes

    public double HighestBar(Input x, double length) { ExtremeAt(x, Cur(x), length, 1, out int bar); return bar; }
    public double LowestBar(Input x, double length) { ExtremeAt(x, Cur(x), length, -1, out int bar); return bar; }

    public double Extremes(Input x, double length, double hiLo, ref double value, ref double bar)
    {
        value = ExtremeAt(x, Cur(x), length, (int)hiLo, out int b);
        bar = b;
        return 1;
    }

    /// <summary>ExtremesFC: the extreme and its bars-ago, rescanning only when the extreme leaves the window.</summary>
    public double ExtremesFC(Input x, double length, double hiLo, ref double value, ref double bar)
    {
        int hl = (int)hiLo;
        var f = RunSeries("XFC|" + x.Key + "|" + K(length) + "|" + hl, 2, x.Stream, (f, j, cb) =>
        {
            double v0 = cb == 1 ? 0 : f.Get(0, j - 1);
            double v1 = cb == 1 ? length - 1 : f.Get(1, j - 1);
            double px = In(x, j);
            bool cond = cb == 1 || (hl == 1 && px < v0) || (hl == -1 && px > v0);
            if (cond)
            {
                v1 += 1;
                if (v1 >= length)
                {
                    v0 = px;
                    v1 = 0;
                    for (int v = 1; v <= length - 1; v++)
                    {
                        double p = In(x, j - v);
                        if ((hl == 1 && p > v0) || (hl == -1 && p < v0)) { v0 = p; v1 = v; }
                    }
                }
            }
            else
            {
                v0 = px;
                v1 = 0;
            }
            f.Set(0, j, v0);
            f.Set(1, j, v1);
        });
        int c = Cur(x);
        value = f.Get(0, c);
        bar = f.Get(1, c);
        return 1;
    }

    public double HighestFC(Input x, double length) { double v = 0, b = 0; ExtremesFC(x, length, 1, ref v, ref b); return v; }
    public double LowestFC(Input x, double length) { double v = 0, b = 0; ExtremesFC(x, length, -1, ref v, ref b); return v; }

    // ---------------------------------------------------------------- linear regression

    public double LinearReg(Input x, double length, double tgtBar, ref double slope, ref double angle, ref double intercept, ref double value)
    {
        if (!(length > 1)) return -1;
        int j = Cur(x);
        double sumX = length * (length - 1) * .5;
        double sumX2 = length * (length - 1) * (2 * length - 1) * (1.0 / 6);
        double div = sumX * sumX - length * sumX2;
        double sumXY = 0;
        for (int v = 0; v <= length - 1; v++) sumXY += v * In(x, j - v);
        double sumY = SumAt(x, j, length);
        slope = (length * sumXY - sumX * sumY) / div;
        angle = Math.Atan(slope) * 180 / Math.PI;
        intercept = (sumY - slope * sumX) / length;
        value = intercept + slope * (length - 1 - tgtBar);
        return 1;
    }

    public double LinearRegValue(Input x, double length, double tgtBar)
    {
        double s = 0, a = 0, i = 0, v = 0;
        LinearReg(x, length, tgtBar, ref s, ref a, ref i, ref v);
        return v;
    }

    public double LinearRegSlope(Input x, double length)
    {
        double s = 0, a = 0, i = 0, v = 0;
        LinearReg(x, length, 0, ref s, ref a, ref i, ref v);
        return s;
    }

    public double LinearRegAngle(Input x, double length)
    {
        double s = 0, a = 0, i = 0, v = 0;
        LinearReg(x, length, 0, ref s, ref a, ref i, ref v);
        return a;
    }

    // ---------------------------------------------------------------- stochastics

    private double FastKAt(in Input h, in Input l, in Input c, int j, double len, out double num, out double den)
    {
        double lo = ExtremeAt(l, j, len, -1, out _);
        double hi = ExtremeAt(h, j, len, 1, out _);
        num = In(c, j) - lo;
        den = hi - lo;
        return den > 0 ? num / den * 100 : 0;
    }

    public double FastKCustom(Input h, Input l, Input c, double len)
    {
        SameStream(h, c, "FastKCustom");
        return FastKAt(h, l, c, Cur(c), len, out _, out _);
    }

    public double FastKCustomOrig(Input h, Input l, Input c, double len) => FastKCustom(h, l, c, len);
    public double FastKCustomEasy(Input x, double len) => FastKCustom(x, x, x, len);
    public double FastK(double len) => FastKCustom(H1, L1, C1, len);

    private static Input H1 => new SeriesRef(PriceSlot.High, 1, 0);
    private static Input L1 => new SeriesRef(PriceSlot.Low, 1, 0);
    private static Input C1 => new SeriesRef(PriceSlot.Close, 1, 0);

    /// <summary>StochasticExp: FastD = XAverage(FastK, Len1), SlowD = XAverageOrig(FastD, Len2).</summary>
    public double StochasticExp(Input h, Input l, Input c, double stochLen, double len1, double len2, ref double fastD, ref double slowD)
    {
        SameStream(h, c, "StochasticExp");
        double a1 = 2 / (len1 + 1), a2 = 1 / len2;
        var f = RunSeries($"SEXP|{h.Key}|{l.Key}|{c.Key}|{K(stochLen)}|{K(len1)}|{K(len2)}", 2, c.Stream, (f, j, cb) =>
        {
            double k = FastKAt(h, l, c, j, stochLen, out _, out _);
            double d = cb == 1 ? k : f.Get(0, j - 1) + a1 * (k - f.Get(0, j - 1));
            double sd = cb == 1 ? d : f.Get(1, j - 1) + a2 * (d - f.Get(1, j - 1));
            f.Set(0, j, d);
            f.Set(1, j, sd);
        });
        int cur = Cur(c);
        fastD = f.Get(0, cur);
        slowD = f.Get(1, cur);
        return 1;
    }

    // MultiCharts' FastD and SlowK both return StochasticExp's oFastD; SlowD returns its oSlowD.
    public double FastDCustom(Input h, Input l, Input c, double len) { double d = 0, s = 0; StochasticExp(h, l, c, len, 3, 3, ref d, ref s); return d; }
    public double SlowKCustom(Input h, Input l, Input c, double len) { double d = 0, s = 0; StochasticExp(h, l, c, len, 3, 3, ref d, ref s); return d; }
    public double SlowDCustom(Input h, Input l, Input c, double len) { double d = 0, s = 0; StochasticExp(h, l, c, len, 3, 3, ref d, ref s); return s; }
    public double FastD(double len) => FastDCustom(H1, L1, C1, len);
    public double SlowK(double len) => SlowKCustom(H1, L1, C1, len);
    public double SlowD(double len) => SlowDCustom(H1, L1, C1, len);

    private double FastDOrigAt(in Input h, in Input l, in Input c, int j, double stochLen, double smooth)
    {
        double num = 0, den = 0;
        for (int v = 0; v <= smooth - 1; v++)
        {
            FastKAt(h, l, c, j - v, stochLen, out double n, out double d);
            num += n;
            den += d;
        }
        if (smooth == 0) return 0;
        num /= smooth;
        den /= smooth;
        return den > 0 ? num / den * 100 : 0;
    }

    public double FastDCustomOrig(Input h, Input l, Input c, double stochLen, double smooth)
    {
        SameStream(h, c, "FastDCustomOrig");
        return FastDOrigAt(h, l, c, Cur(c), stochLen, smooth);
    }

    public double SlowKCustomOrig(Input h, Input l, Input c, double stochLen, double smooth) => FastDCustomOrig(h, l, c, stochLen, smooth);

    public double SlowDCustomOrig(Input h, Input l, Input c, double stochLen, double smooth1, double smooth2)
    {
        SameStream(h, c, "SlowDCustomOrig");
        int j = Cur(c);
        double s = 0;
        for (int v = 0; v <= smooth2 - 1; v++) s += FastDOrigAt(h, l, c, j - v, stochLen, smooth1);
        return smooth2 == 0 ? 0 : s / smooth2;
    }

    public double FastDClassic(double kLen)
    {
        double s = 0;
        for (int v = 0; v <= 2; v++) s += FastKAt(H1, L1, C1, _i - v, kLen, out _, out _);
        return s / 3;
    }

    public double SlowKClassic(double kLen, double len)
    {
        double s = 0;
        for (int v = 0; v <= len - 1; v++) s += FastKAt(H1, L1, C1, _i - v, kLen, out _, out _);
        return len == 0 ? 0 : s / len;
    }

    public double SlowDClassic(double kLen, double len)
    {
        double s = 0;
        for (int v = 0; v <= len - 1; v++)
        {
            double d = 0;
            for (int w = 0; w <= 2; w++) d += FastKAt(H1, L1, C1, _i - v - w, kLen, out _, out _);
            s += d / 3;
        }
        return len == 0 ? 0 : s / len;
    }

    /// <summary>
    /// Stochastic with SmoothingType 1 (MultiCharts' "original": ratio of averaged numerator and
    /// denominator, padded with the first value until enough bars exist) or 2 (exponential).
    /// Returns 1, or -1 when a denominator was not positive.
    /// </summary>
    public double Stochastic(Input h, Input l, Input c, double stochLen, double len1, double len2, double smoothingType,
        ref double fastK, ref double fastD, ref double slowK, ref double slowD)
    {
        SameStream(h, c, "Stochastic");
        int type = (int)smoothingType;
        double a1 = 2 / (len1 + 1), a2 = 1 / len2;
        // lanes: 0 num, 1 den, 2 cum num, 3 cum den, 4 fastD, 5 cum fastD, 6 slowD, 7 fastK, 8 result
        var f = RunSeries($"STO|{h.Key}|{l.Key}|{c.Key}|{K(stochLen)}|{K(len1)}|{K(len2)}|{type}", 9, c.Stream, (f, j, cb) =>
        {
            double result = 1;
            double k = FastKAt(h, l, c, j, stochLen, out double num, out double den);
            if (!(den > 0)) result = -1;
            f.Set(0, j, num);
            f.Set(1, j, den);
            f.Set(2, j, f.Get(2, j - 1) + num);
            f.Set(3, j, f.Get(3, j - 1) + den);
            f.Set(7, j, k);
            double fd = f.Get(4, j - 1), sd = f.Get(6, j - 1);
            if (type == 1)
            {
                double pad1 = len1 - cb;
                double n4, n5;
                if (pad1 > 0 && cb > 0)
                {
                    n4 = (f.Get(2, j) + pad1 * f.Get(0, f.First)) / len1;
                    n5 = (f.Get(3, j) + pad1 * f.Get(1, f.First)) / len1;
                }
                else
                {
                    double s4 = 0, s5 = 0;
                    for (int v = 0; v <= len1 - 1; v++) { s4 += f.Get(0, j - v); s5 += f.Get(1, j - v); }
                    n4 = s4 / len1;
                    n5 = s5 / len1;
                }
                if (n5 > 0) fd = n4 / n5 * 100;
                else { fd = 0; result = -1; }
                f.Set(4, j, fd);
                f.Set(5, j, f.Get(5, j - 1) + fd);
                double pad2 = len2 - cb;
                if (pad2 > 0 && cb > 0) sd = (f.Get(5, j) + pad2 * f.Get(4, f.First)) / len2;
                else
                {
                    double s = 0;
                    for (int v = 0; v <= len2 - 1; v++) s += f.Get(4, j - v);
                    sd = s / len2;
                }
            }
            else if (type == 2)
            {
                fd = cb == 1 ? k : f.Get(4, j - 1) + a1 * (k - f.Get(4, j - 1));
                f.Set(4, j, fd);
                f.Set(5, j, f.Get(5, j - 1) + fd);
                sd = cb == 1 ? fd : f.Get(6, j - 1) + a2 * (fd - f.Get(6, j - 1));
            }
            else
            {
                f.Set(4, j, fd);
                f.Set(5, j, f.Get(5, j - 1) + fd);
            }
            f.Set(6, j, sd);
            f.Set(8, j, result);
        });
        int cur = Cur(c);
        fastK = f.Get(7, cur);
        fastD = f.Get(4, cur);
        slowK = fastD;
        slowD = f.Get(6, cur);
        return f.Get(8, cur);
    }

    // ---------------------------------------------------------------- directional movement

    private double TrueRangeCustomAt(in Input h, in Input l, in Input c, int j)
    {
        double hi = In(h, j), lo = In(l, j), pc = In(c, j - 1);
        if (pc > hi) hi = pc;
        else if (pc < lo) lo = pc;
        return hi - lo;
    }

    /// <summary>DirMovement: DMI+/DMI−/DMI/ADX/ADXR/volatility with 1/Len smoothing, seeded on CurrentBar 1.</summary>
    public double DirMovement(Input h, Input l, Input c, double len,
        ref double dmiPlus, ref double dmiMinus, ref double dmi, ref double adx, ref double adxr, ref double volty)
    {
        SameStream(h, c, "DirMovement");
        double a = 1 / len;
        // lanes: 0 +DM avg, 1 -DM avg, 2 volty, 3 DMI+, 4 DMI-, 5 DMI, 6 cum DMI, 7 ADX, 8 ADXR
        var f = RunSeries($"DIRM|{h.Key}|{l.Key}|{c.Key}|{K(len)}", 9, c.Stream, (f, j, cb) =>
        {
            double p, m, v;
            if (cb == 1)
            {
                double sp = 0, sm = 0, sv = 0;
                for (int k = 0; k <= len - 1; k++)
                {
                    double up = In(h, j - k) - In(h, j - k - 1);
                    double dn = In(l, j - k - 1) - In(l, j - k);
                    double plus = 0, minus = 0;
                    if (up > dn && up > 0) plus = up;
                    else if (dn > up && dn > 0) minus = dn;
                    sp += plus;
                    sm += minus;
                    sv += TrueRangeCustomAt(h, l, c, j - k);
                }
                p = sp / len;
                m = sm / len;
                v = sv / len;
            }
            else
            {
                double up = In(h, j) - In(h, j - 1);
                double dn = In(l, j - 1) - In(l, j);
                double plus = 0, minus = 0;
                if (up > dn && up > 0) plus = up;
                else if (dn > up && dn > 0) minus = dn;
                p = f.Get(0, j - 1) + a * (plus - f.Get(0, j - 1));
                m = f.Get(1, j - 1) + a * (minus - f.Get(1, j - 1));
                v = f.Get(2, j - 1) + a * (TrueRangeCustomAt(h, l, c, j) - f.Get(2, j - 1));
            }
            double dp = 0, dm = 0;
            if (v > 0)
            {
                dp = 100 * p / v;
                dm = 100 * m / v;
            }
            double sum = dp + dm;
            double dx = sum > 0 ? 100 * Math.Abs(dp - dm) / sum : 0;
            double cum = f.Get(6, j - 1) + dx;
            double ax, axr;
            if (cb <= len && cb > 0)
            {
                ax = cum / cb;
                double first = cb == 1 ? ax : f.Get(7, f.First);
                axr = (ax + first) * .5;
            }
            else
            {
                ax = f.Get(7, j - 1) + a * (dx - f.Get(7, j - 1));
                axr = (ax + f.Get(7, j - (int)(len - 1))) * .5;
            }
            f.Set(0, j, p); f.Set(1, j, m); f.Set(2, j, v);
            f.Set(3, j, dp); f.Set(4, j, dm); f.Set(5, j, dx);
            f.Set(6, j, cum); f.Set(7, j, ax); f.Set(8, j, axr);
        });
        int cur = Cur(c);
        dmiPlus = f.Get(3, cur); dmiMinus = f.Get(4, cur); dmi = f.Get(5, cur);
        adx = f.Get(7, cur); adxr = f.Get(8, cur); volty = f.Get(2, cur);
        return 1;
    }

    private double DirOut(Input h, Input l, Input c, double len, int which)
    {
        double p = 0, m = 0, d = 0, a = 0, r = 0, v = 0;
        DirMovement(h, l, c, len, ref p, ref m, ref d, ref a, ref r, ref v);
        return which switch { 0 => p, 1 => m, 2 => d, 3 => a, _ => r };
    }

    public double DMIPlusCustom(Input h, Input l, Input c, double len) => DirOut(h, l, c, len, 0);
    public double DMIMinusCustom(Input h, Input l, Input c, double len) => DirOut(h, l, c, len, 1);
    public double DMICustom(Input h, Input l, Input c, double len) => DirOut(h, l, c, len, 2);
    public double ADXCustom(Input h, Input l, Input c, double len) => DirOut(h, l, c, len, 3);
    public double ADXRCustom(Input h, Input l, Input c, double len) => DirOut(h, l, c, len, 4);
    public double DMIPlus(double len) => DirOut(H1, L1, C1, len, 0);
    public double DMIMinus(double len) => DirOut(H1, L1, C1, len, 1);
    public double DMI(double len) => DirOut(H1, L1, C1, len, 2);
    public double ADX(double len) => DirOut(H1, L1, C1, len, 3);
    public double ADXR(double len) => DirOut(H1, L1, C1, len, 4);

    // ---------------------------------------------------------------- parabolic

    /// <summary>
    /// ParabolicSAR on Data1. The position and stop are kept by the function from bar to bar (in
    /// MultiCharts they live in the caller's numericref variables, which a caller normally leaves alone).
    /// </summary>
    public double ParabolicSAR(double afStep, double afLimit, ref double parCl, ref double parOp, ref double position, ref double transition)
    {
        // lanes: 0 hi, 1 lo, 2 af, 3 parOp, 4 position, 5 parCl, 6 transition
        var f = RunSeries($"PSAR|{K(afStep)}|{K(afLimit)}", 7, 1, (f, j, cb) =>
        {
            var b = B1(j);
            var b1 = B1(j - 1);
            double hi = f.Get(0, j - 1), lo = f.Get(1, j - 1), af = f.Get(2, j - 1);
            double op = f.Get(3, j - 1), pos = f.Get(4, j - 1), cl = f.Get(5, j - 1);
            double hiPrev = hi, loPrev = lo;
            if (cb == 1)
            {
                op = b.High;
                pos = -1;
                hi = b.High;
                lo = b.Low;
                hiPrev = 0; loPrev = 0;
            }
            double tr = 0;
            if (b.High > hi) hi = b.High;
            if (b.Low < lo) lo = b.Low;
            if (pos == 1)
            {
                if (b.Low <= op)
                {
                    pos = -1; tr = -1; cl = hi; hi = b.High; lo = b.Low; af = afStep;
                    op = cl + af * (lo - cl);
                    if (op < b.High) op = b.High;
                    if (op < b1.High) op = b1.High;
                }
                else
                {
                    cl = op;
                    if (hi > hiPrev && af < afLimit) af = Math.Min(af + afStep, afLimit);
                    op = cl + af * (hi - cl);
                    if (op > b.Low) op = b.Low;
                    if (op > b1.Low) op = b1.Low;
                }
            }
            else
            {
                if (b.High >= op)
                {
                    pos = 1; tr = 1; cl = lo; hi = b.High; lo = b.Low; af = afStep;
                    op = cl + af * (hi - cl);
                    if (op > b.Low) op = b.Low;
                    if (op > b1.Low) op = b1.Low;
                }
                else
                {
                    cl = op;
                    if (lo < loPrev && af < afLimit) af = Math.Min(af + afStep, afLimit);
                    op = cl + af * (lo - cl);
                    if (op < b.High) op = b.High;
                    if (op < b1.High) op = b1.High;
                }
            }
            f.Set(0, j, hi); f.Set(1, j, lo); f.Set(2, j, af);
            f.Set(3, j, op); f.Set(4, j, pos); f.Set(5, j, cl); f.Set(6, j, tr);
        });
        parCl = f.Get(5, _i); parOp = f.Get(3, _i); position = f.Get(4, _i); transition = f.Get(6, _i);
        return 1;
    }

    public double Parabolic(double afStep)
    {
        double cl = 0, op = 0, pos = 0, tr = 0;
        ParabolicSAR(afStep, .2, ref cl, ref op, ref pos, ref tr);
        return cl;
    }

    // ---------------------------------------------------------------- bar-price functions

    public double TypicalPrice => (High + Low + Close) * (1.0 / 3);
    public double MedianPrice => (High + Low) * .5;
    public double AvgPrice => Open != 0 ? (Open + High + Low + Close) * .25 : (High + Low + Close) * (1.0 / 3);
    public double WeightedClose => (2 * Close + High + Low) * .25;
    public double Range => High - Low;
    public double TrueHigh => B1(_i - 1).Close > High && _i > 0 ? B1(_i - 1).Close : High;
    public double TrueLow => B1(_i - 1).Close < Low && _i > 0 ? B1(_i - 1).Close : Low;

    // ---------------------------------------------------------------- PowerLanguage reserved-word math and dates
    // These are compiled into MultiCharts (no PowerLanguage source). Semantics follow the keyword reference.

    public double Round(double x, double precision) => Math.Round(x, Math.Clamp((int)precision, 0, 15), MidpointRounding.AwayFromZero);
    public double Sign(double x) => x > 0 ? 1 : x < 0 ? -1 : 0;
    public double Square(double x) => x * x;
    public double SquareRoot(double x) => x >= 0 ? Math.Sqrt(x) : 0;
    public double Power(double b, double e) => Math.Pow(b, e);
    public double Log(double x) => Math.Log(x);
    public double ExpValue(double x) => Math.Exp(x);
    public double Ceiling(double x) => Math.Ceiling(x);
    public double Floor(double x) => Math.Floor(x);
    public double FracPortion(double x) => x - Math.Truncate(x);
    public double Neg(double x) => -Math.Abs(x);
    public double Sine(double deg) => Math.Sin(deg * Math.PI / 180);
    public double Cosine(double deg) => Math.Cos(deg * Math.PI / 180);
    public double Tangent(double deg) => Math.Tan(deg * Math.PI / 180);
    public double ArcTangent(double x) => Math.Atan(x) * 180 / Math.PI;

    /// <summary>Year(YYYMMDD) is years since 1900 (126 for 2026), like the date it reads.</summary>
    public double Year(double elDate) => Math.Abs((int)Math.Truncate(elDate)) / 10000;
    public double DayOfMonth(double elDate) => Math.Abs((int)Math.Truncate(elDate)) % 100;
    /// <summary>0 = Sunday … 6 = Saturday.</summary>
    public double DayOfWeek(double elDate)
    {
        var d = DecodeElDate(elDate);
        return d == null ? -1 : (int)d.Value.DayOfWeek;
    }
}
