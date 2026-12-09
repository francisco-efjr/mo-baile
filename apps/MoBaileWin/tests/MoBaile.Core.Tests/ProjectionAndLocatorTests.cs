using MoBaile.Core.Engine;
using MoBaile.Core.Help;
using MoBaile.Core.Mirror;

namespace MoBaile.Core.Tests;

[TestClass]
public sealed class ProjectionTests
{
    [TestMethod]
    public void Quadro_em_pe_numa_caixa_larga_fica_centralizado()
    {
        var fitted = Projection.Fit(1000, 800, 450, 1000);
        Assert.AreEqual(800, fitted.Height, 0.001);
        Assert.AreEqual(360, fitted.Width, 0.001);
        Assert.AreEqual(320, fitted.X, 0.001);
        Assert.AreEqual(0, fitted.Y, 0.001);
    }

    [TestMethod]
    public void Toque_no_centro_vira_centro_do_aparelho()
    {
        var fitted = Projection.Fit(1000, 800, 450, 1000);
        var ponto = Projection.ToDevice(500, 400, fitted, 1080, 2400);
        Assert.AreEqual((540, 1200), ponto);
    }

    [TestMethod]
    public void Toque_na_faixa_vazia_nao_vira_toque()
    {
        var fitted = Projection.Fit(1000, 800, 450, 1000);
        Assert.IsNull(Projection.ToDevice(10, 400, fitted, 1080, 2400));
        Assert.IsNull(Projection.ToDevice(990, 400, fitted, 1080, 2400));
    }

    [TestMethod]
    public void Canto_inferior_direito_fica_dentro_do_aparelho()
    {
        var fitted = Projection.Fit(360, 800, 450, 1000);
        var ponto = Projection.ToDevice(fitted.X + fitted.Width, fitted.Y + fitted.Height, fitted, 1080, 2400);
        Assert.AreEqual((1079, 2399), ponto);
    }

    [TestMethod]
    public void Limites_do_elemento_vao_e_voltam()
    {
        var fitted = Projection.Fit(540, 1200, 450, 1000);
        var caixa = Projection.ToView([108, 240, 540, 480], fitted, 1080, 2400);
        Assert.IsNotNull(caixa);
        Assert.AreEqual(54, caixa.Value.X, 0.001);
        Assert.AreEqual(120, caixa.Value.Y, 0.001);
        Assert.AreEqual(216, caixa.Value.Width, 0.001);
        Assert.AreEqual(120, caixa.Value.Height, 0.001);
    }

    [TestMethod]
    public void Limites_invalidos_nao_desenham()
    {
        var fitted = Projection.Fit(540, 1200, 450, 1000);
        Assert.IsNull(Projection.ToView([10, 10, 10, 50], fitted, 1080, 2400));
        Assert.IsNull(Projection.ToView([1, 2, 3], fitted, 1080, 2400));
        Assert.AreEqual(default, Projection.Fit(0, 100, 10, 10));
    }
}

[TestClass]
public sealed class EngineLocatorTests
{
    private static readonly string App = Path.Combine(Path.GetTempPath(), "MoBaile");

    [TestMethod]
    public void Pacote_usa_o_python_embutido_sem_PYTHONPATH()
    {
        var existentes = new HashSet<string>
        {
            Path.Combine(App, "engine", "python", "python.exe"),
            Path.Combine(App, "engine", "src", "mobaile", "__init__.py"),
        };
        var launch = new EngineLocator(existentes.Contains, _ => "C:\\fora\\do\\pacote", _ => null).Locate(App);
        Assert.IsTrue(launch.Bundled);
        Assert.AreEqual(Path.Combine(App, "engine", "python", "python.exe"), launch.Python);
        Assert.IsFalse(launch.Environment.ContainsKey("PYTHONPATH"), "o ._pth do pacote é que monta o sys.path");
        CollectionAssert.Contains(launch.Arguments.ToList(), "mobaile.rpc");
        Assert.AreEqual("1", launch.Environment["PYTHONUTF8"]);
        // go-ios do pacote (ADR 0010): o motor acha o ios.exe por esta pasta.
        Assert.AreEqual(Path.Combine(App, "tools", "ios"), launch.Environment["MOBAILE_TOOLS_DIR"]);
        Assert.AreEqual(Path.Combine(App, "tools", "android"), launch.Environment["MOBAILE_ANDROID_TOOLS_DIR"]);
        Assert.AreEqual(Path.Combine(App, "tools", "airplay"), launch.Environment["MOBAILE_AIRPLAY_TOOLS_DIR"]);
        // O servidor adb que o motor sobe herda a pasta de trabalho e fica no
        // ar depois do app: com a pasta do app, ela ficava presa.
        Assert.AreEqual(EngineLocator.DataDirectory, launch.WorkingDirectory);
        Assert.IsFalse(launch.WorkingDirectory.StartsWith(App, StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Desenvolvimento_acha_o_motor_do_repositorio_subindo_pastas()
    {
        var repo = Path.Combine(Path.GetTempPath(), "repo");
        var appDir = Path.Combine(repo, "apps", "MoBaileWin", "bin", "Debug");
        var existentes = new HashSet<string> { Path.Combine(repo, "engine", "src", "mobaile", "__init__.py") };
        var launch = new EngineLocator(existentes.Contains, _ => null, n => n == "python" ? "C:\\Python313\\python.exe" : null).Locate(appDir);
        Assert.IsFalse(launch.Bundled);
        Assert.AreEqual(Path.Combine(repo, "engine", "src"), launch.Environment["PYTHONPATH"]);
        Assert.AreEqual("C:\\Python313\\python.exe", launch.Python);
    }

    [TestMethod]
    public void Lancador_py_recebe_o_3()
    {
        var existentes = new HashSet<string> { Path.Combine(App, "engine", "src", "mobaile", "__init__.py") };
        var env = new Dictionary<string, string?> { ["MOBAILE_ENGINE_SRC"] = Path.Combine(App, "engine", "src") };
        var launch = new EngineLocator(existentes.Contains, k => env.GetValueOrDefault(k), n => n == "py" ? "C:\\Windows\\py.exe" : null).Locate(App);
        Assert.AreEqual("-3", launch.Arguments[0]);
    }

    [TestMethod]
    public void Sem_python_explica_como_instalar()
    {
        var existentes = new HashSet<string> { Path.Combine(App, "engine", "src", "mobaile", "__init__.py") };
        var env = new Dictionary<string, string?> { ["MOBAILE_ENGINE_SRC"] = Path.Combine(App, "engine", "src") };
        var exc = Assert.ThrowsExactly<EngineException>(() => new EngineLocator(existentes.Contains, k => env.GetValueOrDefault(k), _ => null).Locate(App));
        Assert.AreEqual(EngineFailure.NotStarted, exc.Failure);
        StringAssert.Contains(exc.Message, "winget", StringComparison.Ordinal);
    }

    [TestMethod]
    public void Sem_motor_explica_o_que_fazer()
    {
        var exc = Assert.ThrowsExactly<EngineException>(() => new EngineLocator(_ => false, _ => null, _ => null).Locate(App));
        StringAssert.Contains(exc.Message, "MOBAILE_ENGINE_SRC", StringComparison.Ordinal);
    }
}

[TestClass]
public sealed class HelpCatalogTests
{
    private static readonly string[] Secoes = ["O que é", "Quando usar", "Passo a passo", "Exemplo prático", "Recursos", "Problemas comuns"];

    [TestMethod]
    public void Guias_do_repositorio_carregam_com_as_secoes_fixas()
    {
        var raiz = AppContext.BaseDirectory;
        while (raiz is not null && !Directory.Exists(Path.Combine(raiz, "docs", "ajuda")))
        {
            raiz = Path.GetDirectoryName(raiz);
        }

        Assert.IsNotNull(raiz);
        var guias = HelpCatalog.Load(Path.Combine(raiz, "docs", "ajuda"));
        Assert.HasCount(HelpCatalog.WindowsAreas.Count, guias);
        foreach (var guia in guias.Where(g => g.Area != "relatar-problema"))
        {
            CollectionAssert.IsSubsetOf(Secoes.Take(3).ToList(), guia.Sections.Select(s => s.Heading).ToList(), guia.Area);
            Assert.IsFalse(string.IsNullOrEmpty(guia.Title));
            Assert.IsFalse(guia.Sections.Any(s => s.Body.Contains('⌘', StringComparison.Ordinal)), $"atalho do Mac sobrou em {guia.Area}");
        }
    }

    [TestMethod]
    public void Atalhos_e_markdown_viram_texto_do_windows()
    {
        Assert.AreEqual("Abra Início (Ctrl+0) e Ctrl+Shift+B.", HelpCatalog.ForWindows("Abra **Início** (⌘0) e ⇧⌘B."));
        Assert.AreEqual("Rode adb devices.", HelpCatalog.ForWindows("Rode `adb devices`."));
    }

    [TestMethod]
    public void Cabecalho_e_secoes()
    {
        var doc = HelpCatalog.Parse("x", "---\narea: home\ntitulo: Início\nresumo: Resumo ⌘1\n---\n\n## O que é\n\nTexto.\n\n## Recursos\n\n- **A**: b\n");
        Assert.AreEqual("Início", doc.Title);
        Assert.AreEqual("Resumo Ctrl+1", doc.Summary);
        Assert.HasCount(2, doc.Sections);
        Assert.AreEqual("- A: b", doc.Sections[1].Body);
    }
}
