English | [繁體中文](README.zh-TW.md)

# PL2CS

PowerLanguage / EasyLanguage → C# transpiler, a bar-by-bar runtime, and a MultiCharts parity checker. It is the C# sister of [pine2py](https://github.com/KevinC1203/pine2py): a small, SOLID library that [Algo_Trader](https://github.com/KevinC1203/Algo_Trader) can reference without taking a dependency on a broker SDK.

Everything numeric is `double`. Unsupported syntax and unknown functions are diagnostics with line, column, and a code. They are never compiled as a silent `0`.

## Layout

| Path | Role |
| --- | --- |
| `src/PL2CS.Core` | Lexer, recursive-descent parser, typed AST, semantic checks, C# generator, JSON IR. `LibraryManifest.g.cs` lists the 522 MultiCharts function names. |
| `src/PL2CS.Runtime` | Event-driven bar engine, MultiCharts fill simulator, `IStrategy` / `IPowerLanguageCompiler`. `Lib/` is the series-function engine; `Lib/Generated` is one class per function; `Lib/library.json` is the same list with input modes. |
| `src/PL2CS.Cli` | `pl2cs transpile`, `pl2cs backtest`, `pl2cs verify`, `pl2cs golden` |
| `tests/PL2CS.Tests` | xUnit: language, Roslyn compile, fill rules, the function library, optional MC sample parity |
| `docs/` | `architecture.md` (engine and samples), `library.md` (routing, backtest defaults, regeneration) |
| `tools/libgen` | `libgen.py` rewrites the generated library from a local MultiCharts export. The export is not in this repo. |
| `tools/golden` | `golden_export.el`, the MultiCharts indicator `pl2cs golden` compares against |
| `examples/cross_close.el` | Small strategy: buy next bar when close crosses over the prior close, and sell this bar on close when close is below open |

`PL2CS.Core` does not reference the runtime. `PL2CS.Runtime` references Core only to host the compiler. Strategies talk to `StrategyContext` (orders, series, daily OHLC). A live broker can ignore the built-in fill simulator and consume the same order stream.

## Use

```bash
dotnet build PL2CS.slnx
dotnet run --project src/PL2CS.Cli -- transpile strategy.el -o out/Strategy.cs --ir out/Strategy.ir.json
dotnet run --project src/PL2CS.Cli -- backtest strategy.el --data bars.csv --data2 bars2.csv --tick 1 --point 200
dotnet run --project src/PL2CS.Cli -- golden tools/golden/golden_export.el --data bars.txt --mc golden.csv --maxbarsback 50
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
- `SetStopLoss` is live for the rest of the entry bar (the path after the fill) and, if it does not fill there, for the next bar. After that stop exits, an entry stop that was already working can still fill later on the same path and the stop rearms from the new price. `SetProfitTarget` is a next-bar order: its amount is marked at the close, and an amount of 0 or less is ignored. `setstopposition` is the default (dollars for the whole position); `setstopcontract` is per contract. `setexitonclose` flattens on the last bar of the day.
- `OpenPositionProfit` is the close mark minus one entry commission per contract. The exit commission is charged when the trade closes. `CommissionPerFill` is deducted on each fill. Batch 2 charges 625 per fill, so a one-contract round turn costs 1,250.
- `Month(Date)` is the integer month inside EasyLanguage `YYYMMDD`. Floating-point `date/100` leaves the day behind (July 8 becomes 7.08), so `month(date) <> 7` would never be false.
- `PositionProfit(1)` is the last **closed** trade, not the open profit. `EntryPrice(0)` is the open entry; `EntryPrice(n)` is the nth last closed entry.
- `vars: c1(c)` parses as a series initializer. The same form accepts `c` / `close`, `o` / `open`, `h` / `high`, `l` / `low`, `v` / `volume`, `d` / `date`, and `t` / `time`. The variable starts at 0, and the compiler emits warning `PL0110`, because MultiCharts' initial value for a series initializer is unverified.
- `AvgTrueRange` and the ATR inside `KeltnerChannel` are a simple average of true range (this is what the OB stop distances match). `BollingerBand` is `Average + deviations * population StdDev`. `XAverage` seeds with the price on the first calculated bar (after `MaxBarsBack`), then `Factor * Price + (1 - Factor) * XAvg` with `Factor = 2 / (Length + 1)`.
- `Summation` adds `Price[0]` through `Price[Length - 1]`, newest first. `StdDev` uses divisor `Length` when the data type is 1 (population) and `Length - 1` otherwise, and returns 0 when that variance is not positive.
- `HighD` / `LowD` / `CloseD` / `OpenD` (`OHLCPeriodsAgo`, 50 days) and `HighD2` / `LowD2` / `CloseD2` / `OpenD2` (`OHLCPeriodsAgo2`, 300 days) split bars on the calendar date, so a night session that crosses midnight is two days. Days are tracked from CurrentBar 1 (the first calculated bar): bars reserved by `MaxBarsBack` are never seen, the first day can be partial, and a day not seen yet (or past the cap) returns -1. `LL = min(LL, LowD(n))` therefore reads -1 until n days have been calculated. `CloseD2` is this built-in.
- `F(...)[k]` always uses the generated class. A price-only function is evaluated k bars back with `ExecOffset = k`. A series function reads that call site's history. A bar count such as `HighestBar(...)[k]` adds `ExecOffset`, so the result stays relative to the current bar.
- `crosses above` and `crosses below` accept function calls and other computed operands. The previous value comes from a per-site series recorded each time the comparison runs.
- Option type codes are `Call = 3` and `Put = 2`.
- `LD` is an alias of `LTD`. Both call `LastTradingDate`: the last weekday of the current month, then that many weekdays earlier. February is always 28 days. `LD` is not one of the 522 manifest names.
- Intrabar path when only OHLC is known: open closer to the high walks Open→High→Low→Close; otherwise Open→Low→High→Close, including an exact midpoint. Stops fill at the stop unless the open has gapped through, in which case the fill is the open.
- `this bar on close` fills at the close after the script, before the next bar's market orders. A market entry at the open and a close exit on the same bar are one round trip.
- Default `MaxEntriesPerDirection` is 1.
- When a Data2 bar closes inside a Data1 bar, the script runs again. Plain variables reload from the last committed bar; `intrabarpersist` variables keep the intrabar value. The last pass's orders are the ones sent.

## Function library

The runtime includes every MultiCharts function that was exported: 522 names, in `tests/PL2CS.Tests/McFunctionNames.cs` and `src/PL2CS.Core/LibraryManifest.g.cs`. The export log names 3 further entries that could not be exported. Those 3 are not in the 522.

Of the 522, 446 are computed from bars and arguments. 67 depend on a backtest-environment default; the manifest records the category (`drawing`, `broker`, `quotes`, `session`, `symbol`, `portfolio`, `output`, `app`). A historical backtest has no live source for those, and the stand-in values are in `docs/library.md`. 9 are error stubs. The generated body raises a runtime error whose text says the function is not implemented, which is what MultiCharts' own source does for these names: `GetAccountLotSize`, `GetBDAccountEquity`, `GetBDAccountNetWorth`, `GetBDCashBalance`, `GetBDDayTradingBuyingPower`, `GetBDMarginRequirement`, `GetBDOvernightBuyingPower`, `GetPositionMarketValue`, `GetTodaysRTTradeEquity`.

A manifest name with a golden-tested hand port is emitted as that port. Every other manifest name is emitted as `PL2CS.Runtime.Lib.Generated.F_<Name>`. `LibraryCoverageTests` fails if any of the 522 names is missing from the manifest, fails to compile, is emitted as `Unsupported` or `Undefined`, or is taken from a project `.el` file. `LibraryEquivalenceTests` runs the golden probe once on the hand ports and once with every name forced through its generated class, and requires the same value on every bar.

Series functions advance on every calculated bar, including a call the strategy skipped inside an `if`. See `docs/library.md` and `tools/golden/golden_export.el`.

MultiCharts function source is not in this repository. `python3 tools/libgen/libgen.py <export-dir>` rewrites `src/PL2CS.Runtime/Lib/Generated`, `src/PL2CS.Runtime/Lib/library.json`, and `src/PL2CS.Core/LibraryManifest.g.cs` from a local export, and copies no source text or comments. The export stays out of the repo.

## Sample parity

`pl2cs verify` reads Kevin's MultiCharts export (strategies, bar text, and the trade-list workbooks). The large CSV/xlsx files are not in git. Point `PL2CS_MC_SAMPLES` at the unzipped folder. The xUnit sample test returns immediately when that variable is unset or the folder is missing, so `dotnet test` still passes.

`OB`, `TX_SX`, `os`, and `TE_BHSX` match the workbooks. The `GRlongwave1` and `TX_EKel14` rows are the last measurements from function phase 1, before the full 522-function rollout. Sample parity was not re-run after that rollout. `pl2cs verify` still compares `TX_EKel14` with 60 closed trades and net 2,064,600, and `GRlongwave1` with 36 closed trades and net 404,400.

| Strategy | Fills vs MC | Closed trades | Net profit |
| --- | --- | --- | --- |
| `OB` (14-minute day) | **35 / 35** | 35 / 35 | **1,684,400** exact |
| `TX_SX` (5-minute day) | **22 / 22** | 22 / 22 | **484,600** exact |
| `os` (14-minute TX, 625/fill) | **17 / 17** | 17 / 17 | **−18,250** exact |
| `GRlongwave1` (60-minute TX, 625/fill, MaxBarsBack 50) | **19 / 36** from the start | — | **311,100** vs **404,400**. The remaining gap is an entry-bar stop fill on 2026-08-05 |
| `TE_BHSX` (15-minute TE, MaxBarsBack 400) | **33 / 33** | 33 / 33 | **2,179,750** exact |
| `TX_EKel14` (14-minute + 56-minute Data2, MaxBarsBack 300) | not a full match | 71 vs 60 | **1,701,800** vs **2,064,600**. The Data2 start bar (first calculated bar) is later than MC's 2026-01-09 13:32, so `LowD` returns -1 for the first days |
| `KVRevS02_CDP@TXF_5M` | not run | 87 in the workbook | **−433,350** in the workbook. Missing `_KVf*` sources |

Fill rules and the earlier `TX_EKel14` notes are in [docs/architecture.md](docs/architecture.md). The `GRlongwave1` and `TX_EKel14` figures in that file are older than the phase-1 measurements in the table above. Routing, the series-function engine, and the backtest defaults are in [docs/library.md](docs/library.md).
