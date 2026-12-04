using PL2CS.Runtime;

namespace PL2CS.Tests;

public class RuntimeTests
{
    private static readonly Instrument Tx = new() { TickSize = 1, PointValue = 200, MaxEntriesPerDirection = 1 };

    [Theory]
    [InlineData(23332.984210526316, 23332)]
    [InlineData(23254.994736842105, 23255)]
    [InlineData(21619.98947368421, 21619)]
    [InlineData(23098.6, 23098)]
    public void Sell_stop_rounding_matches_the_tx_cases(double raw, double expected)
    {
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), raw + 80, raw + 100, raw + 40, raw + 60, 1),
            new Bar(new DateTime(2024, 6, 3, 9, 5, 0), raw + 50, raw + 55, raw - 10, raw + 5, 1),
        };
        var result = BacktestEngine.Run(ctx => new SellAtStop(ctx, raw), Tx, bars);
        Assert.Single(result.Trades.Count == 0 ? new[] { result.OpenTrade! } : result.Trades.Cast<Trade?>().Append(result.OpenTrade).Where(t => t != null)!);
        var entry = result.Trades.Count > 0 ? result.Trades[0].EntryPrice : result.OpenTrade!.EntryPrice;
        Assert.Equal(expected, entry);
    }

    [Fact]
    public void Buy_stop_rounds_away_from_the_market()
    {
        double raw = 23332 * 1.009;
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 23340, 23340, 23300, 23320, 1),
            new Bar(new DateTime(2024, 6, 3, 9, 5, 0), 23320, 23330, 23310, 23320, 1),
            new Bar(new DateTime(2024, 6, 3, 9, 10, 0), 23320, 23600, 23310, 23500, 1),
        };
        var result = BacktestEngine.Run(ctx => new CoverAt(ctx, raw), Tx, bars);
        Assert.Equal(23542, Assert.Single(result.Trades).ExitPrice);
    }

    [Fact]
    public void Month_is_the_integer_pair_inside_an_easylanguage_date()
    {
        var ctx = new StrategyContext(Tx, new[] { new Bar(new DateTime(2026, 7, 8, 9, 0, 0), 1, 1, 1, 1, 1) }, null);
        Assert.Equal(7, ctx.Month(StrategyContext.ElDate(new DateTime(2026, 7, 8))));
        Assert.Equal(7, ctx.Month(StrategyContext.ElDate(new DateTime(2026, 7, 31))));
        Assert.Equal(12, ctx.Month(StrategyContext.ElDate(new DateTime(2025, 12, 1))));
        Assert.Equal(1, ctx.Month(StrategyContext.ElDate(new DateTime(2026, 1, 9))));
    }

    [Fact]
    public void Stop_loss_can_exit_on_the_entry_bar_after_the_fill()
    {
        // Open is closer to the low, so the path is Open → Low → High → Close.
        // The buy stop fills at 120 on the way up, after the low of 90. The 10-point
        // stop sits at 110, which the path reaches only on the way back down.
        var bars = new[]
        {
            new Bar(new DateTime(2026, 7, 27, 9, 27, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2026, 7, 27, 9, 41, 0), 100, 130, 90, 100, 1),
        };
        var hit = BacktestEngine.Run(ctx => new BuyStopThenLoss(ctx, 120, 10), Tx, bars);
        var trade = Assert.Single(hit.Trades);
        Assert.Equal(bars[1].Time, trade.EntryTime);
        Assert.Equal(120, trade.EntryPrice);
        Assert.Equal("Stop Loss", trade.ExitSignal);
        Assert.Equal(bars[1].Time, trade.ExitTime);
        Assert.Equal(110, trade.ExitPrice);

        // Same entry, but the close stays above the stop. The pre-entry low of 90 must not stop the trade out.
        var held = new[]
        {
            bars[0],
            new Bar(bars[1].Time, 100, 130, 90, 125, 1),
        };
        var open = BacktestEngine.Run(ctx => new BuyStopThenLoss(ctx, 120, 10), Tx, held);
        Assert.Empty(open.Trades);
        Assert.Equal(120, open.OpenTrade!.EntryPrice);
    }

    [Fact]
    public void A_higher_entry_stop_fills_after_the_same_bar_stop_loss()
    {
        // Open is closer to the high, so the path is Open → High → Low → Close.
        // 110 fills on the way up and is stopped at 90 on the way down. 112 is still
        // working and fills as price returns to the close.
        var bars = new[]
        {
            new Bar(new DateTime(2026, 7, 31, 9, 45, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2026, 7, 31, 10, 45, 0), 100, 150, 40, 120, 1),
        };
        var result = BacktestEngine.Run(ctx => new TwoBuyStops(ctx), Tx, bars);
        var closed = Assert.Single(result.Trades);
        Assert.Equal(110, closed.EntryPrice);
        Assert.Equal(90, closed.ExitPrice);
        Assert.Equal(bars[1].Time, closed.EntryTime);
        Assert.Equal(bars[1].Time, closed.ExitTime);
        Assert.NotNull(result.OpenTrade);
        Assert.Equal(112, result.OpenTrade!.EntryPrice);
        Assert.Equal("L5", result.OpenTrade.EntrySignal);
    }

    [Fact]
    public void Non_positive_profit_target_places_no_order()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2026, 9, 30, 12, 45, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2026, 9, 30, 13, 0, 0), 100, 130, 100, 120, 1),
            new Bar(new DateTime(2026, 9, 30, 13, 15, 0), 120, 140, 110, 135, 1),
        };
        foreach (var amount in new[] { 0.0, -1 })
        {
            var flat = BacktestEngine.Run(ctx => new LongThenFixedTarget(ctx, amount), Tx, bars);
            Assert.Empty(flat.Trades);
            Assert.NotNull(flat.OpenTrade);
        }
    }

    [Fact]
    public void Open_position_profit_subtracts_one_entry_commission_per_contract()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2026, 9, 30, 12, 45, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2026, 9, 30, 13, 0, 0), 100, 110, 100, 110, 1),
            new Bar(new DateTime(2026, 9, 30, 13, 15, 0), 106, 120, 106, 115, 1),
        };
        var charged = new Instrument { TickSize = 1, PointValue = 200, CommissionPerFill = 625 };
        var withFee = BacktestEngine.Run(ctx => new LongThenOpenProfitTarget(ctx), charged, bars);
        var feeTrade = Assert.Single(withFee.Trades);
        // Gross mark is 10 points. One 625 commission leaves 1,375, which is 6.875 points and rounds up to 107.
        Assert.Equal("Profit Target", feeTrade.ExitSignal);
        Assert.Equal(107, feeTrade.ExitPrice);

        var plain = BacktestEngine.Run(ctx => new LongThenOpenProfitTarget(ctx), Tx, bars);
        var plainTrade = Assert.Single(plain.Trades);
        Assert.Equal(110, plainTrade.ExitPrice);
    }

    [Fact]
    public void Profit_target_is_armed_for_the_next_bar()
    {
        // The entry bar trades through 110. The target is marked from this bar's script,
        // so it works on the following bar rather than retroactively on the entry bar.
        var bars = new[]
        {
            new Bar(new DateTime(2026, 9, 30, 12, 45, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2026, 9, 30, 13, 0, 0), 100, 120, 100, 115, 1),
            new Bar(new DateTime(2026, 9, 30, 13, 15, 0), 115, 130, 110, 125, 1),
        };
        var result = BacktestEngine.Run(ctx => new LongThenTarget(ctx), Tx, bars);
        var trade = Assert.Single(result.Trades);
        Assert.Equal(100, trade.EntryPrice);
        Assert.Equal(bars[1].Time, trade.EntryTime);
        Assert.Equal("Profit Target", trade.ExitSignal);
        Assert.Equal(bars[2].Time, trade.ExitTime);
        Assert.Equal(115, trade.ExitPrice);
    }

    [Fact]
    public void Stop_loss_lives_only_for_the_next_bar_when_the_entry_bar_does_not_reach_it()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 100, 101, 99, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 10, 0, 0), 100, 110, 99, 108, 1),
            new Bar(new DateTime(2024, 6, 3, 11, 0, 0), 108, 109, 90, 91, 1),
            new Bar(new DateTime(2024, 6, 3, 12, 0, 0), 91, 92, 80, 81, 1),
        };
        var stopped = BacktestEngine.Run(ctx => new LongThenStop(ctx, arm: true), Tx, bars);
        var trade = Assert.Single(stopped.Trades);
        Assert.Equal("Stop Loss", trade.ExitSignal);
        Assert.Equal(bars[2].Time, trade.ExitTime);

        var held = BacktestEngine.Run(ctx => new LongThenStop(ctx, arm: false), Tx, bars);
        Assert.Empty(held.Trades);
        Assert.NotNull(held.OpenTrade);
    }

    [Fact]
    public void Position_profit_one_is_the_previous_closed_trade()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 10, 0, 0), 100, 101, 99, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 11, 0, 0), 100, 112, 100, 110, 1),
            new Bar(new DateTime(2024, 6, 3, 12, 0, 0), 110, 111, 109, 110, 1),
            new Bar(new DateTime(2024, 6, 3, 13, 0, 0), 110, 111, 109, 110, 1),
        };
        var result = BacktestEngine.Run(ctx => new TwoLongs(ctx), Tx, bars);
        Assert.NotNull(result.OpenTrade);
        Assert.Equal(2, result.OpenTrade!.Quantity);
        Assert.Equal(2000, Assert.Single(result.Trades).Profit);
    }

    [Fact]
    public void Data2_recalc_keeps_intrabarpersist_and_resets_plain_variables()
    {
        var t0 = new DateTime(2024, 6, 3, 9, 0, 0);
        var d1 = new[]
        {
            new Bar(t0, 10, 11, 9, 10, 1),
            new Bar(t0.AddMinutes(14), 10, 12, 10, 11, 1),
        };
        var d2 = new[]
        {
            new Bar(t0.AddMinutes(-30), 10, 10, 10, 10, 1),
            new Bar(t0.AddMinutes(9), 10, 10, 10, 20, 1),
        };
        var ctx = new StrategyContext(new Instrument { RecalculateOnData2Close = true, TickSize = 1, PointValue = 1 }, d1, d2);
        var probe = new PersistProbe(ctx);
        ctx.Run(probe);
        Assert.True(probe.SawRecalc);
        Assert.Equal(1, probe.PersistAtSecondPass);
        Assert.Equal(0, probe.PlainAtSecondPass);
    }

    [Fact]
    public void Round_turn_commission_is_charged_on_both_fills()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 10, 0, 0), 100, 110, 100, 110, 1),
            new Bar(new DateTime(2024, 6, 3, 11, 0, 0), 110, 120, 110, 120, 1),
        };
        var result = BacktestEngine.Run(
            ctx => new RoundTurn(ctx),
            new Instrument { TickSize = 1, PointValue = 200, CommissionPerFill = 625 },
            bars);
        var trade = Assert.Single(result.Trades);
        Assert.Equal((120 - 100) * 200 - 1250, trade.Profit);
    }

    [Fact]
    public void Set_exit_on_close_flattens_on_the_last_bar_of_the_day()
    {
        const string src = """
            if marketposition = 0 then buy("B") next bar at market;
            if marketposition = 1 then setexitonclose;
            """;
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "Eod" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 100, 101, 99, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 13, 0, 0), 100, 108, 100, 105, 1),
            new Bar(new DateTime(2024, 6, 4, 9, 0, 0), 105, 106, 104, 105, 1),
        };
        var result = compiled.Run(new Instrument { TickSize = 1, PointValue = 1 }, bars);
        var trade = Assert.Single(result.Trades);
        Assert.Equal("End of Day Exit", trade.ExitSignal);
        Assert.Equal(bars[1].Time, trade.ExitTime);
        Assert.Equal(105, trade.ExitPrice);
    }

    [Fact]
    public void Specified_max_bars_back_replaces_the_detected_lookback_on_every_series()
    {
        var t0 = new DateTime(2026, 9, 1, 9, 0, 0);
        var d1 = Enumerable.Range(0, 20).Select(i => new Bar(t0.AddMinutes(15 * i), 10, 11, 9, 10, 1)).ToArray();
        var d2 = Enumerable.Range(0, 8).Select(i => new Bar(t0.AddMinutes(56 * i), 10, 11, 9, 10, 1)).ToArray();

        // Detected Data1 lookback is 20 and the floor is 50. The user value 4 wins on Data1.
        var early = new StrategyContext(new Instrument { MinBarsBack = 50, SpecifiedMaxBarsBack = 4, TickSize = 1, PointValue = 1 }, d1, null);
        var one = new FirstBarProbe(early) { Data1Lookback = 20 };
        early.Run(one);
        Assert.Equal(4, one.FirstIndex);
        Assert.Equal(1, one.FirstCurrentBar);

        // The same property is reserved on Data2. Data1 already has 4 bars at index 4,
        // but the aligned Data2 bar is not the 4th until Data1 time reaches the 4th Data2 bar.
        var both = new StrategyContext(new Instrument { MinBarsBack = 50, SpecifiedMaxBarsBack = 4, TickSize = 1, PointValue = 1 }, d1, d2);
        var two = new FirstBarProbe(both) { Data1Lookback = 20, Data2Lookback = 2 };
        both.Run(two);
        // Data2 bar 4 (index 3) is t0+168. The first 15-minute bar at or after that is index 12 (t0+180).
        Assert.Equal(12, two.FirstIndex);
        Assert.True(d1[11].Time < d2[3].Time);

        // With no user value, the floor still wins over a short detected lookback.
        var floor = new StrategyContext(new Instrument { MinBarsBack = 6, TickSize = 1, PointValue = 1 }, d1, null);
        var three = new FirstBarProbe(floor) { Data1Lookback = 2 };
        floor.Run(three);
        Assert.Equal(6, three.FirstIndex);
    }

    [Fact]
    public void XAverage_seeds_from_the_first_price_and_bollinger_uses_population_stddev()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 1, 1, 1, 1, 1),
            new Bar(new DateTime(2024, 6, 3, 9, 5, 0), 2, 2, 2, 2, 1),
            new Bar(new DateTime(2024, 6, 3, 9, 10, 0), 3, 3, 3, 3, 1),
            new Bar(new DateTime(2024, 6, 3, 9, 15, 0), 4, 4, 4, 4, 1),
        };
        var ctx = new StrategyContext(new Instrument { TickSize = 1, PointValue = 1 }, bars, null);
        var probe = new BandProbe(ctx);
        ctx.Run(probe);
        Assert.Equal(3.125, probe.XAvg);
        Assert.Equal(3, probe.Mean);
        double std = Math.Sqrt(2.0 / 3.0);
        Assert.Equal(std, probe.Deviation, 12);
        Assert.Equal(3 - 2 * std, probe.Lower, 12);
    }

    [Fact]
    public void XAverage_seeds_on_the_first_calculated_bar_when_max_bars_back_is_specified()
    {
        var bars = new[]
        {
            new Bar(new DateTime(2024, 6, 3, 9, 0, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 9, 5, 0), 100, 100, 100, 100, 1),
            new Bar(new DateTime(2024, 6, 3, 9, 10, 0), 2, 2, 2, 2, 1),
            new Bar(new DateTime(2024, 6, 3, 9, 15, 0), 4, 4, 4, 4, 1),
        };
        // MaxBarsBack 2: the first calculated bar is index 2, so the seed is 2 (not the 100 of bar 0).
        var ctx = new StrategyContext(new Instrument { TickSize = 1, PointValue = 1, SpecifiedMaxBarsBack = 2 }, bars, null);
        var probe = new BandProbe(ctx);
        ctx.Run(probe);
        Assert.Equal(3.0, probe.XAvg);
    }

    [Fact]
    public void CloseD2_returns_the_prior_calendar_close()
    {
        const string src = """
            vars: y(0);
            if date <> date[1] then
                y = CloseD2(1);
            if y = 11 then
                buy("Y") 1 contracts next bar at market;
            """;
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "CloseD2Demo" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        // The detected MaxBarsBack is 1, so the leading bar is reserved and never seen by the
        // period tracker (as in MultiCharts); Jan 2 is the first calculated day.
        var bars = new[]
        {
            new Bar(new DateTime(2023, 12, 29, 10, 0, 0), 10, 12, 9, 99, 1),
            new Bar(new DateTime(2024, 1, 2, 10, 0, 0), 10, 12, 9, 11, 1),
            new Bar(new DateTime(2024, 1, 3, 10, 0, 0), 11, 14, 10, 13, 1),
            new Bar(new DateTime(2024, 1, 3, 10, 5, 0), 13, 15, 12, 14, 1),
        };
        var result = compiled.Run(new Instrument { TickSize = 1, PointValue = 1 }, bars);
        var entry = result.Trades.FirstOrDefault() ?? result.OpenTrade;
        Assert.NotNull(entry);
        Assert.Equal("Y", entry!.EntrySignal);
        Assert.Equal(13, entry.EntryPrice);
    }

    private sealed class FirstBarProbe(StrategyContext ctx) : StrategyBase(ctx)
    {
        public int Data1Lookback { get; init; }
        public int Data2Lookback { get; init; }
        public override int MaxBarsBack => Data1Lookback;
        public override int MaxBarsBackData2 => Data2Lookback;
        public int FirstIndex { get; private set; } = -1;
        public int FirstCurrentBar { get; private set; }

        public override void OnBar()
        {
            if (FirstIndex >= 0) return;
            FirstIndex = Ctx.BarIndex;
            FirstCurrentBar = Ctx.CurrentBar;
        }
    }

    private sealed class SellAtStop(StrategyContext ctx, double stop) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (MarketPosition == 0)
                Submit(OrderSide.SellShort, "S", 1, OrderWhen.NextBar, OrderPriceKind.Stop, stop);
        }
    }

    private sealed class CoverAt(StrategyContext ctx, double px) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (Ctx.BarIndex == 0)
                Submit(OrderSide.SellShort, "S", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            else if (MarketPosition < 0)
                Submit(OrderSide.BuyToCover, "STP", 1, OrderWhen.NextBar, OrderPriceKind.Stop, px);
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

    private sealed class LongThenOpenProfitTarget(StrategyContext ctx) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (MarketPosition == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0)
                SetProfitTarget(OpenPositionProfit);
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

    private sealed class LongThenStop(StrategyContext ctx, bool arm) : StrategyBase(ctx)
    {
        public override void OnBar()
        {
            if (Ctx.BarIndex == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (arm && Ctx.BarIndex == 1)
                SetStopLoss(3.5 * 200);
        }
    }

    private sealed class TwoLongs(StrategyContext ctx) : StrategyBase(ctx)
    {
        private NumVar Qty => _q ??= Define("q", 1);
        private NumVar? _q;
        public override void OnBar()
        {
            Qty.Value = PositionProfit(1) > 0 ? 2 : 1;
            if (MarketPosition == 0 && Ctx.BarIndex == 0)
                Submit(OrderSide.Buy, "B", 1, OrderWhen.NextBar, OrderPriceKind.Market, 0);
            if (MarketPosition > 0 && Ctx.BarIndex == 2)
                Submit(OrderSide.Sell, "S", 1, OrderWhen.ThisBarOnClose, OrderPriceKind.Market, 0);
            if (MarketPosition == 0 && Ctx.BarIndex == 3)
                Submit(OrderSide.Buy, "B2", Qty.Value, OrderWhen.NextBar, OrderPriceKind.Market, 0);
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

    private sealed class BandProbe(StrategyContext ctx) : StrategyBase(ctx)
    {
        public double XAvg, Mean, Deviation, Lower;
        public override void OnBar()
        {
            if (Ctx.BarIndex != 3) return;
            var close = new SeriesRef(PriceSlot.Close, 1, 0);
            XAvg = XAverage(close, 3);
            Mean = Average(close, 3);
            Deviation = StdDev(close, 3);
            Lower = BollingerBand(close, 3, -2);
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
