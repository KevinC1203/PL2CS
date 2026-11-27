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
    public void Stop_loss_lives_only_for_the_next_bar()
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
        var bars = new[]
        {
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
