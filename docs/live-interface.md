# Shared live-trading interface v1

Language-neutral contract for an incremental strategy session. PL2CS implements it on `ILiveStrategy` / `LiveSession`. The same field names, enum values, and semantics are the contract the Python engine follows, so a host can wrap either runtime.

Prices and cash amounts are decimal strings in JSON (the engine writes the round-trip form of its binary value, which may use an exponent). Timestamps are exchange-local ISO-8601 with a numeric offset, for example `2024-06-03T09:00:00+08:00`.

## Owner decisions

1. Order timing v1: evaluation at bar close and intrabar on every tick (IOG). The strategy declares its mode.
2. Stops and targets: both modes, chosen per order. `Local` means the engine monitors price and emits a `Market` intent when the order is triggered. `Broker` means the engine emits a `Stop`, `Limit`, or `StopLimit` intent for the broker to hold.
3. A host may later execute a JSON IR directly. The contract does not depend on a language runtime.
4. The source of truth for position is the engine's theoretical position. Broker fills and broker positions only reconcile (they report drift). They never overwrite theoretical state automatically.
5. This repository owns the interface and the engine implementation.

## Lifecycle

`ILiveStrategy` is one session.

- `Initialize(config)` — `strategyId`, `symbols`, `series` (`Data1`, `Data2`, …, each with `interval`), `mode` (`BarClose` or `Tick`), `maxBarsBack`, `pointValue`, `sessionTemplateId`.
- `Warmup(historical bars per series)` — replays history. Intents are discarded. The theoretical position and the study state are built. The last warmed bar stays open so a later live bar can continue the same session. A finished backtest calls `Complete`.
- `OnBar(seriesId, bar) -> intents` — one completed OHLCV bar. `time` is the exchange timestamp.
- `OnTick(seriesId, tick) -> intents` — `Tick` mode only. The engine maintains the forming bar.
- `OnFill(FillReport)` — `intentId`, `price`, `qty`, `time`. The theoretical model fills itself with its existing bar rules. The broker fill is stored for reconciliation and slippage. It does not change the theoretical position.
- `Reconcile(BrokerPositionSnapshot) -> ReconcileReport` — `theoreticalQty`, `brokerQty`, `drift` (`brokerQty - theoreticalQty`), `suggestedAction`. No auto-correction. `suggestedAction` is `None` when `drift` is 0 and `Review` otherwise.
- `SaveState() -> JSON` — a versioned blob (`version` is `1`). `RestoreState(blob)` rebuilds the session by replaying that blob through a new strategy instance from the same factory. Restore plus the bars that follow equals an uninterrupted run.
- `Complete()` — the host signals that the session (or a finite replay file) has ended. The open bar is committed. End-of-data `setexitonclose` is applied. The call is idempotent and returns the intents produced while closing. A backtest calls it so the final bar matches a finished historical run. A later `OnBar` after `Complete` is rejected.
- Position query — `qty` (signed contracts), `avgEntry` (decimal string; `"0"` when flat), `openEntries` (entry names still open), `marketPosition` (`Flat`, `Long`, or `Short`).

`config.stopMode` is `Local` or `Broker`. It is the mode of orders the study does not tag itself. The host may change it between orders with `SetStopMode`. There is no study syntax for a per-order mode; the mode in force when the engine builds the order is the one that order keeps.

`sessionTemplateId` `calendar-day` (the default) ends the session on a calendar-date change. `continuous` does not. Any other id is stored and treated as `calendar-day`. `Complete` is always a session end.

`series[].interval` is a positive number of minutes, or `D`, or `W`. Tick buckets are aligned to that size on the exchange clock.

## OrderIntent

| Field | Values |
| --- | --- |
| `kind` | `order` |
| `intentId` | Deterministic `strategyId:barIndex:orderName:seq` |
| `action` | `Buy`, `Sell`, `SellShort`, `BuyToCover` |
| `qty` | Positive contract count |
| `orderType` | `Market`, `Limit`, `Stop`, `StopLimit` |
| `price` | Decimal string. `"0"` on a market. The limit price on a limit. |
| `stopPrice` | Decimal string. The trigger on a stop. `"0"` otherwise. |
| `timing` | `ThisBarClose`, `NextBarOpen`, `Intrabar` |
| `stopMode` | `Local`, `Broker` |
| `orderName` | Study signal name |
| `fromEntry` | Entry name this exit is tied to. Empty when the study did not name one. |
| `ocoGroup` | Empty when the order is not in a group. |
| `validity` | `OneBar` or `GTC`. The engine emits `OneBar`, matching a next-bar working set. |
| `replacesIntentId` | Previous intent this order replaces. Empty when it does not. |

`CancelIntent` is `{ "kind": "cancel", "intentId" }`. A `OneBar` broker order that did not fill is cancelled when the bar closes. A new order with the same name cancels the working one and sets `replacesIntentId`.

`Local` stops and targets are not sent as resting orders. When the theoretical model fills them, the engine emits a `Market` intent. `Broker` stops and targets are emitted as `Stop` or `Limit` when they are armed. The theoretical model still fills on its own rules; the broker's later `OnFill` is slippage only.

`SetStopLoss` and `SetProfitTarget` use the order's `stopMode`. An amount that is not positive still places no target. `setstopposition` and `setstopcontract` are unchanged. `setexitonclose` is an engine market named `End of Day Exit` at the session end (`timing` `ThisBarClose`), not a resting broker stop.

## State blob

```json
{ "version": 1, "config": {}, "events": [], "sealed": false }
```

`events[]` is the input log: `warmup`, `bar`, `tick`, `fill`. Restore replays it. `sealed` means `Complete` had been called.

## What a backtest is

`BacktestEngine.Run` creates a `LiveSession`, initializes it from the instrument, warms up the full series (so the next bar's date and `IsLastBar` match a historical study), and calls `Complete`. The bar loop itself only extends true range, data alignment, and day boundaries through the bar it is on.

Feeding those same bars through `OnBar` (data2 bars first when timestamps tie) and then `Complete`, with theoretical fills, reproduces the backtest trade list for studies that do not read future-bar functions.

## Semantic gaps versus MultiCharts IOG

- Bar-close fills still walk the four-point OHLC path (open toward the nearer extreme, then the far extreme, then the close). Tick mode walks the real tick prices. The same OHLC can fill differently. A tick-mode order becomes working on a later tick; it does not fill on the tick that generated it. MultiCharts can also fill an IOG order inside the signal bar using its own bar-magnifier assumptions. This engine does not replay a synthetic path inside a tick bar.
- `setexitonclose` uses the session template (calendar date, or only `Complete`). It does not know an exchange session clock.
- `IsLastBar`, `NextBarDate`, and `SessionLastBar` see only bars received so far. Warmup of a prefix calculates that prefix's last bar as the last bar; a later live bar does not revise it. A backtest loads the whole series before the first calculation.
- In `BarClose` mode a Data2 bar is applied when the Data1 bar that contains it is calculated, which matches the historical engine. The host should append Data2 bars before that Data1 bar. In `Tick` mode a Data2 bar that arrives while Data1 is forming recalculates immediately.
- Only Data1 and Data2 are calculated.
- The study has one net position. `openEntries` is that entry's name, not a pyramid of separate entries. `MaxEntriesPerDirection` is unchanged.
- Broker partial fills, rejects, and quantity mismatches are recorded and do not change the theoretical quantity.
- `from entry`, OCO groups, `StopLimit`, and `GTC` are fields on the contract. The study language does not emit them yet. `SetBreakEven` and trailing stops are not part of this engine.
- Tick buckets are aligned to the clock in `timeOffset`, not to an exchange session open.
- `SaveState` stores inputs and replays them. It does not snapshot native library objects. Restore matches an uninterrupted run when the study is a function of the bars, ticks, and fills.
