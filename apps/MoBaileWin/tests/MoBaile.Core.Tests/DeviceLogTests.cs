using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Logs do aparelho: captura, filtro, lotes, seguir o fim, salvar, falhas e coleta.</summary>
[TestClass]
public sealed class DeviceLogTests
{
    private const string Iphone = "00008110-001A2B3C4D5E6F70";

    /// <summary>Guarda o que foi postado e só roda no <see cref="Pump"/>: mostra se os lotes foram juntados.</summary>
    private sealed class ManualDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _queue = new();

        public int Pending => _queue.Count;

        public void Post(Action action) => _queue.Enqueue(action);

        public void Pump()
        {
            while (_queue.TryDequeue(out var action))
            {
                action();
            }
        }
    }

    private static object Entry(long seq, string level = "info", string process = "SpringBoard", string message = "oi") => new
    {
        seq, time = "2026-12-09 10:11:12.345", pid = 42, tid = 7, process, level,
        subsystem = "com.apple.springboard", category = "app", tag = (string?)null, message,
    };

    private static async Task<(FakeEngine Engine, EngineSession Session, ConcurrentQueue<(string Method, JsonElement Params)> Calls)> ConnectAsync(
        Func<string, JsonElement, object?>? extra = null, IUiDispatcher? dispatcher = null, string platform = "ios", string device = Iphone)
    {
        var calls = new ConcurrentQueue<(string, JsonElement)>();
        var engine = new FakeEngine((m, p) =>
        {
            if (m == "engine.hello")
            {
                return FakeEngine.Hello();
            }

            calls.Enqueue((m, p));
            if (extra?.Invoke(m, p) is { } custom)
            {
                return custom;
            }

            return m switch
            {
                "session.select_device" => new { platform = p.GetProperty("platform").GetString(), device_id = p.GetProperty("device_id").GetString() },
                "devlog.start" => new { running = true, platform, device_id = device, source = platform == "ios" ? "os_trace" : "logcat", started_at = "2026-12-09T10:00:00" },
                "devlog.stop" => new { running = false, total = 1234 },
                "devlog.filter" => new { entries = new[] { Entry(10, "error", message: "falhou") }, matched = 1, total = 50 },
                "devlog.save" => new { path = @"C:\logs\aparelho\ios-x.log", count = 3, bytes = 2048 },
                "crash.list" => new
                {
                    reports = new[]
                    {
                        new { path = "/a/Velho.ips", name = "Velho.ips", process = "Velho", size = 100, modified = "2026-12-01T10:00:00" },
                        new { path = "/a/Novo.ips", name = "Novo.ips", process = "Novo", size = 5000, modified = "2026-12-09T09:00:00" },
                    },
                },
                "crash.read" => new { name = "Novo.ips", text = "{\"bug_type\":\"309\"}", truncated = true, format = "ips" },
                "crash.pull" => new { folder = @"C:\logs\falhas\x", files = new[] { "Novo.ips" } },
                "devlog.load" => new { total = 2, source = "archive", entries = new[] { Entry(1), Entry(2) } },
                _ => new { },
            };
        });
        var session = new EngineSession(new FakeConnector(engine), dispatcher ?? InlineDispatcher.Instance);
        await session.StartAsync();
        await EngineClientTests.WaitUntil(() =>
        {
            (dispatcher as ManualDispatcher)?.Pump();
            return session.IsReady;
        });
        var select = session.SelectDeviceAsync(platform, device);
        await EngineClientTests.WaitUntil(() =>
        {
            (dispatcher as ManualDispatcher)?.Pump();
            return select.IsCompleted;
        });
        await select;
        (dispatcher as ManualDispatcher)?.Pump();
        return (engine, session, calls);
    }

    private static int Count(ConcurrentQueue<(string Method, JsonElement Params)> calls, string method) => calls.Count(c => c.Method == method);

    private static Task NoDelay(TimeSpan _, CancellationToken token) => token.IsCancellationRequested ? Task.FromCanceled(token) : Task.CompletedTask;

    [TestMethod]
    public async Task Iniciar_e_parar_a_captura()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            Assert.IsTrue(logs.StartCommand.CanExecute(null));
            await logs.StartCommand.ExecuteAsync(null);
            Assert.IsTrue(logs.IsRunning);
            Assert.AreEqual("os_trace", logs.Source);
            Assert.IsTrue(logs.StopCommand.CanExecute(null));
            Assert.IsTrue(calls.Single(c => c.Method == "devlog.start").Params.TryGetProperty("filter", out _));

            await logs.StopCommand.ExecuteAsync(null);
            Assert.IsFalse(logs.IsRunning);
            Assert.AreEqual(1234, logs.Total);
            StringAssert.StartsWith(logs.StatusLine, "os_trace · 1.234 registros");
        }
    }

    [TestMethod]
    public async Task Filtro_espera_parar_de_digitar_e_manda_um_so_devlog_filter()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            logs.TextFilter = "f";
            logs.TextFilter = "fa";
            logs.TextFilter = "fal";
            logs.MinLevel = "error";
            logs.ProcessFilter = "Spring";
            await Task.Delay(150);
            Assert.AreEqual(0, Count(calls, "devlog.filter"), "ainda dentro dos 300 ms");
            await EngineClientTests.WaitUntil(() => Count(calls, "devlog.filter") == 1);
            await Task.Delay(400);
            Assert.AreEqual(1, Count(calls, "devlog.filter"), "um só, com o filtro final");

            var filter = calls.Single(c => c.Method == "devlog.filter").Params.GetProperty("filter");
            Assert.AreEqual("fal", filter.GetProperty("text").GetString());
            Assert.AreEqual("error", filter.GetProperty("min_level").GetString());
            Assert.AreEqual("Spring", filter.GetProperty("process").GetString());
            await EngineClientTests.WaitUntil(() => logs.Entries.Count == 1);
            Assert.AreEqual("falhou", logs.Entries[0].Message);
            Assert.AreEqual(1, logs.Matched);
        }
    }

    [TestMethod]
    public void Filtro_monta_regex_pid_e_campos_vazios_ficam_de_fora()
    {
        var logs = new DeviceLogViewModel(new EngineSession(new FakeConnector(new FakeEngine()), InlineDispatcher.Instance)) { Delay = NoDelay };
        Assert.IsEmpty(logs.BuildFilter(), "sem nada preenchido, filtro vazio");
        logs.TextFilter = "erro \\d+";
        logs.UseRegex = true;
        logs.ProcessFilter = "123";
        logs.SubsystemFilter = "com.apple";
        logs.ExcludeFilter = "  ";
        var filter = logs.BuildFilter();
        Assert.AreEqual("erro \\d+", filter["regex"]);
        Assert.IsFalse(filter.ContainsKey("text"));
        Assert.AreEqual(123, filter["pid"]);
        Assert.AreEqual("com.apple", filter["subsystem"]);
        Assert.IsFalse(filter.ContainsKey("exclude"));
    }

    [TestMethod]
    public async Task Regex_invalida_aparece_no_filtro()
    {
        const string mensagem = "Expressão regular inválida: parêntese sem par.";
        var (engine, session, _) = await ConnectAsync(extra: (m, _) => m == "devlog.filter" ? throw new FakeError("invalid_input", mensagem) : null);
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session) { Delay = NoDelay };
            await logs.ApplyFilterAsync();
            Assert.AreEqual(mensagem, logs.FilterError);
            Assert.IsFalse(logs.HasError, "erro do filtro fica no filtro, não na página");
        }
    }

    [TestMethod]
    public async Task Lotes_que_chegam_juntos_viram_uma_entrega_so()
    {
        var dispatcher = new ManualDispatcher();
        var (engine, session, _) = await ConnectAsync(dispatcher: dispatcher);
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            var appended = new List<int>();
            logs.EntriesAppended += appended.Add;

            for (var lote = 0; lote < 4; lote++)
            {
                var entries = Enumerable.Range(lote * 500, 500).Select(i => Entry(i)).ToArray();
                await engine.NotifyAsync("devlog.entries", new { entries, matched = (lote + 1) * 500, total = 9000, dropped = 3 });
            }

            await EngineClientTests.WaitUntil(() => dispatcher.Pending >= 1 && logs.Deliveries == 0);
            await Task.Delay(100); // os quatro lotes já foram lidos
            dispatcher.Pump();

            Assert.AreEqual(1, logs.Deliveries, "uma entrega na interface para os quatro lotes");
            Assert.AreEqual(2000, logs.Entries.Count);
            CollectionAssert.AreEqual(new[] { 2000 }, appended);
            Assert.AreEqual(2000, logs.Matched);
            Assert.AreEqual(9000, logs.Total);
            Assert.AreEqual(3, logs.Dropped);
            Assert.AreEqual(1999, logs.Entries[^1].Seq);
        }
    }

    [TestMethod]
    public async Task Lista_nao_passa_do_teto_e_tira_os_mais_antigos()
    {
        var (engine, session, _) = await ConnectAsync();
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            var lote = Enumerable.Range(0, 500).ToArray();
            for (var i = 0; i < (DeviceLogViewModel.MaxEntries / 500) + 2; i++)
            {
                var start = i * 500;
                await engine.NotifyAsync("devlog.entries", new { entries = lote.Select(n => Entry(start + n)).ToArray(), matched = 1, total = 1, dropped = 0 });
            }

            var last = ((DeviceLogViewModel.MaxEntries / 500) + 2) * 500 - 1;
            await EngineClientTests.WaitUntil(() => logs.Entries.Count > 0 && logs.Entries[^1].Seq == last, seconds: 30);
            Assert.AreEqual(DeviceLogViewModel.MaxEntries, logs.Entries.Count);
            Assert.AreEqual(1000, logs.Entries[0].Seq, "os 1.000 mais antigos saíram");
        }
    }

    [TestMethod]
    public async Task Seguir_pausa_ao_rolar_e_conta_os_novos()
    {
        var (engine, session, _) = await ConnectAsync();
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            await engine.NotifyAsync("devlog.entries", new { entries = new[] { Entry(1), Entry(2) }, matched = 2, total = 2, dropped = 0 });
            await EngineClientTests.WaitUntil(() => logs.Entries.Count == 2);
            Assert.IsTrue(logs.IsFollowing);
            Assert.AreEqual(0, logs.NewCount, "seguindo, nada conta como novo");

            logs.UserScrolledAway();
            await engine.NotifyAsync("devlog.entries", new { entries = new[] { Entry(3), Entry(4), Entry(5) }, matched = 5, total = 5, dropped = 0 });
            await EngineClientTests.WaitUntil(() => logs.Entries.Count == 5);
            Assert.AreEqual(3, logs.NewCount);
            Assert.IsTrue(logs.HasNewPill);
            Assert.AreEqual("3 novos ↓", logs.NewPill);

            logs.ResumeFollowing();
            Assert.AreEqual(0, logs.NewCount);
            Assert.IsFalse(logs.HasNewPill);
        }
    }

    [TestMethod]
    public async Task Salvar_limpar_e_copiar()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            await logs.SaveAsync("jsonl");
            var save = calls.Single(c => c.Method == "devlog.save").Params;
            Assert.AreEqual("jsonl", save.GetProperty("format").GetString());
            Assert.IsTrue(save.GetProperty("only_filtered").GetBoolean());
            Assert.AreEqual(@"C:\logs\aparelho\ios-x.log", logs.SavedPath);
            Assert.IsTrue(logs.HasSavedNotice);
            StringAssert.Contains(logs.SavedNotice, "3 registros");

            await engine.NotifyAsync("devlog.entries", new { entries = new[] { Entry(1, "fault", message: "linha 1\nlinha 2") }, matched = 1, total = 1, dropped = 0 });
            await EngineClientTests.WaitUntil(() => logs.Entries.Count == 1);
            logs.Selected = logs.Entries[0];
            StringAssert.Contains(logs.SelectedDetails, "Processo: SpringBoard[42]");
            StringAssert.Contains(logs.SelectedDetails, "linha 1\nlinha 2");
            Assert.AreEqual("linha 1 ⏎ linha 2", logs.Entries[0].SingleLine);
            StringAssert.StartsWith(DeviceLogViewModel.FormatLine(logs.Entries[0]), "2026-12-09 10:11:12.345 fault");

            await logs.ClearCommand.ExecuteAsync(null);
            Assert.AreEqual(1, Count(calls, "devlog.clear"));
            Assert.AreEqual(0, logs.Entries.Count);
            Assert.IsNull(logs.Selected);
        }
    }

    [TestMethod]
    public async Task Falhas_lista_le_e_baixa()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            logs.Tab = DeviceLogTab.Crashes;
            await EngineClientTests.WaitUntil(() => logs.Crashes.Count == 2);
            Assert.AreEqual("Novo.ips", logs.Crashes[0].Name, "mais nova primeiro");
            Assert.AreEqual("4,9 KB", logs.Crashes[0].SizeLabel);

            logs.SelectedCrash = logs.Crashes[0];
            await EngineClientTests.WaitUntil(() => logs.CrashPreview is not null);
            Assert.AreEqual("/a/Novo.ips", calls.Single(c => c.Method == "crash.read").Params.GetProperty("path").GetString());
            Assert.IsTrue(logs.CrashTruncated);

            await logs.PullCrashesAsync([logs.Crashes[0], logs.Crashes[1]]);
            var paths = calls.Single(c => c.Method == "crash.pull").Params.GetProperty("paths").EnumerateArray().Select(p => p.GetString()).ToArray();
            CollectionAssert.AreEqual(new[] { "/a/Novo.ips", "/a/Velho.ips" }, paths);
            Assert.AreEqual(@"C:\logs\falhas\x", logs.PulledFolder);

            logs.Tab = DeviceLogTab.Live;
            logs.Tab = DeviceLogTab.Crashes;
            Assert.AreEqual(1, Count(calls, "crash.list"), "a lista não recarrega sozinha");
        }
    }

    [TestMethod]
    public async Task Coleta_do_iphone_mostra_progresso_e_abre_na_lista()
    {
        var liberar = new TaskCompletionSource();
        var (engine, session, calls) = await ConnectAsync(extra: (m, p) =>
        {
            if (m != "logarchive.collect")
            {
                return null;
            }

            liberar.Task.Wait(TimeSpan.FromSeconds(10));
            return new { path = @"C:\logs\x.logarchive", bytes = 1048576, converted = true, jsonl_path = @"C:\logs\x.jsonl", count = 2 };
        });
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session) { CollectMinutes = 15 };
            var coleta = logs.CollectCommand.ExecuteAsync(null);
            await EngineClientTests.WaitUntil(() => calls.Any(c => c.Method == "logarchive.collect"));
            var pedido = calls.Single(c => c.Method == "logarchive.collect").Params;
            Assert.AreEqual(15, pedido.GetProperty("minutes").GetInt32());
            var token = pedido.GetProperty("progress_token").GetString();
            Assert.IsTrue(logs.IsCollecting);
            Assert.IsTrue(logs.CancelCollectCommand.CanExecute(null));

            await engine.NotifyAsync("$/progress", new { token, message = "Baixando 40%", percent = 40.0 });
            await EngineClientTests.WaitUntil(() => logs.CollectProgress == "Baixando 40%");
            Assert.AreEqual(40.0, logs.CollectPercent);

            liberar.SetResult();
            await coleta;
            Assert.IsFalse(logs.IsCollecting);
            Assert.AreEqual(@"C:\logs\x.logarchive", logs.CollectedPath);
            Assert.IsTrue(logs.CanOpenCollected);
            Assert.IsFalse(logs.CollectedNotConverted);

            await logs.OpenCollectedAsync();
            Assert.AreEqual(@"C:\logs\x.jsonl", calls.Single(c => c.Method == "devlog.load").Params.GetProperty("path").GetString());
            Assert.AreEqual(2, logs.Entries.Count);
            StringAssert.StartsWith(logs.StatusLine, "Arquivo coletado");

            await logs.StartCommand.ExecuteAsync(null);
            Assert.AreEqual(0, logs.Entries.Count, "Iniciar volta ao vivo");
            Assert.IsNull(logs.LoadedFile);
        }
    }

    [TestMethod]
    public async Task Coleta_nao_convertida_avisa_que_so_abre_no_mac()
    {
        var (engine, session, _) = await ConnectAsync(extra: (m, _) =>
            m == "logarchive.collect" ? new { path = @"C:\logs\x.logarchive", bytes = 10, converted = false, jsonl_path = (string?)null, count = (int?)null } : null);
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            await logs.CollectCommand.ExecuteAsync(null);
            Assert.IsTrue(logs.CollectedNotConverted);
            Assert.IsFalse(logs.CanOpenCollected);
        }
    }

    [TestMethod]
    public async Task Cancelar_a_coleta_avisa_o_motor_e_nao_guarda_nada()
    {
        var (engine, session, calls) = await ConnectAsync(extra: (m, _) =>
        {
            if (m == "bugreport.collect")
            {
                Thread.Sleep(3000);
                return new { path = "x.zip", bytes = 1 };
            }

            return null;
        }, platform: "android", device: "emulator-5554");
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            Assert.AreEqual("Bug report completo", logs.CollectTitle);
            var coleta = logs.CollectCommand.ExecuteAsync(null);
            await EngineClientTests.WaitUntil(() => calls.Any(c => c.Method == "bugreport.collect"));
            await logs.CancelCollectCommand.ExecuteAsync(null);
            await coleta;
            Assert.IsFalse(logs.IsCollecting);
            Assert.IsNull(logs.CollectedPath);
            Assert.AreEqual("Cancelado. Nada foi salvo.", logs.CollectProgress);
            await EngineClientTests.WaitUntil(() => engine.Received.Any(r => r.Contains("$/cancelRequest", StringComparison.Ordinal)));
        }
    }

    [TestMethod]
    public async Task Captura_que_cai_sozinha_avisa_e_deixa_reconectar()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var logs = new DeviceLogViewModel(session);
            await logs.StartCommand.ExecuteAsync(null);
            await engine.NotifyAsync("devlog.stopped", new { message = "O cabo saiu. Ligue o iPhone de novo e clique em Reconectar." });
            await EngineClientTests.WaitUntil(() => logs.HasStoppedMessage);
            Assert.IsFalse(logs.IsRunning);
            Assert.IsTrue(logs.StartCommand.CanExecute(null), "Reconectar = Iniciar de novo");
            await logs.StartCommand.ExecuteAsync(null);
            Assert.AreEqual(2, Count(calls, "devlog.start"));
            Assert.IsFalse(logs.HasStoppedMessage);
        }
    }

    [TestMethod]
    public void Niveis_tem_ordem_e_nome_em_portugues()
    {
        Assert.IsGreaterThan(DevLogLevels.Rank("warning"), DevLogLevels.Rank("fault"));
        Assert.AreEqual("Falha", DevLogLevels.Label("fault"));
        Assert.AreEqual("SpringBoard[42]", new DevLogEntry { Process = "SpringBoard", Pid = 42 }.ProcessLabel);
        Assert.AreEqual("com.apple.x · rede", new DevLogEntry { Subsystem = "com.apple.x", Category = "rede" }.Origin);
        Assert.AreEqual("ActivityManager", new DevLogEntry { Tag = "ActivityManager", Subsystem = "x" }.Origin);
        Assert.AreEqual("10:11:12.345", new DevLogEntry { Time = "2026-12-09 10:11:12.345" }.ShortTime);
    }
}
