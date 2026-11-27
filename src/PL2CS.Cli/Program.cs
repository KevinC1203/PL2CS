using PL2CS.Runtime;

if (args.Length == 0)
{
    Console.WriteLine("""
        pl2cs transpile <file.el> -o <out.cs> [--ir <out.json>] [--name Class]
        pl2cs backtest <file.el> --data <bars.csv> [--data2 <bars.csv>] [--tick 1] [--point 200] [--trades out.csv]
        pl2cs verify --samples <mc-samples-dir>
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
        _ => Fail($"Unknown command '{cmd}'.")
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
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
    var compiled = new RoslynPowerLanguageCompiler().Compile(File.ReadAllText(file), new CompileRequest
    {
        ClassName = Path.GetFileNameWithoutExtension(file)
    });
    PrintDiags(compiled);
    if (!compiled.Success) return 1;
    var result = compiled.Run(new Instrument { TickSize = tick, PointValue = point }, BarFile.Load(data), data2 == null ? null : BarFile.Load(data2));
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
    var inst = new Instrument { Symbol = "TX", TickSize = 1, PointValue = 200 };
    var compiler = new RoslynPowerLanguageCompiler();
    int failures = 0;
    failures += RunOne(compiler, inst, dir, "OB.txt", "TX~ 14 min.txt", null, "TX~  OB 策略回測績效報告.xlsx", 35, 1_684_400, false);
    failures += RunOne(compiler, inst, dir, "TX_SX.txt", "TX~ 5 分鐘.txt", null, "TX~  TX_SX 策略回測績效報告.xlsx", 22, 484_600, false);
    failures += RunOne(compiler, inst, dir, "TX_EKel14.txt", "TX~ 14 分鐘.txt", "TX~ 56 分鐘.txt", "TX~  TX_EKel14 策略回測績效報告.xlsx", 60, 2_064_600, true);
    return failures == 0 ? 0 : 1;
}

static int RunOne(IPowerLanguageCompiler compiler, Instrument inst, string dir, string strat, string data, string? data2, string xlsx, int expectN, double expectNet, bool allowOpen)
{
    Console.WriteLine($"--- {strat} ---");
    var compiled = compiler.Compile(File.ReadAllText(Path.Combine(dir, strat)), new CompileRequest { ClassName = Path.GetFileNameWithoutExtension(strat) });
    PrintDiags(compiled);
    if (!compiled.Success) return 1;
    var result = compiled.Run(inst, BarFile.Load(Path.Combine(dir, data)), data2 == null ? null : BarFile.Load(Path.Combine(dir, data2)));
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
    bool pass = matched == expectN && result.Trades.Count == expectN && Math.Abs(result.ClosedNetProfit - expectNet) < 0.5 && openOk;
    if (!pass && matched < expected.Closed.Count && matched < result.Trades.Count)
    {
        var a = result.Trades[matched];
        var b = expected.Closed[matched];
        Console.WriteLine($"  first miss #{matched + 1}");
        Console.WriteLine($"  EXP {b.EntrySignal} {b.EntryTime:yyyy-MM-dd HH:mm} @{b.EntryPrice} x{b.Quantity} -> {b.ExitSignal} {b.ExitTime:yyyy-MM-dd HH:mm} @{b.ExitPrice}");
        Console.WriteLine($"  GOT {a.EntrySignal} {a.EntryTime:yyyy-MM-dd HH:mm} @{a.EntryPrice} x{a.Quantity} -> {a.ExitSignal} {a.ExitTime:yyyy-MM-dd HH:mm} @{a.ExitPrice}");
    }
    return pass ? 0 : 1;
}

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
