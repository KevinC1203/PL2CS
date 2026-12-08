using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PL2CS.Core;

public sealed class VarSymbol
{
    public required string Name { get; init; }
    public required string Field { get; init; }
    public double Init { get; init; }
    public bool IntrabarPersist { get; init; }
    public bool IsInput { get; init; }
    public string? InputType { get; init; }
    /// <summary>Array upper bounds (empty = dynamic); null for a plain variable.</summary>
    public IReadOnlyList<Expr>? Dims { get; init; }
    public bool IsArray => Dims != null;
}

public sealed class UserFunction
{
    public required string Name { get; init; }
    public required ProgramSyntax Body { get; init; }
    public List<VarSymbol> Inputs { get; init; } = [];
    public List<VarSymbol> Locals { get; init; } = [];
    public required string ReturnField { get; init; }
}

public sealed class Compilation
{
    public required string CSharp { get; init; }
    public required string ClassName { get; init; }
    public string? IrJson { get; init; }
    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }
    public bool Success => !Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
    public int MaxBarsBack { get; init; }
    public int MaxBarsBackData2 { get; init; }
}

public static class PowerLanguageCompiler
{
    public static Compilation Compile(string source, CompileOptions? options = null)
    {
        options ??= new CompileOptions();
        var diag = new DiagnosticBag();
        var lexer = new Lexer(source, diag);
        var tokens = lexer.Lex();
        var program = new Parser(tokens, diag).ParseProgram();

        var functions = new List<UserFunction>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void LoadLib(string lib, string? forcedName)
        {
            var ld = new DiagnosticBag();
            var lp = new Parser(new Lexer(lib, ld).Lex(), ld).ParseProgram();
            foreach (var d in ld.Items) diag.Error(d.Code, d.Message, d.Position);
            if (TryAsFunction(lp, out var fn, forcedName) && !LibraryManifest.Contains(fn.Name) && seen.Add(fn.Name))
                functions.Add(fn);
        }
        foreach (var lib in StandardLibrary.Sources)
            LoadLib(lib, null);
        for (int ui = 0; ui < options.LibrarySources.Count; ui++)
        {
            var forced = ui < options.LibraryFunctionNames.Count ? options.LibraryFunctionNames[ui] : null;
            LoadLib(options.LibrarySources[ui], forced);
        }

        var symbols = new Dictionary<string, VarSymbol>(StringComparer.OrdinalIgnoreCase);
        int mbb1 = 0, mbb2 = 0;
        CollectVars(program, symbols, diag);
        _arrays = symbols.Values.Where(v => v.IsArray).Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        WalkLookback(program, ref mbb1, ref mbb2);
        CheckCalls(program, symbols, functions, diag);

        var className = SanitizeType(options.ClassName ?? "CompiledStrategy");
        string csharp = "";
        string? ir = null;
        if (!diag.HasErrors)
        {
            csharp = new CSharpGenerator { PreferGenerated = options.PreferGeneratedLibrary }.Generate(program, functions, symbols, className, mbb1, mbb2);
            if (options.EmitIr) ir = IrWriter.Write(program);
        }
        return new Compilation
        {
            CSharp = csharp,
            ClassName = className,
            IrJson = ir,
            Diagnostics = diag.Items,
            MaxBarsBack = mbb1,
            MaxBarsBackData2 = mbb2
        };
    }

    private static void CollectVars(ProgramSyntax program, Dictionary<string, VarSymbol> symbols, DiagnosticBag diag)
    {
        foreach (var s in program.Body)
            CollectVarsStmt(s, symbols, diag);
        // Implicit Value / Condition series are created on first use by the generator.
    }

    private static void CollectVarsStmt(Stmt s, Dictionary<string, VarSymbol> symbols, DiagnosticBag diag)
    {
        switch (s)
        {
            case VarDeclStmt decl:
                bool input = decl.Section.StartsWith("input", StringComparison.OrdinalIgnoreCase);
                foreach (var v in decl.Decls)
                {
                    if (!symbols.ContainsKey(v.Name))
                    {
                        if (v.Init is NameExpr series && IsBarSeries(series.Name))
                            diag.Warn("PL0110",
                                $"'{v.Name}({series.Name})' initializes from a bar series. MultiCharts' initial value for a series initializer is unverified, so the variable starts at 0.",
                                v.Span.Start);
                        symbols[v.Name] = new VarSymbol
                        {
                            Name = v.Name,
                            Field = "v_" + Safe(v.Name),
                            Init = Const(v.Init),
                            IntrabarPersist = v.IntrabarPersist,
                            IsInput = input,
                            InputType = v.TypeName,
                            Dims = v.Dims
                        };
                    }
                }
                break;
            case BlockStmt b:
                foreach (var c in b.Body) CollectVarsStmt(c, symbols, diag);
                break;
            case IfStmt i:
                CollectVarsStmt(i.Then, symbols, diag);
                if (i.Else != null) CollectVarsStmt(i.Else, symbols, diag);
                break;
            case ForStmt f:
                CollectVarsStmt(f.Body, symbols, diag);
                break;
            case WhileStmt w:
                CollectVarsStmt(w.Body, symbols, diag);
                break;
            case SwitchStmt sw:
                foreach (var c in sw.Cases) CollectVarsStmt(c.Body, symbols, diag);
                if (sw.Default != null) CollectVarsStmt(sw.Default, symbols, diag);
                break;
            case OnceStmt o:
                CollectVarsStmt(o.Body, symbols, diag);
                break;
        }
    }

    private static void CheckCalls(ProgramSyntax p, Dictionary<string, VarSymbol> symbols, List<UserFunction> fns, DiagnosticBag diag)
    {
        foreach (var s in p.Body) CheckStmt(s, symbols, fns, diag);
    }

    private static void CheckStmt(Stmt s, Dictionary<string, VarSymbol> symbols, List<UserFunction> fns, DiagnosticBag diag)
    {
        switch (s)
        {
            case AssignStmt a:
                CheckExpr(a.Target, symbols, fns, diag);
                CheckExpr(a.Value, symbols, fns, diag);
                if (a.Target is NameExpr n && !symbols.ContainsKey(n.Name) && !IsKnownName(n.Name) && !Builtins.IsValueName(n.Name))
                    diag.Error("PL0300", $"Variable '{n.Name}' is not declared.", n.Span.Start);
                break;
            case ExprStmt e: CheckExpr(e.Expr, symbols, fns, diag); break;
            case IfStmt i:
                CheckExpr(i.Condition, symbols, fns, diag);
                CheckStmt(i.Then, symbols, fns, diag);
                if (i.Else != null) CheckStmt(i.Else, symbols, fns, diag);
                break;
            case BlockStmt b:
                foreach (var c in b.Body) CheckStmt(c, symbols, fns, diag); break;
            case ForStmt f:
                CheckExpr(f.From, symbols, fns, diag);
                CheckExpr(f.To, symbols, fns, diag);
                CheckStmt(f.Body, symbols, fns, diag); break;
            case WhileStmt w:
                CheckExpr(w.Condition, symbols, fns, diag);
                CheckStmt(w.Body, symbols, fns, diag); break;
            case SwitchStmt sw:
                foreach (var c in sw.Cases) CheckStmt(c.Body, symbols, fns, diag);
                if (sw.Default != null) CheckStmt(sw.Default, symbols, fns, diag);
                break;
            case OnceStmt o: CheckStmt(o.Body, symbols, fns, diag); break;
            case OrderStmt o:
                if (o.Quantity != null) CheckExpr(o.Quantity, symbols, fns, diag);
                if (o.Price != null) CheckExpr(o.Price, symbols, fns, diag); break;
        }
    }

    private static void CheckExpr(Expr e, Dictionary<string, VarSymbol> symbols, List<UserFunction> fns, DiagnosticBag diag)
    {
        switch (e)
        {
            case CallExpr c when c.Target is NameExpr n:
                foreach (var a in c.Args) CheckExpr(a, symbols, fns, diag);
                if (CSharpGenerator.IsLibraryRoute(n.Name) && LibraryManifest.TryGet(n.Name, out var le))
                {
                    if (c.Args.Count != le.Inputs.Length)
                        diag.Error("PL0204",
                            $"'{le.Name}' takes {le.Inputs.Length} argument(s), not {c.Args.Count}.",
                            n.Span.Start);
                    else
                        for (int i = 0; i < le.Inputs.Length; i++)
                            if (le.Inputs[i] == 'R' && c.Args[i] is not NameExpr && c.Args[i] is not IndexExpr { Target: NameExpr })
                                diag.Error("PL0205",
                                    $"Argument {i + 1} of '{le.Name}' is a numericref output and must be a variable.",
                                    n.Span.Start);
                }
                else if (!Builtins.Names.Contains(n.Name) && !Builtins.IsStubBuiltin(n.Name) && !LibraryManifest.Contains(n.Name)
                    && fns.All(f => !f.Name.Equals(n.Name, StringComparison.OrdinalIgnoreCase)))
                    diag.Error("PL0200",
                        $"Unsupported function '{n.Name}'. PL2CS reports this error instead of returning 0.",
                        n.Span.Start);
                else if (!Builtins.Core.Contains(n.Name) && Builtins.Sigs.TryGetValue(n.Name, out var sig)
                    && fns.All(f => !f.Name.Equals(n.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    if (c.Args.Count != sig.Kinds.Length)
                        diag.Error("PL0204",
                            $"'{n.Name}' takes {sig.Kinds.Length} argument(s), not {c.Args.Count}.",
                            n.Span.Start);
                    else
                        for (int i = 0; i < sig.Kinds.Length; i++)
                            if (sig.Kinds[i] == 'R' && c.Args[i] is not NameExpr)
                                diag.Error("PL0205",
                                    $"Argument {i + 1} of '{n.Name}' is a numericref output and must be a variable.",
                                    n.Span.Start);
                }
                break;
            case BinaryExpr b:
                CheckExpr(b.Left, symbols, fns, diag);
                CheckExpr(b.Right, symbols, fns, diag); break;
            case UnaryExpr u: CheckExpr(u.Inner, symbols, fns, diag); break;
            case IndexExpr i:
                CheckExpr(i.Target, symbols, fns, diag);
                CheckExpr(i.Index, symbols, fns, diag); break;
            case OfDataExpr o: CheckExpr(o.Inner, symbols, fns, diag); break;
            case CrossExpr c:
                CheckExpr(c.Left, symbols, fns, diag);
                CheckExpr(c.Right, symbols, fns, diag); break;
            case NameExpr n:
                if (!symbols.ContainsKey(n.Name) && !IsKnownName(n.Name) && !Builtins.IsValueName(n.Name)
                    && !Builtins.Names.Contains(n.Name) && !StrategyStubs.IsAppInfoCode(n.Name)
                    && !(LibraryManifest.TryGet(n.Name, out var le0) && le0.Inputs.Length == 0)
                    && fns.All(f => !f.Name.Equals(n.Name, StringComparison.OrdinalIgnoreCase)))
                    diag.Error("PL0300",
                        $"'{n.Name}' is not declared. PL2CS does not treat a missing function as 0.",
                        n.Span.Start);
                break;
            case CallExpr c2:
                CheckExpr(c2.Target, symbols, fns, diag);
                foreach (var a in c2.Args) CheckExpr(a, symbols, fns, diag); break;
        }
    }

    [ThreadStatic] private static HashSet<string>? _arrays;

    private static void WalkLookback(ProgramSyntax p, ref int d1, ref int d2)
    {
        foreach (var s in p.Body) WalkStmt(s, ref d1, ref d2);
    }

    private static void WalkStmt(Stmt s, ref int d1, ref int d2)
    {
        switch (s)
        {
            case AssignStmt a: WalkExpr(a.Value, ref d1, ref d2); WalkExpr(a.Target, ref d1, ref d2); break;
            case ExprStmt e: WalkExpr(e.Expr, ref d1, ref d2); break;
            case IfStmt i:
                WalkExpr(i.Condition, ref d1, ref d2); WalkStmt(i.Then, ref d1, ref d2);
                if (i.Else != null) WalkStmt(i.Else, ref d1, ref d2); break;
            case BlockStmt b: foreach (var c in b.Body) WalkStmt(c, ref d1, ref d2); break;
            case ForStmt f: WalkExpr(f.From, ref d1, ref d2); WalkExpr(f.To, ref d1, ref d2); WalkStmt(f.Body, ref d1, ref d2); break;
            case WhileStmt w: WalkExpr(w.Condition, ref d1, ref d2); WalkStmt(w.Body, ref d1, ref d2); break;
            case SwitchStmt sw:
                foreach (var c in sw.Cases) WalkStmt(c.Body, ref d1, ref d2);
                if (sw.Default != null) WalkStmt(sw.Default, ref d1, ref d2);
                break;
            case OnceStmt o: WalkStmt(o.Body, ref d1, ref d2); break;
            case OrderStmt o:
                if (o.Price != null) WalkExpr(o.Price, ref d1, ref d2);
                if (o.Quantity != null) WalkExpr(o.Quantity, ref d1, ref d2); break;
        }
    }

    private static void WalkExpr(Expr e, ref int d1, ref int d2)
    {
        switch (e)
        {
            case CallExpr c when c.Target is NameExpr n && Builtins.Sigs.TryGetValue(n.Name, out var sig) && !Builtins.Core.Contains(n.Name):
            {
                int st = 1, sh = 0;
                int sIdx = sig.Kinds.IndexOf('S');
                if (sIdx >= 0 && sIdx < c.Args.Count) DescribeSeries(c.Args[sIdx], ref st, ref sh);
                int need = sig.Extra + sh;
                bool known = true;
                foreach (var li in sig.LengthArgs)
                {
                    if (li < c.Args.Count && c.Args[li] is NumberExpr ln) need += (int)ln.Value;
                    else known = false;
                }
                if (known && (sig.LengthArgs.Length > 0 || sig.Extra > 0))
                {
                    if (st <= 1) d1 = Math.Max(d1, need);
                    else d2 = Math.Max(d2, need);
                }
                foreach (var a in c.Args) WalkExpr(a, ref d1, ref d2);
                break;
            }
            case CallExpr c when c.Target is NameExpr n && CSharpGenerator.IsLibraryRoute(n.Name) && LibraryManifest.TryGet(n.Name, out var le):
            {
                // MultiCharts detects MaxBarsBack at run time. For a library call the largest
                // literal length argument (plus the series shift) is used as the lookback.
                int st = 1, sh = 0, need = 0;
                for (int i = 0; i < Math.Min(le.Inputs.Length, c.Args.Count); i++)
                {
                    if (le.Inputs[i] == 'S') DescribeSeries(c.Args[i], ref st, ref sh);
                    if (le.Inputs[i] == 'N' && c.Args[i] is NumberExpr lit && lit.Value >= 1 && lit.Value <= 5000 && lit.Value == Math.Floor(lit.Value))
                        need = Math.Max(need, (int)lit.Value);
                }
                if (need > 0)
                {
                    if (st <= 1) d1 = Math.Max(d1, need + sh);
                    else d2 = Math.Max(d2, need + sh);
                }
                foreach (var a in c.Args) WalkExpr(a, ref d1, ref d2);
                break;
            }
            case CallExpr c when c.Target is NameExpr n:
                int lenArg = Builtins.LengthArg(n.Name);
                int seriesArg = Builtins.SeriesArg(n.Name);
                int stream = 1;
                int shift = 0;
                if (seriesArg >= 0 && seriesArg < c.Args.Count)
                    DescribeSeries(c.Args[seriesArg], ref stream, ref shift);
                if (lenArg >= 0 && lenArg < c.Args.Count && c.Args[lenArg] is NumberExpr num)
                {
                    int need = (int)num.Value + shift;
                    if (stream <= 1) d1 = Math.Max(d1, need);
                    else d2 = Math.Max(d2, need);
                }
                foreach (var a in c.Args) WalkExpr(a, ref d1, ref d2);
                break;
            case IndexExpr { Target: NameExpr an } ax when _arrays != null && _arrays.Contains(an.Name):
                WalkExpr(ax.Index, ref d1, ref d2);
                if (ax.More != null) foreach (var m in ax.More) WalkExpr(m, ref d1, ref d2);
                break;
            case IndexExpr ix:
                if (ix.Index is NumberExpr nn)
                {
                    int st2 = 1, sh2 = 0;
                    DescribeSeries(ix, ref st2, ref sh2);
                    if (st2 <= 1) d1 = Math.Max(d1, sh2);
                    else d2 = Math.Max(d2, sh2);
                }
                WalkExpr(ix.Target, ref d1, ref d2);
                WalkExpr(ix.Index, ref d1, ref d2); break;
            case BinaryExpr b: WalkExpr(b.Left, ref d1, ref d2); WalkExpr(b.Right, ref d1, ref d2); break;
            case UnaryExpr u: WalkExpr(u.Inner, ref d1, ref d2); break;
            case OfDataExpr o: WalkExpr(o.Inner, ref d1, ref d2); break;
            case CrossExpr c: WalkExpr(c.Left, ref d1, ref d2); WalkExpr(c.Right, ref d1, ref d2); break;
            case CallExpr c3:
                WalkExpr(c3.Target, ref d1, ref d2);
                foreach (var a in c3.Args) WalkExpr(a, ref d1, ref d2); break;
        }
    }

    private static void DescribeSeries(Expr e, ref int stream, ref int shift)
    {
        while (e is IndexExpr ix)
        {
            if (ix.Index is NumberExpr n) shift += (int)n.Value;
            e = ix.Target;
        }
        if (e is OfDataExpr od)
        {
            stream = od.Stream;
            e = od.Inner;
            while (e is IndexExpr ix)
            {
                if (ix.Index is NumberExpr n) shift += (int)n.Value;
                e = ix.Target;
            }
        }
    }

    private static bool TryAsFunction(ProgramSyntax p, out UserFunction fn, string? forcedName = null)
    {
        fn = null!;
        string? name = null;
        foreach (var s in p.Body)
            WalkReturnName(s, p, ref name);
        if (name == null)
            name = forcedName;
        if (name == null) return false;
        var inputs = new List<VarSymbol>();
        var locals = new List<VarSymbol>();
        foreach (var s in p.Body)
        {
            if (s is not VarDeclStmt d) continue;
            bool input = d.Section.StartsWith("input", StringComparison.OrdinalIgnoreCase);
            foreach (var v in d.Decls)
            {
                var sym = new VarSymbol
                {
                    Name = v.Name,
                    Field = Safe(v.Name),
                    Init = Const(v.Init),
                    InputType = v.TypeName,
                    IsInput = input,
                    Dims = v.Dims,
                };
                if (input) inputs.Add(sym); else locals.Add(sym);
            }
        }
        fn = new UserFunction { Name = name, Body = p, Inputs = inputs, Locals = locals, ReturnField = name };
        return true;
    }

    private static void WalkReturnName(Stmt s, ProgramSyntax p, ref string? name)
    {
        switch (s)
        {
            case AssignStmt a when a.Target is NameExpr n && !Builtins.IsValueName(n.Name) && !IsDeclared(p, n.Name):
                name = n.Name;
                break;
            case BlockStmt b:
                foreach (var c in b.Body) WalkReturnName(c, p, ref name);
                break;
            case IfStmt i:
                WalkReturnName(i.Then, p, ref name);
                if (i.Else != null) WalkReturnName(i.Else, p, ref name);
                break;
            case WhileStmt w:
                WalkReturnName(w.Body, p, ref name);
                break;
            case SwitchStmt sw:
                foreach (var c in sw.Cases) WalkReturnName(c.Body, p, ref name);
                if (sw.Default != null) WalkReturnName(sw.Default, p, ref name);
                break;
            case ForStmt f:
                WalkReturnName(f.Body, p, ref name);
                break;
            case OnceStmt o:
                WalkReturnName(o.Body, p, ref name);
                break;
        }
    }

    private static bool IsDeclared(ProgramSyntax p, string name)
    {
        foreach (var s in p.Body)
            if (s is VarDeclStmt d && d.Decls.Any(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return true;
        return false;
    }

    private static bool IsBarSeries(string name) => name.ToLowerInvariant() is
        "c" or "close" or "o" or "open" or "h" or "high" or "l" or "low"
        or "v" or "volume" or "d" or "date" or "t" or "time";

    private static bool IsKnownName(string name)
    {
        return name.ToLowerInvariant() is "c" or "close" or "o" or "open" or "h" or "high" or "l" or "low"
            or "v" or "volume" or "d" or "date" or "t" or "time" or "currentbar" or "currentdate"
            or "marketposition" or "entryprice" or "entrydate" or "exitdate" or "openpositionprofit"
            or "getusername";
    }

    private static double Const(Expr? e) => e switch
    {
        NumberExpr n => n.Value,
        BoolExpr b => b.Value ? 1 : 0,
        UnaryExpr { Op: "-", Inner: NumberExpr n } => -n.Value,
        _ => 0
    };

    private static string Safe(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
        if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }

    private static string SanitizeType(string name)
    {
        var s = Safe(name);
        if (s.Length == 0) return "CompiledStrategy";
        return char.ToUpperInvariant(s[0]) + s[1..];
    }
}

public sealed class CompileOptions
{
    public string? ClassName { get; init; }
    public bool EmitIr { get; init; }
    public List<string> LibrarySources { get; init; } = [];
    /// <summary>When set, same count/order as <see cref="LibrarySources"/>; used when return-assignment name inference fails.</summary>
    public List<string> LibraryFunctionNames { get; init; } = [];
    /// <summary>
    /// Route every library name to its generated class, including names that normally use a
    /// Phase-1 port. Used by the equivalence tests that compare the two implementations.
    /// </summary>
    public bool PreferGeneratedLibrary { get; init; }
}

public static class StandardLibrary
{
    public static IEnumerable<string> Sources
    {
        get
        {
            var asm = typeof(StandardLibrary).Assembly;
            foreach (var res in asm.GetManifestResourceNames())
            {
                if (!res.EndsWith(".el", StringComparison.OrdinalIgnoreCase)) continue;
                using var s = asm.GetManifestResourceStream(res);
                if (s == null) continue;
                using var r = new StreamReader(s);
                var text = r.ReadToEnd();
                yield return text;
            }
        }
    }
}

internal static class IrWriter
{
    public static string Write(ProgramSyntax program)
    {
        var node = Dump(program);
        return JsonSerializer.Serialize(node, new JsonSerializerOptions { WriteIndented = true });
    }

    private static object Dump(Syntax node) => node switch
    {
        ProgramSyntax p => new { kind = "program", body = p.Body.Select(Dump).ToList() },
        VarDeclStmt d => new { kind = "vars", section = d.Section, decls = d.Decls.Select(v => new { v.Name, type = v.TypeName, intra = v.IntrabarPersist, init = v.Init == null ? null : Dump(v.Init) }).ToList() },
        AssignStmt a => new { kind = "assign", target = Dump(a.Target), value = Dump(a.Value) },
        IfStmt i => new { kind = "if", cond = Dump(i.Condition), then = Dump(i.Then), @else = i.Else == null ? null : Dump(i.Else) },
        BlockStmt b => new { kind = "block", body = b.Body.Select(Dump).ToList() },
        ForStmt f => new { kind = "for", var = f.Variable, from = Dump(f.From), to = Dump(f.To), down = f.Down, body = Dump(f.Body) },
        WhileStmt w => new { kind = "while", cond = Dump(w.Condition), body = Dump(w.Body) },
        SwitchStmt sw => new
        {
            kind = "switch",
            cases = sw.Cases.Select(c => new { labels = c.Labels, body = Dump(c.Body) }).ToList(),
            @default = sw.Default == null ? null : Dump(sw.Default)
        },
        OnceStmt o => new { kind = "once", body = Dump(o.Body) },
        AbortStmt => new { kind = "abort" },
        OrderStmt ord => new { kind = "order", side = ord.Side.ToString(), signal = ord.Signal, qty = ord.Quantity == null ? null : Dump(ord.Quantity), when = ord.When.ToString(), priceKind = ord.PriceKind.ToString(), price = ord.Price == null ? null : Dump(ord.Price) },
        ExprStmt e => new { kind = "expr", expr = Dump(e.Expr) },
        EmptyStmt => new { kind = "empty" },
        NumberExpr n => new { kind = "num", n.Value },
        StringExpr str => new { kind = "str", str.Value },
        BoolExpr bo => new { kind = "bool", bo.Value },
        NameExpr n => new { kind = "name", n.Name },
        IndexExpr ix => new { kind = "index", target = Dump(ix.Target), index = Dump(ix.Index) },
        CallExpr c => new { kind = "call", target = Dump(c.Target), args = c.Args.Select(Dump).ToList() },
        BinaryExpr b => new { kind = "bin", op = b.Op, left = Dump(b.Left), right = Dump(b.Right) },
        UnaryExpr u => new { kind = "unary", op = u.Op, inner = Dump(u.Inner) },
        OfDataExpr od => new { kind = "of", stream = od.Stream, inner = Dump(od.Inner) },
        CrossExpr cr => new { kind = "cross", dir = cr.Direction, left = Dump(cr.Left), right = Dump(cr.Right) },
        _ => new { kind = node.GetType().Name }
    };
}
