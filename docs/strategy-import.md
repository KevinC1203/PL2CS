# Strategy import (.el → C# → backtest / live)

PL2CS turns a PowerLanguage strategy file into a C# `StrategyBase` subclass, compiles it with Roslyn, and runs it on the same bar engine used for historical backtests and incremental live sessions.

## End-to-end flow

```mermaid
flowchart LR
  file[".el source"]
  compile["PowerLanguageCompiler.Compile"]
  roslyn["RoslynPowerLanguageCompiler"]
  factory["Func of StrategyContext to StrategyBase"]
  bt["BacktestEngine / CompiledStrategy.Run"]
  live["LiveSession"]
  file --> compile --> roslyn --> factory
  factory --> bt
  factory --> live
```

1. Read the file (path or embedded resource): `File.ReadAllText(path)`.
2. Compile:

```csharp
var compiler = new RoslynPowerLanguageCompiler();
var compiled = compiler.Compile(source, new CompileRequest
{
    ClassName = "MyStrategy",          // optional; defaults from file name
    EmitIr = false,                    // true only for AST JSON debugging
    LibrarySources = [],               // optional extra .el library files
    PreferGeneratedLibrary = false,      // see docs/library.md
});
if (!compiled.Success)
    throw new InvalidOperationException(string.Join(Environment.NewLine, compiled.Diagnostics));
```

3. **Backtest** (whole series):

```csharp
var instrument = new Instrument { TickSize = 1m, PointValue = 200m, MinBarsBack = 50 };
var result = compiled.Run(instrument, data1Bars, data2Bars);
// or: BacktestEngine.Run(compiled.Factory, instrument, data1Bars, data2Bars);
```

4. **Live** (incremental, shared contract with pine2py):

```csharp
using var session = new LiveSession(compiled.Factory);
session.Initialize(liveConfig);
session.Warmup(historicalBarsPerSeries);
// each live bar:
var intents = session.OnBar("Data1", bar);
// optional tick mode: session.OnTick(...)
// broker report (does not overwrite theoretical position by default):
session.OnFill(fillReport);
// end of file / session:
session.Complete();
```

See [live-interface.md](live-interface.md) and `schemas/live-interface.v1.json` for `Initialize` config, intent shapes, `OnFill`, and `Reconcile`.

## MultiCharts `.pla` files

A `.pla` file is UTF-16 XML; the PowerLanguage body is base64 in `GraphNode/NodeText`. Metadata (`StudyProperties.BarRefValue`, `UpdateOnEveryTick`, signal prefix on `data first="s_…"`) is **not** injected into the script. Lines like `{ CL:60min … }` at the top of exported text are `{…}` **comments** in PL2CS and are ignored at compile time—map timeframe and position limits from `.pla` metadata or host settings.

Extract and compile (single study = first `GraphNode`):

```bash
dotnet run --project src/PL2CS.Cli -- extract-pla study.pla -o study.el --meta study.meta.json
# or: python3 tools/plaimport/plaimport.py study.pla -o study.el
dotnet run --project src/PL2CS.Cli -- transpile study.pla -o /tmp/Strategy.cs
```

### PLA bundles (multiple `GraphNode`s)

Many MultiCharts exports (function libraries + indicators + signals) store **every study** in one `.pla`. Use `PlaStudyFile.ReadBundle` or extract them all:

```bash
dotnet run --project src/PL2CS.Cli -- extract-pla pack.pla --all -o /tmp/bundle
# or: python3 tools/plaimport/plaimport.py extract-all pack.pla -o /tmp/bundle
dotnet run --project src/PL2CS.Cli -- transpile-bundle pack.pla --signal sa_MySignal_60M -o /tmp/Signal.cs
dotnet run --project src/PL2CS.Cli -- backtest-bundle pack.pla --signal sa_MySignal_60M --data bars.csv --maxbarsback 100 --point 200
```

`PlaBundleCompile.CompileSignal` sets `CompileOptions.LibrarySources` to every `f_*` function in the bundle (sorted by id), then compiles the chosen signal/indicators source as the main program. For ad-hoc mixes, pass extra libraries with `transpile` / `backtest --lib other.el` (repeatable).

Drawing calls (`Plot1`, `arw_new`, `Alert`, …) and `getappinfo` / `ai*` constants are **stubbed** for compile and backtest smoke runs (see [library.md](library.md)); they do not paint on a chart.

API: [`PlaStudyFile`](../src/PL2CS.Core/PlaStudyFile.cs), [`PlaBundleCompile`](../src/PL2CS.Core/PlaBundleCompile.cs). Password-protected `.pla` (`IsProtectedByPassword="1"`) is not supported yet.

### Daily OHLC depth (`OpenD` / `CloseD` / `opend` / `closed`)

`OpenD`, `CloseD`, `HighD`, and `LowD` on Data1 use an internal **51-bar daily ring** (`periodsAgo` ≤ 50). `OpenD2` / `CloseD2` allow up to **300** days. A loop that calls `opend(count)` for `count` up to 100 (for example `TR_LEN=100`) will not match MultiCharts if MC reads deeper history unless you use Data2, shorten the loop, or extend the engine in a future change.

## CLI (smoke test)

From the repository root:

```bash
dotnet run --project src/PL2CS.Cli -- transpile examples/ema_cross.el -o /tmp/EmaCross.cs
dotnet run --project src/PL2CS.Cli -- backtest examples/ema_cross.el --data /path/to/bars.csv
dotnet run --project src/PL2CS.Cli -- live-replay examples/ema_cross.el --data /path/to/bars.csv
```

Strategy builtins used by imported studies include `entrydate` / `EntryDate(n)`, `exitdate`, and `GetUserName` (set `Instrument.UserName` for backtests).

## Algo_Trader integration

- Reference the **PL2CS** projects or NuGet package built from this repo; do not fork compiler internals into the host.
- The host owns file pickers, credentials, and broker adapters. It should depend only on:
  - `IPowerLanguageCompiler` / `CompiledStrategy`
  - `LiveSession` (or a thin wrapper that maps intents to your broker API)
- Submodule pin: point `external/PL2CS` (or equivalent) at a commit on `main` that passes CI.
- Strategy text stays on the user machine; only compiled C# runs in-process. No MultiCharts runtime is required.

## Language coverage and the CHM manual

- Supported syntax is defined by `PL2CS.Core` (lexer, parser, analyzer) plus the MultiCharts function library in [library.md](library.md).
- Maintainers can index a local `PowerLanguage.chm` with [tools/chmref/README.md](../tools/chmref/README.md) to list official keywords and compare against the compiler. The committed files `schemas/powerlanguage-chm-index.json` and `schemas/powerlanguage-chm-snapshot.json` are **metadata only** (names and Usage syntax lines), not the manual text.
- Unknown functions fail with diagnostic `PL0200`; bare unknown names with `PL0300`. The generator does not emit silent zeros.

## Diagnostics

| Code | Meaning |
| --- | --- |
| PL0001 | Lexer: unsupported character |
| PL01xx | Parser |
| PL0200 | Unknown function |
| PL0300 | Unknown identifier |
| PL0400 | Roslyn emit error |

Optional `EmitIr` / `pl2cs transpile --ir` writes AST JSON for debugging; it is not a user-facing “explain” mode.