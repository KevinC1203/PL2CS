namespace PL2CS.Core;

public static class PlaBundleCompile
{
    public static Compilation CompileSignal(
        PlaStudyBundle bundle,
        string signalId,
        CompileOptions? options = null)
    {
        options ??= new CompileOptions();
        var signal = PlaStudyFile.FindStudy(bundle, signalId);
        if (signal.Kind is not (PlaStudyKind.Signal or PlaStudyKind.Indicator or PlaStudyKind.Unknown))
            throw new InvalidOperationException($"Study '{signal.Id}' is not a signal (kind={signal.Kind}).");

        var fnStudies = bundle.Studies
            .Where(s => s.Kind == PlaStudyKind.Function)
            .OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var libs = fnStudies.Select(s => s.Source).ToList();
        var fnNames = fnStudies.Select(s => PlaFunctionName(s.Id)).ToList();

        var merged = new CompileOptions
        {
            ClassName = options.ClassName ?? SanitizeClass(signal.Id),
            EmitIr = options.EmitIr,
            PreferGeneratedLibrary = options.PreferGeneratedLibrary,
            LibrarySources = options.LibrarySources.Concat(libs).ToList(),
            LibraryFunctionNames = options.LibraryFunctionNames.Concat(fnNames).ToList(),
        };
        return PowerLanguageCompiler.Compile(signal.Source, merged);
    }

    internal static string PlaFunctionName(string plaId) =>
        plaId.StartsWith("f_", StringComparison.OrdinalIgnoreCase) ? plaId[2..] : plaId;

    private static string SanitizeClass(string id)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in id)
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        if (sb.Length == 0 || char.IsDigit(sb[0]))
            sb.Insert(0, '_');
        return sb.ToString();
    }
}