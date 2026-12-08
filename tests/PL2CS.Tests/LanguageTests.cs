using PL2CS.Core;
using PL2CS.Runtime;

namespace PL2CS.Tests;

public class LanguageTests
{
    [Fact]
    public void Lexer_skips_comments_and_reads_cross()
    {
        var diag = new DiagnosticBag();
        var tokens = new Lexer("""
            { header }
            if close cross below in1 then
                buy("L") 1 contracts next bar at highest(high, 5) stop;
            """, diag).Lex();
        Assert.Contains(tokens, t => t.Kind == TokKind.Cross);
        Assert.Contains(tokens, t => t.Kind == TokKind.Below);
        Assert.Contains(tokens, t => t.Kind == TokKind.Buy);
        Assert.DoesNotContain(tokens, t => t.Text.Contains("header"));
        Assert.Empty(diag.Items);
    }

    [Fact]
    public void Parser_reads_numericref_function_and_intrabarpersist()
    {
        var diag = new DiagnosticBag();
        const string src = """
            inputs: Back( numericsimple );
            variables: o1( 0 ), h1( 0 ), l1( 0 ), c1( 0 );
            Value1 = OHLCPeriodsAgo2( 1, Back, o1, h1, l1, c1 );
            """;
        var program = new Parser(new Lexer(src, diag).Lex(), diag).ParseProgram();
        Assert.False(diag.HasErrors);
        Assert.Contains(program.Body, s => s is VarDeclStmt);
        var call = program.Body.OfType<AssignStmt>().Select(a => a.Value).OfType<CallExpr>().First();
        var name = Assert.IsType<NameExpr>(call.Target);
        Assert.Equal("OHLCPeriodsAgo2", name.Name);
        Assert.Equal(6, call.Args.Count);
    }

    [Fact]
    public void Unsupported_function_is_an_error_not_zero()
    {
        var compiled = PowerLanguageCompiler.Compile("vars: x(0);\nx = NotARealFunction(close, 3);\n");
        Assert.False(compiled.Success);
        var d = Assert.Single(compiled.Diagnostics, d => d.Code == "PL0200");
        Assert.Contains("NotARealFunction", d.Message);
        Assert.True(d.Position.Line >= 1);
        Assert.DoesNotContain("return 0", compiled.CSharp);
    }

    [Fact]
    public void Codegen_compiles_and_runs_a_cross_strategy()
    {
        const string src = """
            vars: armed(0);
            if close cross over close[1] then
                buy("Go") 1 contracts next bar at market;
            if marketposition = 1 and close < open then
                sell("Out") this bar on close;
            """;
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "CrossDemo" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        var bars = new List<Bar>
        {
            new(new DateTime(2024, 1, 2, 9, 0, 0), 10, 11, 9, 10, 1),
            new(new DateTime(2024, 1, 2, 9, 5, 0), 10, 10, 7, 8, 1),
            new(new DateTime(2024, 1, 2, 9, 10, 0), 8, 13, 8, 12, 1),
            new(new DateTime(2024, 1, 2, 9, 15, 0), 12, 12, 8, 9, 1),
        };
        var result = compiled.Run(new Instrument { TickSize = 1, PointValue = 1 }, bars);
        var trade = Assert.Single(result.Trades);
        Assert.Equal("Go", trade.EntrySignal);
        Assert.Equal(12, trade.EntryPrice);
        Assert.Equal("Out", trade.ExitSignal);
        Assert.Equal(9, trade.ExitPrice);
    }

    [Fact]
    public void Attribute_and_derived_highest_and_next_bar_of_open_compile()
    {
        const string src = """
            [LegacyColorValue = TRUE];
            inputs: x(3);
            buy("L2") next bar at highest(high - 2, x) stop;
            buytocover("EOM") next bar of open;
            """;
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "DerivedStop" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Contains("HighestDerived", compiled.CSharp);
        Assert.Contains("OrderPriceKind.Market", compiled.CSharp);
    }

    [Fact]
    public void Series_initializer_is_parsed_and_stays_zero_with_a_warning()
    {
        const string src = """
            vars: c1(c), op(o), H1(high), K(C);
            inputs: price(numericseries), length(3);
            """;
        var diag = new DiagnosticBag();
        var program = new Parser(new Lexer(src, diag).Lex(), diag).ParseProgram();
        var vars = Assert.IsType<VarDeclStmt>(program.Body[0]);
        Assert.All(vars.Decls, d =>
        {
            Assert.Null(d.TypeName);
            Assert.IsType<NameExpr>(d.Init);
        });
        Assert.Equal("c", ((NameExpr)vars.Decls[0].Init!).Name);
        Assert.Equal("o", ((NameExpr)vars.Decls[1].Init!).Name);
        Assert.Equal("high", ((NameExpr)vars.Decls[2].Init!).Name);

        var inputs = Assert.IsType<VarDeclStmt>(program.Body[1]);
        Assert.Equal("numericseries", inputs.Decls[0].TypeName);
        Assert.Null(inputs.Decls[0].Init);
        Assert.Equal(3, Assert.IsType<NumberExpr>(inputs.Decls[1].Init!).Value);

        var compiled = PowerLanguageCompiler.Compile(src);
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Equal("C", ((NameExpr)vars.Decls[3].Init!).Name);
        Assert.Equal(4, compiled.Diagnostics.Count(d => d.Code == "PL0110" && d.Severity == DiagnosticSeverity.Warning));
        Assert.Contains("unverified", compiled.Diagnostics[0].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Define(\"c1\", 0,", compiled.CSharp);
        Assert.Contains("Define(\"op\", 0,", compiled.CSharp);
        Assert.DoesNotContain("Define(\"length\", 0,", compiled.CSharp);
        Assert.Contains("Define(\"length\", 3,", compiled.CSharp);
    }

    [Fact]
    public void Missing_zero_arg_function_is_an_error()
    {
        var compiled = PowerLanguageCompiler.Compile("vars: x(0);\nx = _MissingFunc_;\n");
        Assert.False(compiled.Success);
        var d = Assert.Single(compiled.Diagnostics, d => d.Code == "PL0300");
        Assert.Contains("_MissingFunc_", d.Message);
    }

    [Fact]
    public void Entrydate_and_getusername_compile_and_run()
    {
        const string src = """
            once begin
            if getusername <> "test" and getusername <> "" then abort;
            end;
            if marketposition = 1 and date - entrydate > 0 then
                sell("Out") this bar on close;
            """;
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "EntryMeta" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Contains("EntryDate(0)", compiled.CSharp);
        Assert.Contains("GetUserName()", compiled.CSharp);

        var bars = new[]
        {
            new Bar(new DateTime(2024, 1, 2, 9, 0, 0), 10, 11, 9, 10, 1),
            new Bar(new DateTime(2024, 1, 3, 9, 0, 0), 10, 12, 9, 11, 1),
            new Bar(new DateTime(2024, 1, 4, 9, 0, 0), 11, 12, 10, 11.5, 1),
        };
        var inst = new Instrument { TickSize = 1, PointValue = 1, UserName = "test" };
        _ = compiled.Run(inst, bars);
    }

    [Fact]
    public void SetExitOnClose_and_limit_entry_from_CHM_order_grammar_compile()
    {
        const string src = """
            [IntrabarOrderGeneration = FALSE];
            inputs: len(5);
            variables: stopPx(0);
            if close > close[1] then
                buy("L") 1 share next bar at close limit;
            SetExitOnClose;
            """;
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "ChmOrders" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Contains("SetExitOnClose();", compiled.CSharp);
        Assert.Contains("OrderPriceKind.Limit", compiled.CSharp);
    }

    [Fact]
    public void Parser_reads_switch_symbol_block()
    {
        var diag = new DiagnosticBag();
        const string src = """
            vars: x(0);
            switch symbol begin
            Case "A": x = 1;
            end;
            """;
        var program = new Parser(new Lexer(src, diag).Lex(), diag).ParseProgram();
        Assert.False(diag.HasErrors, string.Join("\n", diag.Items));
        Assert.Contains(program.Body, s => s is SwitchStmt);
    }

    [Fact]
    public void While_and_switch_symbol_transpile()
    {
        const string src = """
            vars: n(0);
            switch symbol begin
            Case "A","B":
            n = 1;
            Default:
            n = 2;
            end;
            while n < 3 begin
            n = n + 1;
            end;
            """;
        var compiled = PowerLanguageCompiler.Compile(src, new CompileOptions { ClassName = "WhileSwitch" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Contains("switch (Ctx.Symbol)", compiled.CSharp);
        Assert.Contains("while (", compiled.CSharp);
        Assert.Contains("case \"A\":", compiled.CSharp);
    }

    [Fact]
    public void GetAppInfo_and_plot_stubs_compile()
    {
        const string src = """
            vars: x(0);
            x = getappinfo(ailowestdispvalue);
            Plot1(close, "c");
            if x = 0 then arw_new(0, 0, 0, 0);
            """;
        var compiled = new RoslynPowerLanguageCompiler().Compile(src, new CompileRequest { ClassName = "Stubs" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Contains("GetAppInfo", compiled.CSharp);
        Assert.Contains("Plot1", compiled.CSharp);
        Assert.Contains("arw_new", compiled.CSharp);
    }

    [Fact]
    public void Ir_export_contains_the_order()
    {
        var compiled = PowerLanguageCompiler.Compile(
            "buy(\"A\") next bar at market;",
            new CompileOptions { EmitIr = true, ClassName = "IrDemo" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.NotNull(compiled.IrJson);
        Assert.Contains("\"order\"", compiled.IrJson);
    }
}
