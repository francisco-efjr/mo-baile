using System.Text.Json;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.Tests;

/// <summary>
/// O lado C# do contrato: decodifica os payloads REAIS que o motor gera
/// (<c>make fixtures</c>), os mesmos da <c>EngineContractTests.swift</c>. Se
/// alguém renomear um campo no Python e regerar as fixtures, quebra aqui.
/// </summary>
[TestClass]
public sealed class EngineContractTests
{
    private static readonly Lazy<JsonElement> Fixtures = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "engine_payloads.json");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement.Clone();
    });

    private static T Result<T>(string key) => EngineJson.Deserialize<T>(Fixtures.Value.GetProperty(key).GetProperty("result"));

    private static T Params<T>(string key) => EngineJson.Deserialize<T>(Fixtures.Value.GetProperty(key).GetProperty("params"));

    [TestMethod]
    public void Hello_traz_versao_e_a_tabela_de_metodos()
    {
        var hello = Result<HelloResult>("engine.hello");
        Assert.AreEqual(EngineClient.ProtocolVersion, hello.ProtocolVersion);
        Assert.IsFalse(string.IsNullOrEmpty(hello.EngineVersion));
        Assert.IsTrue(hello.Methods.ContainsKey("hierarchy.dump"));
        Assert.IsTrue(hello.Methods["hierarchy.dump"].TimeoutS > 0);
        foreach (var metodo in new[] { "home.summary", "setup.check", "stream.start", "input.tap", "analytics.start", "report.audit", "report.export" })
        {
            Assert.IsTrue(hello.Methods.ContainsKey(metodo), $"o motor não anuncia {metodo}, que o app do Windows usa");
        }
    }

    [TestMethod]
    public void Versao_do_motor_nas_fixtures_e_a_do_VERSION()
    {
        var raiz = AppContext.BaseDirectory;
        while (raiz is not null && !File.Exists(Path.Combine(raiz, "VERSION")))
        {
            raiz = Path.GetDirectoryName(raiz);
        }

        Assert.IsNotNull(raiz, "VERSION da raiz não encontrado");
        Assert.AreEqual(File.ReadAllText(Path.Combine(raiz, "VERSION")).Trim(), Result<HelloResult>("engine.hello").EngineVersion,
            "fixtures desatualizadas: rode make fixtures");
    }

    [TestMethod]
    public void Erro_de_protocolo_incompativel()
    {
        var erro = Fixtures.Value.GetProperty("erro_incompatible_protocol").GetProperty("error");
        Assert.AreEqual(-32000, erro.GetProperty("code").GetInt32());
        Assert.AreEqual("incompatible_protocol", erro.GetProperty("data").GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task Erro_de_dominio_pelo_cliente()
    {
        var bruto = Fixtures.Value.GetProperty("erro_dominio").GetRawText();
        await using var engine = new FakeEngine((_, _) => null);
        var chamada = engine.Client.CallAsync("input.tap");
        await EngineClientTests.WaitUntil(() => !engine.Received.IsEmpty);
        var id = JsonDocument.Parse(engine.Received.Single()).RootElement.GetProperty("id").GetInt64();
        engine.Client.Route(bruto.Replace("\"id\": 1", $"\"id\": {id}", StringComparison.Ordinal).Replace("\"id\":1", $"\"id\":{id}", StringComparison.Ordinal));
        var exc = await Assert.ThrowsExactlyAsync<EngineException>(() => chamada);
        Assert.AreEqual("invalid_input", exc.Code);
    }

    [TestMethod]
    public void Inicio()
    {
        var home = Result<HomeSummary>("home.summary");
        Assert.AreEqual("daily", home.State);
        Assert.IsTrue(home.Environment.Total >= home.Environment.Ready);
        Assert.IsNotEmpty(home.Targets);
        var alvo = home.Targets[0];
        Assert.IsFalse(string.IsNullOrEmpty(alvo.Id));
        Assert.IsTrue(alvo.Capabilities.Mirror);
        Assert.IsNotEmpty(home.Recent);
        Assert.IsNotNull(home.WhatsNew);
    }

    [TestMethod]
    public void Ambiente()
    {
        var setup = Result<SetupCheck>("setup.check");
        Assert.IsNotEmpty(setup.Groups);
        Assert.IsNotEmpty(setup.Groups[0].Components);
        Assert.IsFalse(string.IsNullOrEmpty(setup.Groups[0].Components[0].State));
        Assert.IsNotNull(setup.NextStep);
    }

    [TestMethod]
    public void Quadro_do_espelho()
    {
        var quadro = Params<StreamFrame>("notif_stream.frame");
        Assert.IsFalse(string.IsNullOrEmpty(quadro.ImageBase64));
        Assert.IsTrue(quadro.Width > 0 && quadro.Height > 0);
        Assert.IsTrue(quadro.SourceWidth >= quadro.Width);
        Assert.AreEqual("emulator-5554", quadro.DeviceId);
        Assert.IsNotEmpty(Convert.FromBase64String(quadro.ImageBase64!));
    }

    [TestMethod]
    public void Hierarquia_e_elemento_sob_o_ponto()
    {
        var dump = Result<HierarchyDump>("hierarchy.dump");
        Assert.AreEqual(dump.Count, dump.Elements.Count);
        var botao = dump.Elements[0];
        Assert.AreEqual("android.widget.Button", botao.ClassName);
        Assert.HasCount(4, botao.Bounds);
        Assert.IsFalse(string.IsNullOrEmpty(botao.DisplayName));
        Assert.IsNotNull(Result<ElementAt>("hierarchy.element_at").Element);
        Assert.IsTrue(Result<ScreenSize>("screen.size").Width > 0);
    }

    [TestMethod]
    public void Evento_de_analytics_com_valores_de_todo_tipo()
    {
        var evento = Params<AnalyticsEvent>("notif_analytics.event");
        Assert.AreEqual("screen_view", evento.EventName);
        Assert.AreEqual("cadastro_demo", EngineJson.Display(evento.Params["screen_name"]));
        Assert.AreEqual("2", EngineJson.Display(evento.Params["step"]));
        Assert.AreEqual("true", EngineJson.Display(evento.Params["first_open"]));
        Assert.AreEqual(JsonValueKind.Array, evento.Params["items"].ValueKind);
    }

    [TestMethod]
    public void Relatorio_spec_auditoria_e_exportacao()
    {
        var spec = Result<ReportSpec>("report.spec");
        Assert.IsTrue(spec.Cards > 0 && spec.Variants >= spec.Cards);
        var audit = Result<AuditReport>("report.audit");
        Assert.AreEqual(audit.Summary.Total, audit.Summary.Ok + audit.Summary.Divergent + audit.Summary.Missing);
        Assert.IsNotEmpty(audit.Results);
        Assert.IsTrue(audit.Results.All(r => r.Status is "ok" or "error" or "missing"));
        Assert.IsNotEmpty(audit.Results[0].Checks);
        Assert.IsFalse(string.IsNullOrEmpty(audit.Markdown));
        var export = Result<ReportExport>("report.export");
        Assert.IsNotEmpty(export.Files);
        Assert.IsTrue(export.Files.All(f => f.Bytes > 0));
    }

    [TestMethod]
    public void Selecao_de_aparelho()
    {
        var escolhido = Result<SelectedDevice>("session.select_device");
        Assert.AreEqual("android", escolhido.Platform);
        Assert.AreEqual("emulator-5554", escolhido.DeviceId);
        Assert.IsNotNull(Result<DeviceList>("devices.list").Devices);
    }
}
