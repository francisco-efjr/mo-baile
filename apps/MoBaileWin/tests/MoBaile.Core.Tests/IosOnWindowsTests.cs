using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>iPhone por cabo no Windows (ADR 0010): WDA antes do espelho e a Rede do iPhone.</summary>
[TestClass]
public sealed class IosOnWindowsTests
{
    private const string Udid = "00008110-001A2B3C4D5E6F70";

    private static async Task<(FakeEngine Engine, EngineSession Session, ConcurrentQueue<(string Method, JsonElement Params)> Calls)> ConnectAsync(
        string platform, string deviceId, Func<string, JsonElement, object?> handler)
    {
        var calls = new ConcurrentQueue<(string, JsonElement)>();
        var engine = new FakeEngine((m, p) =>
        {
            if (m == "engine.hello")
            {
                return FakeEngine.Hello();
            }

            calls.Enqueue((m, p));
            return m == "session.select_device" ? new { platform, device_id = deviceId } : handler(m, p);
        });
        var session = new EngineSession(new FakeConnector(engine), InlineDispatcher.Instance);
        await session.StartAsync();
        await EngineClientTests.WaitUntil(() => session.IsReady);
        await session.SelectDeviceAsync(platform, deviceId);
        return (engine, session, calls);
    }

    private static object? MirrorHandler(string method, bool wdaRunning, int? daysLeft = null) => method switch
    {
        "wda.status" => new { wda_running = wdaRunning, signature_days_left = daysLeft, signature_warning = false },
        "wda.start" => new { udid = Udid, message = "WebDriverAgent respondendo em http://localhost:8100.", wda_running = true, mode = "device", signature_days_left = 5, signature_warning = false },
        "screen.size" => new { width = 1170, height = 2532 },
        "hierarchy.dump" => new { elements = Array.Empty<object>() },
        _ => new { },
    };

    private static int Count(ConcurrentQueue<(string Method, JsonElement Params)> calls, string method) => calls.Count(c => c.Method == method);

    [TestMethod]
    public async Task Espelho_do_iphone_sobe_o_wda_uma_vez_antes_do_stream()
    {
        var (engine, session, calls) = await ConnectAsync("ios", Udid, (m, _) => MirrorHandler(m, wdaRunning: false));
        await using (engine)
        {
            var espelho = new MirrorViewModel(session);
            await espelho.StartCommand.ExecuteAsync(null);
            Assert.IsFalse(espelho.HasError, espelho.Error);
            Assert.IsTrue(espelho.IsStreaming);
            Assert.AreEqual(1, Count(calls, "wda.start"));
            var ordem = calls.Select(c => c.Method).ToList();
            Assert.IsLessThan(ordem.IndexOf("stream.start"), ordem.IndexOf("wda.start"), "o WDA sobe antes do espelho");
            var start = calls.Single(c => c.Method == "wda.start").Params;
            Assert.AreEqual(Udid, start.GetProperty("udid").GetString());
            Assert.IsTrue(start.TryGetProperty("progress_token", out _), "o progresso vem pelo $/progress");
            Assert.AreEqual("A assinatura do WebDriverAgent vence em 5 dias. Assine de novo no Impactor ou no Sideloadly.", espelho.SignatureNote);
            Assert.IsFalse(espelho.IsStartingWda);
        }
    }

    [TestMethod]
    public async Task Espelho_do_iphone_nao_sobe_o_wda_se_ja_esta_de_pe()
    {
        var (engine, session, calls) = await ConnectAsync("ios", Udid, (m, _) => MirrorHandler(m, wdaRunning: true, daysLeft: 1));
        await using (engine)
        {
            var espelho = new MirrorViewModel(session);
            await espelho.StartCommand.ExecuteAsync(null);
            Assert.AreEqual(0, Count(calls, "wda.start"));
            Assert.AreEqual(1, Count(calls, "stream.start"));
            Assert.AreEqual("A assinatura do WebDriverAgent vence em 1 dia. Assine de novo no Impactor ou no Sideloadly.", espelho.SignatureNote);
        }
    }

    [TestMethod]
    public async Task Espelho_do_android_nao_chama_o_wda()
    {
        var (engine, session, calls) = await ConnectAsync("android", "emulator-5554", (m, _) => MirrorHandler(m, wdaRunning: false));
        await using (engine)
        {
            var espelho = new MirrorViewModel(session);
            await espelho.StartCommand.ExecuteAsync(null);
            Assert.IsTrue(espelho.IsStreaming);
            Assert.AreEqual(0, Count(calls, "wda.status"));
            Assert.AreEqual(0, Count(calls, "wda.start"));
            Assert.IsNull(espelho.SignatureNote);
        }
    }

    [TestMethod]
    public async Task Erro_do_wda_start_aparece_como_o_motor_escreveu_e_o_espelho_nao_liga()
    {
        const string mensagem = "Ligue o Modo de desenvolvedor no iPhone (Ajustes > Privacidade e Segurança) e tente de novo.";
        var (engine, session, calls) = await ConnectAsync("ios", Udid, (m, _) =>
            m == "wda.start" ? throw new FakeError("developer_mode_off", mensagem) : MirrorHandler(m, wdaRunning: false));
        await using (engine)
        {
            var espelho = new MirrorViewModel(session);
            await espelho.StartCommand.ExecuteAsync(null);
            Assert.AreEqual(mensagem, espelho.Error);
            Assert.IsFalse(espelho.IsStreaming);
            Assert.AreEqual(0, Count(calls, "stream.start"));
        }
    }

    [TestMethod]
    public async Task Cancelar_interrompe_o_wda_start_e_chama_o_wda_stop()
    {
        // wda.start nunca responde (null): só o Cancelar o encerra.
        var (engine, session, calls) = await ConnectAsync("ios", Udid, (m, _) => m == "wda.start" ? null : MirrorHandler(m, wdaRunning: false));
        await using (engine)
        {
            var espelho = new MirrorViewModel(session);
            var start = espelho.StartCommand.ExecuteAsync(null);
            await EngineClientTests.WaitUntil(() => espelho.IsStartingWda && Count(calls, "wda.start") == 1);
            await espelho.CancelWdaCommand.ExecuteAsync(null);
            await start;
            Assert.IsFalse(espelho.IsStartingWda);
            Assert.IsFalse(espelho.IsStreaming);
            Assert.IsFalse(espelho.HasError, "cancelar não é erro");
            Assert.AreEqual(1, Count(calls, "wda.stop"));
            StringAssert.StartsWith(espelho.WdaProgress, "Cancelado", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public void Aviso_da_assinatura()
    {
        Assert.IsNull(MirrorViewModel.SignatureText(null, false));
        StringAssert.Contains(MirrorViewModel.SignatureText(null, true), "vence em breve", StringComparison.Ordinal);
        Assert.AreEqual("A assinatura do WebDriverAgent vence em 0 dias. Assine de novo no Impactor ou no Sideloadly.", MirrorViewModel.SignatureText(0, true));
    }

    private static object Estado(bool running, int conexoes = 0) => new
    {
        running,
        device_id = Udid,
        packets = 42,
        bytes = 2048,
        error = (string?)null,
        connections = Enumerable.Range(1, conexoes).Select(i => new
        {
            id = i,
            transport = "tcp",
            kind = "tls",
            host = (string?)null,
            sni = i == 1 ? "api.exemplo.com" : null,
            dns_name = i == 2 ? "cdn.exemplo.com" : null,
            ip = "17.0.0." + i,
            port = 443,
            process = "Exemplo",
            pid = 321,
            first_seen = 1765200000.0,
            last_seen = 1765200005.5,
            bytes_up = 1536,
            bytes_down = 3 * 1024 * 1024,
            packets = 12,
            closed = false,
        }).ToArray(),
        dns = new[] { new { name = "api.exemplo.com", count = 2, answers = new[] { "17.0.0.1" }, process = "mDNSResponder", first_seen = 1765200000.0, last_seen = 1765200001.0 } },
    };

    [TestMethod]
    public async Task Rede_do_iphone_liga_le_o_resumo_e_para()
    {
        var (engine, session, calls) = await ConnectAsync("ios", Udid, (m, _) => m switch
        {
            "ios_pcap.start" => Estado(running: true),
            "ios_pcap.summary" => Estado(running: true, conexoes: 3),
            "ios_pcap.stop" => Estado(running: false),
            _ => new { },
        });
        await using (engine)
        {
            var rede = new IosNetworkViewModel(session) { PollInterval = TimeSpan.FromHours(1), Process = "  Exemplo " };
            Assert.IsTrue(rede.IsAvailable);
            await rede.StartCommand.ExecuteAsync(null);
            Assert.IsFalse(rede.HasError, rede.Error);
            Assert.IsTrue(rede.IsCapturing);
            var start = calls.Single(c => c.Method == "ios_pcap.start").Params;
            Assert.AreEqual(Udid, start.GetProperty("udid").GetString());
            Assert.AreEqual("Exemplo", start.GetProperty("process").GetString());

            await rede.PollOnceAsync();
            var summary = calls.Last(c => c.Method == "ios_pcap.summary").Params;
            Assert.AreEqual(500, summary.GetProperty("limit").GetInt32());
            Assert.HasCount(3, rede.Connections);
            Assert.AreEqual("api.exemplo.com", rede.Connections[0].Destination, "sem host, o SNI");
            Assert.AreEqual("cdn.exemplo.com", rede.Connections[1].Destination, "sem SNI, o nome do DNS");
            Assert.AreEqual("17.0.0.3", rede.Connections[2].Destination, "sem nome, o IP");
            Assert.AreEqual("443", rede.Connections[0].Port);
            Assert.AreEqual("↑ 1,5 kB  ↓ 3 MB", rede.Connections[0].Traffic);
            Assert.AreEqual("12 pacotes", rede.Connections[0].Packets);
            Assert.HasCount(1, rede.Dns);
            StringAssert.Contains(rede.HeaderLine, "42 pacotes", StringComparison.Ordinal);
            StringAssert.Contains(rede.HeaderLine, "3 conexões", StringComparison.Ordinal);

            await rede.StopCommand.ExecuteAsync(null);
            Assert.IsFalse(rede.IsCapturing);
            Assert.AreEqual(1, Count(calls, "ios_pcap.stop"));
            Assert.HasCount(3, rede.Connections, "parar mantém a última lista à vista");
        }
    }

    [TestMethod]
    public async Task Rede_do_iphone_mostra_o_erro_da_captura_e_para_de_ler()
    {
        var (engine, session, _) = await ConnectAsync("ios", Udid, (m, _) => m switch
        {
            "ios_pcap.start" => Estado(running: true),
            "ios_pcap.summary" => new { running = false, packets = 0, bytes = 0, error = "O iPhone foi desconectado.", connections = Array.Empty<object>(), dns = Array.Empty<object>() },
            _ => new { },
        });
        await using (engine)
        {
            var rede = new IosNetworkViewModel(session) { PollInterval = TimeSpan.FromHours(1) };
            await rede.StartCommand.ExecuteAsync(null);
            await rede.PollOnceAsync();
            Assert.IsFalse(rede.IsCapturing);
            Assert.IsTrue(rede.HasCaptureError);
            Assert.AreEqual("O iPhone foi desconectado.", rede.CaptureError);
        }
    }

    [TestMethod]
    public async Task Rede_do_iphone_some_com_aparelho_android()
    {
        var (engine, session, _) = await ConnectAsync("android", "emulator-5554", (_, _) => new { });
        await using (engine)
        {
            Assert.IsFalse(new IosNetworkViewModel(session).IsAvailable);
        }
    }

    [TestMethod]
    public void Bytes_em_texto()
    {
        Assert.AreEqual("512 B", IosNetworkViewModel.FormatBytes(512));
        Assert.AreEqual("2 kB", IosNetworkViewModel.FormatBytes(2048));
        Assert.AreEqual("1,5 MB", IosNetworkViewModel.FormatBytes(1536 * 1024));
        Assert.AreEqual(string.Empty, IosNetworkViewModel.FormatTime(null));
    }

    [TestMethod]
    public void Tipo_do_alvo_aparece_em_portugues_no_Inicio()
    {
        Assert.AreEqual("iPhone por cabo", new MoBaile.Core.Dto.HomeTarget { Kind = "physical" }.KindLabel);
        Assert.AreEqual("emulador", new MoBaile.Core.Dto.HomeTarget { Kind = "emulator" }.KindLabel);
        Assert.AreEqual("outro", new MoBaile.Core.Dto.HomeTarget { Kind = "outro" }.KindLabel);
    }
}
