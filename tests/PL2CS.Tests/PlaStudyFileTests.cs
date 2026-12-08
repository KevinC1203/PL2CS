using PL2CS.Core;

namespace PL2CS.Tests;

public class PlaStudyFileTests
{
    [Fact]
    public void Python_plaimport_matches_csharp_fixture()
    {
        var pla = RepoFile("tests/fixtures/minimal_sample.pla");
        var psi = new System.Diagnostics.ProcessStartInfo("python3", $"\"{RepoFile("tools/plaimport/plaimport.py")}\" \"{pla}\"")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var py = p.StandardOutput.ReadToEnd();
        p.WaitForExit(5000);
        Assert.Equal(0, p.ExitCode);
        Assert.Equal(PlaStudyFile.ReadPowerLanguageSource(pla), py);
    }

    [Fact]
    public void ReadBundle_lists_every_graphnode()
    {
        var pla = RepoFile("tests/fixtures/minimal_sample.pla");
        var bundle = PlaStudyFile.ReadBundle(pla);
        Assert.Single(bundle.Studies);
        Assert.Equal(PlaStudyKind.Signal, bundle.Studies[0].Kind);
        Assert.Equal("s_Sample", bundle.Studies[0].Id);
    }

    [Fact]
    public void Minimal_fixture_pla_matches_embedded_el()
    {
        var pla = RepoFile("tests/fixtures/minimal_sample.pla");
        const string expected = """
            inputs: x(1);
            if close > open then
                buy("L") next bar at market;
            
            """;
        var src = PlaStudyFile.ReadPowerLanguageSource(pla);
        Assert.Equal(expected, src);
        var meta = PlaStudyFile.ReadMetadata(pla);
        Assert.Equal("s_Sample", meta.SignalPrefix);
        Assert.Equal(50, meta.BarRefValue);
        Assert.False(meta.IsPasswordProtected);
    }

    [Fact]
    public void Uploaded_hsi_pla_matches_txt_when_present()
    {
        var pla = UploadPath("HSI_BR_bc73.pla");
        var txt = UploadPath("HSI_BR_c692.txt");
        if (!File.Exists(pla) || !File.Exists(txt))
            return;
        static string Norm(string s) => s.Replace("\r\n", "\n").Replace("\r", "\n").TrimEnd() + "\n";
        Assert.Equal(Norm(File.ReadAllText(txt)), Norm(PlaStudyFile.ReadPowerLanguageSource(pla)));
    }

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return path;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(relative);
    }

    private static string UploadPath(string name)
    {
        const string root = "/home/ubuntu/.cursor/projects/workspace/uploads";
        return Path.Combine(root, name);
    }
}