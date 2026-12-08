English | [繁體中文](README.zh-TW.md)

# PL2CS

PowerLanguage / EasyLanguage → C# transpiler, a bar-by-bar runtime, and a MultiCharts parity checker. It is the C# sister of pine2py: a small, SOLID library that Algo_Trader can reference without taking a dependency on a broker SDK.

Everything numeric is `double`. Unsupported syntax and unknown functions are diagnostics with line, column, and a code. They are never compiled as a silent `0`.

## Layout

| Path | Role |
| --- | --- |
| `src/PL2CS.Core` | Lexer, recursive-descent parser, typed AST, semantic checks, C# generator, JSON IR. `LibraryManifest.g.cs` lists the 522 MultiCharts function names. |
| `src/PL2CS.Runtime` | Event-driven bar engine, MultiCharts fill simulator, `IStrategy` / `IPowerLanguageCompiler`. `Lib/` is the series-function engine; `Lib/Generated` is one class per function; `Lib/library.json` is the same list with input modes. |
| `src/PL2CS.Cli` | `pl2cs transpile`, `extract-pla`, `transpile-bundle`, `backtest-bundle`, `backtest`, `golden`, `live-replay` |
| `tests/PL2CS.Tests` | xUnit: language, Roslyn compile, fill rules, the function library, the live session, optional `.pla` bundle smoke (`KvPlaBundleTests`) |
| `docs/` | `architecture.md` (engine), `strategy-import.md` (.el / `.pla` → compile → run), `library.md` (routing, backtest defaults, regeneration), `live-interface.md` (incremental session) |
| `tools/chmref` | Index a local `PowerLanguage.chm` for keyword/function coverage (not shipped in repo) |
| `tools/plaimport` | Extract PowerLanguage from MultiCharts `.pla` (see `pl2cs extract-pla`) |
| `schemas/powerlanguage-chm-*.json` | Committed CHM metadata snapshot for CI (no manual prose) |
| `schemas/live-interface.v1.json` | Shared live-trading JSON contract |
| `tools/libgen` | `libgen.py` rewrites the generated library from a local MultiCharts export. The export is not in this repo. |
| `tools/golden` | `golden_export.el`, the MultiCharts indicator `pl2cs golden` compares against |
| `examples/ema_cross.el` | Public sample: buy the next bar when a fast EMA crosses over a slow EMA, sell the next bar on the cross back, and trail a long with an ATR stop |

`PL2CS.Core` does not reference the runtime. `PL2CS.Runtime` references Core only to host the compiler. Strategies talk to `StrategyContext` (orders, series, daily OHLC). A host wraps `LiveSession` and consumes order intents; the engine keeps the theoretical position.

## Use

```bash
dotnet build PL2CS.slnx
dotnet run --project src/PL2CS.Cli -- transpile strategy.el -o out/Strategy.cs --ir out/Strategy.ir.json
dotnet run --project src/PL2CS.Cli -- backtest strategy.el --data bars.csv --data2 bars2.csv --tick 1 --point 1
dotnet run --project src/PL2CS.Cli -- golden tools/golden/golden_export.el --data bars.txt --mc golden.csv --maxbarsback 50
dotnet run --project src/PL2CS.Cli -- live-replay strategy.el --data bars.csv --mode BarClose
dotnet test PL2CS.slnx -c Release
```

### MultiCharts `.pla` (single study or bundle)

A `.pla` file is UTF-16 XML; PowerLanguage lives in base64 `GraphNode/NodeText`. Extract one study or every `GraphNode` (`f_*` functions, `i_*` indicators, `sa_*` signals), then compile a signal with all bundle functions linked as libraries:

```bash
dotnet run --project src/PL2CS.Cli -- extract-pla study.pla -o study.el --meta study.meta.json
dotnet run --project src/PL2CS.Cli -- extract-pla pack.pla --all -o /tmp/bundle
dotnet run --project src/PL2CS.Cli -- transpile-bundle pack.pla --signal sa_MySignal_60M -o out/Signal.cs
dotnet run --project src/PL2CS.Cli -- backtest-bundle pack.pla --signal sa_MySignal_60M --data bars.csv --maxbarsback 100
# optional extra .el libraries on a plain strategy:
dotnet run --project src/PL2CS.Cli -- transpile strategy.el --lib helper.el -o out/Strategy.cs
```

Python helper: `tools/plaimport/plaimport.py` (`-o` or `--all -o <dir>`). Details, APIs (`PlaStudyFile`, `PlaBundleCompile`), password-protected exports, and drawing / `getappinfo` stubs are in [docs/strategy-import.md](docs/strategy-import.md).

The compiler also supports `while`, `switch symbol` / `case` / `default`, and user-defined functions with `arrays:` locals and ref / array-ref parameters when inlined from bundle libraries.

From another project:

```csharp
var compiled = new RoslynPowerLanguageCompiler().Compile(source, new CompileRequest { ClassName = "MyStrategy" });
var result = compiled.Run(
    new Instrument { Symbol = "SYM", TickSize = 1, PointValue = 1 },
    BarFile.Load("data1.csv"),
    BarFile.Load("data2.csv"));
```

`IStrategy` is the bar callback. `IPowerLanguageCompiler` is the front door Algo_Trader can wrap.

## Live interface

`LiveSession` (`ILiveStrategy`) is the incremental session. `Initialize` sets the symbol, the series, `BarClose` or `Tick` mode, max bars back, point value, and the session template. `Warmup` replays history and discards intents while the theoretical position is built. `OnBar` and `OnTick` return order intents. `OnFill` records a broker fill and does not change that position. `Reconcile` reports drift. `SaveState` / `RestoreState` round-trip a versioned JSON blob. `Complete` ends the session so the final bar matches a finished backtest.

A batch backtest is that same session: the series is warmed up, then the session is completed. The contract is [docs/live-interface.md](docs/live-interface.md). [schemas/live-interface.v1.json](schemas/live-interface.v1.json) is shared verbatim with pine2py.

```bash
dotnet run --project src/PL2CS.Cli -- live-replay strategy.el --data bars.csv --data2 bars2.csv --mode BarClose --stop-mode Local
```

## MultiCharts behavior the engine reproduces

- `double` prices and P&L. Tick rounding: buy stops and sell limits round up to `TickSize`; sell stops and buy limits round down, except a value within 0.006 of the next tick snaps up (`23254.995 → 23255`, `23332.98 → 23332`, `21619.989 → 21619`).
- `CurrentBar` starts at 1 on the first bar after `MaxBarsBack`. Reserved bars are not calculated. Without a user value, `MaxBarsBack` is the larger of the detected constant lookback and `Instrument.MinBarsBack` (MultiCharts' signal default is 50). `Instrument.SpecifiedMaxBarsBack` replaces that: the same number is reserved on every data series, and calculation waits until each series has that many bars.
- `SetStopLoss` is live for the rest of the entry bar (the path after the fill) and, if it does not fill there, for the next bar. After that stop exits, an entry stop that was already working can still fill later on the same path and the stop rearms from the new price. `SetProfitTarget` is a next-bar order: its amount is marked at the close, and an amount of 0 or less is ignored. `setstopposition` is the default (dollars for the whole position); `setstopcontract` is per contract. `setexitonclose` flattens on the last bar of the day.
- `OpenPositionProfit` is the close mark minus one entry commission per contract. The exit commission is charged when the trade closes. `CommissionPerFill` is deducted on each fill. A round turn is two fills.
- `Month(Date)` is the integer month inside EasyLanguage `YYYMMDD`. Floating-point `date/100` leaves the day behind (July 8 becomes 7.08), so `month(date) <> 7` would never be false.
- `PositionProfit(1)` is the last **closed** trade, not the open profit. `EntryPrice(0)` is the open entry; `EntryPrice(n)` is the nth last closed entry.
- `vars: c1(c)` parses as a series initializer. The same form accepts `c` / `close`, `o` / `open`, `h` / `high`, `l` / `low`, `v` / `volume`, `d` / `date`, and `t` / `time`. The variable starts at 0, and the compiler emits warning `PL0110`, because MultiCharts' initial value for a series initializer is unverified.
- `AvgTrueRange` and the ATR inside `KeltnerChannel` are a simple average of true range. `BollingerBand` is `Average + deviations * population StdDev`. `XAverage` seeds with the price on the first calculated bar (after `MaxBarsBack`), then `Factor * Price + (1 - Factor) * XAvg` with `Factor = 2 / (Length + 1)`.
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

More of the fill rules are in [docs/architecture.md](docs/architecture.md). Routing, the series-function engine, and the backtest defaults are in [docs/library.md](docs/library.md).
