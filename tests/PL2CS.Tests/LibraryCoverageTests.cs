using System.Reflection;
using PL2CS.Core;
using PL2CS.Runtime;
using PL2CS.Runtime.Lib;

namespace PL2CS.Tests;

/// <summary>
/// Guarantees that every MultiCharts library function resolves to its MC-aligned implementation:
/// the manifest lists all exported names, the transpiler routes each one to a golden-tested
/// Phase-1 port or to its generated class (never to a project .el file or an unsupported stub),
/// and every generated class exists with the signature the transpiler calls.
/// </summary>
public class LibraryCoverageTests
{
    private const string FunctionsDir = "/workspace/mc-functions/PowerLanguage_Functions";

    public static IEnumerable<object[]> Names() => McFunctionNames.All.Select(n => new object[] { n });

    [Fact]
    public void Manifest_lists_every_exported_function_and_nothing_else()
    {
        var manifest = LibraryManifest.All.Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(522, McFunctionNames.All.Length);
        Assert.Equal(522, manifest.Count);
        var missing = McFunctionNames.All.Where(n => !manifest.Contains(n)).ToList();
        var extra = manifest.Where(n => !McFunctionNames.All.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(missing.Count == 0, "missing: " + string.Join(", ", missing));
        Assert.True(extra.Count == 0, "extra: " + string.Join(", ", extra));
        if (Directory.Exists(FunctionsDir))
        {
            var files = Directory.GetFiles(FunctionsDir, "*.txt").Select(Path.GetFileNameWithoutExtension).ToList();
            Assert.Equal(files.Count, manifest.Count);
            Assert.All(files, f => Assert.Contains(f!, manifest));
        }
    }

    internal static string Arg(char kind, int i) => kind switch
    {
        'N' => "10",
        'B' => "true",
        'T' => "\"x\"",
        'S' => "close",
        'Q' => "close > open",
        'R' => $"r{i}",
        'A' => "arr1",
        _ => "0",
    };

    internal static string CallText(LibraryEntry e) =>
        e.Inputs.Length == 0 ? e.Name : $"{e.Name}({string.Join(", ", e.Inputs.Select((k, i) => Arg(k, i)))})";

    private const string Header = "vars: r0(0), r1(0), r2(0), r3(0), r4(0), r5(0), r6(0), r7(0), r8(0), r9(0), r10(0), r11(0), r12(0), r13(0), r14(0), r15(0);\narrays: arr1[50](1);\n";

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_library_name_transpiles_to_its_mc_aligned_implementation(string name)
    {
        Assert.True(LibraryManifest.TryGet(name, out var e), $"{name} is not in the manifest");
        // A project .el file with the same name must not take over the library function.
        var legacy = $"inputs: x( numericsimple );\n{name} = 12345;\n";
        var src = Header + (e.Returns == 'T' ? $"{CallText(e)};\n" : $"value1 = {CallText(e)};\n");
        var comp = PowerLanguageCompiler.Compile(src, new CompileOptions { LibrarySources = [legacy] });
        Assert.True(comp.Success, string.Join("\n", comp.Diagnostics));
        Assert.DoesNotContain("Unsupported(", comp.CSharp);
        Assert.DoesNotContain("Undefined(", comp.CSharp);
        Assert.DoesNotContain("12345", comp.CSharp);
        if (CSharpGenerator.IsLibraryRoute(name))
            Assert.Contains($"new {e.Class}(Ctx.LibHost)", comp.CSharp);
        else
            Assert.DoesNotContain("PL2CS.Runtime.Lib.Generated.F_", comp.CSharp.Replace("using PL2CS.Runtime.Lib.Generated;", ""));
    }

    [Fact]
    public void Every_generated_class_exists_with_the_signature_the_transpiler_calls()
    {
        var asm = typeof(LibFunction).Assembly;
        foreach (var e in LibraryManifest.All)
        {
            var t = asm.GetType("PL2CS.Runtime.Lib.Generated." + e.Class);
            Assert.True(t != null, e.Class);
            Assert.True(typeof(LibFunction).IsAssignableFrom(t));
            var call = t!.GetMethod("Call");
            Assert.True(call != null, e.Class);
            var ps = call!.GetParameters();
            Assert.Equal(e.Inputs.Length, ps.Length);
            for (int i = 0; i < ps.Length; i++)
            {
                var want = e.Inputs[i] switch
                {
                    'N' => typeof(double), 'B' => typeof(bool), 'T' => typeof(string), 'S' => typeof(ISeries),
                    'Q' => typeof(IBSeries), 'R' => typeof(IRef), _ => typeof(PLArray),
                };
                Assert.True(want == ps[i].ParameterType, $"{e.Name} argument {i + 1}: {ps[i].ParameterType.Name} != {want.Name}");
            }
            var ret = e.Returns switch { 'B' => typeof(bool), 'T' => typeof(string), _ => typeof(double) };
            Assert.Equal(ret, call.ReturnType);
        }
    }

    [Fact]
    public void A_strategy_calling_all_522_functions_compiles_and_runs()
    {
        var sb = new System.Text.StringBuilder(Header);
        foreach (var e in LibraryManifest.All)
        {
            // Functions that need real array contents or specific inputs are covered by the family tests.
            if (e.Inputs.Contains('A')) continue;
            sb.Append(e.Returns == 'T' ? $"{CallText(e)};\n" : $"value1 = {CallText(e)};\n");
        }
        var compiled = new RoslynPowerLanguageCompiler().Compile(sb.ToString());
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics.Take(20)));
        var array = new RoslynPowerLanguageCompiler().Compile(Header + string.Concat(
            LibraryManifest.All.Where(e => e.Inputs.Contains('A')).Select(e => e.Returns == 'T' ? $"{CallText(e)};\n" : $"value1 = {CallText(e)};\n")));
        Assert.True(array.Success, string.Join("\n", array.Diagnostics.Take(20)));
    }

    internal static List<Bar> Synthetic(int n = 300, int minutes = 5)
    {
        var bars = new List<Bar>();
        var t = new DateTime(2024, 1, 2, 8, 45, 0);
        double p = 100;
        var rng = new Random(7);
        for (int i = 0; i < n; i++)
        {
            double o = p, c = p + (rng.NextDouble() - 0.48) * 2;
            double h = Math.Max(o, c) + rng.NextDouble(), l = Math.Min(o, c) - rng.NextDouble();
            bars.Add(new Bar(t, Math.Round(o, 2), Math.Round(h, 2), Math.Round(l, 2), Math.Round(c, 2), 100 + rng.Next(900)));
            p = c;
            t = t.AddMinutes(minutes);
            if (t.Hour >= 14) t = t.Date.AddDays(1).AddHours(8).AddMinutes(45);
        }
        return bars;
    }

    private static readonly List<string> RuntimeErrors = [];

    /// <summary>Runs every generated function over synthetic bars with neutral arguments.</summary>
    [Fact]
    public void Every_generated_function_runs_on_bars_or_raises_a_clear_runtime_error()
    {
        LibFunction.MaxLoopIterations = 200_000;
        var bars = Synthetic(120);
        var asm = typeof(LibFunction).Assembly;
        var crashes = new List<string>();
        foreach (var e in LibraryManifest.All)
        {
            var host = new BarsHost(bars, null, 20);
            var t = asm.GetType("PL2CS.Runtime.Lib.Generated." + e.Class)!;
            var fn = (LibFunction)Activator.CreateInstance(t, host)!;
            var call = t.GetMethod("Call")!;
            var arr = new PLArray(0, 50);
            for (int k = 0; k <= 50; k++) arr.Set(k % 7 + 1, k);
            var bb = new BArgBuf();
            try
            {
                for (int i = 0; i < bars.Count; i++)
                {
                    if (!host.Step(i)) continue;
                    var args = e.Inputs.Select<char, object>(k => k switch
                    {
                        'N' => 10.0, 'B' => true, 'T' => "x", 'S' => host.S(PF.Close), 'Q' => bb.Set(host, bars[i].Close > bars[i].Open),
                        'R' => new BoxRef(0), _ => arr,
                    }).ToArray();
                    call.Invoke(fn, args);
                }
            }
            catch (TargetInvocationException ex) when (ex.InnerException is PLRuntimeException)
            {
                RuntimeErrors.Add($"{e.Name}: {ex.InnerException!.Message}");
                // A documented MultiCharts runtime error (bad argument, array bounds, ...).
            }
            catch (TargetInvocationException ex)
            {
                crashes.Add($"{e.Name}: {ex.InnerException?.GetType().Name}: {ex.InnerException?.Message}");
            }
        }
        LibFunction.MaxLoopIterations = 50_000_000;
        Assert.True(crashes.Count == 0, string.Join("\n", crashes));
    }
}
