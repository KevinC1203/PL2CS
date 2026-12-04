# PL2CS

PowerLanguage / EasyLanguage → C# transpiler, a bar-by-bar runtime, and a MultiCharts parity checker. It is the C# sister of [pine2py](https://github.com/KevinC1203/pine2py): a small, SOLID library that [Algo_Trader](https://github.com/KevinC1203/Algo_Trader) can reference without taking a dependency on a broker SDK.

Everything numeric is `double`. Unsupported syntax and unknown functions are diagnostics with line, column, and a code. They are never compiled as a silent `0`.

## Layout

| Project | Role |
| --- | --- |
| `src/PL2CS.Core` | Lexer, recursive-descent parser, typed AST, semantic checks, C# generator, JSON IR |
| `src/PL2CS.Runtime` | Event-driven bar engine, MultiCharts fill simulator, `IStrategy` / `IPowerLanguageCompiler` |
| `src/PL2CS.Cli` | `pl2cs transpile`, `pl2cs backtest`, `pl2cs verify` |
| `tests/PL2CS.Tests` | xUnit: language, Roslyn compile, fill rules, optional MC sample parity |
| `lib/CloseD2.el` | Kevin's `CloseD2` user function, linked automatically |

`PL2CS.Core` does not reference the runtime. `PL2CS.Runtime` references Core only to host the compiler. Strategies talk to `StrategyContext` (orders, series, daily OHLC). A live broker can ignore the built-in fill simulator and consume the same order stream.

## Use

```bash
dotnet build PL2CS.slnx
dotnet run --project src/PL2CS.Cli -- transpile strategy.el -o out/Strategy.cs --ir out/Strategy.ir.json
dotnet run --project src/PL2CS.Cli -- backtest strategy.el --data bars.csv --data2 bars2.csv --tick 1 --point 200
PL2CS_MC_SAMPLES=/path/to/mc-samples PL2CS_MC_BATCH2=/path/to/mc-batch2 \
  dotnet run --project src/PL2CS.Cli -- verify --samples "$PL2CS_MC_SAMPLES" --batch2 "$PL2CS_MC_BATCH2"
dotnet test PL2CS.slnx -c Release
```

From another project:

```csharp
var compiled = new RoslynPowerLanguageCompiler().Compile(source, new CompileRequest { ClassName = "Ob" });
var result = compiled.Run(
    new Instrument { Symbol = "TX", TickSize = 1, PointValue = 200 },
    BarFile.Load("data1.csv"),
    BarFile.Load("data2.csv"));
```

`IStrategy` is the bar callback. `IPowerLanguageCompiler` is the front door Algo_Trader can wrap.

## MultiCharts behavior the engine reproduces

- `double` prices and P&L. Tick rounding: buy stops and sell limits round up to `TickSize`; sell stops and buy limits round down, except a value within 0.006 of the next tick snaps up (`23254.995 → 23255`, `23332.98 → 23332`, `21619.989 → 21619`).
- `CurrentBar` starts at 1 on the first bar after `MaxBarsBack`. Reserved bars are not calculated. Without a user value, `MaxBarsBack` is the larger of the detected constant lookback and `Instrument.MinBarsBack` (MultiCharts' signal default is 50). `Instrument.SpecifiedMaxBarsBack` replaces that: the same number is reserved on every data series, and calculation waits until each series has that many bars.
- `SetStopLoss` is live for the rest of the entry bar (the path after the fill) and, if it does not fill there, for the next bar. After that stop exits, an entry stop that was already working can still fill later on the same path and the stop rearms from the new price. `SetProfitTarget` is a next-bar order: its amount is marked at the close. `setstopposition` is the default (dollars for the whole position); `setstopcontract` is per contract. `setexitonclose` flattens on the last bar of the day.
- `Month(Date)` is the integer month inside EasyLanguage `YYYMMDD`. Floating-point `date/100` leaves the day behind (July 8 becomes 7.08), so `month(date) <> 7` would never be false.
- `PositionProfit(1)` is the last **closed** trade, not the open profit. `EntryPrice(0)` is the open entry; `EntryPrice(n)` is the nth last closed entry.
- `AvgTrueRange` and the ATR inside `KeltnerChannel` are a simple average of true range (this is what the OB stop distances match). `BollingerBand` is `Average + deviations * population StdDev`. `XAverage` seeds with the price on the first calculated bar (after `MaxBarsBack`), then `Factor * Price + (1 - Factor) * XAvg` with `Factor = 2 / (Length + 1)`.
- `CommissionPerFill` is deducted on each fill. Batch 2 charges 625 per fill, so a one-contract round turn costs 1,250.
- `HighD` / `LowD` / `CloseD` / `OpenD` (`OHLCPeriodsAgo`, 50 days) and `HighD2` … `CloseD2` (`OHLCPeriodsAgo2`, 300 days) split bars on the calendar date, so a night session that crosses midnight is two days. As in MultiCharts, days are tracked from CurrentBar 1 (the first calculated bar): bars reserved by MaxBarsBack are never seen, the first day can be partial, and a day not seen yet (or past the cap) returns -1. `LL = min(LL, LowD(n))` therefore reads -1 until n days have been calculated.
- Ported MultiCharts library functions (RSI, MACD, Stochastic family, ADX/DMI, ParabolicSAR, TRIX, ...) run as series functions: they advance on every calculated bar even when called inside an `if`. See `docs/architecture.md` and `tools/golden/golden_export.el` for bar-by-bar comparison with MultiCharts.
- Intrabar path when only OHLC is known: open closer to the high walks Open→High→Low→Close; otherwise Open→Low→High→Close, including an exact midpoint. Stops fill at the stop unless the open has gapped through, in which case the fill is the open.
- `this bar on close` fills at the close after the script, before the next bar's market orders. A market entry at the open and a close exit on the same bar are one round trip.
- Default `MaxEntriesPerDirection` is 1.
- When a Data2 bar closes inside a Data1 bar, the script runs again. Plain variables reload from the last committed bar; `intrabarpersist` variables keep the intrabar value. The last pass's orders are the ones sent.

## Sample parity

`pl2cs verify` reads Kevin's MultiCharts export (strategies, bar text, and the trade-list workbooks). The large CSV/xlsx files are not in git. Point `PL2CS_MC_SAMPLES` at the unzipped folder.

| Strategy | Fills vs MC | Closed trades | Net profit |
| --- | --- | --- | --- |
| `OB` (14-minute day) | **35 / 35** | 35 / 35 | **1,684,400** exact |
| `TX_SX` (5-minute day) | **22 / 22** | 22 / 22 | **484,600** exact |
| `os` (14-minute TX, 625/fill) | **17 / 17** | 17 / 17 | **−18,250** exact |
| `GRlongwave1` (60-minute TX, 625/fill, MaxBarsBack 50) | **1 / 36** | 39 / 36 | **274,450** vs **404,400**. 50 matches the previous floor |
| `TE_BHSX` (15-minute TE, MaxBarsBack 400) | **33 / 33** | 33 / 33 | **2,179,750** exact. Verified locally |
| `TX_EKel14` (14-minute + 56-minute Data2, MaxBarsBack 300) | not re-run | — | 300 bars are reserved on both series. The 300th 56-minute bar is after 2026-01-09, so the published first short is not that bar. Prior 240-bar Data2 gate was 0/60, 72 closed, net 2,349,200 |
| `KVRevS02_CDP@TXF_5M` | not run | 87 in the workbook | **−433,350** in the workbook. Missing `_KVf*` sources |

Details and the other fill rules are in [docs/architecture.md](docs/architecture.md).
