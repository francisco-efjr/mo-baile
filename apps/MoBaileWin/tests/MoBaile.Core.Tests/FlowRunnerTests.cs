using System.Text.Json;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Execução de fluxo no Windows: passos gravados, rodar, parar, console, andamento, Maestro.</summary>
[TestClass]
public sealed class FlowRunnerTests
{
    private static readonly object[] TwoSteps =
    [
        new
        {
            step_num = 1, recorded_at = 1757030000.0, action_type = "click", var_name = "BOTAO_ENTRAR", element_name = "Entrar",
            class_name = "android.widget.Button", strategy = "id", locator_value = "br.app:id/entrar", coords = new[] { 10, 20 },
            input_text = (string?)null, package = "br.app", platform = "android", anchor = (object?)null,
        },
        new
        {
            step_num = 2, recorded_at = 1757030001.0, action_type = "input", var_name = "CAMPO_SENHA", element_name = "position",
            class_name = "android.widget.EditText", strategy = "position", locator_value = "", coords = new[] { 60, 45 },
            input_text = "segredo123", package = "br.app", platform = "android", anchor = (object?)null,
        },
    ];

    private static object? Handler(string method) => method switch
    {
        "codegen.steps" => new { steps = TwoSteps },
        "flow.run" => new { running = true, steps = 2, runner = "locator" },
        "flow.stop" => new { running = true, stopped = true },
        "flow.status" => new { running = false, cancelled = false },
        "flow.maestro_export" => new { yaml = "appId: br.app\n---\n- tapOn: Entrar\n", variables = new[] { "SENHA" }, steps = 2, path = "C:\\Users\\x\\Documents\\Mo baile\\flows\\login.yaml" },
        "flow.maestro_run" => new { running = true, app_id = "br.app", name = "login", tags = Array.Empty<string>(), steps = new[] { "launchApp", "tapOn Entrar", "inputText" } },
        _ => new { },
    };

    private static async Task<(FakeEngine Engine, FlowRunnerViewModel Flow, System.Collections.Concurrent.ConcurrentQueue<(string Method, JsonElement Params)> Calls)> OpenAsync(
        string platform = "android", string? device = "emulator-5554", Func<string, object?>? handler = null)
    {
        var (engine, session, calls) = await HttpNetworkTests.ConnectAsync(platform, device, (m, _) => (handler ?? Handler)(m));
        var relogio = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var flow = new FlowRunnerViewModel(session) { Clock = () => relogio };
        await flow.EnsureLoadedAsync();
        Assert.IsFalse(flow.HasError, flow.Error);
        return (engine, flow, calls);
    }

    [TestMethod]
    public async Task Abrir_le_os_passos_e_mostra_a_estrutura_sem_o_texto_digitado()
    {
        var (engine, flow, _) = await OpenAsync();
        await using (engine)
        {
            Assert.AreEqual(2, flow.Steps.Count);
            Assert.AreEqual("2 passos gravados", flow.StepsLine);
            var primeiro = flow.Steps[0];
            Assert.AreEqual("click", primeiro.Action);
            Assert.AreEqual("Entrar", primeiro.Element);
            Assert.AreEqual("ID", primeiro.Strategy);
            Assert.AreEqual("br.app:id/entrar", primeiro.Selector);
            var segundo = flow.Steps[1];
            Assert.AreEqual("toque em 60, 45", segundo.Element);
            Assert.AreEqual("Coords", segundo.Strategy);
            Assert.AreEqual("x: 60, y: 45", segundo.Selector);
            Assert.AreEqual("••••••", segundo.MaskedInput);
            Assert.IsFalse(segundo.AccessibleName.Contains("segredo", StringComparison.Ordinal));
            Assert.AreEqual("1. click Entrar\n2. input toque em 60, 45", flow.CopySummary());
            Assert.IsTrue(flow.CanRun);
            Assert.AreEqual("Pronto", flow.Badge);
        }
    }

    [TestMethod]
    public async Task Rodar_acompanha_passos_log_e_fim_aprovado()
    {
        var (engine, flow, calls) = await OpenAsync();
        await using (engine)
        {
            flow.LaunchApp = true;
            await flow.RunCommand.ExecuteAsync(null);
            Assert.IsFalse(flow.HasError, flow.Error);
            Assert.IsTrue(flow.IsRunning);
            Assert.IsFalse(flow.RunCommand.CanExecute(null), "uma execução por vez");
            Assert.IsTrue(flow.StopCommand.CanExecute(null));
            Assert.IsTrue(calls.Single(c => c.Method == "flow.run").Params.GetProperty("launch_app").GetBoolean());
            Assert.AreEqual("passo 0 de 2", flow.ProgressText);

            await engine.NotifyAsync("flow.step", new { index = 1, total = 2 });
            await engine.NotifyAsync("flow.log", new { line = "toque em Entrar" });
            await EngineClientTests.WaitUntil(() => flow.Log.Count == 1);
            Assert.AreEqual(FlowStepState.Running, flow.Steps[0].State);
            Assert.AreEqual(FlowStepState.Pending, flow.Steps[1].State);
            Assert.AreEqual("passo 1 de 2", flow.ProgressText);
            Assert.AreEqual("RUN", flow.Log[0].Prefix);
            Assert.AreEqual("toque em Entrar", flow.Log[0].Message);

            await engine.NotifyAsync("flow.step", new { index = 2, total = 2 });
            await EngineClientTests.WaitUntil(() => flow.Steps[1].State == FlowStepState.Running);
            Assert.AreEqual(FlowStepState.Passed, flow.Steps[0].State);
            Assert.AreEqual(50, flow.ProgressPercent, 0.01);

            await engine.NotifyAsync("flow.finished", new { success = true, message = "Automação concluída.", cancelled = false });
            await EngineClientTests.WaitUntil(() => flow.RunState == FlowRunState.Passed);
            Assert.AreEqual("Concluído", flow.Badge);
            Assert.IsTrue(flow.Steps.All(s => s.State == FlowStepState.Passed));
            Assert.AreEqual("PASS", flow.Log[^1].Prefix);
            Assert.AreEqual("Automação concluída.", flow.Notice);
            Assert.AreEqual("2 aprovados · 0 falhas · tempo 0,0 s", flow.SummaryLine);
            Assert.IsTrue(flow.RunCommand.CanExecute(null));

            // Aviso atrasado, depois do fim, não move o destaque.
            await engine.NotifyAsync("flow.step", new { index = 1, total = 2 });
            await engine.NotifyAsync("flow.log", new { line = "atrasada" });
            await EngineClientTests.WaitUntil(() => flow.Log.Count == 3);
            Assert.IsTrue(flow.Steps.All(s => s.State == FlowStepState.Passed));
        }
    }

    [TestMethod]
    public async Task Falha_marca_o_passo_e_conta_uma_falha()
    {
        var (engine, flow, _) = await OpenAsync();
        await using (engine)
        {
            await flow.RunCommand.ExecuteAsync(null);
            await engine.NotifyAsync("flow.step", new { index = 2, total = 2 });
            await engine.NotifyAsync("flow.finished", new { success = false, message = "Elemento não encontrado.", cancelled = false });
            await EngineClientTests.WaitUntil(() => flow.RunState == FlowRunState.Failed);
            Assert.AreEqual(FlowStepState.Passed, flow.Steps[0].State);
            Assert.AreEqual(FlowStepState.Failed, flow.Steps[1].State);
            Assert.AreEqual("FAIL", flow.Log[^1].Prefix);
            Assert.AreEqual("Falha", flow.Badge);
            StringAssert.StartsWith(flow.SummaryLine, "1 aprovado · 1 falha", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Parar_pede_ao_motor_e_a_parada_nao_e_falha()
    {
        var (engine, flow, calls) = await OpenAsync();
        await using (engine)
        {
            Assert.IsFalse(flow.StopCommand.CanExecute(null));
            await flow.RunCommand.ExecuteAsync(null);
            await engine.NotifyAsync("flow.step", new { index = 2, total = 2 });
            await EngineClientTests.WaitUntil(() => flow.Steps[1].State == FlowStepState.Running);
            await flow.StopCommand.ExecuteAsync(null);
            Assert.AreEqual(1, HttpNetworkTests.Count(calls, "flow.stop"));
            await engine.NotifyAsync("flow.finished", new { success = false, message = "Automação cancelada.", cancelled = true });
            await EngineClientTests.WaitUntil(() => !flow.IsRunning);
            Assert.AreEqual(FlowRunState.Idle, flow.RunState);
            Assert.AreEqual("STOP", flow.Log[^1].Prefix);
            Assert.AreEqual(FlowStepState.Passed, flow.Steps[0].State);
            Assert.AreEqual(FlowStepState.Pending, flow.Steps[1].State, "o passo interrompido não conta como aprovado");
        }
    }

    [TestMethod]
    public async Task Execucao_recusada_pelo_motor_vira_falha_com_o_erro()
    {
        var (engine, flow, _) = await OpenAsync(handler: m =>
            m == "flow.run" ? throw new FakeError("device_busy", "O aparelho está ocupado pelo projeto loja.") : Handler(m));
        await using (engine)
        {
            await flow.RunCommand.ExecuteAsync(null);
            Assert.AreEqual(FlowRunState.Failed, flow.RunState);
            Assert.AreEqual("O aparelho está ocupado pelo projeto loja.", flow.Error);
        }
    }

    [TestMethod]
    public async Task Iphone_roda_por_coordenada_e_nao_pede_para_abrir_o_app()
    {
        var (engine, flow, calls) = await OpenAsync(platform: "ios", device: "00008110-001A2B3C4D5E6F70", handler: m =>
            m == "flow.run" ? new { running = true, steps = 2, runner = "coordinates", script = "C:\\tmp\\run.py" } : Handler(m));
        await using (engine)
        {
            Assert.IsTrue(flow.IsIos);
            StringAssert.Contains(flow.DeviceLine, "WDA", StringComparison.Ordinal);
            flow.LaunchApp = true;
            await flow.RunCommand.ExecuteAsync(null);
            Assert.IsFalse(calls.Single(c => c.Method == "flow.run").Params.TryGetProperty("launch_app", out _));
            StringAssert.Contains(flow.Notice, "coordenadas", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Sem_aparelho_ou_sem_passos_nao_roda()
    {
        var (engine, flow, _) = await OpenAsync(device: null, handler: m => m == "codegen.steps" ? new { steps = Array.Empty<object>() } : Handler(m));
        await using (engine)
        {
            Assert.IsFalse(flow.CanRun);
            Assert.IsFalse(flow.RunCommand.CanExecute(null));
            Assert.IsFalse(flow.ExportMaestroCommand.CanExecute(null));
            Assert.IsFalse(flow.CanRunMaestro);
            StringAssert.StartsWith(flow.DeviceLine, "Nenhum aparelho", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Exportar_maestro_grava_e_diz_as_variaveis()
    {
        var (engine, flow, calls) = await OpenAsync();
        await using (engine)
        {
            flow.FlowName = "login";
            await flow.ExportMaestroCommand.ExecuteAsync(null);
            Assert.IsFalse(flow.HasError, flow.Error);
            var p = calls.Single(c => c.Method == "flow.maestro_export").Params;
            Assert.IsTrue(p.GetProperty("save").GetBoolean());
            Assert.AreEqual("login", p.GetProperty("name").GetString());
            Assert.AreEqual("C:\\Users\\x\\Documents\\Mo baile\\flows\\login.yaml", flow.ExportedPath);
            Assert.AreEqual("Flow salvo em flows\\login.yaml · pede SENHA em env.", flow.Notice);
        }
    }

    [TestMethod]
    public async Task Flow_do_maestro_roda_pelo_caminho_com_o_total_do_resumo()
    {
        var (engine, flow, calls) = await OpenAsync();
        await using (engine)
        {
            await flow.RunMaestroAsync("C:\\flows\\login.yaml");
            Assert.IsFalse(flow.HasError, flow.Error);
            Assert.AreEqual(FlowRunSource.Maestro, flow.Source);
            Assert.AreEqual("C:\\flows\\login.yaml", calls.Single(c => c.Method == "flow.maestro_run").Params.GetProperty("path").GetString());
            Assert.AreEqual("passo 0 de 3", flow.ProgressText);
            Assert.AreEqual("Flow do Maestro · login.yaml", flow.RunTitle);
            await engine.NotifyAsync("flow.step", new { index = 2, total = 3 });
            await EngineClientTests.WaitUntil(() => flow.ProgressText == "passo 2 de 3");
            Assert.IsTrue(flow.Steps.All(s => s.State == FlowStepState.Pending), "os passos gravados não são o que roda no Maestro");
        }
    }

    [TestMethod]
    public async Task Execucao_ja_em_andamento_aparece_ao_abrir()
    {
        var (engine, flow, _) = await OpenAsync(handler: m => m == "flow.status" ? new { running = true, cancelled = false } : Handler(m));
        await using (engine)
        {
            Assert.IsTrue(flow.IsRunning);
            Assert.IsTrue(flow.StopCommand.CanExecute(null));
        }
    }

    [TestMethod]
    public void Andamento_igual_ao_do_mac()
    {
        var parado = new FlowRunProgress(FlowRunState.Idle, 3, 4, FlowRunSource.RecordedSteps, 4);
        Assert.AreEqual(2, parado.Approved);
        Assert.AreEqual(FlowStepState.Passed, parado.StateOf(2));
        Assert.AreEqual(FlowStepState.Pending, parado.StateOf(3));
        var antesDoPrimeiro = new FlowRunProgress(FlowRunState.Running, 0, 0, FlowRunSource.RecordedSteps, 5);
        Assert.AreEqual(5, antesDoPrimeiro.Total);
        Assert.AreEqual(0, antesDoPrimeiro.Fraction);
        var maestro = new FlowRunProgress(FlowRunState.Running, 1, 0, FlowRunSource.Maestro, 5);
        Assert.AreEqual(0, maestro.Total);
        Assert.AreEqual(4, new FlowRunProgress(FlowRunState.Passed, 1, 4, FlowRunSource.RecordedSteps, 4).CurrentDisplay);
    }

    [TestMethod]
    public void Contrato_das_fixtures_do_motor()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "engine_payloads.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var raiz = doc.RootElement;
        var passos = EngineJson.Deserialize<RecordedStepList>(raiz.GetProperty("codegen.steps").GetProperty("result"));
        Assert.AreEqual("position", passos.Steps.Single().Strategy);
        Assert.AreEqual(2, passos.Steps.Single().Coords.Count);
        var passo = EngineJson.Deserialize<FlowStepNotice>(raiz.GetProperty("notif_flow.step").GetProperty("params"));
        Assert.AreEqual(2, passo.Index);
        Assert.AreEqual(3, passo.Total);
        var fim = EngineJson.Deserialize<FlowFinishedNotice>(raiz.GetProperty("notif_flow.finished").GetProperty("params"));
        Assert.IsTrue(fim.Cancelled);
        Assert.IsFalse(fim.Success);
        Assert.IsFalse(EngineJson.Deserialize<FlowFinishedNotice>(JsonSerializer.SerializeToElement(new { success = true, message = "ok" })).Cancelled,
            "motor anterior à 3.12 não manda cancelled");
    }
}
