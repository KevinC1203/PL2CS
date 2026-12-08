using System.Text;
using System.Xml.Linq;

namespace PL2CS.Core;

/// <summary>MultiCharts .pla study container (XML + base64-encoded PowerLanguage in NodeText).</summary>
public static class PlaStudyFile
{
    public sealed record Metadata(
        string? SignalPrefix,
        int? BarRefValue,
        bool? UpdateOnEveryTick,
        bool IsPasswordProtected);

    public static string ReadPowerLanguageSource(string plaPath)
    {
        var doc = LoadDocument(plaPath);
        var nodeText = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "NodeText")
            ?? throw new InvalidOperationException("No GraphNode/NodeText in .pla file.");
        var raw = (nodeText.Value ?? "").Replace("\r", "").Replace("\n", "").Replace(" ", "");
        if (raw.Length == 0)
            throw new InvalidOperationException("NodeText is empty.");
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(raw);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("NodeText is not valid base64.", ex);
        }
        return Encoding.UTF8.GetString(bytes);
    }

    public static Metadata ReadMetadata(string plaPath)
    {
        var doc = LoadDocument(plaPath);
        string? prefix = null;
        foreach (var data in doc.Descendants().Where(e => e.Name.LocalName == "data"))
        {
            var first = data.Attribute("first")?.Value;
            if (first != null && first.StartsWith("s_", StringComparison.Ordinal))
                prefix = first;
        }

        int? barRef = null;
        bool? iog = null;
        var props = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "StudyProperties");
        if (props != null)
        {
            if (int.TryParse(props.Attribute("BarRefValue")?.Value, out var b))
                barRef = b;
            if (props.Attribute("UpdateOnEveryTick")?.Value is { } u)
                iog = u is "1" or "true" or "True";
        }

        var pwd = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "PasswordState");
        bool protected_ = pwd?.Attribute("IsProtectedByPassword")?.Value is "1" or "true" or "True";

        return new Metadata(prefix, barRef, iog, protected_);
    }

    private static XDocument LoadDocument(string plaPath)
    {
        using var stream = File.OpenRead(plaPath);
        return XDocument.Load(stream, LoadOptions.None);
    }
}