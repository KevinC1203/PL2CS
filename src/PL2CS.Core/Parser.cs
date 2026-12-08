namespace PL2CS.Core;

public sealed class Parser
{
    private readonly List<Token> _t;
    private readonly DiagnosticBag _diag;
    private int _i;

    public Parser(List<Token> tokens, DiagnosticBag diag)
    {
        _t = tokens;
        _diag = diag;
    }

    public ProgramSyntax ParseProgram()
    {
        var start = Peek.Pos;
        var body = new List<Stmt>();
        while (!Check(TokKind.Eof))
        {
            if (Check(TokKind.Semi)) { Advance(); continue; }
            int guard = _i;
            body.Add(ParseStmt());
            if (_i == guard) Advance();
            if (Check(TokKind.Semi)) Advance();
        }
        var end = Peek.Pos;
        return new ProgramSyntax(body, new SourceSpan(start, end));
    }

    private Stmt ParseStmt()
    {
        if (Check(TokKind.LBracket))
            return ParseAttribute();
        if (Check(TokKind.Vars) || Check(TokKind.Inputs) || Check(TokKind.Arrays))
            return ParseDecls();
        if (Check(TokKind.If)) return ParseIf();
        if (Check(TokKind.For)) return ParseFor();
        if (Check(TokKind.While)) return ParseWhile();
        if (Check(TokKind.Switch)) return ParseSwitch();
        if (Check(TokKind.Once)) return ParseOnce();
        if (Check(TokKind.Abort)) { var p = Advance(); return new AbortStmt(Span1(p)); }
        if (Check(TokKind.Begin)) return ParseBlock();
        if (Check(TokKind.Buy) || Check(TokKind.Sell) || Check(TokKind.SellShort) || Check(TokKind.BuyToCover))
            return ParseOrder();
        if (Check(TokKind.Semi)) { var p = Advance(); return new EmptyStmt(Span1(p)); }
        return ParseAssignOrExpr();
    }

    private Stmt ParseAttribute()
    {
        var start = Advance();
        while (!Check(TokKind.RBracket) && !Check(TokKind.Eof)) Advance();
        if (Check(TokKind.RBracket)) Advance();
        else _diag.Error("PL0109", "Unterminated attribute '[...]'.", start.Pos);
        return new EmptyStmt(Span1(start));
    }

    private Stmt ParseDecls()
    {
        var kw = Advance();
        Expect(TokKind.Colon, "':' after a declaration section");
        var decls = new List<VarDeclarator>();
        do
        {
            bool intra = false;
            if (Check(TokKind.IntrabarPersist)) { Advance(); intra = true; }
            if (!Check(TokKind.Ident))
            {
                _diag.Error("PL0100", "Expected a name in a declaration.", Peek.Pos);
                break;
            }
            var nameTok = Advance();
            Expr? init = null;
            string? typeName = null;
            List<Expr>? dims = null;
            if (kw.Kind == TokKind.Inputs && Check(TokKind.LBracket))
            {
                Advance();
                if (!Check(TokKind.RBracket))
                {
                    ParseExpr();
                }
                Expect(TokKind.RBracket, "']' after an input array template");
            }
            if (kw.Kind == TokKind.Arrays && Check(TokKind.LBracket))
            {
                Advance();
                dims = [];
                while (!Check(TokKind.RBracket) && !Check(TokKind.Eof))
                {
                    dims.Add(ParseExpr());
                    if (Check(TokKind.Comma)) Advance(); else break;
                }
                Expect(TokKind.RBracket, "']' after array bounds");
            }
            if (Check(TokKind.LParen))
            {
                Advance();
                // `c1(c)` is an initial value, not a type. `price(numericseries)` is still a type.
                if (Check(TokKind.Ident) && Look(1).Kind == TokKind.RParen && !IsBarSeries(Peek.Text))
                    typeName = Advance().Text;
                else if (!Check(TokKind.RParen))
                    init = ParseExpr();
                Expect(TokKind.RParen, "')' after a declaration initializer");
            }
            decls.Add(new VarDeclarator(nameTok.Text, init, typeName, intra, Span1(nameTok)) { Dims = dims });
            if (Check(TokKind.Comma)) { Advance(); continue; }
            break;
        } while (!Check(TokKind.Eof) && !Check(TokKind.Semi));
        return new VarDeclStmt(kw.Text, decls, new SourceSpan(kw.Pos, Peek.Pos));
    }

    private Stmt ParseIf()
    {
        var kw = Advance();
        var cond = ParseExpr();
        if (Check(TokKind.Then)) Advance();
        var then = ParseStmt();
        if (Check(TokKind.Semi) && Look(1).Kind == TokKind.Else)
            Advance();
        Stmt? els = null;
        if (Check(TokKind.Else))
        {
            Advance();
            els = ParseStmt();
        }
        return new IfStmt(cond, then, els, new SourceSpan(kw.Pos, Peek.Pos));
    }

    private Stmt ParseFor()
    {
        var kw = Advance();
        if (!Check(TokKind.Ident))
            _diag.Error("PL0101", "Expected a loop variable.", Peek.Pos);
        var name = Check(TokKind.Ident) ? Advance().Text : "_";
        Expect(TokKind.Eq, "'=' in a for loop");
        var from = ParseExpr();
        bool down = false;
        if (Check(TokKind.Downto)) { down = true; Advance(); }
        else Expect(TokKind.To, "'to' in a for loop");
        var to = ParseExpr();
        Stmt body = Check(TokKind.Begin) ? ParseBlock() : ParseStmt();
        return new ForStmt(name, from, to, down, body, new SourceSpan(kw.Pos, Peek.Pos));
    }

    private Stmt ParseOnce()
    {
        var kw = Advance();
        var body = Check(TokKind.Begin) ? ParseBlock() : ParseStmt();
        return new OnceStmt(body, new SourceSpan(kw.Pos, Peek.Pos));
    }

    private Stmt ParseWhile()
    {
        var kw = Advance();
        var cond = ParseExpr();
        Stmt body = Check(TokKind.Begin) ? ParseBlock() : ParseStmt();
        return new WhileStmt(cond, body, new SourceSpan(kw.Pos, Peek.Pos));
    }

    private Stmt ParseSwitch()
    {
        var kw = Advance();
        Expect(TokKind.Symbol, "'symbol' after 'switch'");
        Expect(TokKind.Begin, "'begin' after 'switch symbol'");
        var cases = new List<SwitchCase>();
        Stmt? def = null;
        while (!Check(TokKind.End) && !Check(TokKind.Eof))
        {
            if (Check(TokKind.Semi)) { Advance(); continue; }
            if (Check(TokKind.Case))
            {
                var caseKw = Advance();
                var labels = new List<string>();
                while (!Check(TokKind.Colon) && !Check(TokKind.Eof))
                {
                    if (Check(TokKind.String))
                        labels.Add(Advance().Text);
                    else
                    {
                        _diag.Error("PL0111", "Expected a string label in 'case'.", Peek.Pos);
                        Advance();
                    }
                    if (Check(TokKind.Comma)) Advance(); else break;
                }
                Expect(TokKind.Colon, "':' after case labels");
                var body = ParseSwitchFragment();
                cases.Add(new SwitchCase(labels, body, new SourceSpan(caseKw.Pos, Peek.Pos)));
                continue;
            }
            if (Check(TokKind.Default))
            {
                var defKw = Advance();
                Expect(TokKind.Colon, "':' after 'default'");
                def = ParseSwitchFragment();
                continue;
            }
            _diag.Error("PL0112", "Expected 'case' or 'default' inside switch.", Peek.Pos);
            Advance();
        }
        var end = Expect(TokKind.End, "'end' to close switch");
        return new SwitchStmt(cases, def, new SourceSpan(kw.Pos, end.Pos));
    }

    private Stmt ParseSwitchFragment()
    {
        var body = new List<Stmt>();
        var start = Peek.Pos;
        while (!Check(TokKind.Case) && !Check(TokKind.Default) && !Check(TokKind.End) && !Check(TokKind.Eof))
        {
            if (Check(TokKind.Semi)) { Advance(); continue; }
            if (StartsAssignment())
            {
                var target = ParsePostfix();
                Expect(TokKind.Eq, "'='");
                var value = ParseExpr();
                body.Add(new AssignStmt(target, value, new SourceSpan(target.Span.Start, Peek.Pos)));
            }
            else
                body.Add(ParseStmt());
            if (Check(TokKind.Semi)) Advance();
        }
        if (body.Count == 0)
            return new EmptyStmt(new SourceSpan(start, Peek.Pos));
        if (body.Count == 1)
            return body[0];
        return new BlockStmt(body, new SourceSpan(start, Peek.Pos));
    }

    private BlockStmt ParseBlock()
    {
        var kw = Expect(TokKind.Begin, "'begin'");
        var body = new List<Stmt>();
        while (!Check(TokKind.End) && !Check(TokKind.Eof))
        {
            if (Check(TokKind.Semi)) { Advance(); continue; }
            body.Add(ParseStmt());
            if (Check(TokKind.Semi)) Advance();
        }
        var end = Expect(TokKind.End, "'end'");
        return new BlockStmt(body, new SourceSpan(kw.Pos, end.Pos));
    }

    private Stmt ParseOrder()
    {
        var sideTok = Advance();
        var side = sideTok.Kind switch
        {
            TokKind.Buy => OrderSide.Buy,
            TokKind.Sell => OrderSide.Sell,
            TokKind.SellShort => OrderSide.SellShort,
            _ => OrderSide.BuyToCover
        };
        string? signal = null;
        if (Check(TokKind.LParen))
        {
            Advance();
            if (Check(TokKind.String)) signal = Advance().Text;
            else _diag.Error("PL0102", "Order signal must be a string.", Peek.Pos);
            Expect(TokKind.RParen, "')' after the order signal");
        }
        Expr? qty = null;
        if (!Check(TokKind.Next) && !Check(TokKind.This) && !Check(TokKind.Stop) && !Check(TokKind.Limit)
            && !Check(TokKind.Market) && !Check(TokKind.Semi) && !Check(TokKind.Eof) && !Check(TokKind.End))
        {
            // quantity expression, optionally followed by contracts/shares
            if (!(Check(TokKind.Ident) && IsTimingIdent()))
            {
                qty = ParseExpr();
                if (Check(TokKind.Contracts) || Check(TokKind.Shares)) Advance();
            }
        }
        OrderWhen when = OrderWhen.NextBar;
        OrderPriceKind kind = OrderPriceKind.Market;
        Expr? price = null;
        if (Check(TokKind.This))
        {
            Advance();
            Expect(TokKind.Bar, "'bar'");
            Expect(TokKind.On, "'on'");
            if (Check(TokKind.Ident) && Peek.Text.Equals("close", StringComparison.OrdinalIgnoreCase)) Advance();
            else _diag.Error("PL0103", "Expected 'close' in 'this bar on close'.", Peek.Pos);
            when = OrderWhen.ThisBarOnClose;
        }
        else if (Check(TokKind.Next))
        {
            Advance();
            Expect(TokKind.Bar, "'bar'");
            if (Check(TokKind.Of))
            {
                Advance();
                if (Check(TokKind.Ident)) Advance();
                kind = OrderPriceKind.Market;
            }
            else
            {
                if (Check(TokKind.At)) Advance();
                if (Check(TokKind.Market)) { Advance(); kind = OrderPriceKind.Market; }
                else if (Check(TokKind.Stop) || Check(TokKind.Limit) || Check(TokKind.Semi) || Check(TokKind.Eof))
                    _diag.Error("PL0103", "Expected a price before stop/limit.", Peek.Pos);
                else
                {
                    price = ParseExpr();
                    if (Check(TokKind.Stop)) { Advance(); kind = OrderPriceKind.Stop; }
                    else if (Check(TokKind.Limit)) { Advance(); kind = OrderPriceKind.Limit; }
                    else _diag.Error("PL0103", "Expected 'stop', 'limit', or 'market' after the order price.", Peek.Pos);
                }
            }
        }
        else
        {
            _diag.Error("PL0104", "Expected 'next bar' or 'this bar on close' on the order.", Peek.Pos);
        }
        return new OrderStmt(side, signal, qty, when, kind, price, new SourceSpan(sideTok.Pos, Peek.Pos));
    }

    private bool IsTimingIdent() => false;

    private Stmt ParseAssignOrExpr()
    {
        // '=' is comparison inside expressions and assignment at statement start.
        // Detect `name =` / `name[i] =` before the expression parser consumes '='.
        if (StartsAssignment())
        {
            var target = ParsePostfix();
            Expect(TokKind.Eq, "'='");
            var value = ParseExpr();
            return new AssignStmt(target, value, new SourceSpan(target.Span.Start, Peek.Pos));
        }
        var expr = ParseExpr();
        return new ExprStmt(expr, expr.Span);
    }

    private bool StartsAssignment()
    {
        if (!(Check(TokKind.Ident) || IsBareName())) return false;
        if (Look(1).Kind == TokKind.Eq) return true;
        if (Look(1).Kind != TokKind.LBracket) return false;
        int depth = 0;
        for (int k = 1; _i + k < _t.Count; k++)
        {
            var kind = _t[_i + k].Kind;
            if (kind == TokKind.LBracket) depth++;
            else if (kind == TokKind.RBracket)
            {
                depth--;
                if (depth == 0) return _i + k + 1 < _t.Count && _t[_i + k + 1].Kind == TokKind.Eq;
            }
            else if (kind == TokKind.Eof) break;
        }
        return false;
    }

    private Expr ParseExpr() => ParseOr();

    private Expr ParseOr()
    {
        var e = ParseAnd();
        while (Check(TokKind.Or))
        {
            var op = Advance();
            var r = ParseAnd();
            e = new BinaryExpr("or", e, r, Span(e, r));
        }
        return e;
    }

    private Expr ParseAnd()
    {
        var e = ParseNot();
        while (Check(TokKind.And))
        {
            Advance();
            var r = ParseNot();
            e = new BinaryExpr("and", e, r, Span(e, r));
        }
        return e;
    }

    private Expr ParseNot()
    {
        if (Check(TokKind.Not))
        {
            var op = Advance();
            var inner = ParseNot();
            return new UnaryExpr("not", inner, new SourceSpan(op.Pos, inner.Span.End));
        }
        return ParseCompare();
    }

    private Expr ParseCompare()
    {
        var e = ParseAdd();
        if (Check(TokKind.Cross) || Check(TokKind.Crosses))
        {
            Advance();
            string dir;
            if (Check(TokKind.Above) || Check(TokKind.Over)) { dir = "above"; Advance(); }
            else if (Check(TokKind.Below) || Check(TokKind.Under)) { dir = "below"; Advance(); }
            else
            {
                _diag.Error("PL0105", "Expected 'above'/'over' or 'below'/'under' after cross.", Peek.Pos);
                dir = "above";
            }
            var r = ParseAdd();
            return new CrossExpr(e, dir, r, Span(e, r));
        }
        if (IsCompare())
        {
            var op = Advance().Text;
            var r = ParseAdd();
            e = new BinaryExpr(op, e, r, Span(e, r));
        }
        return e;
    }

    private bool IsCompare() => Peek.Kind is TokKind.Eq or TokKind.Ne or TokKind.Lt or TokKind.Gt or TokKind.Le or TokKind.Ge;

    private Expr ParseAdd()
    {
        var e = ParseMul();
        while (Check(TokKind.Plus) || Check(TokKind.Minus))
        {
            var op = Advance().Text;
            var r = ParseMul();
            e = new BinaryExpr(op, e, r, Span(e, r));
        }
        return e;
    }

    private Expr ParseMul()
    {
        var e = ParseUnary();
        while (Check(TokKind.Star) || Check(TokKind.Slash))
        {
            var op = Advance().Text;
            var r = ParseUnary();
            e = new BinaryExpr(op, e, r, Span(e, r));
        }
        return e;
    }

    private Expr ParseUnary()
    {
        if (Check(TokKind.Minus) || Check(TokKind.Plus))
        {
            var op = Advance();
            var inner = ParseUnary();
            return new UnaryExpr(op.Text, inner, new SourceSpan(op.Pos, inner.Span.End));
        }
        return ParsePostfix();
    }

    private Expr ParsePostfix()
    {
        var e = ParseAtom();
        while (true)
        {
            if (Check(TokKind.LBracket))
            {
                Advance();
                var idx = ParseExpr();
                List<Expr>? more = null;
                while (Check(TokKind.Comma))
                {
                    Advance();
                    (more ??= []).Add(ParseExpr());
                }
                Expect(TokKind.RBracket, "']'");
                e = new IndexExpr(e, idx, new SourceSpan(e.Span.Start, Peek.Pos)) { More = more };
                continue;
            }
            if (Check(TokKind.Of))
            {
                Advance();
                int stream = 1;
                if (Check(TokKind.Ident))
                {
                    var id = Advance().Text;
                    if (id.StartsWith("data", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(id.AsSpan(4), out var n))
                        stream = n;
                    else
                        _diag.Error("PL0106", $"Expected 'dataN' after 'of', found '{id}'.", Peek.Pos);
                }
                else _diag.Error("PL0106", "Expected 'dataN' after 'of'.", Peek.Pos);
                e = new OfDataExpr(e, stream, new SourceSpan(e.Span.Start, Peek.Pos));
                continue;
            }
            break;
        }
        return e;
    }

    private Expr ParseAtom()
    {
        if (Check(TokKind.Number))
        {
            var t = Advance();
            return new NumberExpr(t.Number, Span1(t));
        }
        if (Check(TokKind.String))
        {
            var t = Advance();
            return new StringExpr(t.Text, Span1(t));
        }
        if (Check(TokKind.True) || Check(TokKind.False))
        {
            var t = Advance();
            return new BoolExpr(t.Kind == TokKind.True, Span1(t));
        }
        if (Check(TokKind.LParen))
        {
            Advance();
            var e = ParseExpr();
            Expect(TokKind.RParen, "')'");
            return e;
        }
        if (Check(TokKind.Ident) || IsBareName())
        {
            var t = Advance();
            var name = new NameExpr(t.Text, Span1(t));
            if (Check(TokKind.LParen))
            {
                Advance();
                var args = new List<Expr>();
                if (!Check(TokKind.RParen))
                {
                    do
                    {
                        args.Add(ParseExpr());
                        if (Check(TokKind.Comma)) { Advance(); continue; }
                        break;
                    } while (!Check(TokKind.Eof));
                }
                Expect(TokKind.RParen, "')' after arguments");
                return new CallExpr(name, args, new SourceSpan(t.Pos, Peek.Pos));
            }
            return name;
        }
        _diag.Error("PL0107", $"Unexpected token '{Peek.Text}' ({Peek.Kind}).", Peek.Pos);
        Advance();
        return new NumberExpr(0, new SourceSpan(Peek.Pos, Peek.Pos));
    }

    private static bool IsBarSeries(string name) => name.ToLowerInvariant() is
        "c" or "close" or "o" or "open" or "h" or "high" or "l" or "low"
        or "v" or "volume" or "d" or "date" or "t" or "time";

    private bool IsBareName() => Peek.Kind is TokKind.Ident
        or TokKind.Market or TokKind.Stop or TokKind.Limit or TokKind.Bar or TokKind.On or TokKind.At;

    private Token Expect(TokKind kind, string what)
    {
        if (Check(kind)) return Advance();
        _diag.Error("PL0108", $"Expected {what}, found '{Peek.Text}' ({Peek.Kind}).", Peek.Pos);
        return Peek;
    }

    private bool Check(TokKind k) => Peek.Kind == k;
    private Token Look(int n) => _i + n < _t.Count ? _t[_i + n] : _t[^1];
    private Token Peek => _i < _t.Count ? _t[_i] : _t[^1];
    private Token Advance() => _i < _t.Count ? _t[_i++] : _t[^1];
    private static SourceSpan Span1(Token t) => new(t.Pos, t.Pos);
    private static SourceSpan Span(Expr a, Expr b) => new(a.Span.Start, b.Span.End);
}
