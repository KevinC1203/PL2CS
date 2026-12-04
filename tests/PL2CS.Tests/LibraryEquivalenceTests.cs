using PL2CS.Runtime;

namespace PL2CS.Tests;

/// <summary>
/// The golden probe (every Phase-1 ported function) is run twice: once with the Phase-1 ports and
/// once with every library name routed to its generated class. The two must agree bar by bar.
/// </summary>
public class LibraryEquivalenceTests
{
    private static StrategyContext Run(bool generated)
    {
        var compiled = new RoslynPowerLanguageCompiler().Compile(FunctionGoldenTests.Probe,
            new CompileRequest { ClassName = generated ? "ProbeGen" : "ProbePort", PreferGeneratedLibrary = generated });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics.Take(30)));
        var ctx = new StrategyContext(new Instrument { TickSize = 0.5, PointValue = 1, SpecifiedMaxBarsBack = 40 }, FunctionGoldenTests.Bars(), null);
        ctx.Run(compiled.Factory(ctx));
        return ctx;
    }

    internal static readonly string[] ProbeVariables = ProbeNames();

    private static string[] ProbeNames()
    {
        var names = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                     FunctionGoldenTests.Probe, @"\b(p[a-z0-9]+)\s*\(\s*-?[0-9.]+\s*\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            names.Add(m.Groups[1].Value);
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [Fact]
    public void Generated_library_matches_the_phase1_ports_bar_by_bar()
    {
        var port = Run(false);
        var gen = Run(true);
        var diffs = new List<string>();
        int compared = 0;
        foreach (var name in ProbeVariables)
        {
            var a = port.Variable(name);
            var b = gen.Variable(name);
            if (a == null || b == null) continue;
            compared++;
            Assert.Equal(a.History.Count, b.History.Count);
            for (int k = 0; k < a.History.Count; k++)
            {
                double x = a.History[k], y = b.History[k];
                if (Math.Abs(x - y) > 1e-9 * Math.Max(1, Math.Abs(x)))
                {
                    diffs.Add($"{name} bar {k}: port {x:R} generated {y:R}");
                    break;
                }
            }
        }
        Assert.True(compared >= 40, $"only {compared} probe variables compared");
        Assert.True(diffs.Count == 0, string.Join("\n", diffs));
    }
}
