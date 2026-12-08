using System.Text.Json;
using PL2CS.Core;

namespace PL2CS.Tests;

/// <summary>
/// Locks the committed CHM reference snapshot (no .chm file required in CI).
/// Regenerate with: python3 tools/chmref/chmref.py extract /path/to/PowerLanguage.chm --out /tmp/x --commit-snapshot
/// </summary>
public class ChmSnapshotTests
{
    private static JsonDocument LoadSnapshot()
    {
        var path = Path.Combine(RepoRoot(), "schemas", "powerlanguage-chm-snapshot.json");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir, "PL2CS.slnx")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new InvalidOperationException("PL2CS.slnx not found");
    }

    [Fact]
    public void Snapshot_stats_match_committed_index()
    {
        using var snap = LoadSnapshot();
        var indexPath = Path.Combine(RepoRoot(), "schemas", "powerlanguage-chm-index.json");
        using var index = JsonDocument.Parse(File.ReadAllText(indexPath));

        var snapStats = snap.RootElement.GetProperty("stats");
        var indexStats = index.RootElement.GetProperty("stats");

        Assert.Equal(indexStats.GetProperty("topics").GetInt32(), snapStats.GetProperty("topics").GetInt32());
        Assert.Equal(indexStats.GetProperty("keywords").GetInt32(), snapStats.GetProperty("keywords").GetInt32());
        Assert.Equal(indexStats.GetProperty("functions").GetInt32(), snapStats.GetProperty("functions").GetInt32());
        Assert.Equal(
            indexStats.GetProperty("nameSetSha256").GetString(),
            snapStats.GetProperty("nameSetSha256").GetString());
    }

    [Fact]
    public void Core_strategy_order_keywords_from_CHM_are_in_lexer()
    {
        var lexer = ReadLexerKeywords();
        string[] required =
        [
            "buy", "sell", "sellshort", "buytocover", "next", "bar", "at", "on",
            "market", "stop", "limit", "contracts", "shares", "cross", "crosses",
            "above", "below", "over", "under", "if", "then", "else", "begin", "end",
            "inputs", "variables", "arrays", "intrabarpersist",
        ];
        foreach (var kw in required)
            Assert.True(lexer.Contains(kw), $"Lexer missing CHM strategy keyword: {kw}");
    }

    [Fact]
    public void Library_manifest_count_matches_snapshot()
    {
        using var snap = LoadSnapshot();
        var expected = snap.RootElement.GetProperty("libraryManifestCount").GetInt32();
        Assert.Equal(expected, LibraryManifest.All.Length);
    }

    private static HashSet<string> ReadLexerKeywords()
    {
        var path = Path.Combine(RepoRoot(), "src", "PL2CS.Core", "Lexer.cs");
        var text = File.ReadAllText(path);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\[""([^""]+)""\]\s*=\s*TokKind\."))
            set.Add(m.Groups[1].Value);
        return set;
    }
}