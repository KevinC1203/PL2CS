using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PL2CS.Core;
using CoreDiag = PL2CS.Core.Diagnostic;

namespace PL2CS.Runtime;

/// <summary>Algo_Trader strategy surface. The engine calls <see cref="OnBar"/> once per primary bar close.</summary>
public interface IStrategy
{
    int MaxBarsBack { get; }
    int MaxBarsBackData2 { get; }
    void OnBar();
}

/// <summary>
/// Compiles PowerLanguage into a runnable strategy. Implementations must not swallow
/// unsupported syntax as a numeric zero — failures stay on <see cref="CompiledStrategy.Diagnostics"/>.
/// </summary>
public interface IPowerLanguageCompiler
{
    CompiledStrategy Compile(string source, CompileRequest? request = null);
}

public sealed class CompileRequest
{
    public string? ClassName { get; init; }
    public bool EmitIr { get; init; }
    public List<string> LibrarySources { get; init; } = [];
    /// <summary>See <see cref="CompileOptions.PreferGeneratedLibrary"/>.</summary>
    public bool PreferGeneratedLibrary { get; init; }
}

public sealed class CompiledStrategy
{
    public required string CSharp { get; init; }
    public string? IrJson { get; init; }
    public required IReadOnlyList<CoreDiag> Diagnostics { get; init; }
    public bool Success { get; init; }
    public required Func<StrategyContext, StrategyBase> Factory { get; init; }

    public BacktestResult Run(Instrument instrument, IReadOnlyList<Bar> data1, IReadOnlyList<Bar>? data2 = null)
    {
        if (!Success) throw new InvalidOperationException(string.Join(Environment.NewLine, Diagnostics));
        return BacktestEngine.Run(Factory, instrument, data1, data2);
    }
}

public sealed class RoslynPowerLanguageCompiler : IPowerLanguageCompiler
{
    public CompiledStrategy Compile(string source, CompileRequest? request = null)
    {
        request ??= new CompileRequest();
        var comp = PowerLanguageCompiler.Compile(source, new CompileOptions
        {
            ClassName = request.ClassName,
            EmitIr = request.EmitIr,
            LibrarySources = request.LibrarySources,
            PreferGeneratedLibrary = request.PreferGeneratedLibrary
        });
        return Finish(comp);
    }

    /// <summary>Roslyn-emit a completed <see cref="Compilation"/> (for example from <see cref="PlaBundleCompile"/>).</summary>
    public CompiledStrategy CompileFromCompilation(Core.Compilation comp) => Finish(comp);

    private CompiledStrategy Finish(Core.Compilation comp)
    {
        Func<StrategyContext, StrategyBase> factory = _ =>
            throw new InvalidOperationException("Compilation failed.");
        if (comp.Success)
        {
            var asm = Emit(comp.CSharp, out var errors);
            if (errors.Count > 0)
            {
                var diags = comp.Diagnostics.ToList();
                diags.AddRange(errors.Select(e => new CoreDiag("PL0400", e, new SourcePos(0, 0, 0))));
                return new CompiledStrategy
                {
                    CSharp = comp.CSharp,
                    IrJson = comp.IrJson,
                    Diagnostics = diags,
                    Success = false,
                    Factory = factory
                };
            }
            var type = asm!.GetTypes().First(t => typeof(StrategyBase).IsAssignableFrom(t) && !t.IsAbstract);
            factory = ctx => (StrategyBase)Activator.CreateInstance(type, ctx)!;
        }
        return new CompiledStrategy
        {
            CSharp = comp.CSharp,
            IrJson = comp.IrJson,
            Diagnostics = comp.Diagnostics,
            Success = comp.Success,
            Factory = factory
        };
    }

    private static Assembly? Emit(string code, out List<string> errors)
    {
        errors = [];
        var tree = CSharpSyntaxTree.ParseText(code);
        var refs = ReferenceSet();
        var compilation = CSharpCompilation.Create(
            "pl2cs_" + Guid.NewGuid().ToString("N"),
            [tree],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var ms = new MemoryStream();
        var result = compilation.Emit(ms);
        if (!result.Success)
        {
            errors.AddRange(result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.ToString()));
            return null;
        }
        return Assembly.Load(ms.ToArray());
    }

    private static List<MetadataReference> ReferenceSet()
    {
        var list = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (string.IsNullOrEmpty(path) || !seen.Add(path)) return;
            if (File.Exists(path)) list.Add(MetadataReference.CreateFromFile(path));
        }
        Add(typeof(object).Assembly.Location);
        Add(typeof(StrategyBase).Assembly.Location);
        Add(typeof(Console).Assembly.Location);
        Add(typeof(Enumerable).Assembly.Location);
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (a.IsDynamic) continue;
            Add(a.Location);
        }
        var trust = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (trust != null)
        {
            foreach (var name in new[] { "System.Runtime.dll", "System.Private.CoreLib.dll", "System.Console.dll", "System.Linq.dll", "netstandard.dll" })
                Add(Path.Combine(trust, name));
        }
        return list;
    }
}
