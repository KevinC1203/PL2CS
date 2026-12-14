namespace PL2CS.Runtime;

public enum PriceSlot { Open, High, Low, Close, Volume, Date, Time }
public enum OrderSide { Buy, Sell, SellShort, BuyToCover }
public enum OrderWhen { NextBar, ThisBarOnClose }
public enum OrderPriceKind { Market, Stop, Limit }

public readonly record struct SeriesRef(PriceSlot Slot, int Stream, int Shift);

public readonly record struct Bar(DateTime Time, double Open, double High, double Low, double Close, double Volume)
{
    public DateTime Date => Time.Date;
    public int ElTime => Time.Hour * 100 + Time.Minute;
}

public sealed class Instrument
{
    public string Symbol { get; init; } = "";
    public double TickSize { get; init; } = 1;
    public double PriceScale { get; init; } = 1;
    public double MinMove { get; init; } = 1;
    /// <summary>Cash deducted on each fill. A round turn is two fills.</summary>
    public double CommissionPerFill { get; init; }
    public double PointValue { get; init; } = 200;
    /// <summary>MultiCharts default is one entry per direction (no pyramiding).</summary>
    public int MaxEntriesPerDirection { get; init; } = 1;
    /// <summary>Re-run the strategy when a secondary series bar closes inside a primary bar.</summary>
    public bool RecalculateOnData2Close { get; init; } = false;
    /// <summary>
    /// Signal property "Maximum number of bars study will reference" when the user leaves it at the default.
    /// MultiCharts' default is 50. The engine reserves at least the detected lookback.
    /// Ignored when <see cref="SpecifiedMaxBarsBack"/> is set.
    /// </summary>
    public int MinBarsBack { get; init; }
    /// <summary>
    /// User-specified "Maximum number of bars study will reference".
    /// When set, this replaces the auto-detected lookback and <see cref="MinBarsBack"/> on every data series.
    /// MultiCharts will not calculate until every series has this many bars.
    /// </summary>
    public int? SpecifiedMaxBarsBack { get; init; }
    /// <summary>Returned by <c>GetUserName</c> in strategy code (MultiCharts account name).</summary>
    public string UserName { get; init; } = "";
}

public sealed class Trade
{
    public DateTime EntryTime { get; init; }
    public double EntryPrice { get; init; }
    public string EntrySignal { get; init; } = "";
    public DateTime? ExitTime { get; set; }
    public double? ExitPrice { get; set; }
    public string? ExitSignal { get; set; }
    public int Quantity { get; init; }
    public int Direction { get; init; }
    public double? Profit { get; set; }
    public bool IsOpen => ExitTime == null;
}

public sealed class BacktestResult
{
    public List<Trade> Trades { get; init; } = [];
    public Trade? OpenTrade { get; init; }
    public double ClosedNetProfit => Trades.Where(t => t.Profit.HasValue).Sum(t => t.Profit!.Value);
    public IReadOnlyList<string> Diagnostics { get; init; } = [];
}

public sealed class NumVar
{
    private readonly List<double> _hist = [];
    /// <summary>Position in the context's variable list; identifies the variable as a series input.</summary>
    public int Id { get; internal set; } = -1;
    /// <summary>The k-th committed value (k = 0 is the first calculated bar); the initial value outside the history.</summary>
    internal double Committed(int k) => (uint)k < (uint)_hist.Count ? _hist[k] : _init;
    /// <summary>Values committed at the end of each calculated bar, oldest first.</summary>
    public IReadOnlyList<double> History => _hist;
    private readonly double _init;
    public bool IntrabarPersist { get; }
    public double Value;

    public NumVar(double init, bool intrabarPersist)
    {
        _init = init;
        Value = init;
        IntrabarPersist = intrabarPersist;
    }

    public double this[int ago]
    {
        get
        {
            if (ago <= 0) return Value;
            int i = _hist.Count - ago;
            return (uint)i < (uint)_hist.Count ? _hist[i] : _init;
        }
    }

    public void Reload() => Value = _hist.Count == 0 ? _init : _hist[^1];
    public void Commit() => _hist.Add(Value);
}

public sealed partial class StrategyContext
{
    private readonly Instrument _inst;
    private readonly List<Bar> _d1;
    private readonly List<Bar> _d2;
    private readonly List<int> _d2At = [];
    private int _firstCalc = -1;
    private readonly List<(DateTime Date, int Start, int End, double O, double H, double L, double C)> _days = [];
    private readonly List<NumVar> _vars = [];
    private readonly Dictionary<string, NumVar> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<double> _tr1 = [];
    private readonly List<double> _tr2 = [];
    private readonly List<WorkingOrder> _pending = [];
    private readonly List<WorkingOrder> _generated = [];
    private readonly List<WorkingOrder> _thisClose = [];
    private readonly List<Trade> _closed = [];
    private readonly List<int> _exitBars = [];

    private int _i = -1;
    private int _pos;
    private double[] _path = [];
    private int _entrySeg = -1;
    private double _entryCursor;
    private bool _exitOnClose;
    private bool _stopPerContract;
    private readonly List<int> _entryBars = [];
    private double _entry;
    private int _entryBar;
    private string _entrySignal = "";
    private int _entryQty;
    private double? _stopAmt;
    private double? _targetAmt;
    public bool Aborted { get; private set; }
    public StrategyBase? Strategy { get; private set; }

    public StrategyContext(Instrument instrument, IReadOnlyList<Bar> data1, IReadOnlyList<Bar>? data2)
    {
        _inst = instrument;
        _d1 = data1.ToList();
        _d2 = data2?.ToList() ?? [];
    }

    public int BarIndex => _i;
    public int BarCount => _d1.Count;
    public Bar Bar => _d1[_i];
    public int CurrentBar { get; set; }
    public double PointValue => _inst.PointValue;
    public double TickSize => _inst.TickSize;

    public double Open => Bar.Open;
    public double High => Bar.High;
    public double Low => Bar.Low;
    public double Close => Bar.Close;
    public double Volume => Bar.Volume;
    public double Date => ElDate(Bar.Date);
    public double Time => Bar.ElTime;
    public double CurrentDate => Date;

    public NumVar Define(string name, double init, bool intrabar)
    {
        var v = new NumVar(init, intrabar) { Id = _vars.Count };
        _vars.Add(v);
        _byName[name] = v;
        return v;
    }

    /// <summary>A declared strategy variable by name (for probes and golden comparisons), or null.</summary>
    public NumVar? Variable(string name) => _byName.TryGetValue(name, out var v) ? v : null;
    /// <summary>Bar index of CurrentBar 1, or -1 before the first calculated bar.</summary>
    public int FirstCalculatedIndex => _firstCalc;

    public void BeginPass(bool reloadNonPersistOnly)
    {
        _passNo++;
        CancelNonCarry();
        foreach (var v in _vars)
        {
            if (reloadNonPersistOnly && v.IntrabarPersist) continue;
            v.Reload();
        }
        _generated.Clear();
        _thisClose.Clear();
        _stopAmt = null;
        _targetAmt = null;
        _exitOnClose = false;
    }

    public void Commit()
    {
        _mpHist.Add(MarketPosition);
        foreach (var v in _vars) v.Commit();
    }

    public void RequestAbort() => Aborted = true;

    public int MarketPosition => _pos > 0 ? 1 : _pos < 0 ? -1 : 0;
    public double EntryPrice => _pos == 0 ? 0 : _entry;

    public double EntryPriceAt(double n)
    {
        int k = Math.Max(1, (int)n);
        return k <= _closed.Count ? _closed[^k].EntryPrice : 0;
    }
    public double OpenPositionProfit
    {
        get
        {
            if (_pos == 0) return 0;
            double gross = (_pos > 0 ? Close - _entry : _entry - Close) * _inst.PointValue * Math.Abs(_pos);
            // One entry commission per contract. The exit commission is charged when the trade closes.
            return gross - _inst.CommissionPerFill * Math.Abs(_pos);
        }
    }

    public double CurrentContracts => Math.Abs(_pos);
    public double BigPointValue => _inst.PointValue;
    public double PriceScale => _inst.PriceScale;
    public double MinMove => _inst.MinMove;
    public double TotalTrades => _closed.Count;

    public double BarsSinceEntry()
    {
        if (_entryBars.Count == 0) return 1_000_000;
        return _i - _entryBars[^1];
    }

    public double BarsSinceExit(double n)
    {
        int k = Math.Max(1, (int)n);
        if (k > _exitBars.Count) return 1_000_000;
        return _i - _exitBars[^k];
    }

    public double EntriesToday(double elDate)
    {
        var day = DecodeElDate(elDate) ?? Bar.Date;
        return _entryBars.Count(b => _d1[b].Date == day);
    }

    public double ExitDate(double n)
    {
        int k = Math.Max(1, (int)n);
        if (k > _exitBars.Count) return 0;
        return ElDate(_d1[_exitBars[^k]].Date);
    }

    public double EntryDate(double n)
    {
        int k = Math.Max(0, (int)n);
        if (k == 0 && _pos != 0)
            return ElDate(_d1[_entryBar].Date);
        if (k > 0 && k <= _closed.Count)
            return ElDate(_closed[^k].EntryTime.Date);
        return 0;
    }

    public string GetUserName() => _inst.UserName;
    public string Symbol => _inst.Symbol;

    /// <summary>
    /// Last weekday of the current month, then <paramref name="daysAgo"/> weekdays earlier
    /// (Saturday and Sunday skipped). February is always treated as 28 days. LD and LTD are the same.
    /// </summary>
    public double LastTradingDate(double daysAgo)
    {
        var today = Bar.Date;
        int last = today.Month switch
        {
            2 => 28,
            4 or 6 or 9 or 11 => 30,
            _ => 31
        };
        var d = new DateTime(today.Year, today.Month, last);
        if (d.DayOfWeek == System.DayOfWeek.Sunday) d = d.AddDays(-2);
        else if (d.DayOfWeek == System.DayOfWeek.Saturday) d = d.AddDays(-1);
        // "for count = 1 to daysAgo": the body runs while count <= daysAgo, and only if daysAgo > 0.
        for (int count = 1; count <= daysAgo; count++)
        {
            d = d.AddDays(-1);
            if (d.DayOfWeek == System.DayOfWeek.Sunday) d = d.AddDays(-2);
            else if (d.DayOfWeek == System.DayOfWeek.Saturday) d = d.AddDays(-1);
        }
        return ElDate(d);
    }

    public double LD(double daysAgo) => LastTradingDate(daysAgo);
    public double LTD(double daysAgo) => LastTradingDate(daysAgo);

    public void SetExitOnClose() => _exitOnClose = true;
    public void SetStopMode(bool perContract) => _stopPerContract = perContract;

    public double PositionProfit(double n)
    {
        int k = (int)n;
        if (k <= 0) return OpenPositionProfit;
        if (k > _closed.Count) return 0;
        return _closed[^k].Profit ?? 0;
    }

    public double ExitsToday(double elDate)
    {
        var day = DecodeElDate(elDate) ?? Bar.Date;
        int n = 0;
        foreach (var b in _exitBars)
            if (_d1[b].Date == day) n++;
        return n;
    }

    public double CloseAgo(int ago) => Read(PriceSlot.Close, 1, ago);
    public double OpenAgo(int ago) => Read(PriceSlot.Open, 1, ago);
    public double HighAgo(int ago) => Read(PriceSlot.High, 1, ago);
    public double LowAgo(int ago) => Read(PriceSlot.Low, 1, ago);
    public double VolumeAgo(int ago) => Read(PriceSlot.Volume, 1, ago);
    public double DateAgo(int ago) => Read(PriceSlot.Date, 1, ago);
    public double TimeAgo(int ago) => Read(PriceSlot.Time, 1, ago);
    public double CloseOf(int stream, int ago) => Read(PriceSlot.Close, stream, ago);
    public double OpenOf(int stream, int ago) => Read(PriceSlot.Open, stream, ago);
    public double HighOf(int stream, int ago) => Read(PriceSlot.High, stream, ago);
    public double LowOf(int stream, int ago) => Read(PriceSlot.Low, stream, ago);
    public double VolumeOf(int stream, int ago) => Read(PriceSlot.Volume, stream, ago);
    public double DateOf(int stream, int ago) => Read(PriceSlot.Date, stream, ago);
    public double TimeOf(int stream, int ago) => Read(PriceSlot.Time, stream, ago);

    public double Average(SeriesRef s, double length)
    {
        int n = Len(length);
        if (!HasWindow(s, n)) return 0;
        double sum = 0;
        for (int k = 0; k < n; k++) sum += Read(s.Slot, s.Stream, s.Shift + k);
        return sum / n;
    }

    public double StdDev(SeriesRef s, double length, double dataType = 1)
    {
        int n = Len(length);
        if (!HasWindow(s, n)) return 0;
        double mean = Average(s, n);
        double acc = 0;
        for (int k = 0; k < n; k++)
        {
            double d = Read(s.Slot, s.Stream, s.Shift + k) - mean;
            acc += d * d;
        }
        // VariancePS: the divisor is Len for DataType 1 (population) and Len - 1 for any other
        // DataType (sample). StandardDev returns 0 unless the variance is positive.
        double div = dataType == 1 ? n : n - 1;
        if (div <= 0) return 0;
        double variance = acc / div;
        return variance > 0 ? Math.Sqrt(variance) : 0;
    }

    public double Highest(SeriesRef s, double length)
    {
        int n = Len(length);
        int avail = Available(s);
        if (avail <= 0) return 0;
        n = Math.Min(n, avail);
        double m = double.NegativeInfinity;
        for (int k = 0; k < n; k++) m = Math.Max(m, Read(s.Slot, s.Stream, s.Shift + k));
        return m;
    }

    public double Lowest(SeriesRef s, double length)
    {
        int n = Len(length);
        int avail = Available(s);
        if (avail <= 0) return 0;
        n = Math.Min(n, avail);
        double m = double.PositiveInfinity;
        for (int k = 0; k < n; k++) m = Math.Min(m, Read(s.Slot, s.Stream, s.Shift + k));
        return m;
    }

    // MultiCharts' Summation adds PriceValue[0..Len-1] newest first. It is not Average * Len
    // (which divides and multiplies back and can differ in the last bit).
    public double Summation(SeriesRef s, double length)
    {
        int n = Len(length);
        if (!HasWindow(s, n)) return 0;
        double sum = 0;
        for (int k = 0; k < n; k++) sum += Read(s.Slot, s.Stream, s.Shift + k);
        return sum;
    }

    public double AvgTrueRange(double length)
    {
        int n = Len(length);
        if (_i + 1 < n) return 0;
        double sum = 0;
        for (int k = 0; k < n; k++) sum += _tr1[_i - k];
        return sum / n;
    }

    public double TrueRange() => _i >= 0 && _i < _tr1.Count ? _tr1[_i] : 0;

    public double BollingerBand(SeriesRef s, double length, double deviations) =>
        Average(s, length) + deviations * StdDev(s, length);

    public double XAverage(SeriesRef s, double length) => XAverage((Input)s, length);

    public double HighestDerived(SeriesRef s, string op, double rhs, double length) =>
        ExtremeDerived(s, op, rhs, length, true);

    public double LowestDerived(SeriesRef s, string op, double rhs, double length) =>
        ExtremeDerived(s, op, rhs, length, false);

    private double ExtremeDerived(SeriesRef s, string op, double rhs, double length, bool high)
    {
        int n = Len(length);
        int avail = Available(s);
        if (avail <= 0) return 0;
        n = Math.Min(n, avail);
        double m = high ? double.NegativeInfinity : double.PositiveInfinity;
        for (int k = 0; k < n; k++)
        {
            double px = Read(s.Slot, s.Stream, s.Shift + k);
            px = op == "-" ? px - rhs : px + rhs;
            m = high ? Math.Max(m, px) : Math.Min(m, px);
        }
        return m;
    }

    public double KeltnerChannel(SeriesRef s, double length, double factor)
    {
        int n = Len(length);
        if (!HasWindow(s, n)) return 0;
        double avg = Average(s, n);
        var tr = s.Stream <= 1 ? _tr1 : _tr2;
        int idx = IndexOf(s.Stream);
        if (idx + 1 < n) return 0;
        double atr = SmaTail(tr, idx, n);
        return avg + factor * atr;
    }

    public double MaxList(params double[] xs) => xs.Length == 0 ? double.NegativeInfinity : xs.Max();
    public double MinList(params double[] xs) => xs.Length == 0 ? double.PositiveInfinity : xs.Min();
    public double Iff(double cond, double a, double b) => cond != 0 ? a : b;
    public double Abs(double x) => Math.Abs(x);
    public double IntPortion(double x) => Math.Truncate(x);
    public double Mod(double a, double b) => b == 0 ? 0 : a - b * Math.Floor(a / b);
    /// <summary>
    /// EasyLanguage <c>Month(date)</c>. <c>Date</c> is YYYMMDD (years since 1900), so the
    /// month is the middle pair. Integer division is required: <c>1260708 / 100 % 100</c> is 7,
    /// while the same operations in floating point leave the day as a fraction (7.08).
    /// </summary>
    public double Month(double elDate)
    {
        int n = (int)Math.Truncate(elDate);
        if (n < 0) n = -n;
        return (n / 100) % 100;
    }

    // MultiCharts' HighD/LowD/CloseD/OpenD call OHLCPeriodsAgo (a 51-slot ring, PeriodsAgo <= 50);
    // HighD2/LowD2/CloseD2/OpenD2 call OHLCPeriodsAgo2 (301 slots, PeriodsAgo <= 300).
    public double HighD(double daysAgo) => PeriodValue(1, daysAgo, 50, 'H');
    public double LowD(double daysAgo) => PeriodValue(1, daysAgo, 50, 'L');
    public double CloseD(double daysAgo) => PeriodValue(1, daysAgo, 50, 'C');
    public double OpenD(double daysAgo) => PeriodValue(1, daysAgo, 50, 'O');
    public double HighD2(double daysAgo) => PeriodValue(1, daysAgo, 300, 'H');
    public double LowD2(double daysAgo) => PeriodValue(1, daysAgo, 300, 'L');
    public double CloseD2(double daysAgo) => PeriodValue(1, daysAgo, 300, 'C');
    public double OpenD2(double daysAgo) => PeriodValue(1, daysAgo, 300, 'O');

    public double OHLCPeriodsAgo(double periodType, double periodsAgo, ref double o, ref double h, ref double l, ref double c)
        => Ohlc(periodType, periodsAgo, 50, ref o, ref h, ref l, ref c);

    public double OHLCPeriodsAgo2(double periodType, double periodsAgo, ref double o, ref double h, ref double l, ref double c)
        => Ohlc(periodType, periodsAgo, 300, ref o, ref h, ref l, ref c);

    public void SetStopLoss(double amount) => _stopAmt = amount;
    public void SetProfitTarget(double amount)
    {
        // A non-positive amount is not a working target. TE's target is open profit plus a
        // cushion; while that sum is still <= 0 the order must not be sent.
        if (amount <= 0) return;
        _targetAmt = amount;
    }

    public void Submit(OrderSide side, string signal, double qty, OrderWhen when, OrderPriceKind kind, double price)
    {
        if (CurrentBar < 1 || Aborted) return;
        double q = qty <= 0 ? 1 : qty;
        var order = new WorkingOrder
        {
            Side = side,
            Signal = string.IsNullOrEmpty(signal) ? DefaultSignal(side) : signal,
            Qty = q,
            When = when,
            Kind = kind,
            Price = kind == OrderPriceKind.Market ? price : RoundPrice(price, side, kind)
        };
        PrepareOrder(order, kind);
        if (when == OrderWhen.ThisBarOnClose) _thisClose.Add(order);
        else _generated.Add(order);
    }

    public void Unsupported(string name, int line, int column) =>
        throw new NotSupportedException($"PL0200 Unsupported function '{name}' at {line}:{column}. PL2CS does not return 0 for unknown functions.");

    public double Undefined(string name) =>
        throw new NotSupportedException($"PL0300 Variable '{name}' is not declared.");

    public void Run(StrategyBase strategy) => RunLoaded(strategy, sealEnd: true);

    public BacktestResult Result()
    {
        Trade? open = null;
        if (_pos != 0)
        {
            open = new Trade
            {
                EntryTime = _d1[_entryBar].Time,
                EntryPrice = _entry,
                EntrySignal = _entrySignal,
                Quantity = Math.Abs(_entryQty),
                Direction = _pos > 0 ? 1 : -1
            };
        }
        return new BacktestResult { Trades = _closed.ToList(), OpenTrade = open };
    }

    private List<WorkingOrder> FinalizeOrders()
    {
        var list = new List<WorkingOrder>(_generated);
        AppendProtective(list);
        foreach (var od in list)
        {
            if (od.IntentId == null && !od.EmitOnFill)
                EmitResting(od, od.When == OrderWhen.ThisBarOnClose ? "ThisBarClose" : "NextBarOpen");
            od.Carry = true;
        }
        return list;
    }

    private void AppendProtective(List<WorkingOrder> list, bool includeTarget = true, string timing = "NextBarOpen")
    {
        void Add(OrderSide side, string signal, double price, OrderPriceKind kind)
        {
            var od = MakeExit(side, signal, price, kind);
            list.Add(od);
            if (!od.EmitOnFill) EmitResting(od, timing);
        }

        if (_pos != 0 && _stopAmt is double stop)
        {
            double qtyForStop = _stopPerContract ? 1 : Math.Abs(_pos);
            double dist = stop / (_inst.PointValue * qtyForStop);
            if (_pos > 0)
                Add(OrderSide.Sell, "Stop Loss", RoundPrice(_entry - dist, OrderSide.Sell, OrderPriceKind.Stop), OrderPriceKind.Stop);
            else
                Add(OrderSide.BuyToCover, "Stop Loss", RoundPrice(_entry + dist, OrderSide.BuyToCover, OrderPriceKind.Stop), OrderPriceKind.Stop);
        }
        if (includeTarget && _pos != 0 && _targetAmt is double tgt)
        {
            double dist = tgt / (_inst.PointValue * Math.Abs(_pos));
            if (_pos > 0)
                Add(OrderSide.Sell, "Profit Target", RoundPrice(_entry + dist, OrderSide.Sell, OrderPriceKind.Limit), OrderPriceKind.Limit);
            else
                Add(OrderSide.BuyToCover, "Profit Target", RoundPrice(_entry - dist, OrderSide.BuyToCover, OrderPriceKind.Limit), OrderPriceKind.Limit);
        }
    }

    private readonly record struct BookSnap(int Pos, double Entry, int EntryBar, string Signal, int Qty, int Closed, int Entries, int Exits);

    private BookSnap CaptureBook() => new(_pos, _entry, _entryBar, _entrySignal, _entryQty, _closed.Count, _entryBars.Count, _exitBars.Count);

    private void RestoreBook(BookSnap s)
    {
        _pos = s.Pos;
        _entry = s.Entry;
        _entryBar = s.EntryBar;
        _entrySignal = s.Signal;
        _entryQty = s.Qty;
        if (_closed.Count > s.Closed) _closed.RemoveRange(s.Closed, _closed.Count - s.Closed);
        if (_entryBars.Count > s.Entries) _entryBars.RemoveRange(s.Entries, _entryBars.Count - s.Entries);
        if (_exitBars.Count > s.Exits) _exitBars.RemoveRange(s.Exits, _exitBars.Count - s.Exits);
    }

    private void ArmProtective(List<WorkingOrder> pending)
    {
        if (_sink != null)
        {
            foreach (var o in pending)
                if (o.Signal is "Stop Loss" or "Profit Target")
                    CancelWorking(o);
        }
        pending.RemoveAll(o => o.Signal is "Stop Loss" or "Profit Target");
        // Profit-target amounts are often marked off the close, so they belong to the
        // next bar. The stop distance is known at the fill and can exit on the rest of this bar.
        AppendProtective(pending, includeTarget: false, timing: "Intrabar");
    }

    private WorkingOrder MakeExit(OrderSide side, string signal, double price, OrderPriceKind kind)
    {
        var order = new WorkingOrder
        {
            Side = side,
            Signal = signal,
            Qty = Math.Abs(_pos),
            Kind = kind,
            Price = price,
            When = OrderWhen.NextBar
        };
        PrepareOrder(order, kind);
        return order;
    }

    private void FillThisClose(Bar bar)
    {
        _fillTiming = "ThisBarClose";
        foreach (var od in _thisClose)
            if (!od.EmitOnFill) EmitResting(od, "ThisBarClose");
        // This-bar-close orders are one group: execute by MultiCharts priority, re-sorting
        // after every fill because the position (and so the priorities) may have changed.
        var left = Enumerable.Range(0, _thisClose.Count).ToList();
        while (left.Count > 0)
        {
            int pick = -1;
            foreach (var k in left)
                if (CanFill(_thisClose[k]) && (pick < 0 || Priority(_thisClose[k]) > Priority(_thisClose[pick])))
                    pick = k;
            if (pick < 0) break;
            left.Remove(pick);
            TryFill(_thisClose[pick], bar.Close, bar);
        }
    }

    private void ProcessPending(List<WorkingOrder> orders, Bar bar, bool armStops)
    {
        var pending = new List<WorkingOrder>(orders);
        double o = bar.Open, h = bar.High, l = bar.Low, c = bar.Close;
        bool upFirst = (h - o) < (o - l);
        _path = upFirst ? new[] { o, h, l, c } : new[] { o, l, h, c };
        _fillTiming = "NextBarOpen";
        FillOpens(pending, bar);
        if (armStops && _entryBar == _i && _pos != 0) ArmProtective(pending);
        _fillTiming = "Intrabar";
        for (int s = 0; s < _path.Length - 1; s++)
            Walk(pending, _path[s], _path[s + 1], bar, s, armStops);
    }

    private void NoteEntry(WorkingOrder od, int seg, double price)
    {
        if (od.Side is OrderSide.Buy or OrderSide.SellShort)
        {
            _entrySeg = seg;
            _entryCursor = price;
        }
    }

    private void Walk(List<WorkingOrder> pending, double a, double b, Bar bar, int seg = -1, bool armStops = false)
    {
        if (Math.Abs(a - b) < 1e-12) return;
        double cursor = a;
        for (int guard = 0; guard < 8; guard++)
        {
            bool up = b > cursor;
            int best = -1;
            double bestDist = 0, hitPx = 0;
            for (int i = 0; i < pending.Count; i++)
            {
                var od = pending[i];
                if (!CanFill(od)) continue;
                double p = od.Price;
                bool hit = up
                    ? od.Kind is OrderPriceKind.Stop && IsBuy(od) && cursor < p && p <= b + 1e-9
                      || od.Kind is OrderPriceKind.Limit && !IsBuy(od) && cursor < p && p <= b + 1e-9
                    : od.Kind is OrderPriceKind.Stop && !IsBuy(od) && b - 1e-9 <= p && p < cursor
                      || od.Kind is OrderPriceKind.Limit && IsBuy(od) && b - 1e-9 <= p && p < cursor;
                // Rewrite clearly below.
                hit = false;
                if (up)
                {
                    if ((od.Kind == OrderPriceKind.Stop && IsBuyStop(od)) || (od.Kind == OrderPriceKind.Limit && IsSellLimit(od)))
                        if (cursor < p && p <= b + 1e-9) hit = true;
                }
                else
                {
                    if ((od.Kind == OrderPriceKind.Stop && IsSellStop(od)) || (od.Kind == OrderPriceKind.Limit && IsBuyLimit(od)))
                        if (b - 1e-9 <= p && p < cursor) hit = true;
                }
                if (!hit) continue;
                double dist = Math.Abs(p - cursor);
                if (best < 0 || dist < bestDist - 1e-12 || (Math.Abs(dist - bestDist) < 1e-12 && i < best))
                {
                    best = i; bestDist = dist; hitPx = p;
                }
            }
            if (best < 0) break;
            var chosen = pending[best];
            if (TryFill(chosen, hitPx, bar))
            {
                if (seg >= 0) NoteEntry(chosen, seg, hitPx);
                pending.RemoveAt(best);
                if (armStops && chosen.Side is OrderSide.Buy or OrderSide.SellShort) ArmProtective(pending);
            }
            else pending.RemoveAt(best);
            cursor = hitPx;
        }
    }

    private static bool IsBuy(WorkingOrder o) => o.Side is OrderSide.Buy or OrderSide.BuyToCover;
    private static bool IsBuyStop(WorkingOrder o) => o.Kind == OrderPriceKind.Stop && IsBuy(o);
    private static bool IsSellStop(WorkingOrder o) => o.Kind == OrderPriceKind.Stop && !IsBuy(o);
    private static bool IsBuyLimit(WorkingOrder o) => o.Kind == OrderPriceKind.Limit && IsBuy(o);
    private static bool IsSellLimit(WorkingOrder o) => o.Kind == OrderPriceKind.Limit && !IsBuy(o);

    private static bool TriggeredAtOpen(WorkingOrder od, double o) => od.Kind switch
    {
        OrderPriceKind.Stop when IsBuy(od) => o >= od.Price - 1e-9,
        OrderPriceKind.Stop => o <= od.Price + 1e-9,
        OrderPriceKind.Limit when IsBuy(od) => o <= od.Price + 1e-9,
        OrderPriceKind.Limit => o >= od.Price - 1e-9,
        _ => false
    };

    private bool CanFill(WorkingOrder od) => od.Side switch
    {
        // Buy / SellShort are entries: flat, or the opposite position (which they reverse).
        // An entry in the same direction as the open position needs pyramiding, which is off.
        OrderSide.Buy => _pos <= 0,
        OrderSide.SellShort => _pos >= 0,
        OrderSide.Sell => _pos > 0,
        OrderSide.BuyToCover => _pos < 0,
        _ => false
    };

    /// <summary>
    /// MultiCharts order execution priority inside one order group, given the current position.
    /// An entry opposite to the position ranks first (3), then an exit (2), then a same-direction
    /// or flat entry (1). Ties keep script order.
    /// </summary>
    private int Priority(WorkingOrder od) => od.Side switch
    {
        OrderSide.Buy => _pos < 0 ? 3 : 1,
        OrderSide.SellShort => _pos > 0 ? 3 : 1,
        OrderSide.Sell => 2,
        OrderSide.BuyToCover => 2,
        _ => 0
    };

    /// <summary>
    /// A filled Buy closes an open short and a filled SellShort closes an open long; the new
    /// position is opened at the same price. The closed trade carries the reversing order's name.
    /// </summary>
    private void CloseOnReversal(WorkingOrder od, double price, Bar bar)
    {
        int q = Math.Abs(_pos);
        bool wasLong = _pos > 0;
        double pnl = wasLong
            ? (price - _entry) * _inst.PointValue * q
            : (_entry - price) * _inst.PointValue * q;
        pnl -= _inst.CommissionPerFill * 2;
        _closed.Add(new Trade
        {
            EntryTime = _d1[_entryBar].Time,
            EntryPrice = _entry,
            EntrySignal = _entrySignal,
            ExitTime = bar.Time,
            ExitPrice = price,
            ExitSignal = od.Signal,
            Quantity = q,
            Direction = wasLong ? 1 : -1,
            Profit = pnl
        });
        _exitBars.Add(_i);
        _pos = 0;
        _entry = 0;
        _entrySignal = "";
    }

    private bool TryFill(WorkingOrder od, double price, Bar bar)
    {
        if (!CanFill(od)) return false;
        int qty = (int)Math.Max(1, Math.Round(od.Qty));
        switch (od.Side)
        {
            case OrderSide.Buy:
                if (_pos < 0) CloseOnReversal(od, price, bar);
                _pos = qty; _entry = price; _entryBar = _i; _entrySignal = od.Signal; _entryQty = qty;
                _entryBars.Add(_i);
                AfterFill(od, price, qty);
                return true;
            case OrderSide.SellShort:
                if (_pos > 0) CloseOnReversal(od, price, bar);
                _pos = -qty; _entry = price; _entryBar = _i; _entrySignal = od.Signal; _entryQty = qty;
                _entryBars.Add(_i);
                AfterFill(od, price, qty);
                return true;
            case OrderSide.Sell:
            case OrderSide.BuyToCover:
                int q = Math.Abs(_pos);
                double pnl = od.Side == OrderSide.Sell
                    ? (price - _entry) * _inst.PointValue * q
                    : (_entry - price) * _inst.PointValue * q;
                pnl -= _inst.CommissionPerFill * 2;
                _closed.Add(new Trade
                {
                    EntryTime = _d1[_entryBar].Time,
                    EntryPrice = _entry,
                    EntrySignal = _entrySignal,
                    ExitTime = bar.Time,
                    ExitPrice = price,
                    ExitSignal = od.Signal,
                    Quantity = q,
                    Direction = od.Side == OrderSide.Sell ? 1 : -1,
                    Profit = pnl
                });
                _exitBars.Add(_i);
                _pos = 0; _entry = 0; _entrySignal = "";
                AfterFill(od, price, q);
                return true;
            default:
                return false;
        }
    }

    private double RoundPrice(double price, OrderSide side, OrderPriceKind kind)
    {
        bool buy = side is OrderSide.Buy or OrderSide.BuyToCover;
        bool up = (kind == OrderPriceKind.Stop && buy) || (kind == OrderPriceKind.Limit && !buy);
        double tick = _inst.TickSize <= 0 ? 1 : _inst.TickSize;
        double n = price / tick;
        return (up ? Math.Ceiling(n - 1e-9) : Math.Floor(n + 0.006 + 1e-12)) * tick;
    }

    private double ReadAbs(PriceSlot slot, int stream, int absolute) =>
        Read(slot, stream, IndexOf(stream) - absolute);

    private double Read(PriceSlot slot, int stream, int ago)
    {
        var bars = stream <= 1 ? _d1 : _d2;
        int idx = IndexOf(stream) - ago;
        if (idx < 0 || idx >= bars.Count) return 0;
        var b = bars[idx];
        return slot switch
        {
            PriceSlot.Open => b.Open,
            PriceSlot.High => b.High,
            PriceSlot.Low => b.Low,
            PriceSlot.Close => b.Close,
            PriceSlot.Volume => b.Volume,
            PriceSlot.Date => ElDate(b.Date),
            PriceSlot.Time => b.ElTime,
            _ => 0
        };
    }

    private int IndexOf(int stream) => stream <= 1 ? _i : (_i >= 0 && _i < _d2At.Count ? _d2At[_i] : -1);

    private bool HasWindow(SeriesRef s, int n)
    {
        int idx = IndexOf(s.Stream);
        return idx - (s.Shift + n - 1) >= 0;
    }

    private int Available(SeriesRef s)
    {
        int idx = IndexOf(s.Stream);
        return Math.Max(0, idx - s.Shift + 1);
    }

    private static double SmaTail(List<double> tr, int idx, int n)
    {
        double sum = 0;
        for (int k = 0; k < n; k++) sum += tr[idx - k];
        return sum / n;
    }

    private static double Wilder(List<double> tr, int idx, int n)
    {
        if (idx < 0 || n < 1 || idx + 1 < n) return 0;
        double a = 0;
        for (int i = 0; i < n; i++) a += tr[i];
        a /= n;
        for (int i = n; i <= idx; i++) a = (a * (n - 1) + tr[i]) / n;
        return a;
    }

    private static int Len(double length)
    {
        int n = (int)Math.Truncate(length);
        return n < 1 ? 1 : n;
    }

    // Period OHLC as MultiCharts' OHLCPeriodsAgo computes it. It is a series function, so it runs on
    // every calculated bar starting with CurrentBar 1: the first period opens on the first calculated
    // bar (a partial day when that bar is mid-session), reserved MaxBarsBack bars are never seen, and a
    // period that has not been seen yet reads as -1 (the ring is initialised to -1).
    private sealed class PeriodTrack
    {
        public readonly List<(double O, double H, double L, double C)> P = [];
        public int Last = -1;
    }
    private readonly PeriodTrack?[] _periods = new PeriodTrack?[5];

    private PeriodTrack StepPeriods(int type)
    {
        var tr = _periods[type] ??= new PeriodTrack();
        if (_i < 0) return tr;
        int first = _firstCalc < 0 ? _i : _firstCalc;
        for (int j = Math.Max(tr.Last + 1, first); j <= _i; j++)
        {
            var b = _d1[j];
            bool open = j == first || NewPeriod(type, b.Date, _d1[j - 1].Date);
            if (open) tr.P.Add((b.Open, b.High, b.Low, b.Close));
            else
            {
                var x = tr.P[^1];
                tr.P[^1] = (x.O, b.High > x.H ? b.High : x.H, b.Low < x.L ? b.Low : x.L, b.Close);
            }
            tr.Last = j;
        }
        return tr;
    }

    private static bool NewPeriod(int type, DateTime now, DateTime prev) => type switch
    {
        1 => now != prev,
        2 => (int)now.DayOfWeek < (int)prev.DayOfWeek,
        3 => now.Month != prev.Month,
        4 => now.Year != prev.Year,
        _ => false
    };

    private double PeriodValue(int type, double periodsAgo, int cap, char which)
    {
        double o = 0, h = 0, l = 0, c = 0;
        Ohlc(type, periodsAgo, cap, ref o, ref h, ref l, ref c);
        return which switch { 'H' => h, 'L' => l, 'O' => o, _ => c };
    }

    private double Ohlc(double periodType, double periodsAgo, int cap, ref double o, ref double h, ref double l, ref double c)
    {
        int kind = (int)periodType;
        if (kind is < 1 or > 4)
            throw new NotSupportedException($"PL0201 OHLCPeriodsAgo period type {periodType} is not implemented (1 = day, 2 = week, 3 = month, 4 = year; 0 = session needs session data).");
        if (periodsAgo > cap)
        {
            o = h = l = c = -1;
            return -1;
        }
        var tr = StepPeriods(kind);
        int k = tr.P.Count - 1 - (int)periodsAgo;
        if (tr.P.Count == 0 || k < 0 || k >= tr.P.Count)
        {
            o = h = l = c = -1;
            return 1;
        }
        (o, h, l, c) = tr.P[k];
        return 1;
    }

    private List<int> Data2Events(int i)
    {
        var list = new List<int>();
        if (_d2.Count == 0) return list;
        DateTime prev = i == 0 ? DateTime.MinValue : _d1[i - 1].Time;
        DateTime now = _d1[i].Time;
        int end = _d2At[i];
        for (int j = end; j >= 0; j--)
        {
            if (_d2[j].Time <= prev) break;
            if (_d2[j].Time <= now) list.Add(j);
        }
        list.Reverse();
        return list;
    }

    public static double ElDate(DateTime d) => (d.Year - 1900) * 10000 + d.Month * 100 + d.Day;

    private static DateTime? DecodeElDate(double el)
    {
        int n = (int)el;
        int y = 1900 + n / 10000;
        int m = (n / 100) % 100;
        int d = n % 100;
        if (m is < 1 or > 12 || d is < 1 or > 31) return null;
        try { return new DateTime(y, m, d); }
        catch { return null; }
    }

    private static string DefaultSignal(OrderSide side) => side switch
    {
        OrderSide.Buy => "Buy",
        OrderSide.Sell => "Sell",
        OrderSide.SellShort => "SellShort",
        _ => "Cover"
    };

    private sealed class WorkingOrder
    {
        public OrderSide Side;
        public string Signal = "";
        public double Qty;
        public OrderWhen When;
        public OrderPriceKind Kind;
        public double Price;
        public string StopMode = "Local";
        public string FromEntry = "";
        public string OcoGroup = "";
        public string Validity = "OneBar";
        public string Timing = "";
        public string? IntentId;
        public string? ReplacesIntentId;
        public bool EmitOnFill;
        public bool Filled;
        public bool Cancelled;
        public bool Carry;
    }
}

public abstract class StrategyBase : IStrategy
{
    protected StrategyContext Ctx { get; }
    protected StrategyBase(StrategyContext ctx) => Ctx = ctx;
    public virtual int MaxBarsBack => 0;
    public virtual int MaxBarsBackData2 => 0;
    public abstract void OnBar();

    protected NumVar Define(string name, double init, bool intrabar = false) => Ctx.Define(name, init, intrabar);
    protected double Open => Ctx.Open;
    protected double High => Ctx.High;
    protected double Low => Ctx.Low;
    protected double Close => Ctx.Close;
    protected double Volume => Ctx.Volume;
    protected double Date => Ctx.Date;
    protected double Time => Ctx.Time;
    protected double CurrentDate => Ctx.CurrentDate;
    protected double CurrentBar => Ctx.CurrentBar;
    protected double MarketPosition => Ctx.MarketPosition;
    protected double EntryPrice(double n) => n <= 0 ? Ctx.EntryPrice : Ctx.EntryPriceAt(n);
    protected double OpenPositionProfit => Ctx.OpenPositionProfit;

    protected double CloseAgo(int ago) => Ctx.CloseAgo(ago);
    protected double OpenAgo(int ago) => Ctx.OpenAgo(ago);
    protected double HighAgo(int ago) => Ctx.HighAgo(ago);
    protected double LowAgo(int ago) => Ctx.LowAgo(ago);
    protected double VolumeAgo(int ago) => Ctx.VolumeAgo(ago);
    protected double DateAgo(int ago) => Ctx.DateAgo(ago);
    protected double TimeAgo(int ago) => Ctx.TimeAgo(ago);
    protected double CloseOf(int stream, int ago) => Ctx.CloseOf(stream, ago);
    protected double OpenOf(int stream, int ago) => Ctx.OpenOf(stream, ago);
    protected double HighOf(int stream, int ago) => Ctx.HighOf(stream, ago);
    protected double LowOf(int stream, int ago) => Ctx.LowOf(stream, ago);
    protected double VolumeOf(int stream, int ago) => Ctx.VolumeOf(stream, ago);
    protected double DateOf(int stream, int ago) => Ctx.DateOf(stream, ago);
    protected double TimeOf(int stream, int ago) => Ctx.TimeOf(stream, ago);

    protected SeriesRef Series(PriceSlot slot, int stream, int shift) => new(slot, stream, shift);
    protected double Average(SeriesRef s, double length) => Ctx.Average(s, length);
    protected double StdDev(SeriesRef s, double length, double dataType = 1) => Ctx.StdDev(s, length, dataType);
    protected double Highest(SeriesRef s, double length) => Ctx.Highest(s, length);
    protected double Lowest(SeriesRef s, double length) => Ctx.Lowest(s, length);
    protected double HighestDerived(SeriesRef s, string op, double rhs, double length) => Ctx.HighestDerived(s, op, rhs, length);
    protected double LowestDerived(SeriesRef s, string op, double rhs, double length) => Ctx.LowestDerived(s, op, rhs, length);
    protected double XAverage(SeriesRef s, double length) => Ctx.XAverage(s, length);
    protected double BollingerBand(SeriesRef s, double length, double deviations) => Ctx.BollingerBand(s, length, deviations);
    protected double EntriesToday(double d) => Ctx.EntriesToday(d);
    protected double BarsSinceEntry() => Ctx.BarsSinceEntry();
    protected double BarsSinceExit(double n) => Ctx.BarsSinceExit(n);
    protected double ExitDate(double n) => Ctx.ExitDate(n);
    protected double EntryDate(double n) => Ctx.EntryDate(n);
    protected string GetUserName() => Ctx.GetUserName();
    protected string Symbol => Ctx.Symbol;
    protected void Plot1(double v, string name = "") { }
    protected void Plot2(double v, string name = "") { }
    protected void Plot3(double v, string name = "") { }
    protected void Plot4(double v, string name = "") { }
    protected void Plot(double v, string name = "") { }
    protected double arw_new(params double[] _) => Ctx.LibHost.NewDrawingId();
    protected double arw_newself(params double[] _) => Ctx.LibHost.NewDrawingId();
    protected double tl_new(params double[] _) => Ctx.LibHost.NewDrawingId();
    protected double text_new(params double[] _) => Ctx.LibHost.NewDrawingId();
    protected double rectangle_new(params double[] _) => Ctx.LibHost.NewDrawingId();
    protected double LastTradingDate(double daysAgo) => Ctx.LastTradingDate(daysAgo);
    protected double LD(double daysAgo) => Ctx.LastTradingDate(daysAgo);
    protected double CloseD2(double daysAgo) => Ctx.CloseD2(daysAgo);
    protected double LTD(double daysAgo) => Ctx.LastTradingDate(daysAgo);
    protected double TotalTrades => Ctx.TotalTrades;
    protected double CurrentContracts => Ctx.CurrentContracts;
    protected double BigPointValue => Ctx.BigPointValue;
    protected double PriceScale => Ctx.PriceScale;
    protected double MinMove => Ctx.MinMove;
    protected void SetExitOnClose() => Ctx.SetExitOnClose();
    protected void SetStopMode(bool perContract) => Ctx.SetStopMode(perContract);
    protected double Summation(SeriesRef s, double length) => Ctx.Summation(s, length);
    protected double AvgTrueRange(double length) => Ctx.AvgTrueRange(length);
    protected double TrueRange() => Ctx.TrueRange();
    protected double KeltnerChannel(SeriesRef s, double length, double factor) => Ctx.KeltnerChannel(s, length, factor);
    protected double MaxList(params double[] xs) => Ctx.MaxList(xs);
    protected double MinList(params double[] xs) => Ctx.MinList(xs);
    protected double Iff(double cond, double a, double b) => Ctx.Iff(cond, a, b);
    protected double Abs(double x) => Ctx.Abs(x);
    protected double IntPortion(double x) => Ctx.IntPortion(x);
    protected double Mod(double a, double b) => Ctx.Mod(a, b);
    protected double Month(double elDate) => Ctx.Month(elDate);
    protected double HighD(double n) => Ctx.HighD(n);
    protected double LowD(double n) => Ctx.LowD(n);
    protected double CloseD(double n) => Ctx.CloseD(n);
    protected double OpenD(double n) => Ctx.OpenD(n);
    protected double HighD2(double n) => Ctx.HighD2(n);
    protected double LowD2(double n) => Ctx.LowD2(n);
    protected double OpenD2(double n) => Ctx.OpenD2(n);
    protected double OHLCPeriodsAgo(double t, double n, ref double o, ref double h, ref double l, ref double c) => Ctx.OHLCPeriodsAgo(t, n, ref o, ref h, ref l, ref c);
    protected double OHLCPeriodsAgo2(double t, double n, ref double o, ref double h, ref double l, ref double c) => Ctx.OHLCPeriodsAgo2(t, n, ref o, ref h, ref l, ref c);
    protected double ExitsToday(double d) => Ctx.ExitsToday(d);
    protected double PositionProfit(double n) => Ctx.PositionProfit(n);
    protected void SetStopLoss(double amount) => Ctx.SetStopLoss(amount);
    protected void SetProfitTarget(double amount) => Ctx.SetProfitTarget(amount);
    protected void Submit(OrderSide side, string signal, double qty, OrderWhen when, OrderPriceKind kind, double price) => Ctx.Submit(side, signal, qty, when, kind, price);
    protected void Abort() => Ctx.RequestAbort();
    protected double Unsupported(string name, int line, int column) { Ctx.Unsupported(name, line, column); return 0; }
    protected double Undefined(string name) { return Ctx.Undefined(name); }
    protected bool CrossAbove(double now, double prev, double levelNow, double levelPrev) => now > levelNow && prev <= levelPrev;
    protected bool CrossBelow(double now, double prev, double levelNow, double levelPrev) => now < levelNow && prev >= levelPrev;
    protected static bool CrossAboveS(PL2CS.Runtime.Lib.ISeries a, PL2CS.Runtime.Lib.ISeries b) => a[0] > b[0] && a[1] <= b[1];
    protected static bool CrossBelowS(PL2CS.Runtime.Lib.ISeries a, PL2CS.Runtime.Lib.ISeries b) => a[0] < b[0] && a[1] >= b[1];
}

public static class BacktestEngine
{
    public static BacktestResult Run(Func<StrategyContext, StrategyBase> factory, Instrument instrument, IReadOnlyList<Bar> data1, IReadOnlyList<Bar>? data2 = null)
    {
        var live = new LiveSession(factory);
        live.Initialize(LiveConfig.FromInstrument(instrument, data2 is { Count: > 0 }));
        live.WarmupRaw(data1, data2);
        return live.Result();
    }
}

public static class BarFile
{
    public static List<Bar> Load(string path)
    {
        var list = new List<Bar>();
        foreach (var raw in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var p = raw.Split(',');
            if (p.Length < 6) continue;
            var ds = p[0].Trim().Trim('<', '>', ' ');
            var ts = p[1].Trim().Trim('<', '>', ' ');
            if (!DateTime.TryParse(ds + " " + ts, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt)
                && !DateTime.TryParse(ds + " " + ts, out dt))
                continue;
            list.Add(new Bar(dt, Num(p[2]), Num(p[3]), Num(p[4]), Num(p[5]), p.Length > 6 ? Num(p[6]) : 0));
        }
        return list;
    }

    private static double Num(string s)
    {
        double.TryParse(s.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v);
        return v;
    }
}
