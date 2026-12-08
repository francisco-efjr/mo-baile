using System.Text.Json;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

[TestClass]
public sealed class ViewModelTests
{
    private static readonly JsonElement Fixtures = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "engine_payloads.json"))).RootElement.Clone();

    private static JsonElement Fixture(string key) => Fixtures.GetProperty(key).GetProperty("result");

    private static async Task<(FakeEngine Engine, EngineSession Session)> ConnectAsync(Func<string, JsonElement, object?> handler)
    {
        var engine = new FakeEngine((m, p) => m == "engine.hello" ? FakeEngine.Hello() : handler(m, p));
        var session = new EngineSession(new FakeConnector(engine), InlineDispatcher.Instance);
        await session.StartAsync();
        return (engine, session);
    }

    [TestMethod]
    public async Task Sessao_fica_pronta_e_guarda_o_aparelho()
    {
        var (engine, session) = await ConnectAsync((m, _) => m == "session.select_device" ? Fixture("session.select_device") : new { });
        await using (engine)
        {
            Assert.AreEqual(EngineStatus.Ready, session.Status);
            Assert.AreEqual("9.9.9", session.EngineVersion);
            await session.SelectDeviceAsync("android", "emulator-5554");
            Assert.AreEqual("emulator-5554", session.DeviceId);
        }
    }

    [TestMethod]
    public async Task Sessao_diz_por_que_o_motor_caiu()
    {
        var (engine, session) = await ConnectAsync((_, _) => new { });
        await using (engine)
        {
            engine.CloseOutput();
            await EngineClientTests.WaitUntil(() => session.Status == EngineStatus.Failed);
            StringAssert.Contains(session.StatusMessage, "O motor parou", StringComparison.Ordinal);
            StringAssert.Contains(session.StatusMessage, "engine.log", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Inicio_esconde_so_o_simulador_ios_no_windows()
    {
        var (engine, session) = await ConnectAsync((m, _) => m == "home.summary" ? Fixture("home.summary") : new { });
        await using (engine)
        {
            var home = new HomeViewModel(session);
            await home.RefreshAsync();
            Assert.IsFalse(home.HasError, home.Error);
            Assert.IsNotNull(home.Summary);
            // A fixture é do Mac: os alvos iOS dela são simuladores, que só existem lá.
            Assert.IsTrue(home.Targets.All(t => !(t.Platform == "ios" && t.Kind == "simulator")));
            Assert.IsNotEmpty(home.Targets);
            // Pendência do iOS que não é do Xcode aparece (ADR 0010).
            CollectionAssert.Contains(home.Pending.Select(p => p.Id).ToList(), "appium");
            Assert.IsNotEmpty(home.Recent);
            StringAssert.Contains(home.EnvironmentLine, "itens obrigatórios", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public void Inicio_mostra_o_iphone_por_cabo_no_windows()
    {
        Assert.IsTrue(HomeViewModel.IsSupportedOnWindows(new HomeTarget { Platform = "ios", Kind = "physical", Id = "00008110-X" }));
        Assert.IsTrue(HomeViewModel.IsSupportedOnWindows(new HomeTarget { Platform = "android", Kind = "physical" }));
        Assert.IsFalse(HomeViewModel.IsSupportedOnWindows(new HomeTarget { Platform = "ios", Kind = "simulator" }));
        Assert.IsTrue(HomeViewModel.MacOnlyComponents.Contains("xcode"));
        Assert.IsFalse(HomeViewModel.MacOnlyComponents.Contains("apple_mobile_device"));
        Assert.IsFalse(HomeViewModel.MacOnlyComponents.Contains("pymobiledevice3"));
    }

    [TestMethod]
    public async Task Espelho_sem_aparelho_pede_para_escolher()
    {
        var (engine, session) = await ConnectAsync((_, _) => new { });
        await using (engine)
        {
            var espelho = new MirrorViewModel(session);
            await espelho.StartCommand.ExecuteAsync(null);
            Assert.IsFalse(espelho.IsStreaming);
            StringAssert.Contains(espelho.Error, "Escolha um aparelho", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Espelho_recebe_quadro_e_toque_vai_em_pixels_do_aparelho()
    {
        var toques = new List<(int, int)>();
        var (engine, session) = await ConnectAsync((m, p) => m switch
        {
            "session.select_device" => Fixture("session.select_device"),
            "screen.size" => new { width = 1080, height = 2400 },
            "stream.start" => new { fps = 6, max_width = 900, format = "jpeg" },
            "hierarchy.dump" => Fixture("hierarchy.dump"),
            "input.tap" => Record(toques, p),
            _ => new { },
        });
        await using (engine)
        {
            await session.SelectDeviceAsync("android", "emulator-5554");
            var espelho = new MirrorViewModel(session);
            var quadros = 0;
            espelho.FrameReady += _ => Interlocked.Increment(ref quadros);
            await espelho.StartCommand.ExecuteAsync(null);
            Assert.IsTrue(espelho.IsStreaming, espelho.Error);
            Assert.HasCount(1, espelho.Elements);

            var png = Convert.ToBase64String(new byte[] { 1, 2, 3 });
            await engine.NotifyAsync("stream.frame", new { format = "jpeg", image_base64 = png, width = 450, height = 1000, source_width = 1080, source_height = 2400, device_id = "emulator-5554" });
            await engine.NotifyAsync("stream.frame", new { format = "jpeg", image_base64 = png, width = 450, height = 1000, source_width = 1080, source_height = 2400, device_id = "outro-aparelho" });
            await EngineClientTests.WaitUntil(() => Volatile.Read(ref quadros) >= 1);
            await Task.Delay(100);
            Assert.AreEqual(1, Volatile.Read(ref quadros), "quadro de outro aparelho não pode aparecer");

            await espelho.TapAsync(500, 400, 1000, 800);
            CollectionAssert.AreEqual(new[] { (540, 1200) }, toques);
            await espelho.TapAsync(5, 400, 1000, 800);
            Assert.HasCount(1, toques, "toque fora da imagem não vai ao aparelho");
        }
    }

    private static object Record(List<(int, int)> toques, JsonElement p)
    {
        toques.Add((p.GetProperty("x").GetInt32(), p.GetProperty("y").GetInt32()));
        return new { ok = true };
    }

    [TestMethod]
    public void Analytics_guarda_o_mais_novo_em_cima_e_filtra()
    {
        var session = new EngineSession(new FakeConnector(null!), InlineDispatcher.Instance);
        var analytics = new AnalyticsViewModel(session);
        var evento = EngineJson.Deserialize<AnalyticsEvent>(Fixtures.GetProperty("notif_analytics.event").GetProperty("params"));
        analytics.Add(evento with { EventName = "primeiro" });
        analytics.Add(evento with { EventName = "segundo" });
        Assert.AreEqual("segundo", analytics.Rows[0].Name);
        Assert.AreEqual("cadastro_demo", analytics.Rows[0].Screen);
        analytics.Filter = "primeiro";
        Assert.HasCount(1, analytics.Rows);
        analytics.Filter = "cadastro_demo";
        Assert.HasCount(2, analytics.Rows);
        analytics.Filter = string.Empty;
        for (var i = 0; i < AnalyticsViewModel.MaxRows + 10; i++)
        {
            analytics.Add(evento);
        }

        Assert.AreEqual(AnalyticsViewModel.MaxRows, analytics.Count);
        Assert.HasCount(AnalyticsViewModel.MaxRows, analytics.Rows);
    }

    [TestMethod]
    public async Task Relatorio_spec_log_auditoria_e_exportacao()
    {
        JsonElement? pedidoAuditoria = null;
        var (engine, session) = await ConnectAsync((m, p) =>
        {
            switch (m)
            {
                case "report.spec":
                    return Fixture("report.spec");
                case "report.audit":
                    pedidoAuditoria = p.Clone();
                    return Fixture("report.audit");
                case "report.export":
                    return Fixture("report.export");
                default:
                    return new { };
            }
        });
        await using (engine)
        {
            var relatorio = new ReportViewModel(session);
            Assert.IsFalse(relatorio.AuditCommand.CanExecute(null));
            await relatorio.OpenSpecAsync("C:\\specs\\demanda.json");
            Assert.IsFalse(relatorio.AuditCommand.CanExecute(null), "falta o log");
            relatorio.UseLog("C:\\logs\\log.txt");
            Assert.IsTrue(relatorio.AuditCommand.CanExecute(null));
            await relatorio.AuditCommand.ExecuteAsync(null);
            Assert.IsFalse(relatorio.HasError, relatorio.Error);
            Assert.AreEqual("file", pedidoAuditoria!.Value.GetProperty("source").GetString());
            Assert.AreEqual("C:\\logs\\log.txt", pedidoAuditoria.Value.GetProperty("log_path").GetString());
            StringAssert.Contains(relatorio.SummaryLine, "42,9% conforme", StringComparison.Ordinal);
            relatorio.StatusFilter = "ok";
            Assert.IsTrue(relatorio.Results.All(r => r.Status == "ok"));
            await relatorio.ExportCommand.ExecuteAsync(null);
            Assert.IsNotNull(relatorio.ExportLine);
        }
    }

    [TestMethod]
    public async Task Ambiente_com_ios_sem_o_xcode_e_com_o_comando_do_powershell()
    {
        var (engine, session) = await ConnectAsync((m, _) => m == "setup.check" ? Fixture("setup.check") : new { });
        await using (engine)
        {
            var ambiente = new EnvironmentViewModel(session) { InstallerScriptPath = "C:\\Mo baile\\tools\\setup\\instalar-windows.ps1" };
            await ambiente.RefreshAsync();
            var ios = ambiente.Groups.SingleOrDefault(g => g.Id == "ios");
            Assert.IsNotNull(ios, "o grupo iOS aparece no Windows (iPhone por cabo, ADR 0010)");
            Assert.IsTrue(ambiente.Groups.SelectMany(g => g.Components).All(c => c.Id != "xcode"), "o Xcode é só do Mac");
            StringAssert.StartsWith(ambiente.InstallCommand, "powershell -ExecutionPolicy Bypass -File \"C:\\Mo baile", StringComparison.Ordinal);
            StringAssert.Contains(ambiente.NextStepLine, "Próximo passo", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public void Ambiente_monta_o_comando_de_qualquer_chave_de_instalacao()
    {
        var ambiente = new EnvironmentViewModel(new EngineSession(new FakeConnector(new FakeEngine((_, _) => new { })), InlineDispatcher.Instance))
        {
            InstallerScriptPath = "C:\\Mo baile\\tools\\setup\\instalar-windows.ps1",
        };
        Assert.AreEqual(
            "powershell -ExecutionPolicy Bypass -File \"C:\\Mo baile\\tools\\setup\\instalar-windows.ps1\" apple-mobile-device",
            ambiente.InstallCommandFor("apple-mobile-device"));
        StringAssert.EndsWith(ambiente.InstallCommandFor("ios-device"), " ios-device", StringComparison.Ordinal);
        Assert.IsNull(ambiente.InstallCommandFor(null));
        Assert.IsNull(ambiente.InstallCommandFor(" "));
    }

    [TestMethod]
    public void Ambiente_tira_grupo_que_so_tinha_o_xcode()
    {
        var grupos = EnvironmentViewModel.ForWindows(
        [
            new SetupGroup { Id = "ios", Components = [new SetupComponent { Id = "xcode" }] },
            new SetupGroup { Id = "android", Components = [new SetupComponent { Id = "adb" }] },
        ]).ToList();
        Assert.HasCount(1, grupos);
        Assert.AreEqual("android", grupos[0].Id);
    }
}
