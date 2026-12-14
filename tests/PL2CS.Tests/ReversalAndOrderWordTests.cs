using PL2CS.Core;
using PL2CS.Runtime;

namespace PL2CS.Tests;

public class ReversalAndOrderWordTests
{
    private static readonly Instrument Inst = new() { TickSize = 1, PointValue = 1 };

    private static BacktestResult Run(string src, params (double o, double h, double l, double c)[] bars)
    {
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "RevTest" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        var list = bars.Select((b, i) => new Bar(new DateTime(2025, 1, 6, 9, 0, 0).AddMinutes(5 * i), b.o, b.h, b.l, b.c, 1)).ToList();
        return compiled.Run(Inst, list);
    }

    private static string Describe(BacktestResult r) =>
        string.Join(" | ", r.Trades.Select(t => $"{t.EntrySignal}@{t.EntryPrice}->{t.ExitSignal}@{t.ExitPrice}"));

    [Fact]
    public void SellShort_reverses_a_long_position()
    {
        var r = Run("""
            if currentbar = 1 then buy("LE") next bar at market;
            if currentbar = 3 then sellshort("SE") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (102, 103, 101, 102), (104, 105, 103, 104), (104, 105, 103, 104));
        var t = Assert.Single(r.Trades);
        Assert.Equal("LE", t.EntrySignal);
        Assert.Equal("SE", t.ExitSignal);
        Assert.Equal(100, t.EntryPrice);
        Assert.Equal(104, t.ExitPrice);
        Assert.Equal(4, t.Profit);
        Assert.NotNull(r.OpenTrade);
        Assert.Equal("SE", r.OpenTrade!.EntrySignal);
        Assert.Equal(-1, r.OpenTrade.Direction);
        Assert.Equal(104, r.OpenTrade.EntryPrice);
    }

    [Fact]
    public void Buy_reverses_a_short_position()
    {
        var r = Run("""
            if currentbar = 1 then sellshort("SE") next bar at market;
            if currentbar = 3 then buy("LE") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (98, 99, 97, 98), (96, 97, 95, 96), (96, 97, 95, 96));
        var t = Assert.Single(r.Trades);
        Assert.Equal("SE", t.EntrySignal);
        Assert.Equal("LE", t.ExitSignal);
        Assert.Equal(4, t.Profit);
        Assert.Equal(1, r.OpenTrade!.Direction);
        Assert.Equal("LE", r.OpenTrade.EntrySignal);
    }

    [Fact]
    public void Reversal_exit_is_named_after_the_reversing_order_and_charges_commission()
    {
        var compiled = new RoslynPowerLanguageCompiler().Compile("""
            if currentbar = 1 then buy("LE") next bar at market;
            if currentbar = 2 then sell short ("SE") next bar at market;
            """, new CompileRequest { ClassName = "RevComm" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        var bars = new List<Bar>();
        for (int i = 0; i < 4; i++) bars.Add(new Bar(new DateTime(2025, 1, 6, 9, 0, 0).AddMinutes(5 * i), 100, 100, 100, 100, 1));
        var r = compiled.Run(new Instrument { TickSize = 1, PointValue = 200, CommissionPerFill = 40 }, bars);
        var t = Assert.Single(r.Trades);
        Assert.Equal("SE", t.ExitSignal);
        Assert.Equal(-80, t.Profit);
    }

    [Fact]
    public void Same_direction_entry_does_not_pyramid()
    {
        var r = Run("""
            if currentbar = 1 then buy("LE1") next bar at market;
            if currentbar = 3 then buy("LE2") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (102, 103, 101, 102), (104, 105, 103, 104), (104, 105, 103, 104));
        Assert.Empty(r.Trades);
        Assert.Equal("LE1", r.OpenTrade!.EntrySignal);
        Assert.Equal(100, r.OpenTrade.EntryPrice);
    }

    [Fact]
    public void Both_entries_while_flat_fill_in_script_order_buy_then_sellshort()
    {
        // Flat: both entries have the same priority, so script order decides. Buy fills first,
        // then SellShort reverses it: a zero-point long trade, and the strategy ends short.
        var r = Run("""
            if currentbar = 2 then buy("LE") next bar at market;
            if currentbar = 2 then sellshort("SE") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (102, 103, 101, 102), (104, 105, 103, 104));
        var t = Assert.Single(r.Trades);
        Assert.Equal("LE", t.EntrySignal);
        Assert.Equal("SE", t.ExitSignal);
        Assert.Equal(102, t.EntryPrice);
        Assert.Equal(102, t.ExitPrice);
        Assert.Equal(-1, r.OpenTrade!.Direction);
    }

    [Fact]
    public void Both_entries_while_flat_fill_in_script_order_sellshort_then_buy()
    {
        var r = Run("""
            if currentbar = 2 then sellshort("SE") next bar at market;
            if currentbar = 2 then buy("LE") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (102, 103, 101, 102), (104, 105, 103, 104));
        var t = Assert.Single(r.Trades);
        Assert.Equal("SE", t.EntrySignal);
        Assert.Equal("LE", t.ExitSignal);
        Assert.Equal(1, r.OpenTrade!.Direction);
    }

    [Fact]
    public void Both_entries_while_long_reverse_twice_and_end_long()
    {
        // Long: the opposite entry (SellShort, priority 3) goes first and reverses to short;
        // Buy then reverses back to long. Two trades close on that bar.
        var r = Run("""
            if currentbar = 1 then buy("LE0") next bar at market;
            if currentbar = 2 then buy("LE") next bar at market;
            if currentbar = 2 then sellshort("SE") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (102, 103, 101, 102), (104, 105, 103, 104));
        Assert.Equal(2, r.Trades.Count);
        Assert.Equal("LE0", r.Trades[0].EntrySignal);
        Assert.Equal("SE", r.Trades[0].ExitSignal);
        Assert.Equal(2, r.Trades[0].Profit);
        Assert.Equal("SE", r.Trades[1].EntrySignal);
        Assert.Equal("LE", r.Trades[1].ExitSignal);
        Assert.Equal(0, r.Trades[1].Profit);
        Assert.Equal(1, r.OpenTrade!.Direction);
        Assert.Equal("LE", r.OpenTrade.EntrySignal);
    }

    [Fact]
    public void Both_entries_while_short_reverse_twice_and_end_short()
    {
        var r = Run("""
            if currentbar = 1 then sellshort("SE0") next bar at market;
            if currentbar = 2 then sellshort("SE") next bar at market;
            if currentbar = 2 then buy("LE") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (102, 103, 101, 102), (104, 105, 103, 104));
        Assert.Equal(2, r.Trades.Count);
        Assert.Equal("SE0", r.Trades[0].EntrySignal);
        Assert.Equal("LE", r.Trades[0].ExitSignal);
        Assert.Equal("LE", r.Trades[1].EntrySignal);
        Assert.Equal("SE", r.Trades[1].ExitSignal);
        Assert.Equal(-1, r.OpenTrade!.Direction);
        Assert.Equal("SE", r.OpenTrade.EntrySignal);
    }

    [Fact]
    public void Reversing_entry_has_priority_over_a_market_exit_on_the_same_bar()
    {
        // Long: SellShort (priority 3) executes before Sell (priority 2); the Sell is then discarded.
        var r = Run("""
            if currentbar = 1 then buy("LE") next bar at market;
            if currentbar = 2 then sell("LX") next bar at market;
            if currentbar = 2 then sellshort("SE") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (102, 103, 101, 102), (104, 105, 103, 104));
        var t = Assert.Single(r.Trades);
        Assert.Equal("SE", t.ExitSignal);
        Assert.Equal(-1, r.OpenTrade!.Direction);
    }

    [Fact]
    public void Stop_entry_reverses_an_opposite_position_intrabar()
    {
        var r = Run("""
            if currentbar = 1 then buy("LE") next bar at market;
            if marketposition = 1 then sellshort("SE") next bar at 97 stop;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (100, 101, 96, 98), (98, 99, 97, 98), (98, 99, 97, 98));
        var t = Assert.Single(r.Trades);
        Assert.Equal("SE", t.ExitSignal);
        Assert.Equal(97, t.ExitPrice);
        Assert.Equal(-1, r.OpenTrade!.Direction);
    }

    [Fact]
    public void Protective_exit_belongs_to_the_reversed_position()
    {
        // Short from bar 2 open at 100; Buy reverses at bar 3 open (102). The long stop at 1%
        // below 102 is not reached; the short stop that belonged to the old short is gone.
        var r = Run("""
            if currentbar = 1 then sellshort("SE") next bar at market;
            if currentbar = 2 then buy("LE") next bar at market;
            if marketposition > 0 then sell("LX") next bar at entryprice * 0.9 stop;
            if marketposition < 0 then buytocover("SX") next bar at entryprice * 1.01 stop;
            """, (100, 100, 100, 100), (100, 100, 100, 100), (102, 103, 101, 102), (102, 103, 90, 91), (91, 91, 91, 91));
        Assert.Equal(2, r.Trades.Count);
        Assert.Equal("LE", r.Trades[0].ExitSignal);
        Assert.Equal("LX", r.Trades[1].ExitSignal);
        Assert.Null(r.OpenTrade);
    }

    [Theory]
    [InlineData("Sell Short")]
    [InlineData("sell short")]
    [InlineData("SELL  SHORT")]
    [InlineData("SellShort")]
    public void Sell_short_written_as_two_words_parses(string keyword)
    {
        var r = Run($"""
            if currentbar = 1 then {keyword}("SE") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (100, 101, 99, 100));
        Assert.Equal("SE", r.OpenTrade!.EntrySignal);
        Assert.Equal(-1, r.OpenTrade.Direction);
    }

    [Theory]
    [InlineData("Buy To Cover")]
    [InlineData("buy to cover")]
    [InlineData("BuyToCover")]
    public void Buy_to_cover_written_as_words_parses(string keyword)
    {
        var r = Run($"""
            if currentbar = 1 then sellshort("SE") next bar at market;
            if currentbar = 2 then {keyword}("SX") next bar at market;
            """, (100, 101, 99, 100), (100, 101, 99, 100), (100, 101, 99, 100), (100, 101, 99, 100));
        var t = Assert.Single(r.Trades);
        Assert.Equal("SX", t.ExitSignal);
        Assert.Null(r.OpenTrade);
    }

    [Fact]
    public void Order_words_split_by_a_comment_are_not_joined()
    {
        var diag = new DiagnosticBag();
        var tokens = new Lexer("sell {c} short(\"x\") next bar at market;", diag).Lex();
        Assert.Equal(TokKind.Sell, tokens[0].Kind);
        Assert.NotEqual(TokKind.SellShort, tokens[1].Kind);
    }
}
