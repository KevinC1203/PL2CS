# MultiCharts function library in PL2CS

PL2CS ships every function of the MultiCharts PowerLanguage library that was exported from
MultiCharts (522 names; the export log lists 3 more entries that could not be exported).

## Routing (what the transpiler emits)

`src/PL2CS.Core/LibraryManifest.g.cs` lists every name with its input kinds. For a call to one of
these names the generator emits, in this order:

1. the golden-tested Phase-1 port (`Builtins.Sigs` / `CSharpGenerator.HandPorted`) when there is one;
2. otherwise the generated class `PL2CS.Runtime.Lib.Generated.F_<Name>`.

A manifest name never resolves to a project `.el` file (such files are ignored) and never to the
`Unsupported` stub. `F(...)[k]` always uses the generated class. `LibraryCoverageTests` fails if any
of the 522 names is unresolved, routed elsewhere, or its class or signature is missing.
`LibraryEquivalenceTests` runs the golden probe with both implementations and requires them to match
bar for bar.

## Series-function engine (`src/PL2CS.Runtime/Lib`)

- One instance per call site. Variables keep bar history; a new bar pushes it, and a
  recalculation of the same bar (a new pass) rolls back non-IntrabarPersist variables.
- Series functions run on every calculated bar. A caller runs any series child it skipped on a
  bar at the end of that bar; strategy-level sites are run by the engine after `OnBar`.
- numericseries arguments: prices and variables are passed with their history; a price-only
  expression is evaluated on earlier bars on demand; a price-only (non-series) function, or an
  expression containing one, is evaluated on earlier bars through a shifted host (`ShiftHost`),
  so it has real values before its first call. Other expressions are recorded per call site; bars
  before the first record read the first value.
- numericref arguments write the caller's variable; `ref[k]` reads that variable's history.
- `F(...)[k]` of a price-only function is evaluated k bars back with `ExecOffset = k`; for a series
  function it reads the call site's history.
- Arrays have upper bounds per dimension (`a[10]` holds 0..10); an out-of-range index raises a
  runtime error (`PLRuntimeException`). Strategy code can declare `arrays:` and pass them.
- Loops evaluate the end bound once; a loop running more than `LibFunction.MaxLoopIterations`
  iterations on one bar raises a runtime error.

## Backtest defaults

Things a historical backtest has no source for return fixed values (`LibHost`):

| Area | Value |
|---|---|
| Quotes (`InsideAsk`, `InsideBid`, `CurrentAsk`, `CurrentBid`) | the bar's close |
| Drawing (`TL_*`, `Text_*`, `Arw_*`, `Rectangle`, `TPO`) | ids are handed out, nothing is drawn; `*_Exist` false |
| Broker / accounts / positions (`GetAccount*`, `GetPosition*`, `GetRT*`) | 0 / empty; functions MultiCharts marks "not implemented" raise that runtime error |
| Sessions | one session per day, 00:00-24:00 |
| `DailyLimit` | 0 (no limit) |
| `GetAppInfo` | highest/lowest displayed value = bar high/low, display date-times = bar date-time, platform 1, others 0 |
| Calc/update date-times | the bar's date-time |
| `BarStatus` | 2 (bar closed) |
| Currency conversion, portfolio money management | amount unchanged / the given default |
| `Print`, `Alert`, `SetCustomFitnessValue` | collected in `LibHost.Output` / ignored |
| Background colour | black |
| Ticks / UpTicks / DownTicks / OpenInt | Volume / Volume / 0 / 0 (bars carry one volume field) |

## Regenerating

The generator reads MultiCharts' exported function texts, which are not part of this repository:

```
python3 tools/libgen/libgen.py <dir with the exported .txt functions>
```

It rewrites `src/PL2CS.Runtime/Lib/Generated/*.g.cs`, `src/PL2CS.Runtime/Lib/library.json` and
`src/PL2CS.Core/LibraryManifest.g.cs`. The generated code contains no source text or comments
from MultiCharts.
