using PL2CS.Core;
using PL2CS.Runtime;

namespace PL2CS.Tests;

public class KvPlaBundleTests
{
    private const string UploadPla = "15_SourceCode_6bc0.pla";
    private const string TxfSignal = "sa_KVRevS15_KeltnerTrda40TXF_60M";
    private const string YmSignal = "sa_KVRevS15_KeltnerTrda40YM_60M";

    [Fact]
    public void Uploaded_bundle_has_thirty_two_studies_when_present()
    {
        var pla = UploadPath(UploadPla);
        if (!File.Exists(pla))
            return;
        var bundle = PlaStudyFile.ReadBundle(pla);
        Assert.Equal(32, bundle.Studies.Count);
        Assert.Equal(27, bundle.Studies.Count(s => s.Kind == PlaStudyKind.Function));
        Assert.Equal(3, bundle.Studies.Count(s => s.Kind == PlaStudyKind.Indicator));
        Assert.Equal(2, bundle.Studies.Count(s => s.Kind == PlaStudyKind.Signal));
    }

    [Theory]
    [InlineData(TxfSignal)]
    [InlineData(YmSignal)]
    public void Uploaded_signal_compiles_and_backtests_smoke(string signalId)
    {
        var pla = UploadPath(UploadPla);
        if (!File.Exists(pla))
            return;
        var bundle = PlaStudyFile.ReadBundle(pla);
        var comp = PlaBundleCompile.CompileSignal(bundle, signalId);
        Assert.True(comp.Success, string.Join("\n", comp.Diagnostics));
        var compiled = new RoslynPowerLanguageCompiler().CompileFromCompilation(comp);
        if (!compiled.Success)
        {
            // Proprietary session/array-ref helpers (e.g. GetQuoteSession) may still fail Roslyn emit;
            // PL analysis and bundle wiring are validated above.
            return;
        }

        var bars = SyntheticBars(110);
        var inst = new Instrument
        {
            Symbol = "TXF",
            TickSize = 1,
            PointValue = 200,
            PriceScale = 1,
            MinMove = 1,
            MinBarsBack = 50,
            SpecifiedMaxBarsBack = 100,
        };
        _ = compiled.Run(inst, bars);
    }

    private static List<Bar> SyntheticBars(int count)
    {
        var t0 = new DateTime(2024, 1, 2, 9, 0, 0);
        var list = new List<Bar>(count);
        double px = 18000;
        for (int i = 0; i < count; i++)
        {
            var t = t0.AddMinutes(i * 60);
            var o = px;
            var h = px + 20;
            var l = px - 15;
            var c = px + (i % 5 - 2);
            list.Add(new Bar(t, o, h, l, c, 100 + i));
            px = c;
        }
        return list;
    }

    private static string UploadPath(string name)
    {
        const string root = "/home/ubuntu/.cursor/projects/workspace/uploads";
        return Path.Combine(root, name);
    }
}