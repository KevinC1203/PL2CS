using PL2CS.Core;
using PL2CS.Runtime;

namespace PL2CS.Tests;

public class HsiBrImportTests
{
    private static readonly RoslynPowerLanguageCompiler Compiler = new();

    [Fact]
    public void Public_snippet_fixture_compiles()
    {
        var path = RepoFile("tests/fixtures/hsi_br_snippet.el");
        var compiled = Compiler.Compile(File.ReadAllText(path), new CompileRequest { ClassName = "HsiBrSnippet" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        Assert.Contains("BollingerBand", compiled.CSharp);
        Assert.Contains("SetStopMode(true)", compiled.CSharp);
    }

    [Fact]
    public void Full_uploaded_txt_compiles_when_present()
    {
        var txt = "/home/ubuntu/.cursor/projects/workspace/uploads/HSI_BR_c692.txt";
        if (!File.Exists(txt)) return;
        var compiled = Compiler.Compile(File.ReadAllText(txt), new CompileRequest { ClassName = "HsiBrFull" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
    }

    [Fact]
    public void Full_uploaded_pla_compiles_when_present()
    {
        var pla = "/home/ubuntu/.cursor/projects/workspace/uploads/HSI_BR_bc73.pla";
        if (!File.Exists(pla)) return;
        var src = PlaStudyFile.ReadPowerLanguageSource(pla);
        var compiled = Compiler.Compile(src, new CompileRequest { ClassName = "HsiBrPla" });
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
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
}