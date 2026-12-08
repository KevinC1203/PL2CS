[English](README.md) | 繁體中文

# PL2CS

PowerLanguage / EasyLanguage → C# 轉譯器、逐 bar 的執行期，以及 MultiCharts 對照檢查。它是 pine2py 的 C# 姊妹專案：一個小的 SOLID 函式庫，讓 Algo_Trader 可以直接參考，不必相依任何券商 SDK。

所有數值都是 `double`。不支援的語法與未知函式會變成診斷，帶有行、欄與代碼。它們不會被默默編成 `0`。

## 配置

| 路徑 | 用途 |
| --- | --- |
| `src/PL2CS.Core` | 詞法分析、遞迴下降剖析器、有型別的 AST、語意檢查、C# 產生器、JSON IR。`LibraryManifest.g.cs` 列出 522 個 MultiCharts 函式名稱。 |
| `src/PL2CS.Runtime` | 事件驅動的 bar 引擎、MultiCharts 成交模擬、`IStrategy` / `IPowerLanguageCompiler`。`Lib/` 是序列函式引擎；`Lib/Generated` 每個函式一個類別；`Lib/library.json` 是同一份清單，並帶有參數模式。 |
| `src/PL2CS.Cli` | `pl2cs transpile`、`extract-pla`、`transpile-bundle`、`backtest-bundle`、`pl2cs backtest`、`pl2cs golden`、`pl2cs live-replay` |
| `tests/PL2CS.Tests` | xUnit：語言、Roslyn 編譯、成交規則、函式庫、即時工作階段；可選 `.pla` 套件煙霧測試（`KvPlaBundleTests`） |
| `docs/` | `architecture.md`（引擎）、`strategy-import.md`（`.el` / `.pla` → 編譯 → 執行）、`library.md`（路由、回測預設值、重新產生）、`live-interface.md`（增量工作階段） |
| `tools/chmref` | 索引本機 `PowerLanguage.chm`，對照關鍵字／函式覆蓋（repo 不含 CHM 本體） |
| `tools/plaimport` | 從 MultiCharts `.pla` 抽出 PowerLanguage（見 `pl2cs extract-pla`） |
| `schemas/powerlanguage-chm-*.json` | 已提交的 CHM 中繼資料快照（供 CI；非手冊全文） |
| `schemas/live-interface.v1.json` | 共用的即時交易 JSON 契約 |
| `tools/libgen` | `libgen.py` 依本機的 MultiCharts 匯出重寫產生出來的函式庫。該匯出不在這個 repo。 |
| `tools/golden` | `golden_export.el`，供 `pl2cs golden` 對照的 MultiCharts 指標 |
| `examples/ema_cross.el` | 公開範例：快 EMA 向上穿越慢 EMA 時，下一根 bar 買進；反向穿越時下一根 bar 賣出；多單以 ATR 移動停損出場 |

`PL2CS.Core` 不參考執行期。`PL2CS.Runtime` 參考 Core 只是為了掛載編譯器。策略透過 `StrategyContext` 下單、讀序列、讀每日 OHLC。宿主包一層 `LiveSession`，消費委託意圖；理論部位由引擎自己維護。

## 使用

```bash
dotnet build PL2CS.slnx
dotnet run --project src/PL2CS.Cli -- transpile strategy.el -o out/Strategy.cs --ir out/Strategy.ir.json
dotnet run --project src/PL2CS.Cli -- backtest strategy.el --data bars.csv --data2 bars2.csv --tick 1 --point 1
dotnet run --project src/PL2CS.Cli -- golden tools/golden/golden_export.el --data bars.txt --mc golden.csv --maxbarsback 50
dotnet run --project src/PL2CS.Cli -- live-replay strategy.el --data bars.csv --mode BarClose
dotnet test PL2CS.slnx -c Release
```

### MultiCharts `.pla`（單一 study 或整套套件）

`.pla` 為 UTF-16 XML；PowerLanguage 在 base64 的 `GraphNode/NodeText` 裡。可抽出單一 study，或一次抽出所有 `GraphNode`（`f_*` 函式、`i_*` 指標、`sa_*` 訊號），再以 bundle 內全部函式當 library 編譯某一個訊號：

```bash
dotnet run --project src/PL2CS.Cli -- extract-pla study.pla -o study.el --meta study.meta.json
dotnet run --project src/PL2CS.Cli -- extract-pla pack.pla --all -o /tmp/bundle
dotnet run --project src/PL2CS.Cli -- transpile-bundle pack.pla --signal sa_MySignal_60M -o out/Signal.cs
dotnet run --project src/PL2CS.Cli -- backtest-bundle pack.pla --signal sa_MySignal_60M --data bars.csv --maxbarsback 100
# 一般 .el 策略可重複指定額外 library：
dotnet run --project src/PL2CS.Cli -- transpile strategy.el --lib helper.el -o out/Strategy.cs
```

Python 輔助：`tools/plaimport/plaimport.py`（`-o` 或 `--all -o <dir>`）。API（`PlaStudyFile`、`PlaBundleCompile`）、密碼保護匯出、繪圖／`getappinfo` stub 等細節見 [docs/strategy-import.md](docs/strategy-import.md)。

編譯器另支援 `while`、`switch symbol` / `case` / `default`，以及從 bundle library 內嵌時的 user function（含 `arrays:` 區域變數與 ref／array-ref 參數）。

從另一個專案：

```csharp
var compiled = new RoslynPowerLanguageCompiler().Compile(source, new CompileRequest { ClassName = "MyStrategy" });
var result = compiled.Run(
    new Instrument { Symbol = "SYM", TickSize = 1, PointValue = 1 },
    BarFile.Load("data1.csv"),
    BarFile.Load("data2.csv"));
```

`IStrategy` 是每根 bar 的回呼。`IPowerLanguageCompiler` 是 Algo_Trader 可以包起來的入口。

## 即時介面

`LiveSession`（`ILiveStrategy`）是增量的工作階段。`Initialize` 設定商品、序列、`BarClose` 或 `Tick` 模式、最大回溯根數、點值與交易時段範本。`Warmup` 重播歷史並丟棄委託意圖，同時把理論部位建立起來。`OnBar` 與 `OnTick` 回傳委託意圖。`OnFill` 記錄券商成交，不改動理論部位。`Reconcile` 回報部位落差。`SaveState` / `RestoreState` 以帶版本的 JSON 往返。`Complete` 結束工作階段，讓最後一根 bar 與一份做完的回測一致。

批次回測就是同一個工作階段：先暖機整段序列，再結束工作階段。契約在 [docs/live-interface.md](docs/live-interface.md)。[schemas/live-interface.v1.json](schemas/live-interface.v1.json) 與 pine2py 逐字共用。

```bash
dotnet run --project src/PL2CS.Cli -- live-replay strategy.el --data bars.csv --data2 bars2.csv --mode BarClose --stop-mode Local
```

## 引擎對齊的 MultiCharts 行為

- 價格與損益都是 `double`。Tick 取整：買進停損與賣出限價向上取整到 `TickSize`；賣出停損與買進限價向下取整，但距離下一檔 tick 在 0.006 以內會向上靠（`23254.995 → 23255`、`23332.98 → 23332`、`21619.989 → 21619`）。
- `CurrentBar` 在 `MaxBarsBack` 之後的第一根 bar 從 1 開始。被保留的 bar 不計算。沒有使用者指定的值時，`MaxBarsBack` 取偵測到的常數回看與 `Instrument.MinBarsBack` 的較大者（MultiCharts 訊號的預設是 50）。`Instrument.SpecifiedMaxBarsBack` 會取代上述兩者：每個資料序列都保留同一個數字，而且要每個序列都累積到那麼多根 bar 才開始計算。
- `SetStopLoss` 在進場那根 bar 剩下的路徑上就生效；若那裡沒有成交，下一根 bar 也生效。該停損出場之後，原本已經掛著的進場停損仍可能在同一條路徑上稍後成交，停損再從新價格重新武裝。`SetProfitTarget` 是下一根 bar 的委託，金額以收盤計，金額小於或等於 0 時略過。`setstopposition` 是預設（整筆部位的金額）；`setstopcontract` 是每口。`setexitonclose` 在當日最後一根 bar 平倉。
- `OpenPositionProfit` 是以收盤計的未平倉損益，再減去每口一筆進場手續費。出場手續費在交易平倉時才扣。每一筆成交扣一次 `CommissionPerFill`。來回是兩筆成交。
- `Month(Date)` 是 EasyLanguage `YYYMMDD` 裡的整數月份。浮點的 `date/100` 會把日留在小數（7 月 8 日變成 7.08），因此 `month(date) <> 7` 整個月都不會是假。
- `PositionProfit(1)` 是最近一筆**已平倉**交易，不是未平倉損益。`EntryPrice(0)` 是未平倉的進場價；`EntryPrice(n)` 是倒數第 n 筆已平倉進場價。
- `vars: c1(c)` 剖析成序列初值。同樣的寫法接受 `c` / `close`、`o` / `open`、`h` / `high`、`l` / `low`、`v` / `volume`、`d` / `date`、`t` / `time`。變數從 0 開始，編譯器發出警告 `PL0110`，因為 MultiCharts 對序列初值的起始值尚未核對。
- `AvgTrueRange` 以及 `KeltnerChannel` 裡的 ATR 是真實波幅的簡單平均。`BollingerBand` 是 `Average + deviations * population StdDev`。`XAverage` 以第一根計算 bar（`MaxBarsBack` 之後）的價格當種子，之後是 `Factor * Price + (1 - Factor) * XAvg`，`Factor = 2 / (Length + 1)`。
- `Summation` 由新到舊把 `Price[0]` 加到 `Price[Length - 1]`。`StdDev` 在資料型別為 1（母體）時除以 `Length`，其餘除以 `Length - 1`；該變異數不是正數時回傳 0。
- `HighD` / `LowD` / `CloseD` / `OpenD`（`OHLCPeriodsAgo`，50 日）與 `HighD2` / `LowD2` / `CloseD2` / `OpenD2`（`OHLCPeriodsAgo2`，300 日）依日曆日切 bar，所以跨越午夜的夜盤算兩天。日從 CurrentBar 1（第一根計算 bar）開始累積：`MaxBarsBack` 保留的 bar 不會被看到，第一天可以是不完整的一天，還沒看過的日（或超過上限）回傳 -1。因此 `LL = min(LL, LowD(n))` 在算出 n 天之前會讀到 -1。`CloseD2` 就是這個內建函式。
- `F(...)[k]` 一律使用產生出來的類別。只看價格的函式會往回 k 根 bar 計算，並把 `ExecOffset` 設成 k。序列函式讀取該呼叫點自己的歷史。`HighestBar(...)[k]` 這類 bar 計數會加上 `ExecOffset`，所以結果仍是相對於目前這根 bar。
- `crosses above` 與 `crosses below` 可以接函式呼叫與其他計算出來的運算元。前一值來自每次比較時寫入的、屬於該呼叫點的序列。
- 選擇權類別代碼是 `Call = 3`、`Put = 2`。
- `LD` 是 `LTD` 的別名。兩者都呼叫 `LastTradingDate`：當月最後一個平日，再往前數那麼多個平日。二月一律以 28 日計算。`LD` 不是 522 個清單名稱之一。
- 只有 OHLC 時的棒內路徑：開盤較靠近最高價時走 Open→High→Low→Close；其餘情況（含開盤正好在中點）走 Open→Low→High→Close。停損以停損價成交；開盤已經跳空穿過時，成交價是開盤價。
- `this bar on close` 在腳本結束後、下一根 bar 的市價單之前，以收盤價成交。開盤的市價進場與同一根 bar 的收盤出場是一筆來回。
- `MaxEntriesPerDirection` 的預設是 1。
- Data2 的一根 bar 收在 Data1 這根 bar 裡面時，腳本會再跑一次。一般變數從上一根已提交的 bar 重新載入；`intrabarpersist` 變數保留棒內的值。送出的是最後一次計算的委託。

## 函式庫

執行期包含從 MultiCharts 匯出的全部函式：522 個名稱，列在 `tests/PL2CS.Tests/McFunctionNames.cs` 與 `src/PL2CS.Core/LibraryManifest.g.cs`。匯出紀錄另有 3 個無法匯出的項目。這 3 個不在 522 之中。

522 個裡，446 個由 bar 與參數計算得出。67 個依賴回測環境的預設值；清單上記著類別（`drawing`、`broker`、`quotes`、`session`、`symbol`、`portfolio`、`output`、`app`）。歷史回測沒有這些東西的即時來源，代替用的數值寫在 `docs/library.md`。9 個是錯誤 stub。產生出來的程式會丟出執行期錯誤，訊息寫著該函式尚未實作，這與 MultiCharts 自己的原始碼對這些名稱的寫法相同：`GetAccountLotSize`、`GetBDAccountEquity`、`GetBDAccountNetWorth`、`GetBDCashBalance`、`GetBDDayTradingBuyingPower`、`GetBDMarginRequirement`、`GetBDOvernightBuyingPower`、`GetPositionMarketValue`、`GetTodaysRTTradeEquity`。

清單上的名稱若已有經過 golden 測試的手寫移植，就產出那個移植；其餘清單名稱產出 `PL2CS.Runtime.Lib.Generated.F_<Name>`。`LibraryCoverageTests` 會在 522 個名稱之中有任何一個不在清單裡、編譯失敗、被編成 `Unsupported` 或 `Undefined`、或改由專案裡的 `.el` 檔提供時失敗。`LibraryEquivalenceTests` 把 golden 探針跑兩次：一次用手寫移植，一次把每個名稱都強制走產生出來的類別，並要求每一根 bar 的值相同。

序列函式在每一根計算 bar 上都會前進，包含策略在 `if` 裡跳過的呼叫。見 `docs/library.md` 與 `tools/golden/golden_export.el`。

MultiCharts 的函式原始碼不在這個儲存庫裡。`python3 tools/libgen/libgen.py <export-dir>` 會依本機匯出重寫 `src/PL2CS.Runtime/Lib/Generated`、`src/PL2CS.Runtime/Lib/library.json` 與 `src/PL2CS.Core/LibraryManifest.g.cs`，而且不複製任何原始碼文字或註解。該匯出留在 repo 之外。

更多成交規則在 [docs/architecture.md](docs/architecture.md)。路由、序列函式引擎與回測預設值在 [docs/library.md](docs/library.md)。
