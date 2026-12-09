using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Aba Execução no Windows: projetos, leitura, interpretador, doctor, confiança, execução, console e resumo.</summary>
[TestClass]
public sealed class ExecutionTests
{
    private static readonly Lazy<JsonElement> Fixtures = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "engine_payloads.json"))).RootElement.Clone());

    private static JsonElement Fixture(string key, string part = "result") => Fixtures.Value.GetProperty(key).GetProperty(part);

    private static object Project(bool trusted = false) => new
    {
        id = "p1",
        root = @"C:\Projetos\app_behave",
        name = "app_behave",
        entry = "main.py",
        trusted,
        opened_at = 1757030000.0,
    };

    /// <summary>Leitura que deixa rodar: entrada achada, interpretador existe, config ativa local.</summary>
    private static object Inspection(bool trusted = false, string hub = "local", string platform = "android", bool exists = true) => new
    {
        project = Project(trusted),
        entry = new { file = "main.py", function = "main", found = true },
        interpreter = new
        {
            path = @"C:\Projetos\app_behave\.venv\Scripts\python.exe",
            source = "venv",
            exists,
            candidates = new[] { new { path = @"C:\Python313\python.exe", version = "3.13.1", behave = (string?)null } },
        },
        working_dir = @"C:\Projetos\app_behave",
        active_config = "config_local",
        hub_state = hub,
        configs = new[]
        {
            new { name = "config_local", active = true, found = true, file = "configs.py", line = 12, platform, values = new Dictionary<string, object> { ["udid"] = "emulator-5554", ["newCommandTimeout"] = 300 }, hub = "http://127.0.0.1:4723", cloud = false, hub_state = hub, keys = new[] { "udid" } },
        },
        suites = new[] { new { name = "regressivo", defined = true, line = 3, runs = new[] { new { squad = "login", feature = "entrar", line = 4, found = true, path = "login/entrar.feature", title = "Entrar", scenarios = new[] { "a", "b" } } } } },
        unused_suites = new[] { "smoke" },
        problems = Array.Empty<object>(),
    };

    private static object Doctor(bool needsTrust = false) => new
    {
        project_id = "p1",
        checks = new[]
        {
            new { id = "interpreter", label = "Interpretador do projeto", state = "ok", message = "Python 3.13", hint = (string?)null, needs_trust = false },
            new { id = "packages", label = "Pacotes de teste", state = needsTrust ? "skip" : "ok", message = "behave", hint = (string?)"Confie no projeto", needs_trust = needsTrust },
        },
        summary = new { ok = needsTrust ? 1 : 2, warn = 0, fail = 0, skip = needsTrust ? 1 : 0 },
        ready = !needsTrust,
        trusted = !needsTrust,
    };

    private static object Started(string runId = "r1") => new
    {
        run_id = runId,
        project_id = "p1",
        folder = @"C:\Users\qa\Documents\Mo baile\Execuções\app_behave\r1",
        device_id = "emulator-5554",
        platform = "android",
        config = "config_local",
        command = new { interpreter = "python", entry = "main.py", working_dir = "." },
        video = new { mode = "scrcpy", warning = (string?)null },
        started_at = 1757030000.0,
    };

    private static async Task<(FakeEngine Engine, EngineSession Session, ConcurrentQueue<(string Method, JsonElement Params)> Calls, ExecutionViewModel Vm)> ConnectAsync(
        Func<string, JsonElement, object?> extra, string platform = "android", string? deviceId = "emulator-5554", object? projects = null)
    {
        var (engine, session, calls) = await HttpNetworkTests.ConnectAsync(platform, deviceId, (m, p) =>
        {
            var r = extra(m, p);
            if (r is not null)
            {
                return r;
            }

            return m switch
            {
                "project.list" => projects ?? new { projects = new[] { Project() } },
                "run.status" => new { running = false, run = (object?)null, last = (object?)null },
                "project.inspect" => Inspection(),
                "project.doctor" => Doctor(),
                _ => null,
            };
        });
        var vm = new ExecutionViewModel(session);
        return (engine, session, calls, vm);
    }

    private static int Count(ConcurrentQueue<(string Method, JsonElement Params)> calls, string method) => HttpNetworkTests.Count(calls, method);

    private static JsonElement Last(ConcurrentQueue<(string Method, JsonElement Params)> calls, string method) => calls.Last(c => c.Method == method).Params;

    [TestMethod]
    public void Fixtures_do_mac_decodificam_nos_dtos_do_windows()
    {
        var inspecao = EngineJson.Deserialize<ExecInspection>(Fixture("project.inspect"));
        Assert.AreEqual("projeto_exemplo_behave", inspecao.Project.Name);
        Assert.AreEqual("main_sem_args", inspecao.Entry.Function);
        Assert.IsFalse(inspecao.Interpreter.Usable);
        Assert.AreEqual("config_android_local_HLG", inspecao.ActiveConfiguration?.Name);
        Assert.AreEqual("local", inspecao.RunHub);
        StringAssert.Contains(ExecutionText.RunBlockReason(inspecao, engineReady: true, busy: false), "não existe nesta máquina");
        Assert.AreEqual(3, inspecao.RunConfiguration?.EnvNames.Count);

        var doctor = EngineJson.Deserialize<ExecDoctor>(Fixture("project.doctor"));
        Assert.AreEqual("interpreter", doctor.Checks[0].Id);
        Assert.IsTrue(doctor.NeedsTrust);
        Assert.IsFalse(string.IsNullOrEmpty(ExecutionText.DoctorSummary(doctor.Summary)));

        var inicio = EngineJson.Deserialize<ExecRunStarted>(Fixture("run.start"));
        Assert.AreEqual("20250905-000000-0a1b2c", inicio.RunId);
        Assert.IsNull(inicio.Video?.Mode);

        var fim = EngineJson.Deserialize<ExecRunFinished>(Fixture("notif_run.finished", "params"));
        var resumo = new ExecResultSummary(fim);
        Assert.AreEqual("Falhou", resumo.Title);
        CollectionAssert.AreEqual(new[] { "Features: 0 passaram, 1 falhou", "Cenários: 1 passou, 1 falhou", "Steps: 5 passaram, 1 falhou" }, resumo.Counts.ToArray());
        Assert.AreEqual("1,2 s", resumo.Duration);

        foreach (var chave in new[] { "project.list", "project.inspect_sem_interpretador", "project.doctor_sem_confianca", "project.doctor_confiavel", "project.configure" })
        {
            Assert.IsTrue(Fixtures.Value.TryGetProperty(chave, out _), chave);
        }

        Assert.IsNotEmpty(EngineJson.Deserialize<ExecProjectList>(Fixture("project.list")).Projects);
        Assert.IsFalse(EngineJson.Deserialize<ExecRunStatus>(Fixture("run.status")).Running);
        Assert.IsTrue(EngineJson.Deserialize<ExecRunStopped>(Fixture("run.stop")) is not null);
        Assert.IsTrue(EngineJson.Deserialize<ExecProjectResult>(Fixture("project.trust")).Project?.Trusted);
        Assert.IsTrue(EngineJson.Deserialize<ExecForgotten>(Fixture("project.forget")).Removed);
    }

    [TestMethod]
    public void Textos_de_duracao_contagem_e_tom_do_console()
    {
        Assert.AreEqual("42,0 s", ExecutionText.Duration(42));
        Assert.AreEqual("2 min 05 s", ExecutionText.Duration(125));
        Assert.AreEqual("1 h 02 min", ExecutionText.Duration(3720));
        Assert.AreEqual("00:42", ExecutionText.Elapsed(42));
        Assert.AreEqual("1:02:03", ExecutionText.Elapsed(3723));
        Assert.AreEqual("Features: 1 passou, 2 indefinidas, 1 pulada, 3 não testadas",
            ExecutionText.CountsText("Features", new ExecRunCountSet { Passed = 1, Undefined = 2, Skipped = 1, Untested = 3 }, feminine: true));
        Assert.AreEqual(ConsoleTone.Fail, ExecutionText.Tone("Traceback (most recent call last):"));
        Assert.AreEqual(ConsoleTone.Pass, ExecutionText.Tone("2 scenarios passed, 0 failed"));
        Assert.AreEqual(ConsoleTone.Dim, ExecutionText.Tone("    Dado que abro o app  # steps/login.py:3"));
        Assert.AreEqual(ConsoleTone.Normal, ExecutionText.Tone("Feature: Login"));
        Assert.AreEqual("1 ok · 1 atenção · 2 falhas · 1 pulada", ExecutionText.DoctorSummary(new ExecDoctorSummary { Ok = 1, Warn = 1, Fail = 2, Skip = 1 }));
    }

    [TestMethod]
    public void Rodar_fica_travado_com_motivo_claro()
    {
        var nuvem = EngineJson.Deserialize<ExecInspection>(JsonSerializer.SerializeToElement(Inspection(hub: "cloud")));
        StringAssert.Contains(ExecutionText.RunBlockReason(nuvem, true, false), "roda na nuvem");
        var desconhecido = EngineJson.Deserialize<ExecInspection>(JsonSerializer.SerializeToElement(Inspection(hub: "estranho")));
        Assert.AreEqual("unknown", desconhecido.RunHub, "valor que o front não conhece falha fechado");
        Assert.IsNull(ExecutionText.RunBlockReason(desconhecido, true, false), "hub não confirmado deixa tentar; o motor pede a confirmação");
        Assert.AreEqual("O motor não está no ar.", ExecutionText.RunBlockReason(null, false, false));
        Assert.AreEqual("Abra um projeto para rodar.", ExecutionText.RunBlockReason(null, true, false));
    }

    [TestMethod]
    public async Task Primeira_visita_lista_abre_o_recente_le_e_roda_o_doctor_com_progresso()
    {
        var (engine, session, calls, vm) = await ConnectAsync((_, _) => null);
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();

        Assert.HasCount(1, vm.Projects);
        Assert.AreEqual("app_behave", vm.CurrentProject?.Name);
        Assert.IsTrue(vm.HasInspection);
        Assert.AreEqual("main.py → main()", vm.EntryText);
        Assert.AreEqual("venv do projeto", vm.InterpreterSourceText);
        Assert.HasCount(1, vm.Candidates);
        Assert.AreEqual("Python 3.13.1 · sem behave", vm.Candidates[0].Detail);
        Assert.HasCount(1, vm.Configs);
        StringAssert.Contains(vm.Configs[0].Values, "udid: emulator-5554");
        StringAssert.Contains(vm.Configs[0].Values, "newCommandTimeout: 300");
        Assert.AreEqual("Automático (emulator-5554)", vm.TargetText);
        StringAssert.Contains(vm.Suites[0].Runs, "login/entrar · Entrar · 2 cenários");
        StringAssert.Contains(vm.UnusedSuitesText, "smoke");
        Assert.HasCount(2, vm.DoctorRows);
        Assert.AreEqual("2 ok", vm.DoctorSummaryText);
        Assert.IsTrue(vm.CanRun);
        Assert.IsFalse(vm.IsIosRun);

        var doctor = Last(calls, "project.doctor");
        Assert.AreEqual("p1", doctor.GetProperty("project_id").GetString());
        StringAssert.StartsWith(doctor.GetProperty("progress_token").GetString(), "project.doctor-");
        Assert.IsFalse(doctor.TryGetProperty("device_id", out _), "automático deixa o motor escolher");

        // Segunda visita não relista nem refaz o doctor.
        await vm.EnsureLoadedAsync();
        Assert.AreEqual(1, Count(calls, "project.list"));
        Assert.AreEqual(1, Count(calls, "project.doctor"));
        Assert.AreEqual(2, Count(calls, "run.status"));
    }

    [TestMethod]
    public async Task Progresso_do_doctor_vem_do_token_proprio()
    {
        var liberar = new TaskCompletionSource();
        var (engine, session, calls, vm) = await ConnectAsync((m, _) =>
        {
            if (m == "project.doctor")
            {
                liberar.Task.Wait(TimeSpan.FromSeconds(10));
            }

            return null;
        });
        await using var _s = session;
        await using var _e = engine;
        var carga = vm.EnsureLoadedAsync();
        await EngineClientTests.WaitUntil(() => vm.DoctorRunning && Count(calls, "project.doctor") == 1);
        var token = Last(calls, "project.doctor").GetProperty("progress_token").GetString()!;
        await engine.NotifyAsync("$/progress", new { token = "outro", message = "não é meu" });
        await engine.NotifyAsync("$/progress", new { token, message = "Conferindo o Appium" });
        await EngineClientTests.WaitUntil(() => vm.DoctorProgress == "Conferindo o Appium");
        liberar.SetResult();
        await carga;
        Assert.IsFalse(vm.DoctorRunning);
        Assert.IsNull(vm.DoctorProgress);
    }

    [TestMethod]
    public async Task Abrir_pasta_registra_le_e_verifica_e_esquecer_nao_toca_a_pasta()
    {
        var (engine, session, calls, vm) = await ConnectAsync((m, _) => m switch
        {
            "project.open" => new { project = Project() },
            "project.forget" => new { removed = true },
            _ => null,
        }, projects: new { projects = Array.Empty<object>() });
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();
        Assert.IsFalse(vm.HasProject);
        Assert.AreEqual(0, Count(calls, "project.inspect"));

        await vm.OpenProjectAsync(@"C:\Projetos\app_behave");
        Assert.AreEqual(@"C:\Projetos\app_behave", Last(calls, "project.open").GetProperty("path").GetString());
        Assert.AreEqual("app_behave", vm.CurrentProject?.Name);
        Assert.AreEqual(1, Count(calls, "project.inspect"));
        Assert.AreEqual(1, Count(calls, "project.doctor"));
        Assert.AreEqual("Projeto app_behave aberto", vm.Notice);

        await vm.ForgetCurrentAsync();
        Assert.AreEqual("p1", Last(calls, "project.forget").GetProperty("project_id").GetString());
        Assert.IsEmpty(vm.Projects);
        Assert.IsFalse(vm.HasProject);
        Assert.IsFalse(vm.HasInspection);
        StringAssert.Contains(vm.Notice, "A pasta do projeto não foi tocada");
    }

    [TestMethod]
    public async Task Interpretador_manual_e_volta_a_deteccao_refazem_o_doctor()
    {
        var (engine, session, calls, vm) = await ConnectAsync((m, p) => m == "project.configure"
            ? p.GetProperty("interpreter").ValueKind == JsonValueKind.Null
                ? Inspection()
                : JsonSerializer.SerializeToElement(Inspection()) is var el
                    ? MutateSource(el, "manual", p.GetProperty("interpreter").GetString()!)
                    : null
            : null);
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();

        await vm.ConfigureInterpreterAsync(@"C:\Python313\python.exe");
        Assert.AreEqual(@"C:\Python313\python.exe", Last(calls, "project.configure").GetProperty("interpreter").GetString());
        Assert.IsTrue(vm.IsManualInterpreter);
        Assert.AreEqual("escolhido por você", vm.InterpreterSourceText);
        Assert.AreEqual(@"Interpretador escolhido: C:\Python313\python.exe", vm.Notice);
        Assert.AreEqual(2, Count(calls, "project.doctor"));

        await vm.ConfigureInterpreterAsync(null);
        Assert.AreEqual(JsonValueKind.Null, Last(calls, "project.configure").GetProperty("interpreter").ValueKind);
        Assert.IsFalse(vm.IsManualInterpreter);
        Assert.AreEqual("Interpretador volta a ser o detectado", vm.Notice);
        Assert.AreEqual(3, Count(calls, "project.doctor"));
    }

    private static Dictionary<string, object?> MutateSource(JsonElement inspection, string source, string path)
    {
        var d = JsonSerializer.Deserialize<Dictionary<string, object?>>(inspection.GetRawText())!;
        d["interpreter"] = new { path, source, exists = true, candidates = Array.Empty<object>() };
        return d;
    }

    [TestMethod]
    public async Task Projeto_nao_confiavel_pede_confianca_explicita_e_repete_com_trusted()
    {
        var (engine, session, calls, vm) = await ConnectAsync((m, p) => m == "run.start"
            ? p.TryGetProperty("trusted", out var t) && t.GetBoolean() ? Started() : throw new FakeError("project_not_trusted", "O projeto ainda não é confiável.")
            : null);
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();
        var leiturasAntes = Count(calls, "project.inspect");

        await vm.StartRunAsync();
        Assert.IsFalse(vm.IsRunning);
        Assert.AreEqual(leiturasAntes + 1, Count(calls, "project.inspect"), "o diálogo mostra a leitura de agora");
        var pedido = vm.Confirmation;
        Assert.IsNotNull(pedido);
        Assert.IsTrue(pedido.IsTrust);
        Assert.AreEqual("Confiar neste projeto?", pedido.Title);
        Assert.AreEqual("Confiar e rodar", pedido.ConfirmLabel);
        StringAssert.Contains(pedido.Body, "executa o código de app_behave nesta máquina");
        Assert.AreEqual(@"C:\Projetos\app_behave\.venv\Scripts\python.exe", pedido.Interpreter);
        Assert.AreEqual("main.py", pedido.Entry);
        Assert.AreEqual(@"C:\Projetos\app_behave", pedido.WorkingDir);
        Assert.AreEqual("O projeto ainda não é confiável.", pedido.Message);
        Assert.IsTrue(vm.RecordVideo);

        await vm.ConfirmAsync(pedido);
        Assert.IsNull(vm.Confirmation);
        var inicio = Last(calls, "run.start");
        Assert.IsTrue(inicio.GetProperty("trusted").GetBoolean());
        Assert.IsTrue(inicio.GetProperty("record_video").GetBoolean());
        Assert.IsTrue(vm.IsRunning);
        Assert.IsTrue(vm.CurrentProject?.Trusted);
        Assert.IsFalse(vm.ProjectFree, "projeto não troca com execução rodando");
        StringAssert.Contains(vm.ProjectLockText, "Espere a execução terminar");
    }

    [TestMethod]
    public async Task Cancelar_a_confianca_nao_roda_nada()
    {
        var (engine, session, calls, vm) = await ConnectAsync((m, _) => m == "run.start" ? throw new FakeError("project_not_trusted", "não confiável") : null);
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();
        await vm.StartRunAsync();
        Assert.IsNotNull(vm.Confirmation);
        vm.CancelConfirmation();
        Assert.IsNull(vm.Confirmation);
        Assert.AreEqual(1, Count(calls, "run.start"));
        Assert.IsFalse(vm.IsRunning);
    }

    [TestMethod]
    public async Task Confiar_pelo_doctor_chama_project_trust_e_verifica_de_novo()
    {
        var confiou = false;
        object Confiar()
        {
            confiou = true;
            return new { project = Project(trusted: true) };
        }

        var (engine, session, calls, vm) = await ConnectAsync((m, _) => m switch
        {
            "project.doctor" => Doctor(needsTrust: !confiou),
            "project.trust" => Confiar(),
            _ => null,
        });
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();
        Assert.IsTrue(vm.DoctorNeedsTrust);

        await vm.RequestTrustForDoctorAsync();
        var pedido = vm.Confirmation!;
        Assert.AreEqual("Confiar e verificar", pedido.ConfirmLabel);
        await vm.ConfirmAsync(pedido);
        Assert.AreEqual("p1", Last(calls, "project.trust").GetProperty("project_id").GetString());
        Assert.AreEqual(2, Count(calls, "project.doctor"));
        Assert.IsFalse(vm.DoctorNeedsTrust);
        Assert.IsTrue(vm.CurrentProject?.Trusted);
        Assert.AreEqual(0, Count(calls, "run.start"));
    }

    [TestMethod]
    public async Task Hub_nao_confirmado_pede_confirmacao_e_repete_com_allow_unknown_hub()
    {
        var (engine, session, calls, vm) = await ConnectAsync((m, p) => m switch
        {
            "project.list" => new { projects = new[] { Project(trusted: true) } },
            "project.inspect" => Inspection(trusted: true, hub: "unknown"),
            "run.start" => p.TryGetProperty("allow_unknown_hub", out _) ? Started() : throw new FakeError("hub_unknown", "O hub 10.0.0.9 pode estar em outra máquina."),
            _ => null,
        });
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();
        await vm.StartRunAsync();
        var pedido = vm.Confirmation!;
        Assert.IsFalse(pedido.IsTrust);
        Assert.AreEqual("Rodar mesmo assim", pedido.ConfirmLabel);
        Assert.AreEqual("O hub 10.0.0.9 pode estar em outra máquina.", pedido.Message);
        await vm.ConfirmAsync(pedido);
        var inicio = Last(calls, "run.start");
        Assert.IsTrue(inicio.GetProperty("allow_unknown_hub").GetBoolean());
        Assert.IsFalse(inicio.TryGetProperty("trusted", out _));
        Assert.IsTrue(vm.IsRunning);
    }

    [TestMethod]
    public async Task Console_filtra_pelo_run_id_tem_teto_e_o_fim_vira_resumo()
    {
        var (engine, session, calls, vm) = await ConnectAsync((m, _) => m switch
        {
            "project.list" => new { projects = new[] { Project(trusted: true) } },
            "project.inspect" => Inspection(trusted: true),
            "run.start" => Started(),
            "run.stop" => new { running = true, stopped = true, run_id = "r1" },
            _ => null,
        });
        await using var _s = session;
        await using var _e = engine;
        var agora = DateTimeOffset.FromUnixTimeSeconds(1757030042);
        vm.Clock = () => agora;
        await vm.EnsureLoadedAsync();
        vm.RecordVideo = false;
        vm.UseSessionDevice = true;
        await vm.StartRunAsync();
        var inicio = Last(calls, "run.start");
        Assert.IsFalse(inicio.GetProperty("record_video").GetBoolean());
        Assert.AreEqual("emulator-5554", inicio.GetProperty("device_id").GetString());
        Assert.IsTrue(vm.IsRunning);
        vm.Tick();
        Assert.AreEqual("00:42", vm.ElapsedText);
        Assert.IsFalse(vm.CanRun);
        Assert.IsTrue(vm.CanStop);

        await engine.NotifyAsync("run.log", new { run_id = "outra", line = "não é desta" });
        await engine.NotifyAsync("run.log", new { run_id = "r1", line = "Feature: Login\r\ncontinua" });
        await engine.NotifyAsync("run.log", new { run_id = "r1", line = "Traceback (most recent call last):" });
        await EngineClientTests.WaitUntil(() => vm.Console.Count == 2);
        Assert.AreEqual("Feature: Login continua", vm.Console[0].Text);
        Assert.AreEqual(ConsoleTone.Fail, vm.Console[1].Tone);

        for (var i = 0; i < ExecutionViewModel.ConsoleLimit + 3; i++)
        {
            await engine.NotifyAsync("run.log", new { run_id = "r1", line = $"linha {i}" });
        }

        await EngineClientTests.WaitUntil(() => vm.DroppedLines == 5, seconds: 60); // 5.003 avisos: folga para máquina carregada
        Assert.HasCount(ExecutionViewModel.ConsoleLimit, vm.Console);
        Assert.AreEqual("5 linhas antigas descartadas", vm.DroppedNotice);

        await vm.StopRunAsync();
        Assert.IsTrue(vm.Stopping);
        Assert.IsTrue(vm.IsRunning, "continua rodando até o run.finished");
        await engine.NotifyAsync("run.finished", new { run_id = "r1", status = "cancelled", folder = @"C:\exec\r1", video = @"C:\exec\r1\video.mp4", message = "Parado por você.", duration_s = 130.0 });
        await EngineClientTests.WaitUntil(() => !vm.IsRunning);
        Assert.IsFalse(vm.Stopping);
        Assert.IsTrue(vm.HasResult);
        Assert.AreEqual("Cancelado · 2 min 10 s", vm.Summary!.Headline);
        Assert.IsTrue(vm.Summary.HasVideo);
        Assert.IsTrue(vm.Summary.HasFolder);
        Assert.AreEqual("Cancelado: Parado por você.", vm.Notice);
        Assert.IsTrue(vm.CanRun);
    }

    [TestMethod]
    public async Task Fim_que_chega_antes_da_resposta_do_run_start_nao_volta_a_rodando()
    {
        FakeEngine? motor = null;
        var (engine, session, _, vm) = await ConnectAsync((m, _) =>
        {
            if (m == "run.start")
            {
                motor!.NotifyAsync("run.log", new { run_id = "r9", line = "ModuleNotFoundError: behave" }).GetAwaiter().GetResult();
                motor!.NotifyAsync("run.finished", new { run_id = "r9", status = "failed", message = "O main saiu com erro." }).GetAwaiter().GetResult();
                return Started("r9");
            }

            return m switch
            {
                "project.list" => new { projects = new[] { Project(trusted: true) } },
                "project.inspect" => Inspection(trusted: true),
                _ => null,
            };
        });
        motor = engine;
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();
        await vm.StartRunAsync();
        await EngineClientTests.WaitUntil(() => vm.HasResult);
        Assert.IsFalse(vm.IsRunning);
        Assert.AreEqual("Falhou", vm.Summary!.Title);
        Assert.HasCount(1, vm.Console);
    }

    [TestMethod]
    public async Task Run_status_adota_execucao_em_andamento_e_o_ultimo_resultado()
    {
        var rodando = true;
        var (engine, session, _, vm) = await ConnectAsync((m, _) => m == "run.status"
            ? rodando
                ? new { running = true, run = (object?)new { run_id = "r5", project_id = "p1", project_name = "app_behave", device_id = "emulator-5554", platform = "android", folder = @"C:\exec\r5", started_at = 1757030000.0, elapsed_s = 3.0, lines = 10, video = "scrcpy", stopping = false }, last = (object?)null }
                : new { running = false, run = (object?)null, last = (object?)new { run_id = "r5", status = "passed", duration_s = 9.5 } }
            : null);
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();
        Assert.IsTrue(vm.IsRunning);
        Assert.AreEqual("r5", vm.ActiveRunId);
        StringAssert.Contains(vm.RunningText, "emulator-5554");

        rodando = false;
        await vm.RefreshRunStatusAsync();
        Assert.IsFalse(vm.IsRunning);
        Assert.AreEqual("Passou · 9,5 s", vm.Summary!.Headline);
    }

    [TestMethod]
    public async Task Iphone_avisa_que_a_execucao_sai_sem_video()
    {
        var (engine, session, _, vm) = await ConnectAsync((m, _) => m == "project.inspect" ? Inspection(platform: "ios") : null, platform: "ios", deviceId: "00008110-000A");
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();
        Assert.IsTrue(vm.IsIosRun);
        StringAssert.Contains(vm.IosVideoNote, "sem vídeo");
    }

    [TestMethod]
    public async Task Erro_do_motor_aparece_em_linha_e_queda_encerra_a_execucao()
    {
        var (engine, session, _, vm) = await ConnectAsync((m, _) => m switch
        {
            "project.list" => new { projects = new[] { Project(trusted: true) } },
            "project.inspect" => Inspection(trusted: true),
            "run.start" => Started(),
            _ => null,
        });
        await using var _s = session;
        await vm.EnsureLoadedAsync();
        await vm.StartRunAsync();
        Assert.IsTrue(vm.IsRunning);

        await engine.DisposeAsync();
        await EngineClientTests.WaitUntil(() => !vm.IsRunning);
        Assert.AreEqual("Indeterminado", vm.Summary!.Title);
        StringAssert.Contains(vm.Summary.Message, "O motor encerrou durante a execução");
        Assert.IsFalse(vm.CanRun);
    }

    [TestMethod]
    public async Task Aparelho_ocupado_vira_erro_em_linha()
    {
        var (engine, session, _, vm) = await ConnectAsync((m, _) => m switch
        {
            "project.list" => new { projects = new[] { Project(trusted: true) } },
            "project.inspect" => Inspection(trusted: true),
            "run.start" => throw new FakeError("device_busy", "O aparelho emulator-5554 está ocupado com um flow."),
            _ => null,
        });
        await using var _s = session;
        await using var _e = engine;
        await vm.EnsureLoadedAsync();
        await vm.StartRunAsync();
        Assert.AreEqual("O aparelho emulator-5554 está ocupado com um flow.", vm.Error);
        Assert.IsFalse(vm.IsRunning);
        Assert.IsFalse(vm.Starting);
        Assert.IsNull(vm.Confirmation);
    }
}
