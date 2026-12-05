using PL2CS.Runtime;

namespace PL2CS.Tests;

public class LiveFillTests
{
    [Fact]
    public void Broker_fill_of_a_working_limit_sets_position_entry_price_and_bar()
    {
        var compiled = new RoslynPowerLanguageCompiler().Compile(
            "buy(\"L\") 1 contracts next bar at 1 limit;");
        Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics.Select(item => item.Message)));
        var session = Session(compiled, "Broker");
        OrderIntent? limit = null;
        var seen = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            foreach (var intent in session.OnBar("Data1", Bar(i, 100)))
            {
                seen.Add(LiveSession.FormatIntent(intent));
                if (intent is OrderIntent order && order.Action == "Buy")
                    limit = order;
            }

            if (limit != null && session.Position.MarketPosition == "Flat")
                break;
        }

        Assert.True(limit != null, "SEEN " + string.Join(" || ", seen));
        Assert.Equal("Flat", session.Position.MarketPosition);
        session.OnFill(new FillReport
        {
            IntentId = limit!.IntentId,
            Price = "100",
            Qty = "1",
            Time = "2024-10-29T09:03:00+08:00",
        });
        Assert.Equal("Long", session.Position.MarketPosition);
        Assert.Equal("1", session.Position.Qty);
        Assert.Equal("100", session.Position.AvgEntry);
        var open = session.Result().OpenTrade;
        Assert.NotNull(open);
        Assert.Equal(100, open!.EntryPrice);
        Assert.Equal("L", open.EntrySignal);

        session.OnFill(new FillReport
        {
            IntentId = limit.IntentId,
            Price = "90",
            Qty = "1",
            Time = "2024-10-29T09:04:00+08:00",
        });
        Assert.Equal("1", session.Position.Qty);
        Assert.Equal("100", session.Position.AvgEntry);
    }

    [Fact]
    public void Fractional_fill_and_a_repeated_market_fill_do_not_change_the_book()
    {
        var compiled = new RoslynPowerLanguageCompiler().Compile(
            "if currentbar = 1 then buy(\"M\") 1 contracts next bar at market;");
        Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics.Select(item => item.Message)));
        var session = Session(compiled);
        OrderIntent? market = null;
        for (var i = 0; i < 4 && session.Position.MarketPosition != "Long"; i++)
        {
            foreach (var intent in session.OnBar("Data1", Bar(i, 100)))
            {
                if (intent is OrderIntent order && order.Action == "Buy")
                    market = order;
            }
        }

        Assert.Equal("Long", session.Position.MarketPosition);
        Assert.NotNull(market);
        var entry = session.Position.AvgEntry;
        session.OnFill(new FillReport { IntentId = market!.IntentId, Price = "50", Qty = "1", Time = "2024-10-29T09:03:00+08:00" });
        Assert.Equal("1", session.Position.Qty);
        Assert.Equal(entry, session.Position.AvgEntry);
        session.OnFill(new FillReport { IntentId = market.IntentId, Price = "50", Qty = "0.5", Time = "2024-10-29T09:04:00+08:00" });
        Assert.Equal("1", session.Position.Qty);
    }

    private static LiveSession Session(CompiledStrategy compiled, string stopMode = "Local")
    {
        var session = new LiveSession(compiled.Factory);
        session.Initialize(new LiveConfig
        {
            StrategyId = "fill",
            Symbols = ["TX"],
            Series = [new SeriesSpec("Data1", "1", "TX")],
            Mode = "BarClose",
            PointValue = "200",
            SessionTemplateId = "calendar-day",
            StopMode = stopMode,
            TickSize = "1",
            PriceScale = "1",
            MinMove = "1",
            MinBarsBack = 0,
            SpecifiedMaxBarsBack = 1,
            MaxEntriesPerDirection = 1,
        });
        return session;
    }

    private static LiveBar Bar(int minute, double price) => new()
    {
        Time = $"2024-10-29T09:{minute:00}:00+08:00",
        Open = price.ToString(System.Globalization.CultureInfo.InvariantCulture),
        High = (price + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        Low = (price - 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        Close = price.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Volume = "1",
    };
}
