namespace PL2CS.Core;

public enum TokKind
{
    Eof, Ident, Number, String,
    Plus, Minus, Star, Slash,
    Eq, Ne, Lt, Gt, Le, Ge,
    LParen, RParen, LBracket, RBracket,
    Comma, Semi, Colon,
    // keywords
    And, Or, Not, If, Then, Else, Begin, End, For, To, Downto, Once, Abort,
    While, Switch, Case, Default, Symbol,
    Vars, Inputs, Arrays, IntrabarPersist,
    Buy, Sell, SellShort, BuyToCover,
    Next, This, Bar, At, On, Market, Stop, Limit,
    Contracts, Shares,
    Cross, Crosses, Above, Over, Below, Under,
    Of, True, False
}

public readonly record struct Token(TokKind Kind, string Text, double Number, SourcePos Pos);

public sealed class Lexer
{
    private readonly string _s;
    private readonly DiagnosticBag _diag;
    private int _i, _line = 1, _col = 1;

    private static readonly Dictionary<string, TokKind> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["and"] = TokKind.And, ["or"] = TokKind.Or, ["not"] = TokKind.Not,
        ["if"] = TokKind.If, ["then"] = TokKind.Then, ["else"] = TokKind.Else,
        ["begin"] = TokKind.Begin, ["end"] = TokKind.End,
        ["for"] = TokKind.For, ["to"] = TokKind.To, ["downto"] = TokKind.Downto,
        ["while"] = TokKind.While,
        ["switch"] = TokKind.Switch, ["case"] = TokKind.Case, ["default"] = TokKind.Default,
        ["symbol"] = TokKind.Symbol,
        ["once"] = TokKind.Once, ["abort"] = TokKind.Abort,
        ["vars"] = TokKind.Vars, ["var"] = TokKind.Vars, ["variables"] = TokKind.Vars,
        ["inputs"] = TokKind.Inputs, ["input"] = TokKind.Inputs,
        ["arrays"] = TokKind.Arrays, ["array"] = TokKind.Arrays,
        ["intrabarpersist"] = TokKind.IntrabarPersist,
        ["buy"] = TokKind.Buy, ["sell"] = TokKind.Sell,
        ["sellshort"] = TokKind.SellShort, ["buytocover"] = TokKind.BuyToCover,
        ["next"] = TokKind.Next, ["this"] = TokKind.This, ["bar"] = TokKind.Bar,
        ["at"] = TokKind.At, ["on"] = TokKind.On,
        ["market"] = TokKind.Market, ["stop"] = TokKind.Stop, ["limit"] = TokKind.Limit,
        ["contracts"] = TokKind.Contracts, ["contract"] = TokKind.Contracts,
        ["shares"] = TokKind.Shares, ["share"] = TokKind.Shares,
        ["cross"] = TokKind.Cross, ["crosses"] = TokKind.Crosses,
        ["above"] = TokKind.Above, ["over"] = TokKind.Over,
        ["below"] = TokKind.Below, ["under"] = TokKind.Under,
        ["of"] = TokKind.Of,
        ["true"] = TokKind.True, ["false"] = TokKind.False,
    };

    public Lexer(string source, DiagnosticBag diag)
    {
        _s = source ?? "";
        _diag = diag;
    }

    public List<Token> Lex()
    {
        var list = new List<Token>();
        while (true)
        {
            var t = Next();
            list.Add(t);
            if (t.Kind == TokKind.Eof) break;
        }
        return JoinOrderWords(list);
    }

    /// <summary>
    /// MultiCharts accepts the order words written with spaces: <c>Sell Short</c> and
    /// <c>Buy To Cover</c>. Join them into the single SellShort / BuyToCover token. The words
    /// must be separated by spaces or tabs only (not a line break or a comment).
    /// </summary>
    private List<Token> JoinOrderWords(List<Token> tokens)
    {
        static bool Word(Token t, string w) =>
            t.Text.Length > 0 && char.IsLetter(t.Text[0]) && string.Equals(t.Text, w, StringComparison.OrdinalIgnoreCase);

        bool SpacedByBlanks(Token a, Token b)
        {
            int from = a.Pos.Offset + a.Text.Length;
            if (b.Pos.Offset <= from) return false;
            for (int k = from; k < b.Pos.Offset; k++)
                if (_s[k] is not (' ' or '\t')) return false;
            return true;
        }

        var joined = new List<Token>(tokens.Count);
        for (int i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind == TokKind.Sell && i + 1 < tokens.Count && Word(tokens[i + 1], "short")
                && SpacedByBlanks(t, tokens[i + 1]))
            {
                joined.Add(new Token(TokKind.SellShort, "SellShort", 0, t.Pos));
                i++;
                continue;
            }
            if (t.Kind == TokKind.Buy && i + 2 < tokens.Count && tokens[i + 1].Kind == TokKind.To
                && Word(tokens[i + 2], "cover")
                && SpacedByBlanks(t, tokens[i + 1]) && SpacedByBlanks(tokens[i + 1], tokens[i + 2]))
            {
                joined.Add(new Token(TokKind.BuyToCover, "BuyToCover", 0, t.Pos));
                i += 2;
                continue;
            }
            joined.Add(t);
        }
        return joined;
    }

    private Token Next()
    {
        SkipTrivia();
        if (_i >= _s.Length) return new Token(TokKind.Eof, "", 0, Pos());
        var start = Pos();
        char c = _s[_i];
        if (char.IsDigit(c) || (c == '.' && _i + 1 < _s.Length && char.IsDigit(_s[_i + 1])))
            return LexNumber(start);
        if (c == '"') return LexString(start);
        if (IsIdentStart(c)) return LexIdent(start);
        _i++; _col++;
        char n = _i < _s.Length ? _s[_i] : '\0';
        switch (c)
        {
            case '+': return new Token(TokKind.Plus, "+", 0, start);
            case '-': return new Token(TokKind.Minus, "-", 0, start);
            case '*': return new Token(TokKind.Star, "*", 0, start);
            case '/': return new Token(TokKind.Slash, "/", 0, start);
            case '(': return new Token(TokKind.LParen, "(", 0, start);
            case ')': return new Token(TokKind.RParen, ")", 0, start);
            case '[': return new Token(TokKind.LBracket, "[", 0, start);
            case ']': return new Token(TokKind.RBracket, "]", 0, start);
            case ',': return new Token(TokKind.Comma, ",", 0, start);
            case ';': return new Token(TokKind.Semi, ";", 0, start);
            case ':': return new Token(TokKind.Colon, ":", 0, start);
            case '=': return new Token(TokKind.Eq, "=", 0, start);
            case '<':
                if (n == '>') { Bump(); return new Token(TokKind.Ne, "<>", 0, start); }
                if (n == '=') { Bump(); return new Token(TokKind.Le, "<=", 0, start); }
                return new Token(TokKind.Lt, "<", 0, start);
            case '>':
                if (n == '=') { Bump(); return new Token(TokKind.Ge, ">=", 0, start); }
                return new Token(TokKind.Gt, ">", 0, start);
            default:
                _diag.Error("PL0001", $"Unsupported character '{c}'.", start);
                return new Token(TokKind.Ident, c.ToString(), 0, start);
        }
    }

    private Token LexNumber(SourcePos start)
    {
        int b = _i;
        while (_i < _s.Length && char.IsDigit(_s[_i])) BumpRaw();
        if (_i < _s.Length && _s[_i] == '.')
        {
            BumpRaw();
            while (_i < _s.Length && char.IsDigit(_s[_i])) BumpRaw();
        }
        var text = _s[b.._i];
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n))
        {
            _diag.Error("PL0002", $"Invalid number '{text}'.", start);
            n = 0;
        }
        return new Token(TokKind.Number, text, n, start);
    }

    private Token LexString(SourcePos start)
    {
        BumpRaw();
        int b = _i;
        while (_i < _s.Length && _s[_i] != '"')
        {
            if (_s[_i] == '\n') { _line++; _col = 1; _i++; }
            else BumpRaw();
        }
        var text = _s[b.._i];
        if (_i < _s.Length && _s[_i] == '"') BumpRaw();
        else _diag.Error("PL0003", "Unterminated string.", start);
        return new Token(TokKind.String, text, 0, start);
    }

    private Token LexIdent(SourcePos start)
    {
        int b = _i;
        BumpRaw();
        while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_')) BumpRaw();
        var text = _s[b.._i];
        if (Keywords.TryGetValue(text, out var k)) return new Token(k, text, 0, start);
        return new Token(TokKind.Ident, text, 0, start);
    }

    private void SkipTrivia()
    {
        while (_i < _s.Length)
        {
            char c = _s[_i];
            if (c is ' ' or '\t' or '\r' or '\n') { BumpRaw(); continue; }
            if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '/')
            {
                while (_i < _s.Length && _s[_i] != '\n') BumpRaw();
                continue;
            }
            if (c == '{')
            {
                BumpRaw();
                while (_i < _s.Length && _s[_i] != '}') BumpRaw();
                if (_i < _s.Length) BumpRaw();
                else _diag.Error("PL0004", "Unterminated block comment.", Pos());
                continue;
            }
            break;
        }
    }

    private bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';
    private SourcePos Pos() => new(_line, _col, _i);
    private void Bump() { if (_i < _s.Length) { _i++; _col++; } }
    private void BumpRaw()
    {
        if (_i >= _s.Length) return;
        if (_s[_i] == '\n') { _line++; _col = 1; _i++; }
        else { _i++; _col++; }
    }
}
