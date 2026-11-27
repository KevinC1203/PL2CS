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
PL2CS_MC_SAMPLES=/path/to/mc-samples dotnet run --project src/PL2CS.Cli -- verify --samples "$PL2CS_MC_SAMPLES"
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
- `CurrentBar` starts at 1 on the first bar after `MaxBarsBack`. The reserved bars still update series. Orders are ignored until `CurrentBar >= 1`. `MaxBarsBack` is the largest constant lookback, tracked per data stream.
- `SetStopLoss` / `SetProfitTarget` arm a protective order for the **next bar only**, and only if that bar's script called them.
- `PositionProfit(1)` is the last **closed** trade, not the open profit.
- `AvgTrueRange` is a simple average of true range (this is what the OB stop distances match). `KeltnerChannel` is `Average ± factor * Wilder ATR`.
- `HighD` / `LowD` / `CloseD` / `OHLCPeriodsAgo2(1, …)` split bars on the calendar date, so a night session that crosses midnight is two days. Missing days return 0, which is why `LL = min(LL, LowD(n))` can collapse until 18 days exist.
- Intrabar path when only OHLC is known: open closer to the high walks Open→High→Low→Close; otherwise Open→Low→High→Close, including an exact midpoint. Stops fill at the stop unless the open has gapped through, in which case the fill is the open.
- `this bar on close` fills at the close after the script, before the next bar's market orders. A market entry at the open and a close exit on the same bar are one round trip.
- Default `MaxEntriesPerDirection` is 1.
- When a Data2 bar closes inside a Data1 bar, the script runs again. Plain variables reload from the last committed bar; `intrabarpersist` variables keep the intrabar value. The last pass's orders are the ones sent.

## Sample parity

`pl2cs verify` reads Kevin's MultiCharts export (strategies, bar text, and the trade-list workbooks). The large CSV/xlsx files are not in git. Point `PL2CS_MC_SAMPLES` at the unzipped folder.

| Strategy | Result |
| --- | --- |
| `OB` (14-minute day session) | **35 / 35** fills, net **1,684,400** |
| `TX_SX` (5-minute day session) | **22 / 22** fills, net **484,600** |
| `TX_EKel14` (14-minute full session + 56-minute Data2) | Open trade **#61** entry matches (2026-10-12 09:20 @ 49067 × 2). Closed net equals **2,064,600**. The closed list is not fill-by-fill: the published first short is 2026-01-09 13:46, and on that signal bar `close > HH` is false because 30449 is below the 14-calendar-day high 30676. The engine enters on the next breakout (2026-01-10 01:38) and covers on the same bar the report does. |

Details and the other fill rules are in [docs/architecture.md](docs/architecture.md).
