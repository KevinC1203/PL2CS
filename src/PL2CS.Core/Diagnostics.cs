namespace PL2CS.Core;

public readonly record struct SourcePos(int Line, int Column, int Offset)
{
    public static readonly SourcePos Missing = new(0, 0, 0);
    public override string ToString() => $"{Line}:{Column}";
}

public readonly record struct SourceSpan(SourcePos Start, SourcePos End)
{
    public static readonly SourceSpan Empty = new(SourcePos.Missing, SourcePos.Missing);
}

public enum DiagnosticSeverity { Info, Warning, Error }

public sealed record Diagnostic(
    string Code,
    string Message,
    SourcePos Position,
    DiagnosticSeverity Severity = DiagnosticSeverity.Error)
{
    public override string ToString() => $"{Severity.ToString().ToUpperInvariant()} {Code} at {Position}: {Message}";
}

public sealed class DiagnosticBag
{
    private readonly List<Diagnostic> _items = [];
    public IReadOnlyList<Diagnostic> Items => _items;
    public bool HasErrors => _items.Exists(d => d.Severity == DiagnosticSeverity.Error);

    public void Error(string code, string message, SourcePos pos) =>
        _items.Add(new Diagnostic(code, message, pos, DiagnosticSeverity.Error));

    public void Warn(string code, string message, SourcePos pos) =>
        _items.Add(new Diagnostic(code, message, pos, DiagnosticSeverity.Warning));
}
