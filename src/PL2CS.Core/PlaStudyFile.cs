using System.Text;
using System.Xml.Linq;

namespace PL2CS.Core;

public enum PlaStudyKind { Unknown, Function, Indicator, Signal }

public sealed record PlaStudyEntry(
    string Id,
    PlaStudyKind Kind,
    string Source,
    int? BarRefValue,
    bool? UpdateOnEveryTick);

public sealed record PlaStudyBundle(IReadOnlyList<PlaStudyEntry> Studies);

/// <summary>MultiCharts .pla study container (XML + base64-encoded PowerLanguage per GraphNode).</summary>
public static class PlaStudyFile
{
    public sealed record Metadata(
        string? SignalPrefix,
        int? BarRefValue,
        bool? UpdateOnEveryTick,
        bool IsPasswordProtected);

    public static PlaStudyBundle ReadBundle(string plaPath)
    {
        var doc = LoadDocument(plaPath);
        var list = new List<PlaStudyEntry>();
        foreach (var gn in doc.Descendants().Where(e => e.Name.LocalName == "GraphNode"))
        {
            var data = gn.Elements().FirstOrDefault(e => e.Name.LocalName == "data");
            var id = data?.Attribute("first")?.Value;
            var nodeText = gn.Elements().FirstOrDefault(e => e.Name.LocalName == "NodeText");
            if (string.IsNullOrEmpty(id) || nodeText == null)
                continue;
            var raw = (nodeText.Value ?? "").Replace("\r", "").Replace("\n", "").Replace(" ", "");
            if (raw.Length == 0)
                continue;
            string source;
            try
            {
                source = Encoding.UTF8.GetString(Convert.FromBase64String(raw));
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException($"Invalid base64 in NodeText for '{id}'.", ex);
            }

            int? barRef = null;
            bool? iog = null;
            var props = gn.Elements().FirstOrDefault(e => e.Name.LocalName == "StudyProperties");
            if (props != null)
            {
                if (int.TryParse(props.Attribute("BarRefValue")?.Value, out var b))
                    barRef = b;
                if (props.Attribute("UpdateOnEveryTick")?.Value is { } u)
                    iog = u is "1" or "true" or "True";
            }

            list.Add(new PlaStudyEntry(id, Classify(id), source, barRef, iog));
        }
        if (list.Count == 0)
            throw new InvalidOperationException("No GraphNode studies found in .pla file.");
        return new PlaStudyBundle(list);
    }

    public static string ReadPowerLanguageSource(string plaPath) =>
        ReadBundle(plaPath).Studies[0].Source;

    public static Metadata ReadMetadata(string plaPath)
    {
        var bundle = ReadBundle(plaPath);
        string? prefix = bundle.Studies.FirstOrDefault(s => s.Kind == PlaStudyKind.Signal)?.Id
            ?? bundle.Studies.FirstOrDefault(s => s.Id.StartsWith("s_", StringComparison.Ordinal))?.Id;
        var first = bundle.Studies[0];
        return new Metadata(prefix, first.BarRefValue, first.UpdateOnEveryTick, false);
    }

    public static PlaStudyEntry FindStudy(PlaStudyBundle bundle, string signalId)
    {
        var exact = bundle.Studies.FirstOrDefault(s =>
            s.Id.Equals(signalId, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
            return exact;
        var suffix = bundle.Studies.Where(s =>
            s.Id.Contains(signalId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (suffix.Count == 1)
            return suffix[0];
        throw new InvalidOperationException(
            $"Signal '{signalId}' not found in bundle ({bundle.Studies.Count} studies).");
    }

    internal static PlaStudyKind Classify(string id)
    {
        if (id.StartsWith("f_", StringComparison.OrdinalIgnoreCase)) return PlaStudyKind.Function;
        if (id.StartsWith("i_", StringComparison.OrdinalIgnoreCase)) return PlaStudyKind.Indicator;
        if (id.StartsWith("sa_", StringComparison.OrdinalIgnoreCase) || id.StartsWith("s_", StringComparison.OrdinalIgnoreCase))
            return PlaStudyKind.Signal;
        return PlaStudyKind.Unknown;
    }

    private static XDocument LoadDocument(string plaPath)
    {
        using var stream = File.OpenRead(plaPath);
        return XDocument.Load(stream, LoadOptions.None);
    }
}