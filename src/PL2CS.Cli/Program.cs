using PL2CS.Core;
using PL2CS.Runtime;

if (args.Length == 0)
{
    Console.WriteLine("""
        pl2cs extract-pla <file.pla> -o <out.el> [--meta <meta.json>] [--all -o <outdir>]
        pl2cs transpile <file.el|file.pla> -o <out.cs> [--ir <out.json>] [--name Class] [--lib <other.el> ...]
        pl2cs transpile-bundle <file.pla> --signal <id> -o <out.cs> [--ir <out.json>] [--name Class]
        pl2cs backtest <file.el|file.pla> --data <bars.csv> [--data2 <bars.csv>] [--tick 1] [--point 1] [--maxbarsback N] [--trades out.csv] [--lib <other.el> ...]
        pl2cs backtest-bundle <file.pla> --signal <id> --data <bars.csv> [--data2 <bars.csv>] [--tick 1] [--point 1] [--maxbarsback N]
        pl2cs golden <golden_export.el> --data <bars.txt> --mc <golden.csv> --maxbarsback N [--data2 <bars.txt>]
        pl2cs live-replay <file.el> --data <bars.csv> [--data2 <bars.csv>] [--mode BarClose|Tick] [--stop-mode Local|Broker] [--tick 1] [--point 1] [--offset +00:00] [--timezone IANA]
        """);
    return 1;
}

var cmd = args[0].ToLowerInvariant();
try
{
    return cmd switch
    {
        "extract-pla" => ExtractPla(args),
        "transpile" => Transpile(args),
        "transpile-bundle" => TranspileBundle(args),
        "backtest" => Backtest(args),
        "backtest-bundle" => BacktestBundle(args),
        "golden" => Golden(args),
        "live-replay" => LiveReplay(args),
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

static int LiveReplay(string[] args)
{
    var file = Need(args, 1);
    var data = Opt(args, "--data") ?? throw new InvalidOperationException("--data is required");
    var data2 = Opt(args, "--data2");
    var mode = Opt(args, "--mode") ?? "BarClose";
    var stop = Opt(args, "--stop-mode") ?? "Local";
    var offset = Opt(args, "--offset") ?? "+00:00";
    var timezone = Opt(args, "--timezone");
    double tickSize = double.Parse(Opt(args, "--tick") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
    double point = double.Parse(Opt(args, "--point") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
    double commission = double.Parse(Opt(args, "--commission") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
    int? maxBarsBack = Opt(args, "--maxbarsback") is string mbb
        ? int.Parse(mbb, System.Globalization.CultureInfo.InvariantCulture)
        : null;
    var compiled = new RoslynPowerLanguageCompiler().Compile(ReadStudySource(file), new CompileRequest
    {
        ClassName = Path.GetFileNameWithoutExtension(file)
    });
    PrintDiags(compiled);
    if (!compiled.Success) return 1;
    var bars = BarFile.Load(data);
    var bars2 = data2 == null ? null : BarFile.Load(data2);
    var interval = Opt(args, "--interval") ?? InferInterval(bars);
    var cfg = LiveConfig.FromInstrument(new Instrument
    {
        Symbol = Opt(args, "--strategy-id") ?? "strategy",
        TickSize = tickSize,
        PointValue = point,
        CommissionPerFill = commission,
        PriceScale = tickSize == 1 ? 1 : 100,
        MinMove = tickSize == 1 ? 1 : tickSize * 100,
        MinBarsBack = 50,
        SpecifiedMaxBarsBack = maxBarsBack
    }, bars2 != null, mode, stop);
    cfg = new LiveConfig
    {
        StrategyId = cfg.StrategyId,
        Symbols = cfg.Symbols,
        Series = cfg.Series.Select(s => new SeriesSpec(s.Id, s.Id == "Data2" ? (Opt(args, "--interval2") ?? interval) : interval, s.Symbol)).ToList(),
        Mode = mode,
        MaxBarsBack = cfg.MaxBarsBack,
        PointValue = cfg.PointValue,
        SessionTemplateId = Opt(args, "--session") ?? "calendar-day",
        StopMode = stop,
        TimeOffset = offset,
        Timezone = timezone,
        TickSize = cfg.TickSize,
        CommissionPerFill = cfg.CommissionPerFill,
        PriceScale = cfg.PriceScale,
        MinMove = cfg.MinMove,
        MinBarsBack = cfg.MinBarsBack,
        SpecifiedMaxBarsBack = cfg.SpecifiedMaxBarsBack,
        MaxEntriesPerDirection = cfg.MaxEntriesPerDirection,
        RecalculateOnData2Close = args.Contains("--recalc")
    };
    var live = new LiveSession(compiled.Factory);
    live.Initialize(cfg);
    var rows = new List<(DateTime Time, int Stream, Bar Bar)>();
    foreach (var b in bars) rows.Add((b.Time, 1, b));
    if (bars2 != null)
        foreach (var b in bars2) rows.Add((b.Time, 2, b));
    rows.Sort((a, b) =>
    {
        int c = a.Time.CompareTo(b.Time);
        return c != 0 ? c : b.Stream.CompareTo(a.Stream);
    });
    if (mode.Equals("Tick", StringComparison.OrdinalIgnoreCase))
    {
        foreach (var row in rows)
        {
            if (row.Stream == 2)
            {
                foreach (var intent in live.OnBar("Data2", LiveBar.From(row.Bar, offset, timezone)))
                    Console.WriteLine(LiveSession.FormatIntent(intent));
            }
            else
            {
                foreach (var tick in PathTicks(row.Bar))
                    foreach (var intent in live.OnTick("Data1", new LiveTick
                    {
                        Time = LiveClock.Format(tick.Time, offset, timezone),
                        Price = LiveJson.Dec(tick.Price),
                        Volume = LiveJson.Dec(tick.Volume)
                    }))
                        Console.WriteLine(LiveSession.FormatIntent(intent));
            }
        }
    }
    else
    {
        foreach (var row in rows)
        {
            var id = row.Stream == 1 ? "Data1" : "Data2";
            foreach (var intent in live.OnBar(id, LiveBar.From(row.Bar, offset, timezone)))
                Console.WriteLine(LiveSession.FormatIntent(intent));
        }
    }
    foreach (var intent in live.Complete())
        Console.WriteLine(LiveSession.FormatIntent(intent));
    return 0;
}

static string InferInterval(List<Bar> bars)
{
    if (bars.Count < 2) return "1";
    var gaps = new List<double>();
    for (int i = 1; i < Math.Min(bars.Count, 200); i++)
        gaps.Add((bars[i].Time - bars[i - 1].Time).TotalMinutes);
    gaps.Sort();
    double g = gaps[gaps.Count / 2];
    if (g >= 6 * 1440) return "W";
    if (g >= 20 * 60) return "D";
    int minutes = Math.Max(1, (int)Math.Round(g));
    return minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

static IEnumerable<(DateTime Time, double Price, double Volume)> PathTicks(Bar bar)
{
    bool upFirst = (bar.High - bar.Open) < (bar.Open - bar.Low);
    double[] path = upFirst ? [bar.Open, bar.High, bar.Low, bar.Close] : [bar.Open, bar.Low, bar.High, bar.Close];
    for (int i = 0; i < path.Length; i++)
    {
        if (i > 0 && path[i] == path[i - 1]) continue;
        yield return (bar.Time.AddSeconds(i), path[i], i == 0 ? bar.Volume : 0);
    }
}

static int ExtractPla(string[] args)
{
    var file = Need(args, 1);
    if (args.Contains("--all"))
    {
        var dir = Opt(args, "-o") ?? throw new InvalidOperationException("--all requires -o <directory>.");
        var bundle = PlaStudyFile.ReadBundle(file);
        Directory.CreateDirectory(dir);
        var manifest = new List<object>();
        foreach (var s in bundle.Studies.OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase))
        {
            var fname = SanitizePlaFileName(s.Id);
            var path = Path.Combine(dir, fname);
            File.WriteAllText(path, s.Source);
            manifest.Add(new { id = s.Id, kind = s.Kind.ToString(), file = fname, s.BarRefValue, s.UpdateOnEveryTick });
        }
        var manifestPath = Path.Combine(dir, "manifest.json");
        File.WriteAllText(manifestPath,
            System.Text.Json.JsonSerializer.Serialize(new { studies = manifest },
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        Console.WriteLine($"Wrote {bundle.Studies.Count} studies to {dir}");
        return 0;
    }
    var outPath = Opt(args, "-o") ?? Path.ChangeExtension(file, ".el");
    var metaPath = Opt(args, "--meta");
    var src = PlaStudyFile.ReadPowerLanguageSource(file);
    File.WriteAllText(outPath, src);
    Console.WriteLine($"Wrote {outPath}");
    if (metaPath != null)
    {
        var m = PlaStudyFile.ReadMetadata(file);
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            signalPrefix = m.SignalPrefix,
            barRefValue = m.BarRefValue,
            updateOnEveryTick = m.UpdateOnEveryTick,
            isPasswordProtected = m.IsPasswordProtected
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(metaPath, json + Environment.NewLine);
        Console.WriteLine($"Wrote {metaPath}");
    }
    return 0;
}

static string SanitizePlaFileName(string id)
{
    var sb = new System.Text.StringBuilder();
    foreach (var ch in id)
        sb.Append(char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_');
    return sb + ".el";
}

static string ReadStudySource(string file) =>
    file.EndsWith(".pla", StringComparison.OrdinalIgnoreCase)
        ? PlaStudyFile.ReadPowerLanguageSource(file)
        : File.ReadAllText(file);

static List<string> LibPaths(string[] args)
{
    var list = new List<string>();
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i] == "--lib") list.Add(args[i + 1]);
    return list;
}

static int Transpile(string[] args)
{
    var file = Need(args, 1);
    var outPath = Opt(args, "-o") ?? Path.ChangeExtension(file, ".cs");
    var ir = Opt(args, "--ir");
    var name = Opt(args, "--name");
    var src = ReadStudySource(file);
    var libs = LibPaths(args).Select(File.ReadAllText).ToList();
    var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest
    {
        ClassName = name ?? Path.GetFileNameWithoutExtension(file),
        EmitIr = ir != null,
        LibrarySources = libs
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

static CompiledStrategy CompilePlaBundle(string pla, string signalId, string? className, bool emitIr)
{
    var bundle = PlaStudyFile.ReadBundle(pla);
    var comp = PlaBundleCompile.CompileSignal(bundle, signalId, new CompileOptions
    {
        ClassName = className ?? SanitizePlaClass(signalId),
        EmitIr = emitIr
    });
    return new RoslynPowerLanguageCompiler().CompileFromCompilation(comp);
}

static string SanitizePlaClass(string id) =>
    string.Concat(id.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));

static int TranspileBundle(string[] args)
{
    var file = Need(args, 1);
    var signal = Opt(args, "--signal") ?? throw new InvalidOperationException("--signal is required");
    var outPath = Opt(args, "-o") ?? Path.ChangeExtension(file, ".cs");
    var ir = Opt(args, "--ir");
    var name = Opt(args, "--name");
    var compiled = CompilePlaBundle(file, signal, name, emitIr: ir != null);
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

static int BacktestBundle(string[] args)
{
    var file = Need(args, 1);
    var signal = Opt(args, "--signal") ?? throw new InvalidOperationException("--signal is required");
    var data = Opt(args, "--data") ?? throw new InvalidOperationException("--data is required");
    var data2 = Opt(args, "--data2");
    double tick = double.Parse(Opt(args, "--tick") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
    double point = double.Parse(Opt(args, "--point") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
    double commission = double.Parse(Opt(args, "--commission") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
    int? maxBarsBack = Opt(args, "--maxbarsback") is string mbb
        ? int.Parse(mbb, System.Globalization.CultureInfo.InvariantCulture)
        : null;
    var compiled = CompilePlaBundle(file, signal, className: null, emitIr: false);
    PrintDiags(compiled);
    if (!compiled.Success) return 1;
    var result = compiled.Run(new Instrument
    {
        TickSize = tick,
        PointValue = point,
        CommissionPerFill = commission,
        PriceScale = tick == 1 ? 1 : 100,
        MinMove = tick == 1 ? 1 : tick * 100,
        MinBarsBack = 50,
        SpecifiedMaxBarsBack = maxBarsBack
    }, BarFile.Load(data), data2 == null ? null : BarFile.Load(data2));
    var tradesPath = Opt(args, "--trades");
    WriteTrades(result, tradesPath);
    Console.WriteLine($"Closed trades: {result.Trades.Count}");
    Console.WriteLine($"Closed net profit: {result.ClosedNetProfit:0}");
    return 0;
}

static int Backtest(string[] args)
{
    var file = Need(args, 1);
    var data = Opt(args, "--data") ?? throw new InvalidOperationException("--data is required");
    var data2 = Opt(args, "--data2");
    double tick = double.Parse(Opt(args, "--tick") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
    double point = double.Parse(Opt(args, "--point") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
    double commission = double.Parse(Opt(args, "--commission") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
    int? maxBarsBack = Opt(args, "--maxbarsback") is string mbb
        ? int.Parse(mbb, System.Globalization.CultureInfo.InvariantCulture)
        : null;
    var libs = LibPaths(args).Select(File.ReadAllText).ToList();
    var compiled = new RoslynPowerLanguageCompiler().Compile(ReadStudySource(file), new CompileRequest
    {
        ClassName = Path.GetFileNameWithoutExtension(file),
        LibrarySources = libs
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
