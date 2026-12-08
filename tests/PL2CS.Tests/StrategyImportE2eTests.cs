using PL2CS.Runtime;

namespace PL2CS.Tests;

/// <summary>End-to-end: read .el, Roslyn compile, backtest and live replay.</summary>
public class StrategyImportE2eTests
{
  private static readonly RoslynPowerLanguageCompiler Compiler = new();

    [Fact]
    public void Ema_cross_transpiles_backtests_and_live_replays()
    {
        var path = RepoFile("examples/ema_cross.el");
        var src = File.ReadAllText(path);
        var compiled = Compiler.Compile(src, new CompileRequest { ClassName = "EmaCrossE2e" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Contains("class EmaCrossE2e", compiled.CSharp);

        var t0 = new DateTime(2024, 6, 3, 9, 0, 0);
        var bars = new List<Bar>();
        for (var i = 0; i < 45; i++)
        {
            var cl = i < 25 ? 100.0 : 100 + (i - 24);
            bars.Add(new Bar(t0.AddMinutes(5 * i), cl, cl + 1, cl - 1, cl, 1));
        }

        var inst = new Instrument { TickSize = 1, PointValue = 1, MinBarsBack = 50 };
        _ = compiled.Run(inst, bars);

        var live = new LiveSession(compiled.Factory);
        live.Initialize(LiveConfig.FromInstrument(inst, includeData2: false));
        foreach (var bar in bars)
            live.OnBar("Data1", LiveBar.From(bar, "+00:00"));
        live.Complete();
    }

    [Fact]
    public void Chm_order_fragment_backtests_with_set_exit_on_close()
    {
        const string src = """
            inputs: len(3);
            if close > open then
                buy("L") 1 contract next bar at market;
            SetExitOnClose;
            """;
        var compiled = Compiler.Compile(src, new CompileRequest { ClassName = "ChmFragment" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));

        var bars = new[]
        {
            new Bar(new DateTime(2024, 1, 2, 9, 0, 0), 10, 11, 9, 10.5, 1),
            new Bar(new DateTime(2024, 1, 2, 9, 5, 0), 10, 12, 9, 11, 1),
            new Bar(new DateTime(2024, 1, 2, 15, 55, 0), 11, 12, 10, 11.5, 1),
            new Bar(new DateTime(2024, 1, 3, 9, 0, 0), 11, 13, 10, 12, 1),
        };
        var result = compiled.Run(new Instrument { TickSize = 0.01, PointValue = 1 }, bars);
        Assert.NotEmpty(result.Trades);
    }

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return path;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(relative);
    }
}