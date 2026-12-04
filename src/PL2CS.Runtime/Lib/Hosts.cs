using PL2CS.Runtime.Lib;

namespace PL2CS.Runtime.Lib
{
    /// <summary>Shared bar-field reads for the hosts.</summary>
    internal static class BarFields
    {
        public static double Read(Bar b, PF f) => f switch
        {
            PF.Open => b.Open,
            PF.High => b.High,
            PF.Low => b.Low,
            PF.Close => b.Close,
            PF.Volume => b.Volume,
            // Bars imported with a single volume field: MultiCharts keeps it as the tick/up volume.
            PF.Ticks => b.Volume,
            PF.UpTicks => b.Volume,
            PF.DownTicks => 0,
            PF.OpenInt => 0,
            PF.Date => StrategyContext.ElDate(b.Time.Date),
            PF.Time => b.ElTime,
            PF.TimeS => b.Time.Hour * 10000 + b.Time.Minute * 100 + b.Time.Second,
            PF.DateTime => b.Time.ToOADate(),
            _ => 0,
        };

        /// <summary>Bar type from the spacing of the bars: 2 daily, 3 weekly, 4 monthly, otherwise 1 (intraday).</summary>
        public static (int Type, double Interval) Infer(IReadOnlyList<Bar> bars)
        {
            if (bars.Count < 2) return (1, 1);
            var gaps = new List<double>();
            for (int i = 1; i < Math.Min(bars.Count, 200); i++)
                gaps.Add((bars[i].Time - bars[i - 1].Time).TotalMinutes);
            gaps.Sort();
            double g = gaps[gaps.Count / 2];
            if (g >= 28 * 1440) return (4, 1);
            if (g >= 7 * 1440) return (3, 1);
            if (g >= 1440 && bars.All(b => b.Time.TimeOfDay == TimeSpan.Zero)) return (2, 1);
            return (1, Math.Max(1, Math.Round(g)));
        }
    }

    /// <summary>
    /// A host over plain bar lists, used to run library functions as an indicator would
    /// (no strategy state). Call <see cref="Step"/> once per bar, in order.
    /// </summary>
    public sealed class BarsHost : LibHost
    {
        private readonly IReadOnlyList<Bar> _d1;
        private readonly IReadOnlyList<Bar> _d2;
        private readonly int[] _at;
        private readonly int _mbb;
        private readonly (int Type, double Interval) _kind;
        private int _i = -1;
        private long _pass;

        public BarsHost(IReadOnlyList<Bar> data1, IReadOnlyList<Bar>? data2 = null, int maxBarsBack = 0)
        {
            _d1 = data1;
            _d2 = data2 ?? [];
            _mbb = maxBarsBack;
            _kind = BarFields.Infer(data1);
            _at = new int[_d1.Count];
            int j = -1;
            for (int i = 0; i < _d1.Count; i++)
            {
                while (j + 1 < _d2.Count && _d2[j + 1].Time <= _d1[i].Time) j++;
                _at[i] = j;
            }
        }

        /// <summary>Moves to bar <paramref name="i"/>; returns false while the bar is inside MaxBarsBack (not calculated).</summary>
        public bool Step(int i)
        {
            _i = i;
            _pass++;
            return CurrentBar() >= 1;
        }

        /// <summary>Recalculates the current bar (a new pass of the same bar).</summary>
        public void Repass() => _pass++;

        public override int BarIndex => _i;
        public override long Pass => _pass;
        public override int MaxBarsBack => _mbb;
        public override int CurrentBar(int stream = 1) =>
            stream <= 1 ? Math.Max(0, _i + 1 - _mbb) : Math.Max(0, Idx(stream) + 1 - Math.Max(0, Idx2At(_mbb - 1)));
        private int Idx2At(int i) => i < 0 || _at.Length == 0 ? -1 : _at[Math.Min(i, _at.Length - 1)];
        private int Idx(int stream) => stream <= 1 ? _i : (_i >= 0 && _i < _at.Length ? _at[_i] : -1);

        public override double Price(PF field, int stream, int ago)
        {
            var bars = stream <= 1 ? _d1 : _d2;
            int idx = Idx(stream) - ago;
            return idx < 0 || idx >= bars.Count ? 0 : BarFields.Read(bars[idx], field);
        }

        public override int BarsAvailable(int stream) => Math.Max(0, Idx(stream) + 1);
        public override int BarType(int stream = 1) => _kind.Type;
        public override double BarInterval(int stream = 1) => _kind.Interval;
        public override bool IsLastBar => _i == _d1.Count - 1;
        public override double NextBarDate() => _i + 1 < _d1.Count ? StrategyContext.ElDate(_d1[_i + 1].Time.Date) : 0;
    }
}

namespace PL2CS.Runtime
{
    /// <summary>The library host of a strategy run: prices, passes and the strategy's position state.</summary>
    public sealed partial class StrategyContext
    {
        private long _passNo;
        private CtxHost? _host;
        private readonly List<(LibFunction Fn, Func<double> Run)> _libSites = [];
        private readonly List<int> _mpHist = [];

        /// <summary>The host library functions called by this strategy read from.</summary>
        public LibHost LibHost => _host ??= new CtxHost(this);

        /// <summary>Registers a strategy-level library call site so it is evaluated on every calculated bar.</summary>
        public T LibSite<T>(T fn, Func<double> run) where T : LibFunction
        {
            _libSites.Add((fn, run));
            return fn;
        }

        /// <summary>
        /// MultiCharts runs a series function on every bar even when the calling code skipped it
        /// (for example inside an <c>if</c>). Sites not reached during the pass run now.
        /// </summary>
        internal void FlushLibrary()
        {
            foreach (var (fn, run) in _libSites)
                if (fn.IsSeries && !fn.CalledThisPass) run();
        }

        /// <summary>Array arguments need array variables, which strategy code does not declare.</summary>
        public PLArray NoArray(string function) =>
            throw new PLRuntimeException($"{function}: array arguments are not supported in strategy code (declare the array in a function).");

        /// <summary>Evaluates a price-only function <paramref name="ago"/> bars back (<c>F(...)[k]</c>).</summary>
        public static double ShiftEval(ShiftHost sh, int ago, Func<double> f)
        {
            sh.Offset = Math.Max(0, ago);
            try { return f(); } finally { sh.Offset = 0; }
        }

        /// <summary>A constant true/false series.</summary>
        public IBSeries LibBool(bool v) => new BArgBuf().Set(LibHost, v);

        /// <summary>A strategy variable as a numericref argument.</summary>
        public static IRef Ref(NumVar v) => new NumVarRef(v);
        private sealed class NumVarRef(NumVar v) : IRef, ISeries
        {
            public double Value { get => v.Value; set => v.Value = value; }
            public double this[int ago] => v[ago];
        }

        /// <summary>A strategy price series as a library series argument.</summary>
        public ISeries LibSeries(SeriesRef s) => new PriceShift(LibHost, s);
        private sealed class PriceShift(LibHost h, SeriesRef s) : ISeries
        {
            public double this[int ago] => h.Price(ToPF(s.Slot), Math.Max(1, s.Stream), ago + s.Shift);
        }
        /// <summary>A strategy variable (with its committed history) as a library series argument.</summary>
        public ISeries LibSeries(NumVar v, int shift) => new VarShift(v, shift);
        private sealed class VarShift(NumVar v, int shift) : ISeries
        {
            public double this[int ago] => v[ago + shift];
        }

        internal static PF ToPF(PriceSlot s) => s switch
        {
            PriceSlot.Open => PF.Open,
            PriceSlot.High => PF.High,
            PriceSlot.Low => PF.Low,
            PriceSlot.Volume => PF.Volume,
            PriceSlot.Date => PF.Date,
            PriceSlot.Time => PF.Time,
            _ => PF.Close,
        };

        private sealed class CtxHost(StrategyContext c) : LibHost
        {
            private (int Type, double Interval) _kind;
            private int _kindCount = -1;
            private (int Type, double Interval) Kind
            {
                get
                {
                    if (_kindCount != c._d1.Count)
                    {
                        _kind = BarFields.Infer(c._d1);
                        _kindCount = c._d1.Count;
                    }
                    return _kind;
                }
            }
            public override int BarIndex => c._i;
            public override long Pass => c._passNo;
            public override int CurrentBar(int stream = 1)
            {
                if (stream <= 1) return c.CurrentBar;
                if (c._firstCalc < 0) return 0;
                int first = c._firstCalc < c._d2At.Count ? c._d2At[c._firstCalc] : -1;
                return Math.Max(0, c.IndexOf(2) - first + 1);
            }
            public override double Price(PF field, int stream, int ago)
            {
                var bars = stream <= 1 ? c._d1 : c._d2;
                int idx = c.IndexOf(stream) - ago;
                return idx < 0 || idx >= bars.Count ? 0 : BarFields.Read(bars[idx], field);
            }
            public override int BarsAvailable(int stream) => Math.Max(0, c.IndexOf(stream) + 1);
            public override int BarType(int stream = 1) => Kind.Type;
            public override double BarInterval(int stream = 1) => Kind.Interval;
            public override int BarStatus(int stream = 1) => stream <= 1 ? c._barStatus : 2;
            public override double BigPointValue => c._inst.PointValue;
            public override double PriceScale => c._inst.TickSize > 0 ? Math.Round(1 / c._inst.TickSize) : 1;
            public override double MinMove => 1;
            public override bool IsLastBar => c._i == c._d1.Count - 1;
            public override double NextBarDate() => c._i + 1 < c._d1.Count ? ElDate(c._d1[c._i + 1].Time.Date) : 0;
            public override int MarketPosition(int ago = 0)
            {
                if (ago <= 0) return c.MarketPosition;
                int k = c._mpHist.Count - ago;
                return k >= 0 && k < c._mpHist.Count ? c._mpHist[k] : 0;
            }
            public override double CurrentContracts => c.CurrentContracts;
            public override double EntryPrice(int n = 0) => n <= 0 ? c.EntryPrice : c.EntryPriceAt(n);
            public override double ExitDate(int n = 0) => c.ExitDate(Math.Max(1, n));
            public override double PositionProfit(int n = 0) => c.PositionProfit(n);
            public override double OpenPositionProfit => c.OpenPositionProfit;
            public override double NetProfit => c._closed.Where(t => t.Profit.HasValue).Sum(t => t.Profit!.Value);
            public override void Print(string line) { base.Print(line); }
        }
    }
}
