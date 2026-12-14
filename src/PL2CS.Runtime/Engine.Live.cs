namespace PL2CS.Runtime;

public sealed partial class StrategyContext
{
    private readonly List<WorkingOrder> _queued = [];
    private readonly List<WorkingOrder> _resting = [];
    private readonly List<WorkingOrder> _tickPending = [];
    private readonly Dictionary<string, int> _intentSeq = new(StringComparer.Ordinal);
    private List<LiveIntent>? _sink;
    private bool _readyToSeal;
    private bool _forming;
    private bool _formingActive;
    private double _lastTick;
    private int _tr1Built;
    private int _tr2Built;
    private int _alignBuilt;
    private int _daysBuilt;
    private int _alignJ = -1;
    private int _barStatus = 2;
    private string _fillTiming = "Intrabar";
    private string _orderStopMode = "Local";
    private readonly Dictionary<string, string> _stopModes = new(StringComparer.Ordinal);
    private string _strategyId = "strategy";
    private string _sessionTemplate = "calendar-day";

    internal bool Forming => _forming;
    internal bool FormingActive => _formingActive;

    internal void Bind(StrategyBase strategy) => Strategy = strategy;

    internal void UseSink(List<LiveIntent>? sink) => _sink = sink;

    internal void ConfigureLive(string strategyId, string stopMode, string sessionTemplate, IReadOnlyDictionary<string, string>? stopModes)
    {
        if (!string.IsNullOrWhiteSpace(strategyId)) _strategyId = strategyId;
        if (stopMode is "Local" or "Broker") _orderStopMode = stopMode;
        if (!string.IsNullOrWhiteSpace(sessionTemplate)) _sessionTemplate = sessionTemplate;
        _stopModes.Clear();
        if (stopModes == null) return;
        foreach (var kv in stopModes)
            if (kv.Value is "Local" or "Broker")
                _stopModes[kv.Key] = kv.Value;
    }

    private string ModeFor(string? orderName)
    {
        if (!string.IsNullOrEmpty(orderName) && _stopModes.TryGetValue(orderName, out var mode))
            return mode;
        return _orderStopMode;
    }

    /// <summary>
    /// Applies a venue fill to the theoretical book when the intent is still working.
    /// An intent the stepper already filled is left alone so the position is not doubled.
    /// </summary>
    internal bool ApplyBrokerFill(FillReport fill)
    {
        if (fill == null || string.IsNullOrWhiteSpace(fill.IntentId)) return false;
        if (!LiveJson.TryQty(fill.Qty, out var qty, out var whole) || !whole || qty == 0) return false;
        var order = FindWorking(fill.IntentId);
        if (order == null || order.Filled || order.Cancelled) return false;
        if (_i < 0 || _d1.Count == 0) return false;
        var price = LiveJson.Num(fill.Price);
        if (!TryFill(order, price, _d1[_i])) return false;
        _tickPending.Remove(order);
        _queued.Remove(order);
        _thisClose.Remove(order);
        _generated.Remove(order);
        return true;
    }

    private WorkingOrder? FindWorking(string intentId)
    {
        static WorkingOrder? Hit(List<WorkingOrder> list, string id) =>
            list.LastOrDefault(order => order.IntentId == id && !order.Filled && !order.Cancelled);

        return Hit(_resting, intentId)
            ?? Hit(_tickPending, intentId)
            ?? Hit(_queued, intentId)
            ?? Hit(_thisClose, intentId)
            ?? Hit(_generated, intentId);
    }

    internal void SetStopModeLive(string mode)
    {
        if (mode is not ("Local" or "Broker"))
            throw new ArgumentException("stopMode must be Local or Broker.", nameof(mode));
        _orderStopMode = mode;
    }

    internal void LoadSeries(IReadOnlyList<Bar> data1, IReadOnlyList<Bar>? data2)
    {
        if (_i >= 0 || _d1.Count > 0 || _d2.Count > 0)
            throw new InvalidOperationException("Series are already loaded.");
        _d1.AddRange(data1);
        if (data2 != null) _d2.AddRange(data2);
    }

    internal void RunLoaded(StrategyBase strategy, bool sealEnd)
    {
        Strategy = strategy;
        _queued.Clear();
        _readyToSeal = false;
        for (int i = 0; i < _d1.Count; i++)
        {
            if (_readyToSeal)
                CloseOpen(_d1[i].Time, endOfData: false);
            OpenBar(i);
            if (Aborted) return;
        }
        if (sealEnd)
            CloseOpen(null, endOfData: true);
    }

    internal void CompleteSession()
    {
        if (Aborted) return;
        if (_forming) FinishForming(null, endOfData: true);
        else CloseOpen(null, endOfData: true);
    }

    internal int AppendPrimary(Bar bar)
    {
        _d1.Add(bar);
        return _d1.Count - 1;
    }

    internal void AppendSecondary(Bar bar)
    {
        _d2.Add(bar);
        if (_alignBuilt <= 0) return;
        int last = _alignBuilt - 1;
        bool moved = false;
        while (_alignJ + 1 < _d2.Count && _d2[_alignJ + 1].Time <= _d1[last].Time)
        {
            _alignJ++;
            moved = true;
        }
        if (moved && last < _d2At.Count)
            _d2At[last] = _alignJ;
        EnsureTr(_d2, _tr2, ref _tr2Built, _alignJ);
    }

    internal void OpenBar(int i)
    {
        if (!Activate(i))
        {
            _readyToSeal = false;
            _queued.Clear();
            return;
        }
        if (Strategy == null) throw new InvalidOperationException("No strategy is bound.");
        BeginPass(false);
        var incoming = _queued.ToList();
        var book = CaptureBook();
        ProcessPending(incoming, _d1[i], armStops: false);
        if (Aborted) return;

        var events = Data2Events(i);
        if (_inst.RecalculateOnData2Close && events.Count > 0 && _d2.Count > 0)
        {
            int saved = _d2At[i];
            _d2At[i] = events[0] - 1;
            Strategy.OnBar();
            FlushLibrary();
            for (int e = 0; e < events.Count; e++)
            {
                BeginPass(true);
                _d2At[i] = events[e];
                if (Aborted) break;
                Strategy.OnBar();
                FlushLibrary();
            }
            _d2At[i] = saved;
        }
        else
        {
            Strategy.OnBar();
            FlushLibrary();
        }
        if (Aborted) return;
        if (_entrySeg >= 0 && (_stopAmt != null || _targetAmt != null))
        {
            RestoreBook(book);
            ProcessPending(incoming, _d1[i], armStops: true);
        }
        FillThisClose(_d1[i]);
        _readyToSeal = true;
    }

    internal void CloseOpen(DateTime? next, bool endOfData)
    {
        if (!_readyToSeal || _i < 0) return;
        CancelUnfilledResting();
        if (_exitOnClose && _pos != 0 && SessionEnds(next, endOfData))
        {
            var side = _pos > 0 ? OrderSide.Sell : OrderSide.BuyToCover;
            var od = new WorkingOrder
            {
                Side = side,
                Signal = "End of Day Exit",
                Qty = Math.Abs(_pos),
                Kind = OrderPriceKind.Market,
                When = OrderWhen.ThisBarOnClose,
                StopMode = _stopModes.TryGetValue("End of Day Exit", out var eodMode) ? eodMode : "Local",
                EmitOnFill = false
            };
            _fillTiming = "ThisBarClose";
            EmitResting(od, "ThisBarClose");
            TryFill(od, _d1[_i].Close, _d1[_i]);
        }
        _queued.Clear();
        if (CurrentBar >= 1) _queued.AddRange(FinalizeOrders());
        Commit();
        _readyToSeal = false;
    }

    internal void BeginForming(DateTime time, double price, double volume)
    {
        if (_readyToSeal && !_forming)
            CloseOpen(time, endOfData: false);
        int i = _d1.Count;
        _d1.Add(new Bar(time, price, price, price, price, volume));
        _forming = true;
        _lastTick = price;
        _barStatus = 0;
        if (!Activate(i))
        {
            _formingActive = false;
            return;
        }
        _formingActive = true;
        _tickPending.Clear();
        _tickPending.AddRange(_queued);
        _fillTiming = "NextBarOpen";
        FillOpens(_tickPending, _d1[i]);
        RunScriptPass(reloadNonPersistOnly: false);
        AfterTickScript(price);
    }

    internal void ContinueForming(double price, double volume)
    {
        if (!_forming) return;
        Widen(price, volume);
        if (!_formingActive) return;
        _barStatus = 1;
        _fillTiming = "Intrabar";
        Walk(_tickPending, _lastTick, price, _d1[_i], seg: 0, armStops: true);
        _lastTick = price;
        RunScriptPass(reloadNonPersistOnly: true);
        AfterTickScript(price);
    }

    internal void FinishForming(DateTime? next, bool endOfData)
    {
        if (!_forming) return;
        _barStatus = 2;
        if (_formingActive)
        {
            _fillTiming = "ThisBarClose";
            FillThisClose(_d1[_i]);
            _readyToSeal = true;
            CloseOpen(next, endOfData);
        }
        _forming = false;
        _formingActive = false;
        _tickPending.Clear();
        _barStatus = 2;
    }

    internal void RecalcOpenData2()
    {
        if (!_formingActive || Strategy == null) return;
        RunScriptPass(reloadNonPersistOnly: true);
        AfterTickScript(_lastTick);
    }

    internal LivePosition LivePositionSnapshot()
    {
        var names = new List<string>();
        if (_pos != 0) names.Add(string.IsNullOrEmpty(_entrySignal) ? (_pos > 0 ? "Buy" : "SellShort") : _entrySignal);
        return new LivePosition
        {
            Qty = LiveJson.Whole(_pos),
            AvgEntry = _pos == 0 ? "0" : LiveJson.Dec(_entry),
            OpenEntries = names,
            MarketPosition = _pos > 0 ? "Long" : _pos < 0 ? "Short" : "Flat"
        };
    }

    private void RunScriptPass(bool reloadNonPersistOnly)
    {
        if (Strategy == null) throw new InvalidOperationException("No strategy is bound.");
        BeginPass(reloadNonPersistOnly);
        if (Aborted) return;
        Strategy.OnBar();
        FlushLibrary();
    }

    private void AfterTickScript(double price)
    {
        if (Aborted || !_formingActive) return;
        if (_pos != 0 && _stopAmt != null)
        {
            ArmProtective(_tickPending);
            _fillTiming = "Intrabar";
            FillIfThrough(_tickPending, price, _d1[_i]);
        }
    }

    private void Widen(double price, double volume)
    {
        var b = _d1[_i];
        _d1[_i] = new Bar(b.Time, b.Open, Math.Max(b.High, price), Math.Min(b.Low, price), price, b.Volume + volume);
        RecomputeTr(_d1, _tr1, _i);
        RebuildDayContaining(_i);
    }

    private bool Activate(int i)
    {
        EnsureThrough(i);
        _i = i;
        int detected = Strategy?.MaxBarsBack ?? 0;
        int reserve = _inst.SpecifiedMaxBarsBack ?? Math.Max(detected, _inst.MinBarsBack);
        CurrentBar = Math.Max(0, i + 1 - reserve);
        int reserve2 = _inst.SpecifiedMaxBarsBack ?? Strategy?.MaxBarsBackData2 ?? 0;
        if (reserve2 > 0 && _d2.Count > 0)
        {
            int d2i = i < _d2At.Count ? _d2At[i] : -1;
            if (d2i + 1 < reserve2) CurrentBar = 0;
        }
        bool active = CurrentBar >= 1;
        if (active && _firstCalc < 0) _firstCalc = i;
        return active;
    }

    private bool SessionEnds(DateTime? next, bool endOfData)
    {
        if (endOfData) return true;
        if (next == null) return false;
        if (string.Equals(_sessionTemplate, "continuous", StringComparison.OrdinalIgnoreCase)) return false;
        return next.Value.Date != _d1[_i].Date;
    }

    private void EnsureThrough(int i)
    {
        EnsureTr(_d1, _tr1, ref _tr1Built, i);
        EnsureAlignThrough(i);
        int d2i = i < _d2At.Count ? _d2At[i] : -1;
        EnsureTr(_d2, _tr2, ref _tr2Built, d2i);
        EnsureDaysThrough(i);
    }

    private void EnsureTr(List<Bar> bars, List<double> tr, ref int built, int indexInclusive)
    {
        if (indexInclusive < 0 || bars.Count == 0) return;
        int target = Math.Min(indexInclusive, bars.Count - 1);
        while (built <= target)
        {
            tr.Add(TrueRangeAt(bars, built));
            built++;
        }
    }

    private static double TrueRangeAt(List<Bar> bars, int i)
    {
        double hl = bars[i].High - bars[i].Low;
        if (i == 0) return hl;
        double pc = bars[i - 1].Close;
        return Math.Max(hl, Math.Max(Math.Abs(bars[i].High - pc), Math.Abs(bars[i].Low - pc)));
    }

    private void RecomputeTr(List<Bar> bars, List<double> tr, int i)
    {
        if ((uint)i >= (uint)bars.Count) return;
        double v = TrueRangeAt(bars, i);
        if (i < tr.Count) tr[i] = v;
        else if (i == tr.Count) tr.Add(v);
    }

    private void EnsureAlignThrough(int i)
    {
        while (_alignBuilt <= i && _alignBuilt < _d1.Count)
        {
            var b = _d1[_alignBuilt];
            while (_alignJ + 1 < _d2.Count && _d2[_alignJ + 1].Time <= b.Time) _alignJ++;
            _d2At.Add(_alignJ);
            _alignBuilt++;
        }
    }

    private void EnsureDaysThrough(int i)
    {
        while (_daysBuilt <= i && _daysBuilt < _d1.Count)
        {
            int k = _daysBuilt;
            var b = _d1[k];
            if (_days.Count == 0 || _days[^1].Date != b.Date)
                _days.Add((b.Date, k, k, b.Open, b.High, b.Low, b.Close));
            else
            {
                var d = _days[^1];
                _days[^1] = (d.Date, d.Start, k, d.O, Math.Max(d.H, b.High), Math.Min(d.L, b.Low), b.Close);
            }
            _daysBuilt++;
        }
    }

    private void RebuildDayContaining(int i)
    {
        if (_days.Count == 0 || i < 0) return;
        int di = _days.Count - 1;
        while (di > 0 && _days[di].Start > i) di--;
        int start = _days[di].Start;
        int end = Math.Max(_days[di].End, i);
        var b0 = _d1[start];
        double h = b0.High, l = b0.Low, c = b0.Close;
        for (int k = start; k <= end && k < _d1.Count; k++)
        {
            h = Math.Max(h, _d1[k].High);
            l = Math.Min(l, _d1[k].Low);
            c = _d1[k].Close;
        }
        _days[di] = (b0.Date, start, end, b0.Open, h, l, c);
    }

    private void FillOpens(List<WorkingOrder> pending, Bar bar)
    {
        _entrySeg = -1;
        double open = bar.Open;
        var openHits = new List<(int pri, int idx, WorkingOrder od)>();
        for (int n = 0; n < pending.Count; n++)
        {
            var od = pending[n];
            if (od.Kind == OrderPriceKind.Market) openHits.Add((0, n, od));
            else if (TriggeredAtOpen(od, open)) openHits.Add((1, n, od));
        }
        openHits.Sort((a, b) =>
        {
            int c1 = a.pri.CompareTo(b.pri);
            if (c1 != 0) return c1;
            if (a.pri == 0) return a.idx.CompareTo(b.idx);
            double da = Math.Abs(a.od.Price - open), db = Math.Abs(b.od.Price - open);
            int cd = db.CompareTo(da);
            return cd != 0 ? cd : a.idx.CompareTo(b.idx);
        });
        // Market orders are one group and price orders already through the open are the next.
        // Inside a group MultiCharts executes the highest-priority order for the current
        // position and sorts again after every fill, so an order that could not fill before a
        // reversal can fill after it. Ties keep the previous order (script order for market
        // orders, farthest from the open first for price orders).
        var used = new HashSet<int>();
        foreach (int pri in new[] { 0, 1 })
        {
            var left = openHits.Where(h => h.pri == pri).Select(h => h.idx).ToList();
            foreach (var k in left) used.Add(k);
            while (left.Count > 0)
            {
                int pick = -1;
                foreach (var k in left)
                    if (CanFill(pending[k]) && (pick < 0 || Priority(pending[k]) > Priority(pending[pick])))
                        pick = k;
                if (pick < 0) break;
                left.Remove(pick);
                if (TryFill(pending[pick], open, bar)) NoteEntry(pending[pick], 0, open);
            }
        }
        for (int n = pending.Count - 1; n >= 0; n--)
            if (used.Contains(n)) pending.RemoveAt(n);
    }

    private void FillIfThrough(List<WorkingOrder> pending, double price, Bar bar)
    {
        for (int n = pending.Count - 1; n >= 0; n--)
        {
            var od = pending[n];
            if (od.Filled || !CanFill(od) || !TriggeredAtOpen(od, price)) continue;
            _fillTiming = "Intrabar";
            if (TryFill(od, price, bar))
            {
                pending.RemoveAt(n);
                if (od.Side is OrderSide.Buy or OrderSide.SellShort) ArmProtective(pending);
            }
            else pending.RemoveAt(n);
        }
    }

    private void CancelNonCarry()
    {
        if (_sink == null) return;
        foreach (var od in _resting.ToList())
            if (!od.Carry && !od.Filled && !od.Cancelled)
                CancelWorking(od);
    }

    private void CancelUnfilledResting()
    {
        if (_sink != null)
        {
            foreach (var od in _resting.ToList())
                if (!od.Filled && !od.Cancelled)
                    CancelWorking(od);
        }
        _resting.Clear();
    }

    private void CancelWorking(WorkingOrder od)
    {
        if (_sink == null || od.IntentId == null || od.Filled || od.Cancelled) return;
        _sink.Add(new CancelIntent { IntentId = od.IntentId });
        od.Cancelled = true;
        _resting.Remove(od);
    }

    private void EmitResting(WorkingOrder od, string timing)
    {
        if (_sink == null || od.IntentId != null) return;
        string? replaces = null;
        var prior = _resting.LastOrDefault(o => !o.Filled && !o.Cancelled && o.Signal == od.Signal && o.IntentId != null);
        if (prior != null)
        {
            replaces = prior.IntentId;
            CancelWorking(prior);
        }
        od.Timing = timing;
        od.IntentId = NextIntentId(string.IsNullOrEmpty(od.Signal) ? "Order" : od.Signal);
        od.ReplacesIntentId = replaces;
        if (string.IsNullOrEmpty(od.StopMode)) od.StopMode = ModeFor(od.Signal);
        _resting.Add(od);
        _sink.Add(ToOrder(od));
    }

    private string NextIntentId(string orderName)
    {
        var key = _i + "\u001f" + orderName;
        _intentSeq.TryGetValue(key, out var n);
        n++;
        _intentSeq[key] = n;
        return $"{_strategyId}:{_i}:{orderName}:{n}";
    }

    private OrderIntent ToOrder(WorkingOrder od) => new()
    {
        Kind = "order",
        IntentId = od.IntentId ?? "",
        Action = od.Side switch
        {
            OrderSide.Buy => "Buy",
            OrderSide.Sell => "Sell",
            OrderSide.SellShort => "SellShort",
            _ => "BuyToCover"
        },
        Qty = LiveJson.Whole(Math.Max(1, (int)Math.Round(Math.Abs(od.Qty)))),
        OrderType = od.Kind switch
        {
            OrderPriceKind.Stop => "Stop",
            OrderPriceKind.Limit => "Limit",
            _ => "Market"
        },
        Price = od.Kind == OrderPriceKind.Limit ? LiveJson.Dec(od.Price) : "0",
        StopPrice = od.Kind == OrderPriceKind.Stop ? LiveJson.Dec(od.Price) : "0",
        Timing = string.IsNullOrEmpty(od.Timing) ? _fillTiming : od.Timing,
        StopMode = od.StopMode is "Broker" or "Local" ? od.StopMode : ModeFor(od.Signal),
        OrderName = od.Signal,
        FromEntry = od.FromEntry,
        OcoGroup = od.OcoGroup,
        Validity = string.IsNullOrEmpty(od.Validity) ? "OneBar" : od.Validity,
        ReplacesIntentId = od.ReplacesIntentId ?? ""
    };

    private void AfterFill(WorkingOrder od, double price, int qty)
    {
        od.Filled = true;
        if (_sink == null) return;
        if (od.EmitOnFill && od.IntentId == null)
        {
            var kind = od.Kind;
            od.Kind = OrderPriceKind.Market;
            EmitResting(od, _fillTiming);
            od.Kind = kind;
        }
    }

    private void PrepareOrder(WorkingOrder order, OrderPriceKind kind)
    {
        order.StopMode = ModeFor(order.Signal);
        order.EmitOnFill = kind != OrderPriceKind.Market && order.StopMode != "Broker";
    }
}
