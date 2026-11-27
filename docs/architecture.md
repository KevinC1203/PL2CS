# Architecture

PL2CS is three assemblies with one dependency direction.

```
PL2CS.Core  →  (no project references)
     ↑
PL2CS.Runtime  →  Core, Roslyn
     ↑
PL2CS.Cli, PL2CS.Tests
```

Algo_Trader should take `IStrategy` and `IPowerLanguageCompiler` from `PL2CS.Runtime`. The runtime does not reference a broker API. `StrategyContext.Submit` is the order port; `BacktestEngine` is the historical fill simulator that implements the MultiCharts rules below. A live adapter can host the same `StrategyBase` and translate `Submit` itself.

## Pipeline

1. **Lexer** (`PL2CS.Core.Lexer`). PowerLanguage is case-insensitive. `//` and `{…}` comments are trivia. `<>`, `<=`, `>=` are single tokens. `buy` / `sellshort` / `buytocover`, `cross` / `crosses`, `above` / `over` / `below` / `under`, and `of` are keywords.
2. **Parser.** Recursive descent. `=` is assignment at the start of a statement and equality inside an expression. Orders accept a signal, a quantity, `next bar at market|stop|limit`, and `this bar on close`.
3. **Analyzer.** Declared variables, implicit `Value1`–`Value99` and `Condition1`–`Condition99`, and unknown calls. An unknown function is diagnostic `PL0200` at the call's line and column. Codegen does not run when any error is present, so nothing falls through as zero.
4. **Generator.** One sealed class in `PL2CS.Generated` deriving from `StrategyBase`. Library functions such as `lib/CloseD2.el` become private methods. `OHLCPeriodsAgo2` passes `numericref` arguments with `ref`. `--ir` writes a JSON dump of the AST for inspection.
5. **Roslyn host** (`RoslynPowerLanguageCompiler`) emits the class in memory and returns a factory `(StrategyContext) → StrategyBase`.

`MaxBarsBack` is the maximum constant length argument of `Average`, `StdDev`, `Highest`, `Lowest`, `KeltnerChannel`, `Summation`, plus any constant bars-ago on that series. The same walk is done per `of dataN` stream.

## Runtime

`StrategyContext` owns the bars, the daily calendar, the position, and the variable series.

- A `NumVar` commits at the end of the primary bar. `var[n]` reads committed history. At the start of a bar every variable reloads from that history.
- A Data2 bar whose close falls strictly after the previous Data1 close and at or before the current Data1 close triggers another pass. Non-`intrabarpersist` variables reload again. `intrabarpersist` variables keep the value written by the earlier pass. Only the last pass submits orders.
- `CurrentBar` is `max(0, barIndex + 1 - MaxBarsBack)`. It is also forced to 0 until Data2 has its own `MaxBarsBack` bars. `Submit` drops orders while `CurrentBar < 1`, but the script still runs so series warm up. This is why OB's `currentbar - sp1 < x` with `sp1` still 0 arms `Lin1` on 2024-11-04 and then goes quiet: after `MaxBarsBack` (50) the bar number is small enough to pass, and a few dozen bars later it is not.

### Fills

Orders generated on bar N for `next bar` are working on bar N+1 only. They are not resting GTC orders.

On bar N+1 the path is:

- Open is closer to the high, `(high - open) < (open - low)`: Open → High → Low → Close.
- Otherwise, including a midpoint open: Open → Low → High → Close.

Market orders fill at the open. A stop or limit that is already through the open fills at the open (the gap). Otherwise it fills at the trigger, the first one touched along the path. Same-price ties keep script order.

`this bar on close` is filled at the close after `OnBar` returns, before the next bar's open. An entry filled at the open and a cover sent `this bar on close` are one round trip. `MarketPosition` during the script includes the open fill and does not yet include the close fill. That is why `TX_EKel14`'s `preMP = marketposition` records the position that was live at the close calculation, and a same-bar cover does not clear it until the following bar.

`SetStopLoss(amount)` and `SetProfitTarget(amount)` are cleared at the start of every pass. If the script calls them and a position is open, the engine adds one protective order for the next bar:

```
distance = amount / (PointValue * contracts)
long stop  = entry - distance
short stop = entry + distance
```

OB's `avgtruerange(21) * 3.5 * 200` is therefore `3.5 * ATR` points when the point value is 200 and the position is one contract. `AvgTrueRange` is the simple mean of true range. The OB stop prices (for example 22638.167 floored to 22638) match that definition and do not match Wilder's smoothing. `KeltnerChannel(price, length, factor)` is `Average(price, length) + factor * WilderATR(length)` on the same stream. The Wilder band is what makes the 2026-03-05 TX_EKel14 long condition true; the SMA band is 14 points too low.

### Tick rounding

TX futures use a tick of 1.

| Order | Rule | Example |
| --- | --- | --- |
| Buy stop, sell limit | ceiling to the tick | `23541.988 → 23542` |
| Sell stop, buy limit | floor to the tick, but add 0.006 tick first | `23332.984 → 23332`, `23254.9947 → 23255`, `21619.989 → 21619` |

The 0.006 snap is the smallest bias that lifts the TX_SX 2024-12-30 sell stop (`23254.9947`) onto 23255 without lifting the 2025-03-28 stop (`21619.989`) off 21619. Both are sell stops, so a pure floor and a pure half-up round disagree with one of them.

### Daily series

`HighD`, `LowD`, `CloseD`, `OpenD`, and `OHLCPeriodsAgo` / `OHLCPeriodsAgo2` with period type `1` build days from the calendar date of each bar. A bar at 23:50 and a bar at 00:10 the next morning are different days, including when they belong to one exchange night session. `n = 0` is the day so far. `n > 0` is a completed earlier day that actually contains bars. A request past the first day returns 0.

`CloseD2` is not a built-in name. The compiler links `lib/CloseD2.el`:

```powerlanguage
inputs: PeriodsAgo(numericsimple);
variables: var0(0), var1(0), var2(0), var3(0);
Value1 = OHLCPeriodsAgo2(1, PeriodsAgo, var0, var1, var2, var3);
CloseD2 = var3;
```

The four `numericref` parameters are real `ref double` arguments. Period types other than daily throw `PL0201` instead of returning a zero OHLC.

`ExitsToday(d)` counts exits whose calendar date is `d`. `PositionProfit(1)` is the most recent closed trade in currency (`(exit - entry) * PointValue * qty` for a long). `OpenPositionProfit` is the open mark at the bar close.

## TX_EKel14 and `close > HH`

The transcribed short is:

```powerlanguage
if preMP = 0 and c < (c[1] + c[2]) / 2 and c > HH
   and close of data2 > Average(close of data2, 240)
   and Average(close of data2, 20) - Average(close of data2, 60) > 150 then
    SellShort("206") Ncontract contracts next bar at market;
```

`{close - in8 > 150}` in the source file is a comment, not a condition. On the bar that would have to fire the published 2026-01-09 13:46 short, the close is 30449 and `HH` (max of `HighD(1)` … `HighD(14)`) is 30676, printed by the 2026-01-07 11:40 bar inside the same export. `close > HH` is false for every bar that day. The first bar where it is true is 2026-01-10 01:24, so the engine sells the next bar's open at 30753 and covers on 2026-01-12 08:52 at 30705 — the same cover as trade 1 in the workbook, one session later.

Replacing `c > HH` with the commented `close - in8 > 150` fires on 2026-01-07, before the workbook's first trade. The engine therefore keeps the source as written.

What does match on this strategy:

- The still-open trade 61: Buy, 2026-10-12 09:20, 49067, 2 contracts.
- Closed-trade net profit **2,064,600**, the same currency total as the 60 closed workbook rows, on a different 64-trade path.
- `Ncontract` is 2 only when `PositionProfit(1) > 0`.
- Same-bar market entry at the open and `BuyToCover this bar on close` at the close.

OB (35/35, net 1,684,400) and TX_SX (22/22, net 484,600) match the workbooks fill for fill, including signal names.
