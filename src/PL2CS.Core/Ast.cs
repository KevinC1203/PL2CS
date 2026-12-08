namespace PL2CS.Core;

public abstract record Syntax(SourceSpan Span);

public sealed record ProgramSyntax(List<Stmt> Body, SourceSpan Span) : Syntax(Span);

public abstract record Stmt(SourceSpan Span) : Syntax(Span);
public sealed record EmptyStmt(SourceSpan Span) : Stmt(Span);
public sealed record VarDeclStmt(string Section, List<VarDeclarator> Decls, SourceSpan Span) : Stmt(Span);
public sealed record VarDeclarator(string Name, Expr? Init, string? TypeName, bool IntrabarPersist, SourceSpan Span)
{
    /// <summary>Upper bounds of an array declaration (<c>a[10, 5](0)</c>); empty for a dynamic array, null for a variable.</summary>
    public IReadOnlyList<Expr>? Dims { get; init; }
}
public sealed record AssignStmt(Expr Target, Expr Value, SourceSpan Span) : Stmt(Span);
public sealed record IfStmt(Expr Condition, Stmt Then, Stmt? Else, SourceSpan Span) : Stmt(Span);
public sealed record BlockStmt(List<Stmt> Body, SourceSpan Span) : Stmt(Span);
public sealed record ForStmt(string Variable, Expr From, Expr To, bool Down, Stmt Body, SourceSpan Span) : Stmt(Span);
public sealed record WhileStmt(Expr Condition, Stmt Body, SourceSpan Span) : Stmt(Span);
public sealed record SwitchCase(IReadOnlyList<string> Labels, Stmt Body, SourceSpan Span);
public sealed record SwitchStmt(IReadOnlyList<SwitchCase> Cases, Stmt? Default, SourceSpan Span) : Stmt(Span);
public sealed record OnceStmt(Stmt Body, SourceSpan Span) : Stmt(Span);
public sealed record AbortStmt(SourceSpan Span) : Stmt(Span);
public sealed record ExprStmt(Expr Expr, SourceSpan Span) : Stmt(Span);

public enum OrderSide { Buy, Sell, SellShort, BuyToCover }
public enum OrderWhen { NextBar, ThisBarOnClose }
public enum OrderPriceKind { Market, Stop, Limit }

public sealed record OrderStmt(
    OrderSide Side,
    string? Signal,
    Expr? Quantity,
    OrderWhen When,
    OrderPriceKind PriceKind,
    Expr? Price,
    SourceSpan Span) : Stmt(Span);

public abstract record Expr(SourceSpan Span) : Syntax(Span);
public sealed record NumberExpr(double Value, SourceSpan Span) : Expr(Span);
public sealed record StringExpr(string Value, SourceSpan Span) : Expr(Span);
public sealed record BoolExpr(bool Value, SourceSpan Span) : Expr(Span);
public sealed record NameExpr(string Name, SourceSpan Span) : Expr(Span);
public sealed record IndexExpr(Expr Target, Expr Index, SourceSpan Span) : Expr(Span)
{
    /// <summary>Further indices of a multi-dimensional array element (<c>a[i, j]</c>).</summary>
    public IReadOnlyList<Expr>? More { get; init; }
}
public sealed record CallExpr(Expr Target, List<Expr> Args, SourceSpan Span) : Expr(Span);
public sealed record BinaryExpr(string Op, Expr Left, Expr Right, SourceSpan Span) : Expr(Span);
public sealed record UnaryExpr(string Op, Expr Inner, SourceSpan Span) : Expr(Span);
public sealed record OfDataExpr(Expr Inner, int Stream, SourceSpan Span) : Expr(Span);
public sealed record CrossExpr(Expr Left, string Direction, Expr Right, SourceSpan Span) : Expr(Span);
