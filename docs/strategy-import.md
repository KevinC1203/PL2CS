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

## CLI (smoke test)

From the repository root:

```bash
dotnet run --project src/PL2CS.Cli -- transpile examples/ema_cross.el -o /tmp/EmaCross.cs
dotnet run --project src/PL2CS.Cli -- backtest examples/ema_cross.el --data /path/to/bars.csv
dotnet run --project src/PL2CS.Cli -- live-replay examples/ema_cross.el --data /path/to/bars.csv
```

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