using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using PL2CS.Runtime;

namespace PL2CS.Tests;

public class LiveInterfaceTests
{
    private static readonly Instrument Unit = new() { TickSize = 1, PointValue = 1 };
    private const string SchemaSha256 = "8d4f1193da4fbbf22079924a322ea0ee1126df7ddee01e0a36e87cde0e4b4a87";

    [Fact]
    public void Shared_schema_bytes_match_the_pine2py_file()
    {
        var bytes = File.ReadAllBytes(RepoFile("schemas/live-interface.v1.json"));
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Assert.Equal(SchemaSha256, hash);
        using var doc = JsonDocument.Parse(bytes);
        Assert.Equal("https://schemas.live-interface/v1.json", doc.RootElement.GetProperty("$id").GetString());
    }

    [Fact]
    public void Decimal_strings_round_trip()
    {
        foreach (var v in new[] { 0d, 1, -2, 0.05, 100, 23254.994736842105, 21619.98947368421 })
            Assert.Equal(v, LiveJson.Num(LiveJson.Dec(v)));
    }

    [Fact]
    public void Bar_by_bar_replay_matches_every_batch_trade_list()
    {
        var failures = new List<string>();
        void Check(string name, Func<StrategyContext, StrategyBase> factory, Instrument inst, IReadOnlyList<Bar> d1, IReadOnlyList<Bar>? d2 = null)
        {
            try { AssertSamePaths(factory, inst, d1, d2); }
            catch (Exception ex) { failures.Add(name + "\n" + ex.Message); }
        }

        var t = new DateTime(2024, 6, 3, 9, 0, 0);
        Check("sell stop", ctx => new SellStop(ctx, 23254.994736842105), new Instrument { TickSize = 1, PointValue = 200 }, new[]
        {
            new Bar(t, 23330, 23350, 23290, 23310, 1),
            new Bar(t.AddMinutes(5), 23300, 23310, 23240, 23250, 1)
        });
        Check("cover stop", ctx => new CoverStop(ctx, 23332 * 1.009), new Instrument { TickSize = 1, PointValue = 200 }, new[]
        {
            new Bar(t, 23340, 23340, 23300, 23320, 1),
            new Bar(t.AddMinutes(5), 23320, 23330, 23310, 23320, 1),
            new Bar(t.AddMinutes(10), 23320, 23600, 23310, 23500, 1)
        });
        Check("entry-bar stop", ctx => new BuyStopThenLoss(ctx, 120, 10), Unit, new[]
        {
            new Bar(t, 100, 100, 100, 100, 1),
            new Bar(t.AddMinutes(14), 100, 130, 90, 100, 1)
        });
        Check("two buy stops", ctx => new TwoBuyStops(ctx), Unit, new[]
        {
            new Bar(t, 100, 100, 100, 100, 1),
            new Bar(t.AddMinutes(60), 100, 150, 40, 120, 1)
        });
        Check("profit target", ctx => new LongThenTarget(ctx), Unit, new[]
        {
            new Bar(t, 100, 100, 100, 100, 1),
            new Bar(t.AddMinutes(15), 100, 120, 100, 115, 1),
            new Bar(t.AddMinutes(30), 115, 130, 110, 125, 1)
        });
        Check("ignored target", ctx => new LongThenFixedTarget(ctx, 0), Unit, new[]
        {
            new Bar(t, 100, 100, 100, 100, 1),
            new Bar(t.AddMinutes(15), 100, 130, 100, 120, 1),
            new Bar(t.AddMinutes(30), 120, 140, 110, 135, 1)
        });
        Check("open profit target", ctx => new LongThenOpenProfit(ctx), new Instrument { TickSize = 1, PointValue = 200, CommissionPerFill = 625 }, new[]
        {
            new Bar(t, 100, 100, 100, 100, 1),
            new Bar(t.AddMinutes(15), 100, 110, 100, 110, 1),
            new Bar(t.AddMinutes(30), 106, 120, 106, 115, 1)
        });
        Check("stop lives one bar", ctx => new LongThenStop(ctx), Unit, new[]
        {
            new Bar(t, 100, 101, 99, 100, 1),
            new Bar(t.AddHours(1), 100, 110, 99, 108, 1),
            new Bar(t.AddHours(2), 108, 109, 90, 91, 1),
            new Bar(t.AddHours(3), 91, 92, 80, 81, 1)
        });
        Check("two longs", ctx => new TwoLongs(ctx), new Instrument { TickSize = 1, PointValue = 200 }, new[]
        {
            new Bar(t, 100, 100, 100, 100, 1),
            new Bar(t.AddHours(1), 100, 101, 99, 100, 1),
            new Bar(t.AddHours(2), 100, 112, 100, 110, 1),
            new Bar(t.AddHours(3), 110, 111, 109, 110, 1),
            new Bar(t.AddHours(4), 110, 111, 109, 110, 1)
        });
        Check("round turn", ctx => new RoundTurn(ctx), new Instrument { TickSize = 1, PointValue = 200, CommissionPerFill = 625 }, new[]
        {
            new Bar(t, 100, 100, 100, 100, 1),
            new Bar(t.AddHours(1), 100, 110, 100, 110, 1),
            new Bar(t.AddHours(2), 110, 120, 110, 120, 1)
        });
        var d1 = new[]
        {
            new Bar(t, 10, 11, 9, 10, 1),
            new Bar(t.AddMinutes(14), 10, 12, 9, 11, 1),
            new Bar(t.AddMinutes(28), 11, 11, 8, 8, 1)
        };
        var d2 = new[]
        {
            new Bar(t.AddMinutes(-30), 10, 10, 10, 10, 1),
            new Bar(t.AddMinutes(9), 10, 12, 10, 20, 1)
        };
        Check("data2", ctx => new Data2Buy(ctx), new Instrument { TickSize = 1, PointValue = 1, RecalculateOnData2Close = true }, d1, d2);

        var eod = Compile("""
            if marketposition = 0 then buy("B") next bar at market;
            if marketposition = 1 then setexitonclose;
            """, "EodLive");
        Check("exit on close", eod, Unit, new[]
        {
            new Bar(t, 100, 101, 99, 100, 1),
            new Bar(t.AddHours(4), 100, 108, 100, 105, 1),
            new Bar(t.AddDays(1), 105, 106, 104, 105, 1)
        });
        var cross = Compile("""
            vars: armed(0);
            if close cross over close[1] then
                buy("Go") 1 contracts next bar at market;
            if marketposition = 1 and close < open then
                sell("Out") this bar on close;
            """, "CrossLive");
        Check("cross", cross, Unit, new[]
        {
            new Bar(new DateTime(2024, 1, 2, 9, 0, 0), 10, 11, 9, 10, 1),
            new Bar(new DateTime(2024, 1, 2, 9, 5, 0), 10, 10, 7, 8, 1),
            new Bar(new DateTime(2024, 1, 2, 9, 10, 0), 8, 13, 8, 12, 1),
            new Bar(new DateTime(2024, 1, 2, 9, 15, 0), 12, 12, 8, 9, 1)
        });
        var closed2 = Compile("""
            vars: y(0);
            if date <> date[1] then
                y = CloseD2(1);
            if y = 11 then
                buy("Y") 1 contracts next bar at market;
            """, "CloseD2Live");
        Check("daily close", closed2, Unit, new[]
        {
            new Bar(new DateTime(2023, 12, 29, 10, 0, 0), 10, 12, 9, 99, 1),
            new Bar(new DateTime(2024, 1, 2, 10, 0, 0), 10, 12, 9, 11, 1),
            new Bar(new DateTime(2024, 1, 3, 10, 0, 0), 11, 14, 10, 13, 1),
            new Bar(new DateTime(2024, 1, 3, 10, 5, 0), 13, 15, 12, 14, 1)
        });
        var sample = Compile(File.ReadAllText(RepoFile("examples/ema_cross.el")), "SampleLive");
        var tSample = new DateTime(2024, 6, 3, 9, 0, 0);
        var sampleBars = new List<Bar>();
        for (int i = 0; i < 45; i++)
        {
            double cl = i < 25 ? 100 : 100 + (i - 24);
            sampleBars.Add(new Bar(tSample.AddMinutes(5 * i), cl, cl + 1, cl - 1, cl, 1));
        }
        Check("sample", sample, Unit, sampleBars);

        Assert.True(failures.Count == 0, string.Join("\n---\n", failures));
    }

    [Fact]
    public void Data2_recalc_through_the_live_api_keeps_intrabar_state()
    {
        var t0 = new DateTime(2024, 6, 3, 9, 0, 0);
        var d1 = new[] { new Bar(t0, 10, 11, 9, 10, 1), new Bar(t0.AddMinutes(14), 10, 12, 10, 11, 1) };
        var d2 = new[] { new Bar(t0.AddMinutes(-30), 10, 10, 10, 10, 1), new Bar(t0.AddMinutes(9), 10, 10, 10, 20, 1) };
        var inst = new Instrument { RecalculateOnData2Close = true, TickSize = 1, PointValue = 1 };
        var ctx = new StrategyContext(inst, d1, d2);
        var batch = new PersistProbe(ctx);
        ctx.Run(batch);
        PersistProbe? liveProbe = null;
        var live = new LiveSession(c => liveProbe = new PersistProbe(c));
        live.Initialize(LiveConfig.FromInstrument(inst, true));
        foreach (var (stream, bar) in Merge(d1, d2))
            live.OnBar(stream == 1 ? "Data1" : "Data2", LiveBar.From(bar, "+00:00"));
        live.Complete();
        Assert.NotNull(liveProbe);
        Assert.True(batch.SawRecalc);
        Assert.True(liveProbe!.SawRecalc);
        Assert.Equal(batch.PersistAtSecondPass, liveProbe.PersistAtSecondPass);
        Assert.Equal(batch.PlainAtSecondPass, liveProbe.PlainAtSecondPass);
    }

    [Fact]
    public void Restore_mid_run_matches_an_uninterrupted_replay()
    {
        var bars = Wave(20);
        var inst = Unit;
        var full = Feed(ctx => new CrossBars(ctx), inst, bars);
        var head = new LiveSession(ctx => new CrossBars(ctx));
        head.Initialize(LiveConfig.FromInstrument(inst, false));
        var headIntents = new List<LiveIntent>();
        for (int i = 0; i < 9; i++)
            headIntents.AddRange(head.OnBar("Data1", LiveBar.From(bars[i], "+00:00")));
        var blob = head.SaveState();
        var schema = new SchemaCheck(File.ReadAllText(RepoFile("schemas/live-interface.v1.json")));
        Assert.Null(schema.Check(blob, "#/$defs/state"));

        var tail = new LiveSession(ctx => new CrossBars(ctx));
        tail.RestoreState(blob);
        Assert.Equal(head.Position.Qty, tail.Position.Qty);
        Assert.Equal(head.Position.MarketPosition, tail.Position.MarketPosition);
        Assert.Equal(head.Position.AvgEntry, tail.Position.AvgEntry);
        var tailIntents = new List<LiveIntent>();
        for (int i = 9; i < bars.Count; i++)
            tailIntents.AddRange(tail.OnBar("Data1", LiveBar.From(bars[i], "+00:00")));
        tailIntents.AddRange(tail.Complete());
        AssertTrades(full.Result, tail.Result());
        var expectedTail = full.Intents.Skip(headIntents.Count).Select(LiveSession.FormatIntent);
        Assert.Equal(expectedTail, tailIntents.Select(LiveSession.FormatIntent));
    }

    [Fact]
    public void Warmup_prefix_then_live_bars_matches_a_full_replay()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 100, 101, 99, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 13, 0, 0), 100, 108, 100, 105, 1),
            new Bar(new DateTime(2024, 6, 4, 9, 0, 0), 105, 106, 104, 105, 1),
            new Bar(new DateTime(2024, 6, 4, 13, 0, 0), 105, 112, 104, 110, 1)
        };
        var factory = Compile("""
            if marketposition = 0 then buy("B") next bar at market;
            if marketposition = 1 then setexitonclose;
            """, "EodWarm");
        var full = Feed(factory, Unit, bars);
        var live = new LiveSession(factory);
        live.Initialize(LiveConfig.FromInstrument(Unit, false));
        live.Warmup(new Dictionary<string, IReadOnlyList<LiveBar>>
        {
            ["Data1"] = bars.Take(2).Select(b => LiveBar.From(b, "+00:00")).ToList()
        });
        for (int i = 2; i < bars.Length; i++)
            live.OnBar("Data1", LiveBar.From(bars[i], "+00:00"));
        AssertTrades(full.Result, live.Result());
    }

    [Fact]
    public void Local_stop_emits_a_market_and_broker_stop_stays_resting()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 10, 0, 0), 100, 110, 100, 108, 1),
            new Bar(new DateTime(2024, 6, 3, 11, 0, 0), 108, 109, 90, 91, 1)
        };
        var local = Feed(ctx => new ArmedLong(ctx), Unit, bars, stopMode: "Local");
        var broker = Feed(ctx => new ArmedLong(ctx), Unit, bars, stopMode: "Broker");
        AssertTrades(local.Result, broker.Result);
        Assert.Equal(95, Assert.Single(local.Result.Trades).ExitPrice);
        Assert.Contains(local.Intents.OfType<OrderIntent>(), o => o.OrderType == "Market" && o.OrderName == "Stop Loss" && o.StopMode == "Local" && o.Timing == "Intrabar");
        Assert.DoesNotContain(local.Intents.OfType<OrderIntent>(), o => o.OrderType == "Stop");
        var stop = Assert.Single(broker.Intents.OfType<OrderIntent>(), o => o.OrderType == "Stop" && o.OrderName == "Stop Loss" && o.Timing == "NextBarOpen");
        Assert.Equal("Broker", stop.StopMode);
        Assert.Equal("95", stop.StopPrice);
        Assert.Contains(broker.Intents.OfType<OrderIntent>(), o => o.OrderType == "Stop" && o.Timing == "Intrabar");
        Assert.Contains(broker.Intents, i => i is CancelIntent);
        Assert.Equal("OneBar", stop.Validity);

        var schema = new SchemaCheck(File.ReadAllText(RepoFile("schemas/live-interface.v1.json")));
        foreach (var intent in local.Intents.Concat(broker.Intents))
        {
            var json = LiveSession.FormatIntent(intent);
            var pointer = intent is CancelIntent ? "#/$defs/cancelIntent" : "#/$defs/orderIntent";
            Assert.Null(schema.Check(json, pointer));
        }
        var broken = JsonDocument.Parse(LiveSession.FormatIntent(stop)).RootElement.EnumerateObject()
            .Where(p => p.Name != "qty")
            .ToDictionary(p => p.Name, p => p.Value);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var kv in broken)
            {
                w.WritePropertyName(kv.Key);
                kv.Value.WriteTo(w);
            }
            w.WriteEndObject();
        }
        Assert.NotNull(schema.Check(System.Text.Encoding.UTF8.GetString(ms.ToArray()), "#/$defs/orderIntent"));

        var held = broker.Result;
        var qty = broker.Session.Position.Qty;
        broker.Session.OnFill(new FillReport
        {
            IntentId = stop.IntentId,
            Price = "90",
            Qty = "1",
            Time = "2024-06-03T11:00:00+00:00"
        });
        Assert.Equal(qty, broker.Session.Position.Qty);
        Assert.Equal(held.Trades[0].ExitPrice, broker.Session.Result().Trades[0].ExitPrice);
        var drift = broker.Session.Reconcile(new BrokerPositionSnapshot { Symbol = "SYM", Qty = "1", AvgPrice = "100" });
        Assert.Equal("0", drift.TheoreticalQty);
        Assert.Equal("1", drift.BrokerQty);
        Assert.Equal("1", drift.Drift);
        Assert.Equal("Review", drift.SuggestedAction);
        Assert.Equal("None", broker.Session.Reconcile(new BrokerPositionSnapshot { Symbol = "SYM", Qty = "0" }).SuggestedAction);
        var fractional = broker.Session.Reconcile(new BrokerPositionSnapshot { Symbol = "SYM", Qty = "1.5" });
        Assert.Equal("Review", fractional.SuggestedAction);
        Assert.Equal("1.5", fractional.BrokerQty);
        Assert.Equal("1.5", fractional.Drift);
        var unread = broker.Session.Reconcile(new BrokerPositionSnapshot { Symbol = "SYM", Qty = "not-a-number" });
        Assert.Equal("Review", unread.SuggestedAction);
        Assert.Equal("0", unread.BrokerQty);
        broker.Session.OnFill(new FillReport
        {
            IntentId = stop.IntentId,
            Price = "91",
            Qty = "0.25",
            Time = "2024-06-03T11:00:01+00:00"
        });
        Assert.Equal(qty, broker.Session.Position.Qty);
        var flat = schema.Check(JsonSerializer.Serialize(broker.Session.Position, LiveJson.Options), "#/$defs/position");
        Assert.Null(flat);
        Assert.Equal("Flat", broker.Session.Position.MarketPosition);
        Assert.Empty(broker.Session.Position.OpenEntries);
    }

    [Fact]
    public void Tick_mode_rebuilds_the_bar_and_fills_a_local_stop_intrabar()
    {
        var cfg = LiveConfig.FromInstrument(Unit, false, "Tick", "Local");
        cfg = WithInterval(cfg, "1");
        TickArm? probe = null;
        var live = new LiveSession(c => probe = new TickArm(c));
        live.Initialize(cfg);
        var intents = new List<LiveIntent>();
        intents.AddRange(Tick(live, "2024-06-03T09:00:00+00:00", 100));
        intents.AddRange(Tick(live, "2024-06-03T09:00:10+00:00", 110));
        Assert.Equal(1, probe!.PlainNow);
        Assert.Equal(2, probe.PersistNow);
        intents.AddRange(Tick(live, "2024-06-03T09:00:20+00:00", 90));
        Assert.Equal(100, probe.SeenOpen);
        Assert.Equal(110, probe.SeenHigh);
        Assert.Equal(90, probe.SeenLow);
        Assert.Equal(90, probe.SeenClose);
        Assert.Equal(1, probe.PlainNow);
        Assert.Equal(3, probe.PersistNow);
        intents.AddRange(Tick(live, "2024-06-03T09:01:00+00:00", 100));
        Assert.Equal("1", live.Position.Qty);
        Assert.Equal("Long", live.Position.MarketPosition);
        Assert.Contains("T", live.Position.OpenEntries);
        Assert.Equal("100", live.Position.AvgEntry);
        intents.AddRange(Tick(live, "2024-06-03T09:01:30+00:00", 80));
        intents.AddRange(live.Complete());
        var trade = Assert.Single(live.Result().Trades);
        Assert.Equal(100, trade.EntryPrice);
        Assert.Equal(95, trade.ExitPrice);
        Assert.Equal("Stop Loss", trade.ExitSignal);
        var stop = Assert.Single(intents.OfType<OrderIntent>(), o => o.OrderName == "Stop Loss");
        Assert.Equal("Market", stop.OrderType);
        Assert.Equal("Intrabar", stop.Timing);
        Assert.Equal("Local", stop.StopMode);
        Assert.Contains(intents.OfType<OrderIntent>(), o => o.OrderName == "T" && o.Timing == "NextBarOpen");

        var schema = new SchemaCheck(File.ReadAllText(RepoFile("schemas/live-interface.v1.json")));
        foreach (var intent in intents)
            Assert.Null(schema.Check(LiveSession.FormatIntent(intent), intent is CancelIntent ? "#/$defs/cancelIntent" : "#/$defs/orderIntent"));

        var again = new LiveSession(c => new TickArm(c));
        again.Initialize(cfg);
        again.OnTick("Data1", new LiveTick { Time = "2024-06-03T09:00:00+00:00", Price = "100", Volume = "1" });
        again.OnTick("Data1", new LiveTick { Time = "2024-06-03T09:00:10+00:00", Price = "110", Volume = "0" });
        var blob = again.SaveState();
        var restored = new LiveSession(c => new TickArm(c));
        restored.RestoreState(blob);
        restored.OnTick("Data1", new LiveTick { Time = "2024-06-03T09:00:20+00:00", Price = "90", Volume = "0" });
        restored.OnTick("Data1", new LiveTick { Time = "2024-06-03T09:01:00+00:00", Price = "100", Volume = "1" });
        restored.OnTick("Data1", new LiveTick { Time = "2024-06-03T09:01:30+00:00", Price = "80", Volume = "0" });
        restored.Complete();
        AssertTrades(live.Result(), restored.Result());
    }

    [Fact]
    public void Tick_mode_data2_close_recalculates_the_forming_bar()
    {
        var inst = new Instrument { TickSize = 1, PointValue = 1, RecalculateOnData2Close = true };
        var cfg = LiveConfig.FromInstrument(inst, true, "Tick");
        cfg = WithInterval(cfg, "1");
        PersistProbe? probe = null;
        var live = new LiveSession(c => probe = new PersistProbe(c));
        live.Initialize(cfg);
        live.OnBar("Data1", new LiveBar
        {
            Time = "2024-06-03T08:00:00+00:00",
            Open = "10", High = "10", Low = "10", Close = "10", Volume = "1"
        });
        live.OnTick("Data1", new LiveTick { Time = "2024-06-03T09:00:00+00:00", Price = "10", Volume = "1" });
        live.OnBar("Data2", new LiveBar
        {
            Time = "2024-06-03T09:00:30+00:00",
            Open = "10", High = "10", Low = "10", Close = "20", Volume = "1"
        });
        Assert.NotNull(probe);
        Assert.True(probe!.SawRecalc);
        Assert.Equal(1, probe.PersistAtSecondPass);
        Assert.Equal(0, probe.PlainAtSecondPass);
    }

    [Fact]
    public void Stop_mode_map_overrides_the_named_order_only()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 10, 0, 0), 100, 110, 100, 108, 1),
            new Bar(new DateTime(2024, 6, 3, 11, 0, 0), 108, 109, 90, 91, 1)
        };
        var cfg = LiveConfig.FromInstrument(Unit, false, stopMode: "Local");
        cfg = new LiveConfig
        {
            StrategyId = cfg.StrategyId,
            Symbols = cfg.Symbols,
            Series = cfg.Series,
            Mode = cfg.Mode,
            MaxBarsBack = cfg.MaxBarsBack,
            PointValue = cfg.PointValue,
            SessionTemplateId = cfg.SessionTemplateId,
            StopMode = "Local",
            TimeOffset = cfg.TimeOffset,
            TickSize = cfg.TickSize,
            CommissionPerFill = cfg.CommissionPerFill,
            PriceScale = cfg.PriceScale,
            MinMove = cfg.MinMove,
            MinBarsBack = cfg.MinBarsBack,
            SpecifiedMaxBarsBack = cfg.SpecifiedMaxBarsBack,
            MaxEntriesPerDirection = cfg.MaxEntriesPerDirection,
            RecalculateOnData2Close = cfg.RecalculateOnData2Close,
            StopModes = new Dictionary<string, string> { ["Stop Loss"] = "Broker" },
            InitialCapital = "100000",
            MarginLong = "10",
            MarginShort = "10"
        };
        var live = new LiveSession(ctx => new ArmedLong(ctx));
        live.Initialize(cfg);
        var intents = new List<LiveIntent>();
        foreach (var bar in bars)
            intents.AddRange(live.OnBar("Data1", LiveBar.From(bar, "+00:00")));
        intents.AddRange(live.Complete());
        Assert.Contains(intents.OfType<OrderIntent>(), o => o.OrderName == "B" && o.StopMode == "Local" && o.Qty == "1");
        Assert.Contains(intents.OfType<OrderIntent>(), o => o.OrderName == "Stop Loss" && o.OrderType == "Stop" && o.StopMode == "Broker");
        Assert.All(intents.OfType<OrderIntent>(), o =>
        {
            if (o.OrderType != "Limit") Assert.Equal("0", o.Price);
            if (o.OrderType != "Stop") Assert.Equal("0", o.StopPrice);
            Assert.Equal("", o.FromEntry);
            Assert.Equal("", o.OcoGroup);
        });
        var stop = intents.OfType<OrderIntent>().First(o => o.OrderType == "Stop");
        Assert.Equal("0", stop.Price);
        Assert.Equal("95", stop.StopPrice);
        using var state = JsonDocument.Parse(live.SaveState());
        Assert.Equal("pl2cs", state.RootElement.GetProperty("engine").GetString());
        Assert.Equal("100000", state.RootElement.GetProperty("config").GetProperty("initialCapital").GetString());
        var schema = new SchemaCheck(File.ReadAllText(RepoFile("schemas/live-interface.v1.json")));
        Assert.Null(schema.Check(live.SaveState(), "#/$defs/state"));
        Assert.Null(schema.Check(LiveSession.FormatIntent(stop), "#/$defs/orderIntent"));
    }

    [Fact]
    public void Timezone_sets_the_offset_and_an_unknown_zone_uses_timeOffset()
    {
        var wall = new DateTime(2024, 6, 3, 9, 0, 0);
        Assert.Equal("2024-06-03T09:00:00+08:00", LiveClock.Format(wall, "+00:00", "Asia/Taipei"));
        Assert.Equal("2024-06-03T09:00:00-04:00", LiveClock.Format(wall, "+00:00", "America/New_York"));
        Assert.Equal("2024-06-03T09:00:00+00:00", LiveClock.Format(wall, "+00:00"));
        Assert.Equal("2024-06-03T09:00:00+00:00", LiveClock.Format(wall, "+00:00", "Not/AZone"));
    }

    [Fact]
    public void Intent_ids_are_deterministic()
    {
        var bars = Wave(12);
        var a = Feed(ctx => new CrossBars(ctx), Unit, bars);
        var b = Feed(ctx => new CrossBars(ctx), Unit, bars);
        Assert.Equal(a.Intents.Select(LiveSession.FormatIntent), b.Intents.Select(LiveSession.FormatIntent));
        Assert.All(a.Intents.OfType<OrderIntent>(), o => Assert.StartsWith("strategy:", o.IntentId));
    }

    private static void AssertSamePaths(Func<StrategyContext, StrategyBase> factory, Instrument inst, IReadOnlyList<Bar> d1, IReadOnlyList<Bar>? d2)
    {
        var ctx = new StrategyContext(inst, d1.ToList(), d2?.ToList());
        ctx.Run(factory(ctx));
        var direct = ctx.Result();
        var batch = BacktestEngine.Run(factory, inst, d1, d2);
        AssertTrades(direct, batch);
        var live = Feed(factory, inst, d1, d2);
        AssertTrades(batch, live.Result);
        Assert.NotEmpty(batch.Trades.Concat(batch.OpenTrade == null ? [] : new[] { batch.OpenTrade }));
    }

    private static Fed Feed(Func<StrategyContext, StrategyBase> factory, Instrument inst, IReadOnlyList<Bar> d1, IReadOnlyList<Bar>? d2 = null, string stopMode = "Local")
    {
        var live = new LiveSession(factory);
        live.Initialize(LiveConfig.FromInstrument(inst, d2 is { Count: > 0 }, stopMode: stopMode));
        var intents = new List<LiveIntent>();
        foreach (var (stream, bar) in Merge(d1, d2))
            intents.AddRange(live.OnBar(stream == 1 ? "Data1" : "Data2", LiveBar.From(bar, "+00:00")));
        intents.AddRange(live.Complete());
        return new Fed(live, live.Result(), intents);
    }

    private readonly record struct Fed(LiveSession Session, BacktestResult Result, List<LiveIntent> Intents);

    private static void AssertTrades(BacktestResult expected, BacktestResult actual)
    {
        Assert.Equal(Signature(expected), Signature(actual));
    }

    private static string Signature(BacktestResult result)
    {
        var lines = result.Trades.Select(t =>
            $"{t.EntrySignal}|{t.EntryTime:o}|{t.EntryPrice}|{t.Quantity}|{t.ExitSignal}|{t.ExitTime:o}|{t.ExitPrice}|{t.Profit}|{t.Direction}");
        var open = result.OpenTrade == null
            ? ""
            : $"OPEN|{result.OpenTrade.EntrySignal}|{result.OpenTrade.EntryTime:o}|{result.OpenTrade.EntryPrice}|{result.OpenTrade.Quantity}|{result.OpenTrade.Direction}";
        return string.Join(";", lines) + "#" + open;
    }

    private static IEnumerable<(int Stream, Bar Bar)> Merge(IReadOnlyList<Bar> d1, IReadOnlyList<Bar>? d2)
    {
        var rows = new List<(DateTime Time, int Stream, Bar Bar)>();
        foreach (var b in d1) rows.Add((b.Time, 1, b));
        if (d2 != null)
            foreach (var b in d2) rows.Add((b.Time, 2, b));
        rows.Sort((a, b) =>
        {
            int c = a.Time.CompareTo(b.Time);
            return c != 0 ? c : b.Stream.CompareTo(a.Stream);
        });
        return rows.Select(r => (r.Stream, r.Bar));
    }

    private static List<Bar> Wave(int n)
    {
        var t = new DateTime(2024, 6, 3, 9, 0, 0);
        var list = new List<Bar>();
        double c = 100;
        for (int i = 0; i < n; i++)
        {
            double o = c;
            double cl = c + (i % 2 == 0 ? 2 : -3);
            list.Add(new Bar(t.AddMinutes(5 * i), o, Math.Max(o, cl) + 1, Math.Min(o, cl) - 1, cl, 1));
            c = cl;
        }
        return list;
    }

    private static IReadOnlyList<LiveIntent> Tick(LiveSession live, string time, double price) =>
        live.OnTick("Data1", new LiveTick { Time = time, Price = LiveJson.Dec(price), Volume = "1" });

    private static LiveConfig WithInterval(LiveConfig cfg, string interval) => new()
    {
        StrategyId = cfg.StrategyId,
        Symbols = cfg.Symbols,
        Series = cfg.Series.Select(s => new SeriesSpec(s.Id, interval, s.Symbol)).ToList(),
        Mode = cfg.Mode,
        MaxBarsBack = cfg.MaxBarsBack,
        PointValue = cfg.PointValue,
        SessionTemplateId = cfg.SessionTemplateId,
        StopMode = cfg.StopMode,
        TimeOffset = cfg.TimeOffset,
        TickSize = cfg.TickSize,
        CommissionPerFill = cfg.CommissionPerFill,
        PriceScale = cfg.PriceScale,
        MinMove = cfg.MinMove,
        MinBarsBack = cfg.MinBarsBack,
        SpecifiedMaxBarsBack = cfg.SpecifiedMaxBarsBack,
        MaxEntriesPerDirection = cfg.MaxEntriesPerDirection,
        RecalculateOnData2Close = cfg.RecalculateOnData2Close,
        StopModes = cfg.StopModes,
        Timezone = cfg.Timezone,
        InitialCapital = cfg.InitialCapital,
        MarginLong = cfg.MarginLong,
        MarginShort = cfg.MarginShort
    };

    private static Func<StrategyContext, StrategyBase> Compile(string source, string name)
    {
        var compiled = new RoslynPowerLanguageCompiler().Compile(source, new CompileRequest { ClassName = name });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        return compiled.Factory;
    }

    private static string RepoFile(string relative)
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

    private sealed class SellStop(StrategyContext ctx, double stop) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (MarketPosition == 0)
                Submit(OrderSide.SellShort, "S", 1, OrderWhen.NextBar, OrderPriceKind.Stop, stop);
        }
    }

    private sealed class CoverStop(StrategyContext ctx, double px) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (Ctx.BarIndex == 0)
                Submit(OrderSide.SellShort, "S", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            else if (MarketPosition < 0)
                Submit(OrderSide.BuyToCover, "STP", 1, OrderWhen.NextBar, OrderPriceKind.Stop, px);
        }
    }

    private sealed class BuyStopThenLoss(StrategyContext ctx, double stop, double points) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (MarketPosition == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Stop, stop);
            if (MarketPosition > 0)
                SetStopLoss(points * Ctx.PointValue);
        }
    }

    private sealed class TwoBuyStops(StrategyContext ctx) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (Ctx.BarIndex == 0)
            {
                Submit(OrderSide.Buy, "L2", 1, OrderWhen.NextBar, OrderPriceKind.Stop, 110);
                Submit(OrderSide.Buy, "L5", 1, OrderWhen.NextBar, OrderPriceKind.Stop, 112);
            }
            if (MarketPosition > 0)
                SetStopLoss(20 * Ctx.PointValue);
        }
    }

    private sealed class LongThenTarget(StrategyContext ctx) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (MarketPosition == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0)
                SetProfitTarget(10 * Ctx.PointValue);
        }
    }

    private sealed class LongThenFixedTarget(StrategyContext ctx, double amount) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (MarketPosition == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0)
                SetProfitTarget(amount);
        }
    }

    private sealed class LongThenOpenProfit(StrategyContext ctx) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (MarketPosition == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0)
                SetProfitTarget(OpenPositionProfit);
        }
    }

    private sealed class LongThenStop(StrategyContext ctx) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (Ctx.BarIndex == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (Ctx.BarIndex == 1)
                SetStopLoss(3.5 * 200);
        }
    }

    private sealed class TwoLongs(StrategyContext ctx) : StrategyBase(ctx)
    {
        private NumVar? _q;
        public override void OnBar()
        {
            _q ??= Define("q", 1);
            _q.Value = PositionProfit(1) > 0 ? 2 : 1;
            if (MarketPosition == 0 && Ctx.BarIndex == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0 && Ctx.BarIndex == 2)
                Submit(OrderSide.Sell, "S", 1, OrderWhen.ThisBarOnClose, OrderPriceKind.Market, 0);
            if (MarketPosition == 0 && Ctx.BarIndex == 3)
                Submit(OrderSide.Buy, "B2", _q.Value, OrderWhen.NextBar, OrderPriceKind.Market, 0);
        }
    }

    private sealed class RoundTurn(StrategyContext ctx) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (Ctx.BarIndex == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0 && Ctx.BarIndex == 2)
                Submit(OrderSide.Sell, "S", 1, OrderWhen.ThisBarOnClose, OrderPriceKind.Market, 0);
        }
    }

    private sealed class Data2Buy(StrategyContext ctx) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (MarketPosition == 0 && CloseOf(2, 0) > Close)
                Submit(OrderSide.Buy, "D", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0 && Close < Open)
                Submit(OrderSide.Sell, "X", 1, OrderWhen.ThisBarOnClose, OrderPriceKind.Market, 0);
        }
    }

    private sealed class CrossBars(StrategyContext ctx) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (Close > CloseAgo(1) && (Ctx.BarIndex == 0 || CloseAgo(1) <= CloseAgo(2)))
                Submit(OrderSide.Buy, "Go", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0 && Close < Open)
                Submit(OrderSide.Sell, "Out", 1, OrderWhen.ThisBarOnClose, OrderPriceKind.Market, 0);
        }
    }

    private sealed class ArmedLong(StrategyContext ctx) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (MarketPosition == 0 && Ctx.BarIndex == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0)
                SetStopLoss(5 * Ctx.PointValue);
        }
    }

    private sealed class TickArm(StrategyContext ctx) : StrategyBase(ctx)
    {
        private NumVar? _arm, _plain, _persist;
        public int PlainNow, PersistNow;
        public double SeenOpen, SeenHigh, SeenLow, SeenClose;
        public override void OnBar()
        {
            _arm ??= Define("arm", 0, true);
            _plain ??= Define("plain", 0, false);
            _persist ??= Define("persist", 0, true);
            _plain.Value += 1;
            _persist.Value += 1;
            PlainNow = (int)_plain.Value;
            PersistNow = (int)_persist.Value;
            SeenOpen = Open;
            SeenHigh = High;
            SeenLow = Low;
            SeenClose = Close;
            if (Close > Open) _arm.Value = 1;
            if (MarketPosition == 0 && _arm.Value == 1)
                Submit(OrderSide.Buy, "T", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0)
                SetStopLoss(5 * Ctx.PointValue);
        }
    }

    private sealed class PersistProbe(StrategyContext ctx) : StrategyBase(ctx)
    {
        private NumVar? _p, _i;
        private int _bar = -1, _pass;
        public bool SawRecalc;
        public double PersistAtSecondPass, PlainAtSecondPass;
        public override void OnBar()
        {
            _p ??= Define("p", 0, false);
            _i ??= Define("i", 0, true);
            if (Ctx.BarIndex != _bar) { _bar = Ctx.BarIndex; _pass = 0; }
            _pass++;
            if (Ctx.BarIndex == 1 && _pass == 1)
            {
                _p.Value = 5;
                _i.Value = 1;
            }
            else if (Ctx.BarIndex == 1 && _pass >= 2)
            {
                SawRecalc = true;
                PersistAtSecondPass = _i.Value;
                PlainAtSecondPass = _p.Value;
            }
        }
    }
}

file sealed class SchemaCheck
{
    private readonly JsonDocument _doc;
    public SchemaCheck(string json) => _doc = JsonDocument.Parse(json);

    public string? Check(string instanceJson, string pointer)
    {
        using var inst = JsonDocument.Parse(instanceJson);
        return Visit(Resolve(pointer), inst.RootElement, "$");
    }

    private JsonElement Resolve(string pointer)
    {
        var cur = _doc.RootElement;
        foreach (var part in pointer.TrimStart('#').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = Uri.UnescapeDataString(part);
            if (!cur.TryGetProperty(name, out cur))
                throw new InvalidOperationException($"Schema pointer {pointer} is missing.");
        }
        if (cur.TryGetProperty("$ref", out var r) && r.ValueKind == JsonValueKind.String && cur.EnumerateObject().Count() == 1)
            return Resolve(r.GetString()!);
        return cur;
    }

    private string? Visit(JsonElement schema, JsonElement value, string path)
    {
        if (schema.TryGetProperty("$ref", out var r) && r.ValueKind == JsonValueKind.String)
        {
            var err = Visit(Resolve(r.GetString()!), value, path);
            if (err != null) return err;
        }
        if (schema.TryGetProperty("oneOf", out var oneOf))
        {
            int ok = 0;
            foreach (var branch in oneOf.EnumerateArray())
                if (Visit(branch, value, path) == null) ok++;
            if (ok != 1) return $"{path} matched {ok} oneOf branches";
        }
        if (schema.TryGetProperty("type", out var typeEl))
        {
            var types = typeEl.ValueKind == JsonValueKind.Array
                ? typeEl.EnumerateArray().Select(t => t.GetString()!).ToArray()
                : new[] { typeEl.GetString()! };
            if (!types.Any(t => TypeOk(t, value)))
                return $"{path} type is {value.ValueKind}, expected {string.Join("|", types)}";
        }
        if (schema.TryGetProperty("const", out var c) && !Same(c, value))
            return $"{path} const {c.GetRawText()} != {value.GetRawText()}";
        if (schema.TryGetProperty("enum", out var en) && !en.EnumerateArray().Any(e => Same(e, value)))
            return $"{path} value {value.GetRawText()} is not in the enum";
        if (schema.TryGetProperty("pattern", out var pat) && value.ValueKind == JsonValueKind.String)
        {
            if (!Regex.IsMatch(value.GetString()!, pat.GetString()!, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                return $"{path} value '{value.GetString()}' does not match {pat.GetString()}";
        }
        if (schema.TryGetProperty("minLength", out var minL) && value.ValueKind == JsonValueKind.String && value.GetString()!.Length < minL.GetInt32())
            return $"{path} is shorter than {minL.GetInt32()}";
        if (schema.TryGetProperty("minimum", out var min) && value.ValueKind == JsonValueKind.Number && value.GetDouble() < min.GetDouble())
            return $"{path} is below {min.GetDouble()}";
        if (schema.TryGetProperty("minItems", out var minI) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() < minI.GetInt32())
            return $"{path} has fewer than {minI.GetInt32()} items";
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var req))
            {
                foreach (var name in req.EnumerateArray())
                    if (!value.TryGetProperty(name.GetString()!, out _))
                        return $"{path} is missing {name.GetString()}";
            }
            if (schema.TryGetProperty("properties", out var props))
            {
                foreach (var prop in value.EnumerateObject())
                {
                    if (props.TryGetProperty(prop.Name, out var child))
                    {
                        var err = Visit(child, prop.Value, path + "." + prop.Name);
                        if (err != null) return err;
                    }
                    else if (schema.TryGetProperty("additionalProperties", out var extra))
                    {
                        if (extra.ValueKind == JsonValueKind.False)
                            return $"{path} has unexpected property {prop.Name}";
                        if (extra.ValueKind == JsonValueKind.Object)
                        {
                            var err = Visit(extra, prop.Value, path + "." + prop.Name);
                            if (err != null) return err;
                        }
                    }
                }
            }
        }
        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items))
        {
            int i = 0;
            foreach (var el in value.EnumerateArray())
            {
                var err = Visit(items, el, path + "[" + i + "]");
                if (err != null) return err;
                i++;
            }
        }
        return null;
    }

    private static bool TypeOk(string type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && Regex.IsMatch(value.GetRawText(), "^-?[0-9]+$"),
        _ => false
    };

    private static bool Same(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind) return false;
        return a.ValueKind switch
        {
            JsonValueKind.String => a.GetString() == b.GetString(),
            JsonValueKind.Number => a.GetDouble() == b.GetDouble(),
            JsonValueKind.True or JsonValueKind.False => a.GetBoolean() == b.GetBoolean(),
            JsonValueKind.Null => true,
            _ => a.GetRawText() == b.GetRawText()
        };
    }
}
