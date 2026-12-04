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
- `CurrentBar` is `max(0, barIndex + 1 - reserve)`. Without a user value, `reserve` is the larger of the detected lookback and `Instrument.MinBarsBack`, and Data2 uses its own detected lookback (an `Average(..., 240)` on Data2 reserves 240 Data2 bars, not the Data1 floor). With `SpecifiedMaxBarsBack`, that one number is the reserve on every series, and the script stays inactive until each series has that many bars. Reserved bars are not calculated. A variable left at its initial 0 therefore still satisfies `currentbar - sp < length` on the first active bars. That is how OB arms `Lin1` and how `GRlongwave1` arms `L2` on 2025-11-28 09:45 when the reserve is 50.

### Fills

Orders generated on bar N for `next bar` are working on bar N+1 only. They are not resting GTC orders.

On bar N+1 the path is:

- Open is closer to the high, `(high - open) < (open - low)`: Open → High → Low → Close.
- Otherwise, including a midpoint open: Open → Low → High → Close.

Market orders fill at the open. A stop or limit that is already through the open fills at the open (the gap). Otherwise it fills at the trigger, the first one touched along the path. Same-price ties keep script order.

`this bar on close` is filled at the close after `OnBar` returns, before the next bar's open. An entry filled at the open and a cover sent `this bar on close` are one round trip. `MarketPosition` during the script includes the open fill and does not yet include the close fill. That is why `TX_EKel14`'s `preMP = marketposition` records the position that was live at the close calculation, and a same-bar cover does not clear it until the following bar.

`SetStopLoss(amount)` and `SetProfitTarget(amount)` are cleared at the start of every pass. If the script calls them and a position is open, the engine adds one protective order for the next bar. `SetProfitTarget` with an amount of 0 or less adds no order. `SetStopLoss` is also checked on the entry bar, along the path that remains after the fill. `SetProfitTarget` is not: the amount is computed at the close (`OpenPositionProfit` is a close mark), so it cannot be filled on the bar that computed it. `OpenPositionProfit` is the close mark minus one entry commission per contract.

On that entry-bar path a stop can flatten the position and an entry stop that was already working can fill afterwards. The stop then rearms from the new entry price for whatever path is left. That is the 2026-07-31 `GRlongwave1` sequence: L2 at 43491 is stopped at 43291 on the way down, then L5 at 43493 fills as price returns to the close. `os` on 2026-07-27 sells at the open 43235 and covers at 43675 on the same bar because the high is 43690.

```
distance = amount / (PointValue * contracts)
long stop  = entry - distance
short stop = entry + distance
```

OB's `avgtruerange(21) * 3.5 * 200` is therefore `3.5 * ATR` points when the point value is 200 and the position is one contract. `AvgTrueRange` and the ATR inside `KeltnerChannel` are the simple mean of true range. `BollingerBand(price, length, deviations)` is `Average + deviations * StdDev` with the population divisor. `XAverage` seeds with the price on the first calculated bar, after `MaxBarsBack`, then applies `Factor * Price + (1 - Factor) * XAvg` with `Factor = 2 / (length + 1)`. Seeding at data bar 0 instead of that bar is what left the 2025-11-11 `TE_BHSX` stop at 1666.45 instead of 1666.85. `setstopcontract` divides the dollar stop by point value once; `setstopposition` (the default) divides by point value times contracts. `setexitonclose` flattens at the close of the last bar of the session. Each fill deducts `Instrument.CommissionPerFill`; a round turn is two fills. Batch 2 reports use 625 per fill.

### Tick rounding

TX futures use a tick of 1.

| Order | Rule | Example |
| --- | --- | --- |
| Buy stop, sell limit | ceiling to the tick | `23541.988 → 23542` |
| Sell stop, buy limit | floor to the tick, but add 0.006 tick first | `23332.984 → 23332`, `23254.9947 → 23255`, `21619.989 → 21619` |

The 0.006 snap is the smallest bias that lifts the TX_SX 2024-12-30 sell stop (`23254.9947`) onto 23255 without lifting the 2025-03-28 stop (`21619.989`) off 21619. Both are sell stops, so a pure floor and a pure half-up round disagree with one of them.

### Daily series

`HighD`, `LowD`, `CloseD`, `OpenD`, and `OHLCPeriodsAgo` / `OHLCPeriodsAgo2` with period type `1` build days from the calendar date of each bar. A bar at 23:50 and a bar at 00:10 the next morning are different days, including when they belong to one exchange night session. `n = 0` is the day so far. `n > 0` is a completed earlier day that actually contains bars. Like MultiCharts' `OHLCPeriodsAgo`, days are accumulated from CurrentBar 1, so bars reserved by MaxBarsBack are never seen and the first day can be partial. A day not seen yet returns -1 (the function returns 1), and a request beyond the cap (50 for `OHLCPeriodsAgo`/`HighD`, 300 for `OHLCPeriodsAgo2`/`HighD2`) returns -1 for every output (the function returns -1). Period types other than 1–4 are compile-time-safe but throw `PL0201` at run time.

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

A follow-up check asked whether waiting for 251 Data2 bars (the 240-bar average plus 11), leaving `HH` at 0 on that first partial day, and recalculating when Data2 closes would reproduce all 60 closed trades. It does not. Forcing the gate to the 251st 56-minute bar (2026-01-09 13:25) makes `HH` stay 0, so `close > HH` is true and the published 13:46 short appears, and the next 29 fills match. One bar earlier or later and the prefix is gone. MultiCharts' own rule for `Average(close of data2, 240)` is to reserve 240 bars of that series, not 251, and turning Data2 recalculation on drops the prefix. The 11-bar pad is not applied.

With the detected 240-bar Data2 reserve the engine produces 72 closed trades and net 2,349,200. None of the 60 workbook rows match in order. The still-open trade 61 does: Buy, 2026-10-12 09:20, 49067, 2 contracts. `Ncontract` is 2 only when `PositionProfit(1) > 0`. A same-bar market entry at the open and `BuyToCover this bar on close` at the close stay one round trip.

Kevin's strategy property for `TX_EKel14` is 300. `pl2cs verify` sets `SpecifiedMaxBarsBack` to that. MultiCharts reserves the user value on every series, so both the 14-minute stream and the 56-minute stream must have 300 bars before the script runs. Data1 bar 300 is only a few sessions after 2025-11-19. Data2 bar 240 is 2026-01-07 13:45 and Data2 bar 251 is 2026-01-09 13:25, so bar 300 is later still (about fifty 56-minute bars after 13:25, several sessions after the published short). The 2026-01-09 13:46 short is therefore not the first fill under this setting. The workbooks are not in this checkout, so the 300-bar series was not re-run; the 72 / 2,349,200 figures above are the previous 240-bar gate.

OB (35/35, net 1,684,400) and TX_SX (22/22, net 484,600) match the workbooks fill for fill, including signal names.

## Batch 2

`pl2cs verify --batch2 <dir>` reads the English workbooks. The trade list is the sheet named "List of Trades", not the first sheet (that sheet is the cancelled Strategy Analysis export). Dates and times are Excel serials. A price above 20000 is left as a price.

`Month(date)` reads the middle pair of the EasyLanguage date with integer division. `1260708 / 100 % 100` is 7. The same operations in floating point leave the day as a fraction, so July 8 is 7.08 and `month(date) <> 7` is true all month. `os` and `GRlongwave1` both gate a signal with that test (`Sin4`, `S5`).

| Strategy | Data | MC | Engine |
| --- | --- | --- | --- |
| `GRlongwave1` | TX 60-minute, point 200, 625 per fill, user MaxBarsBack 50 | 36 closed, net 404,400 | **1/36** fill-by-fill, 39 closed, net 274,450. 50 is the same reserve the default floor already used, so this setting does not move the series. Trade 1 matches: L2 2025-11-28 10:45 @ 27666 → S5 2025-12-01 10:45 @ 27501 (profit −34,250 with the 1,250 round turn). The next engine trade is L5 2025-12-16 13:45 @ 27764. On the signal bar 12:45, close 27742 crosses above `in5` 27615.995 (prior close 27558) and `highest(high, 3)` is 27764, which the 13:45 bar trades through (high 27779). MultiCharts' next entry is L7 2025-12-23 09:45 @ 28391. |
| `os` | TX 14-minute, point 200, 625 per fill | 17 closed, net −18,250 | **17/17**, net **−18,250**. No user MaxBarsBack; the detected lookback and the 50-bar floor are unchanged. The July `Sin4` filter and the 2026-07-27 same-bar stop (entry 43235, stop 43675, bar high 43690) are both required. |
| `TE_BHSX` | TE 15-minute, point 4,000, tick 0.05, 625 per fill, user MaxBarsBack 400 | 33 closed, net 2,179,750 | **33/33**, net **2,179,750** exact. Verified locally. `XAverage` seeds on the first calculated bar (index 400). A non-positive `SetProfitTarget` is ignored, and `OpenPositionProfit` subtracts one entry commission per contract. `vars: c1(c)` is parsed as a series initializer and still starts at 0, with warning `PL0110`, because seeding it from a close broke `os`. |
| `KVRevS02_CDP@TXF_5M` | TX 5-minute, point 200, 625 per fill | 87 closed, net −433,350 | Does not run. The study calls user functions that are not in the upload. |

Missing from the KV study, reported instead of being compiled as 0:

- `_KVfEntryH_` and `_KVfEntryL_` (zero-argument, used as the trail extremes)
- `_KVfTradedate_(date, time)`
- `_KVfRevStrategyProcess_(condition, region, rev, affect, rh, rl, sig, sigS, flag)` — the by-ref signal engine
- `_KVfFindclosedate_(date)` — the one workbook row with "End of Day Exit" depends on this

`tl_new` / `tl_setcolor` are inside a block comment and are not required to run the orders.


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
