using System.Text.Json;

namespace PL2CS.Runtime;

/// <summary>
/// Incremental strategy session. A historical backtest is a warmup of the same session
/// followed by <see cref="Complete"/>.
/// </summary>
public sealed class LiveSession : ILiveStrategy
{
    private readonly Func<StrategyContext, StrategyBase> _factory;
    private LiveConfig _config = new();
    private StrategyContext? _ctx;
    private StrategyBase? _strategy;
    private readonly List<FillReport> _brokerFills = [];
    private List<LiveEvent> _events = [];
    private bool _recording = true;
    private bool _sealed;
    private DateTime? _bucket;
    private Bar? _data2Forming;
    private DateTime? _data2Bucket;

    public LiveSession(Func<StrategyContext, StrategyBase> factory) =>
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public void Initialize(LiveConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Mode is not ("BarClose" or "Tick"))
            throw new ArgumentException("mode must be BarClose or Tick.", nameof(config));
        if (config.StopMode is not ("Local" or "Broker"))
            throw new ArgumentException("stopMode must be Local or Broker.", nameof(config));
        if (config.StopModes != null)
        {
            foreach (var kv in config.StopModes)
                if (kv.Value is not ("Local" or "Broker"))
                    throw new ArgumentException($"stopModes['{kv.Key}'] must be Local or Broker.", nameof(config));
        }
        if (string.IsNullOrWhiteSpace(config.StrategyId))
            throw new ArgumentException("strategyId is required.", nameof(config));
        if (string.IsNullOrWhiteSpace(config.SessionTemplateId))
            throw new ArgumentException("sessionTemplateId is required.", nameof(config));
        if (config.Series.Count == 0)
            throw new ArgumentException("series must include Data1.", nameof(config));
        _ = LiveJson.Num(config.PointValue);
        Reset(config);
    }

    public void Warmup(IReadOnlyDictionary<string, IReadOnlyList<LiveBar>> historical)
    {
        Ensure();
        if (_sealed) throw new InvalidOperationException("The session is complete.");
        var d1 = Bars(historical, "Data1") ?? throw new ArgumentException("Warmup requires Data1.");
        var d2 = Bars(historical, "Data2");
        _ctx!.LoadSeries(d1, d2);
        _ctx.Bind(_strategy!);
        _ctx.RunLoaded(_strategy!, sealEnd: false);
        if (_recording)
            _events.Add(new LiveEvent { Type = "warmup", Historical = Copy(historical) });
    }

    /// <summary>Warmup from engine bars, without a decimal-string round trip.</summary>
    internal void WarmupRaw(IReadOnlyList<Bar> data1, IReadOnlyList<Bar>? data2)
    {
        Ensure();
        if (_sealed) throw new InvalidOperationException("The session is complete.");
        _ctx!.LoadSeries(data1, data2);
        _ctx.Bind(_strategy!);
        _ctx.RunLoaded(_strategy!, sealEnd: false);
        if (_recording)
        {
            var map = new Dictionary<string, List<LiveBar>>
            {
                ["Data1"] = data1.Select(b => LiveBar.From(b, _config.TimeOffset, _config.Timezone)).ToList()
            };
            if (data2 != null)
                map["Data2"] = data2.Select(b => LiveBar.From(b, _config.TimeOffset, _config.Timezone)).ToList();
            _events.Add(new LiveEvent { Type = "warmup", Historical = map });
        }
    }

    public IReadOnlyList<LiveIntent> OnBar(string seriesId, LiveBar bar)
    {
        Ensure();
        if (_sealed) throw new InvalidOperationException("The session is complete.");
        int stream = Stream(seriesId);
        var parsed = bar.ToBar();
        var sink = Borrow();
        try
        {
            if (stream == 2)
            {
                _ctx!.AppendSecondary(parsed);
                if (Tick && _config.RecalculateOnData2Close && _ctx.FormingActive)
                    _ctx.RecalcOpenData2();
            }
            else
            {
                if (_ctx!.Forming) _ctx.FinishForming(parsed.Time, endOfData: false);
                else _ctx.CloseOpen(parsed.Time, endOfData: false);
                _ctx.OpenBar(_ctx.AppendPrimary(parsed));
            }
        }
        finally { Release(); }
        if (_recording)
            _events.Add(new LiveEvent { Type = "bar", SeriesId = stream == 1 ? "Data1" : "Data2", Bar = bar });
        return sink;
    }

    public IReadOnlyList<LiveIntent> OnTick(string seriesId, LiveTick tick)
    {
        Ensure();
        if (!Tick) throw new InvalidOperationException("OnTick is only valid when mode is Tick.");
        if (_sealed) throw new InvalidOperationException("The session is complete.");
        int stream = Stream(seriesId);
        var time = LiveClock.Parse(tick.Time);
        var price = LiveJson.Num(tick.Price);
        var volume = LiveJson.Num(tick.Volume);
        var sink = Borrow();
        try
        {
            if (stream == 2) NoteData2Tick(time, price, volume);
            else NoteData1Tick(time, price, volume);
        }
        finally { Release(); }
        if (_recording)
            _events.Add(new LiveEvent { Type = "tick", SeriesId = stream == 1 ? "Data1" : "Data2", Tick = tick });
        return sink;
    }

    public void OnFill(FillReport fill)
    {
        Ensure();
        // The engine self-fills in theoretical mode (backtests and the live stepper).
        // A broker report moves the book only when that intent is still working.
        // A fractional or unreadable futures quantity is recorded and does not move the book.
        _brokerFills.Add(fill);
        _ctx!.ApplyBrokerFill(fill);
        if (_recording)
            _events.Add(new LiveEvent { Type = "fill", Fill = fill });
    }

    public ReconcileReport Reconcile(BrokerPositionSnapshot snapshot)
    {
        Ensure();
        var theoText = Position.Qty;
        bool theoOk = LiveJson.TryQty(theoText, out var theo, out var theoWhole);
        bool brokerOk = LiveJson.TryQty(snapshot.Qty, out var broker, out var brokerWhole);
        if (!theoOk || !brokerOk || !theoWhole || !brokerWhole)
        {
            return new ReconcileReport
            {
                TheoreticalQty = theoOk ? LiveJson.CanonicalQty(theo) : theoText,
                BrokerQty = brokerOk ? LiveJson.CanonicalQty(broker) : "0",
                Drift = theoOk && brokerOk ? LiveJson.CanonicalQty(broker - theo) : "0",
                SuggestedAction = "Review"
            };
        }
        var drift = broker - theo;
        return new ReconcileReport
        {
            TheoreticalQty = LiveJson.CanonicalQty(theo),
            BrokerQty = LiveJson.CanonicalQty(broker),
            Drift = LiveJson.CanonicalQty(drift),
            SuggestedAction = drift == 0 ? "None" : "Review"
        };
    }

    public string SaveState()
    {
        Ensure();
        var state = new LiveState { Version = 1, Engine = "pl2cs", Config = _config, Events = _events, Sealed = _sealed };
        return JsonSerializer.Serialize(state, LiveJson.Options);
    }

    public void RestoreState(string blob)
    {
        var state = JsonSerializer.Deserialize<LiveState>(blob, LiveJson.Options)
            ?? throw new InvalidOperationException("State blob is empty.");
        if (state.Version != 1)
            throw new InvalidOperationException($"Unsupported live state version {state.Version}.");
        if (!string.Equals(state.Engine, "pl2cs", StringComparison.Ordinal))
            throw new InvalidOperationException($"State engine '{state.Engine}' is not pl2cs.");
        if (state.Config == null)
            throw new InvalidOperationException("State blob is missing config.");
        _recording = false;
        try
        {
            Reset(state.Config);
            foreach (var ev in state.Events)
                Apply(ev);
            if (state.Sealed) Complete();
            _events = state.Events.ToList();
        }
        finally { _recording = true; }
    }

    public IReadOnlyList<LiveIntent> Complete()
    {
        Ensure();
        if (_sealed) return [];
        var sink = Borrow();
        try
        {
            FlushData2();
            _ctx!.CompleteSession();
        }
        finally { Release(); }
        _sealed = true;
        _bucket = null;
        return sink;
    }

    public LivePosition Position
    {
        get
        {
            Ensure();
            return _ctx!.LivePositionSnapshot();
        }
    }

    /// <summary>Finishes the session if it is still open, then returns the theoretical trades.</summary>
    public BacktestResult Result()
    {
        if (!_sealed) Complete();
        return _ctx!.Result();
    }

    /// <summary>Host override for the stop mode of orders built after this call.</summary>
    public void SetStopMode(string mode)
    {
        Ensure();
        _ctx!.SetStopModeLive(mode);
    }

    public IReadOnlyList<FillReport> BrokerFills => _brokerFills;

    public static string FormatIntent(LiveIntent intent) => intent switch
    {
        OrderIntent order => JsonSerializer.Serialize(order, LiveJson.Options),
        CancelIntent cancel => JsonSerializer.Serialize(cancel, LiveJson.Options),
        _ => throw new InvalidOperationException("Unknown intent.")
    };

    private bool Tick => string.Equals(_config.Mode, "Tick", StringComparison.OrdinalIgnoreCase);

    private void Reset(LiveConfig config)
    {
        _config = config;
        _ctx = new StrategyContext(config.ToInstrument(), [], null);
        _ctx.ConfigureLive(config.StrategyId, config.StopMode, config.SessionTemplateId, config.StopModes);
        _strategy = _factory(_ctx);
        _ctx.Bind(_strategy);
        _events = [];
        _brokerFills.Clear();
        _sealed = false;
        _bucket = null;
        _data2Forming = null;
        _data2Bucket = null;
    }

    private void Ensure()
    {
        if (_ctx == null || _strategy == null)
            throw new InvalidOperationException("Call Initialize before using the session.");
    }

    private void Apply(LiveEvent ev)
    {
        switch (ev.Type)
        {
            case "warmup":
                var hist = ev.Historical ?? throw new InvalidOperationException("Warmup event has no bars.");
                Warmup(hist.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<LiveBar>)kv.Value, StringComparer.OrdinalIgnoreCase));
                break;
            case "bar":
                OnBar(ev.SeriesId ?? "Data1", ev.Bar ?? throw new InvalidOperationException("Bar event has no bar."));
                break;
            case "tick":
                OnTick(ev.SeriesId ?? "Data1", ev.Tick ?? throw new InvalidOperationException("Tick event has no tick."));
                break;
            case "fill":
                OnFill(ev.Fill ?? throw new InvalidOperationException("Fill event has no fill."));
                break;
            default:
                throw new InvalidOperationException($"Unknown state event '{ev.Type}'.");
        }
    }

    private void NoteData1Tick(DateTime time, double price, double volume)
    {
        var bucket = LiveClock.Bucket(time, _config.IntervalOf("Data1"));
        if (!_ctx!.Forming || _bucket != bucket)
        {
            if (_ctx.Forming) _ctx.FinishForming(time, endOfData: false);
            _bucket = bucket;
            _ctx.BeginForming(time, price, volume);
        }
        else _ctx.ContinueForming(price, volume);
    }

    private void NoteData2Tick(DateTime time, double price, double volume)
    {
        var bucket = LiveClock.Bucket(time, _config.IntervalOf("Data2"));
        if (_data2Forming == null || _data2Bucket != bucket)
        {
            FlushData2();
            _data2Forming = new Bar(time, price, price, price, price, volume);
            _data2Bucket = bucket;
        }
        else
        {
            var b = _data2Forming.Value;
            _data2Forming = new Bar(b.Time, b.Open, Math.Max(b.High, price), Math.Min(b.Low, price), price, b.Volume + volume);
        }
    }

    private void FlushData2()
    {
        if (_data2Forming == null || _ctx == null) return;
        _ctx.AppendSecondary(_data2Forming.Value);
        _data2Forming = null;
        _data2Bucket = null;
        if (Tick && _config.RecalculateOnData2Close && _ctx.FormingActive)
            _ctx.RecalcOpenData2();
    }

    private List<LiveIntent> _sink = [];

    private List<LiveIntent> Borrow()
    {
        _sink = [];
        _ctx!.UseSink(_sink);
        return _sink;
    }

    private void Release() => _ctx?.UseSink(null);

    private static int Stream(string seriesId)
    {
        if (seriesId.Equals("Data1", StringComparison.OrdinalIgnoreCase)) return 1;
        if (seriesId.Equals("Data2", StringComparison.OrdinalIgnoreCase)) return 2;
        throw new NotSupportedException($"Series '{seriesId}' is not calculated. The engine supports Data1 and Data2.");
    }

    private static List<Bar>? Bars(IReadOnlyDictionary<string, IReadOnlyList<LiveBar>> historical, string id)
    {
        var key = historical.Keys.FirstOrDefault(k => k.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (key == null) return null;
        return historical[key].Select(b => b.ToBar()).ToList();
    }

    private static Dictionary<string, List<LiveBar>> Copy(IReadOnlyDictionary<string, IReadOnlyList<LiveBar>> historical)
    {
        var copy = new Dictionary<string, List<LiveBar>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in historical)
            copy[kv.Key] = kv.Value.ToList();
        return copy;
    }
}
