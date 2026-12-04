namespace PL2CS.Core;

/// <summary>One MultiCharts library function: its name, generated class, return kind, series flag and input kinds.</summary>
/// <param name="Defaults">Backtest-default categories it relies on (drawing, broker, quotes, session, symbol, portfolio, output, app); empty when fully computed from bars.</param>
/// <param name="Pure">Non-series and reads only prices and its arguments, so <c>F(...)[k]</c> is evaluated k bars back (with ExecOffset k).</param>
public readonly record struct LibraryEntry(string Name, string Class, char Returns, bool Series, string Inputs, string Defaults, bool Pure);

/// <summary>
/// The MultiCharts function library known to PL2CS. Every name here is transpiled to its
/// MC-aligned implementation: a golden-tested Phase-1 port where one exists, otherwise the
/// generated class in <c>PL2CS.Runtime.Lib.Generated</c>. A name in this table never falls back
/// to a project .el file or to an "unsupported" stub.
/// </summary>
public static partial class LibraryManifest
{
    private static Dictionary<string, LibraryEntry>? _byName;
    private static Dictionary<string, LibraryEntry> ByName =>
        _byName ??= All.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

    public static bool TryGet(string name, out LibraryEntry entry) => ByName.TryGetValue(name, out entry);
    public static bool Contains(string name) => ByName.ContainsKey(name);
}
