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
2. **Parser.** Recursive descent. `=` is assignment at the start of a statement and equality inside an expression. `[...]` attributes are skipped. Orders accept a signal, a quantity, `next bar at <price> stop|limit` (the `at` is optional), `next bar of open` as a market order, and `this bar on close`. `highest(high - 2, length)` is a derived extreme, not a series name.
3. **Analyzer.** Declared variables, implicit `Value1`–`Value99` and `Condition1`–`Condition99`, and unknown calls. An unknown function is diagnostic `PL0200`. A bare name that is not a variable, price, or built-in is `PL0300`. Codegen does not run when any error is present, so nothing falls through as zero.
4. **Generator.** One sealed class in `PL2CS.Generated` deriving from `StrategyBase`. Project `.el` functions become private methods, except names of the MultiCharts library, which always use the built-in library (see `docs/library.md`). `OHLCPeriodsAgo2` passes `numericref` arguments with `ref`. `--ir` writes a JSON dump of the AST for inspection.
5. **Roslyn host** (`RoslynPowerLanguageCompiler`) emits the class in memory and returns a factory `(StrategyContext) → StrategyBase`.

`MaxBarsBack` is the maximum constant length argument of `Average`, `StdDev`, `Highest`, `Lowest`, `KeltnerChannel`, `BollingerBand`, `XAverage`, `Summation`, plus any constant bars-ago on that series. The same walk is done per `of dataN` stream. A signal's strategy property "Maximum number of bars study will reference" defaults to 50 in MultiCharts; `Instrument.MinBarsBack` applies that floor. The detected lookback wins when it is larger. `Instrument.SpecifiedMaxBarsBack` is the user-specified value of that same property. When it is set it replaces both the detected lookback and the floor, and MultiCharts reserves that many bars on every data series before calculation starts.

## Runtime

`StrategyContext` owns the bars, the daily calendar, the position, and the variable series.

- A `NumVar` commits at the end of the primary bar. `var[n]` reads committed history. At the start of a bar every variable reloads from that history.
- A Data2 bar whose close falls strictly after the previous Data1 close and at or before the current Data1 close triggers another pass. Non-`intrabarpersist` variables reload again. `intrabarpersist` variables keep the value written by the earlier pass. Only the last pass submits orders.
- `CurrentBar` is `max(0, barIndex + 1 - reserve)`. Without a user value, `reserve` is the larger of the detected lookback and `Instrument.MinBarsBack`, and Data2 uses its own detected lookback (an `Average(..., 240)` on Data2 reserves 240 Data2 bars, not the Data1 floor). With `SpecifiedMaxBarsBack`, that one number is the reserve on every series, and the script stays inactive until each series has that many bars. Reserved bars are not calculated. A variable left at its initial 0 therefore still satisfies `currentbar - sp < length` on the first active bars.

`LiveSession` is the incremental form of this loop. True range, Data2 alignment, and day buckets are extended only through the bar being calculated. `BacktestEngine.Run` loads the whole series, warms the session up, and completes it, so a historical run is that session with every bar already in hand. The host contract is [live-interface.md](live-interface.md).

### Fills

Orders generated on bar N for `next bar` are working on bar N+1 only. They are not resting GTC orders.

On bar N+1 the path is:

- Open is closer to the high, `(high - open) < (open - low)`: Open → High → Low → Close.
- Otherwise, including a midpoint open: Open → Low → High → Close.

Market orders fill at the open. A stop or limit that is already through the open fills at the open (the gap). Otherwise it fills at the trigger, the first one touched along the path. Same-price ties keep script order.

`this bar on close` is filled at the close after `OnBar` returns, before the next bar's open. An entry filled at the open and a cover sent `this bar on close` are one round trip. `MarketPosition` during the script includes the open fill and does not yet include the close fill. A variable saved from `MarketPosition` during the script therefore still sees the position that was live at the close calculation, and a same-bar cover does not clear it until the following bar.

Live sessions use the same theoretical book. `OnTick` and `OnBar` fill market, stop, and limit orders themselves, and `MarketPosition`, entry price, and entry bar move at that fill. `OnFill` is the broker report. If that intent is still working, a whole-contract quantity fills it at the reported price and updates the same book. If the stepper already filled the intent, the report is stored for reconciliation and does not change the position again. A fractional or unreadable quantity is stored and does not move the book. Backtests call `WarmupRaw` and never `OnFill`, so this path does not change historical results.

`SetStopLoss(amount)` and `SetProfitTarget(amount)` are cleared at the start of every pass. If the script calls them and a position is open, the engine adds one protective order for the next bar. `SetProfitTarget` with an amount of 0 or less adds no order. `SetStopLoss` is also checked on the entry bar, along the path that remains after the fill. `SetProfitTarget` is not: the amount is computed at the close (`OpenPositionProfit` is a close mark), so it cannot be filled on the bar that computed it. `OpenPositionProfit` is the close mark minus one entry commission per contract.

On that entry-bar path a stop can flatten the position and an entry stop that was already working can fill afterwards. The stop then rearms from the new entry price for whatever path is left. A short that sells at the open and whose stop is inside the same bar's high covers on that bar.

```
distance = amount / (PointValue * contracts)
long stop  = entry - distance
short stop = entry + distance
```

An amount of `AvgTrueRange(length) * factor * PointValue` is `factor * ATR` points on a one-contract position. `AvgTrueRange` and the ATR inside `KeltnerChannel` are the simple mean of true range. `BollingerBand(price, length, deviations)` is `Average + deviations * StdDev` with the population divisor. `XAverage` seeds with the price on the first calculated bar, after `MaxBarsBack`, then applies `Factor * Price + (1 - Factor) * XAvg` with `Factor = 2 / (length + 1)`. Seeding at data bar 0 instead of that bar shifts every later value. `setstopcontract` divides the dollar stop by point value once; `setstopposition` (the default) divides by point value times contracts. `setexitonclose` flattens at the close of the last bar of the session. Each fill deducts `Instrument.CommissionPerFill`; a round turn is two fills.

### Tick rounding

When `TickSize` is 1:

| Order | Rule | Example |
| --- | --- | --- |
| Buy stop, sell limit | ceiling to the tick | `23541.988 → 23542` |
| Sell stop, buy limit | floor to the tick, but add 0.006 tick first | `23332.984 → 23332`, `23254.9947 → 23255`, `21619.989 → 21619` |

The 0.006 snap is the smallest bias that lifts a sell stop at `23254.9947` onto 23255 without lifting `21619.989` off 21619. Both are sell stops, so a pure floor and a pure half-up round disagree with one of them.

### Daily series

`HighD`, `LowD`, `CloseD`, `OpenD`, and `OHLCPeriodsAgo` / `OHLCPeriodsAgo2` with period type `1` build days from the calendar date of each bar. A bar at 23:50 and a bar at 00:10 the next morning are different days, including when they belong to one exchange night session. `n = 0` is the day so far. `n > 0` is a completed earlier day that actually contains bars. Like MultiCharts' `OHLCPeriodsAgo`, days are accumulated from CurrentBar 1, so bars reserved by MaxBarsBack are never seen and the first day can be partial. A day not seen yet returns -1 (the function returns 1), and a request beyond the cap (50 for `OHLCPeriodsAgo`/`HighD`, 300 for `OHLCPeriodsAgo2`/`HighD2`) returns -1 for every output (the function returns -1). Period types other than 1–4 are compile-time-safe but throw `PL0201` at run time.

`CloseD2` is the built-in 300-day close (`OHLCPeriodsAgo2`). `HighD2`, `LowD2`, and `OpenD2` are the same call for high, low, and open. The four `numericref` outputs are real `ref double` arguments.

`ExitsToday(d)` counts exits whose calendar date is `d`. `PositionProfit(1)` is the most recent closed trade in currency (`(exit - entry) * PointValue * qty` for a long). `OpenPositionProfit` is the open mark at the bar close.

A length of N on a data series reserves N bars of that series. No extra pad is added. `vars: c1(c)` parses as a series initializer and starts at 0, with warning `PL0110`.

## Workbooks

`pl2cs verify --batch2 <dir>` reads MultiCharts performance workbooks written in English. The trade list is the sheet named "List of Trades", not the first sheet. Dates and times are Excel serials. A price above 20000 is left as a price.

`Month(date)` reads the middle pair of the EasyLanguage date with integer division. `1260708 / 100 % 100` is 7. The same operations in floating point leave the day as a fraction, so July 8 is 7.08 and `month(date) <> 7` is true all month.

## Ported MultiCharts functions (Phase 1)

`Builtins.Sigs` (Core) lists every ported function with its argument kinds (`S` series, `N` simple, `R` numericref), the arguments that are lengths, and any extra lookback; the compiler uses it for arity (`PL0204`), output-variable checks (`PL0205`) and MaxBarsBack detection. Runtime implementations live in `src/PL2CS.Runtime/Functions.cs` and are written from the documented semantics of the MultiCharts library, not copied from it.

Execution model, matching MultiCharts series functions:

- A stateful function (XAverage, RSI, SmoothedAverage, AverageFC, Cum, OBV, StochasticExp, DirMovement/ADX, ParabolicSAR, TRIX, ...) is keyed by its call site and arguments. Its CurrentBar 1 is the study's first calculated bar; on each call it catches up over any bars it was not called on, so a call inside an `if` returns the same value as an unconditional call. Its own history before CurrentBar 1 reads 0.
- A series argument may be a price, a strategy variable (`Average(myVar, 5)`, history from the variable's committed values) or an expression (`Average(C - O, 5)`, recorded per calculated bar; bars before the first record repeat the first value).
- A pure price function passed as a series argument to another function (for example `FastDCustomOrig` inside `SlowDCustomOrig`) is evaluated on its own past bars, including bars before CurrentBar 1.

`tools/golden/golden_export.el` is a MultiCharts indicator that prints every ported function per bar; `pl2cs golden` runs the same probe (minus its print blocks) and compares it with that CSV. The unit tests run the same probe against an independent array-based restatement (`tests/PL2CS.Tests/McReference.cs`).

## MultiCharts function library

All 522 functions exported from MultiCharts are built in; see `docs/library.md` for routing, the
series-function engine, backtest defaults and how to regenerate `src/PL2CS.Runtime/Lib/Generated`.
