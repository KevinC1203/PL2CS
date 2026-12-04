using PL2CS.Runtime;

if (args.Length == 0)
{
    Console.WriteLine("""
        pl2cs transpile <file.el> -o <out.cs> [--ir <out.json>] [--name Class]
        pl2cs backtest <file.el> --data <bars.csv> [--data2 <bars.csv>] [--tick 1] [--point 200] [--maxbarsback N] [--trades out.csv]
        pl2cs verify --samples <mc-samples-dir>
        pl2cs golden <golden_export.el> --data <bars.txt> --mc <golden.csv> --maxbarsback N [--data2 <bars.txt>]
        """);
    return 1;
}

var cmd = args[0].ToLowerInvariant();
try
{
    return cmd switch
    {
        "transpile" => Transpile(args),
        "backtest" => Backtest(args),
        "verify" => Verify(args),
        "golden" => Golden(args),
        _ => Fail($"Unknown command '{cmd}'.")
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static int Golden(string[] args)
{
    var file = Need(args, 1);
    var data = Opt(args, "--data") ?? throw new InvalidOperationException("--data is required");
    var mc = Opt(args, "--mc") ?? throw new InvalidOperationException("--mc is required");
    var data2 = Opt(args, "--data2");
    int mbb = int.Parse(Opt(args, "--maxbarsback") ?? throw new InvalidOperationException("--maxbarsback is required (the study's user-specified value)"));
    var compiled = new RoslynPowerLanguageCompiler().Compile(GoldenProbe.Strip(File.ReadAllText(file)), new CompileRequest { ClassName = "GoldenProbe" });
    PrintDiags(compiled);
    if (!compiled.Success) return 1;
    var bars = BarFile.Load(data);
    var ctx = new StrategyContext(new Instrument { SpecifiedMaxBarsBack = mbb }, bars, data2 == null ? null : BarFile.Load(data2));
    ctx.Run(compiled.Factory(ctx));
    var report = GoldenProbe.Compare(ctx, bars, File.ReadAllText(mc));
    Console.WriteLine(report);
    return report.Ok ? 0 : 2;
}

static int Transpile(string[] args)
{
    var file = Need(args, 1);
    var outPath = Opt(args, "-o") ?? Path.ChangeExtension(file, ".cs");
    var ir = Opt(args, "--ir");
    var name = Opt(args, "--name");
    var src = File.ReadAllText(file);
    var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest
    {
        ClassName = name ?? Path.GetFileNameWithoutExtension(file),
        EmitIr = ir != null
    });
    PrintDiags(compiled);
    if (!compiled.Success) return 1;
    File.WriteAllText(outPath, compiled.CSharp);
    Console.WriteLine($"Wrote {outPath}");
    if (ir != null && compiled.IrJson != null)
    {
        File.WriteAllText(ir, compiled.IrJson);
        Console.WriteLine($"Wrote {ir}");
    }
    return 0;
}

static int Backtest(string[] args)
{
    var file = Need(args, 1);
    var data = Opt(args, "--data") ?? throw new InvalidOperationException("--data is required");
    var data2 = Opt(args, "--data2");
    double tick = double.Parse(Opt(args, "--tick") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
    double point = double.Parse(Opt(args, "--point") ?? "200", System.Globalization.CultureInfo.InvariantCulture);
    double commission = double.Parse(Opt(args, "--commission") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
    int? maxBarsBack = Opt(args, "--maxbarsback") is string mbb
        ? int.Parse(mbb, System.Globalization.CultureInfo.InvariantCulture)
        : null;
    var compiled = new RoslynPowerLanguageCompiler().Compile(File.ReadAllText(file), new CompileRequest
    {
        ClassName = Path.GetFileNameWithoutExtension(file)
    });
    PrintDiags(compiled);
    if (!compiled.Success) return 1;
    var result = compiled.Run(new Instrument { TickSize = tick, PointValue = point, CommissionPerFill = commission, PriceScale = tick == 1 ? 1 : 100, MinMove = tick == 1 ? 1 : tick * 100, MinBarsBack = 50, SpecifiedMaxBarsBack = maxBarsBack }, BarFile.Load(data), data2 == null ? null : BarFile.Load(data2));
    var tradesPath = Opt(args, "--trades");
    WriteTrades(result, tradesPath);
    Console.WriteLine($"Closed trades: {result.Trades.Count}");
    Console.WriteLine($"Closed net profit: {result.ClosedNetProfit:0}");
    if (result.OpenTrade != null)
        Console.WriteLine($"Open: {result.OpenTrade.EntrySignal} {result.OpenTrade.EntryTime:yyyy-MM-dd HH:mm} @{result.OpenTrade.EntryPrice} x{result.OpenTrade.Quantity}");
    return 0;
}

static int Verify(string[] args)
{
    var dir = Opt(args, "--samples") ?? Environment.GetEnvironmentVariable("PL2CS_MC_SAMPLES")
        ?? throw new InvalidOperationException("Pass --samples or set PL2CS_MC_SAMPLES.");
    var inst = new Instrument { Symbol = "TX", TickSize = 1, PointValue = 200, MinBarsBack = 50 };
    var compiler = new RoslynPowerLanguageCompiler();
    int failures = 0;
    failures += RunOne(compiler, inst, dir, "OB.txt", "TX~ 14 min.txt", null, "TX~  OB 策略回測績效報告.xlsx", 35, 1_684_400, false);
    failures += RunOne(compiler, inst, dir, "TX_SX.txt", "TX~ 5 分鐘.txt", null, "TX~  TX_SX 策略回測績效報告.xlsx", 22, 484_600, false);
    // Kevin's strategy property. 300 is reserved on Data1 and on the 56-minute Data2.
    failures += RunOne(compiler, inst, dir, "TX_EKel14.txt", "TX~ 14 分鐘.txt", "TX~ 56 分鐘.txt", "TX~  TX_EKel14 策略回測績效報告.xlsx", 60, 2_064_600, true, strict: false, specifiedMaxBarsBack: 300);
    var batch2 = Opt(args, "--batch2") ?? Environment.GetEnvironmentVariable("PL2CS_MC_BATCH2");
    if (!string.IsNullOrWhiteSpace(batch2))
        failures += VerifyBatch2(compiler, batch2);
    return failures == 0 ? 0 : 1;
}

static int VerifyBatch2(IPowerLanguageCompiler compiler, string dir)
{
    int failures = 0;
    var tx = new Instrument { Symbol = "TX", TickSize = 1, PointValue = 200, PriceScale = 1, MinMove = 1, CommissionPerFill = 625, MinBarsBack = 50 };
    var te = new Instrument { Symbol = "TE", TickSize = 0.05, PointValue = 4000, PriceScale = 100, MinMove = 5, CommissionPerFill = 625, MinBarsBack = 50 };
    failures += RunOne(compiler, tx, dir, "GRlongwave1.txt", "~TX 60 Minutes.txt", null, "~TX  GRlongwave1; TG_Alert_signal Backtesting Strategy Performance Report.xlsx", 36, 404400, false, strict: false, specifiedMaxBarsBack: 50);
    failures += RunOne(compiler, tx, dir, "os.txt", "~TX 14 Minutes.txt", null, "~TX  OS Backtesting Strategy Performance Report.xlsx", 17, -18250, false, strict: false);
    failures += RunOne(compiler, te, dir, "TE_BHSX.txt", "~TE 15 Minutes.txt", null, "~TE  TE_BHSX; TG_Alert_signal Backtesting Strategy Performance Report.xlsx", 33, 2179750, false, strict: false, specifiedMaxBarsBack: 400);
    failures += RunOne(compiler, tx, dir, "KVRevS02_CDP@TXF_5M.txt", "~TX 5 Minutes.txt", null, "~TX  KVRevS02_CDP@TXF_5M Backtesting Strategy Performance Report.xlsx", 87, -433350, false, strict: false);
    return failures;
}

static int RunOne(IPowerLanguageCompiler compiler, Instrument inst, string dir, string strat, string data, string? data2, string xlsx, int expectN, double expectNet, bool allowOpen, bool strict = true, int? specifiedMaxBarsBack = null)
{
    Console.WriteLine($"--- {strat} ---");
    var compiled = compiler.Compile(File.ReadAllText(Path.Combine(dir, strat)), new CompileRequest { ClassName = Path.GetFileNameWithoutExtension(strat) });
    PrintDiags(compiled);
    if (!compiled.Success) return 1;
    var result = compiled.Run(ApplyMaxBarsBack(inst, specifiedMaxBarsBack), BarFile.Load(Path.Combine(dir, data)), data2 == null ? null : BarFile.Load(Path.Combine(dir, data2)));
    var expected = TradeWorkbook.Load(Path.Combine(dir, xlsx), allowOpen);
    int matched = 0;
    int n = Math.Min(result.Trades.Count, expected.Closed.Count);
    for (int i = 0; i < n; i++)
    {
        var a = result.Trades[i];
        var b = expected.Closed[i];
        if (a.EntryTime == b.EntryTime && a.ExitTime == b.ExitTime && a.EntryPrice == b.EntryPrice && a.ExitPrice == b.ExitPrice
            && a.Quantity == b.Quantity && a.EntrySignal == b.EntrySignal && a.ExitSignal == b.ExitSignal)
            matched++;
        else break;
    }
    bool openOk = !allowOpen || expected.Open == null || (result.OpenTrade != null
        && result.OpenTrade.EntryTime == expected.Open.EntryTime
        && result.OpenTrade.EntryPrice == expected.Open.EntryPrice
        && result.OpenTrade.Quantity == expected.Open.Quantity
        && result.OpenTrade.EntrySignal == expected.Open.EntrySignal);
    Console.WriteLine($"fills {matched}/{expected.Closed.Count} (got {result.Trades.Count}) net {result.ClosedNetProfit:0} expected {expectNet:0} open {(openOk ? "ok" : "mismatch")}");
    bool pass = !strict || (matched == expectN && result.Trades.Count == expectN && Math.Abs(result.ClosedNetProfit - expectNet) < 0.5 && openOk);
    if (matched < expected.Closed.Count)
    {
        for (int k = Math.Max(0, matched - 1); k < Math.Min(matched + 4, Math.Max(result.Trades.Count, expected.Closed.Count)); k++)
        {
            var b = k < expected.Closed.Count ? expected.Closed[k] : null;
            var a = k < result.Trades.Count ? result.Trades[k] : null;
            if (b != null)
                Console.WriteLine($"  EXP#{k + 1} {b.EntrySignal} {b.EntryTime:yyyy-MM-dd HH:mm} @{b.EntryPrice} x{b.Quantity} -> {b.ExitSignal} {b.ExitTime:yyyy-MM-dd HH:mm} @{b.ExitPrice} pnl={b.Profit}");
            if (a != null)
                Console.WriteLine($"  GOT#{k + 1} {a.EntrySignal} {a.EntryTime:yyyy-MM-dd HH:mm} @{a.EntryPrice} x{a.Quantity} -> {a.ExitSignal} {a.ExitTime:yyyy-MM-dd HH:mm} @{a.ExitPrice} pnl={a.Profit}");
        }
    }
    return pass ? 0 : 1;
}

static Instrument ApplyMaxBarsBack(Instrument inst, int? specified) =>
    specified is null ? inst : new Instrument
    {
        Symbol = inst.Symbol,
        TickSize = inst.TickSize,
        PriceScale = inst.PriceScale,
        MinMove = inst.MinMove,
        CommissionPerFill = inst.CommissionPerFill,
        PointValue = inst.PointValue,
        MaxEntriesPerDirection = inst.MaxEntriesPerDirection,
        RecalculateOnData2Close = inst.RecalculateOnData2Close,
        MinBarsBack = inst.MinBarsBack,
        SpecifiedMaxBarsBack = specified
    };

static void WriteTrades(BacktestResult result, string? path)
{
    var lines = new List<string> { "entry_time,entry_signal,entry_price,qty,exit_time,exit_signal,exit_price,profit" };
    foreach (var t in result.Trades)
        lines.Add($"{t.EntryTime:yyyy-MM-dd HH:mm},{t.EntrySignal},{t.EntryPrice},{t.Quantity},{t.ExitTime:yyyy-MM-dd HH:mm},{t.ExitSignal},{t.ExitPrice},{t.Profit}");
    var text = string.Join('\n', lines);
    if (path != null) File.WriteAllText(path, text);
    else Console.WriteLine(text);
}

static void PrintDiags(CompiledStrategy c)
{
    foreach (var d in c.Diagnostics)
        Console.WriteLine(d);
}

static string Need(string[] args, int i) => i < args.Length ? args[i] : throw new InvalidOperationException("Missing argument.");

static string? Opt(string[] args, string name)
{
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i] == name) return args[i + 1];
    return null;
}

static int Fail(string m) { Console.Error.WriteLine(m); return 1; }
