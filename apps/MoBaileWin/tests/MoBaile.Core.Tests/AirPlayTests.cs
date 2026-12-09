using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>iPhone sem fio (AirPlay) na Tela do aparelho, o QR de Wi-Fi e o guia com capturas.</summary>
[TestClass]
public sealed class AirPlayTests
{
    private const string Iphone = "00008110-001A2B3C4D5E6F70";
    private const int ReceptorPid = 5150;

    private sealed class FakeHost : IEmbeddedWindowHost
    {
        public List<int> ProcessAttaches { get; } = [];

        public List<string?> Titles { get; } = [];

        public int Detached { get; private set; }

        public bool Result { get; set; } = true;

        public Task<bool> AttachAsync(string windowTitle, int processId, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);

        public Task<bool> AttachToProcessAsync(int processId, string? preferredTitle, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            ProcessAttaches.Add(processId);
            Titles.Add(preferredTitle);
            return Task.FromResult(Result);
        }

        public void Detach() => Detached++;

        public void SetVisible(bool visible)
        {
        }
    }

    private sealed class FakeHotspot(HotspotInfo info) : IHotspotService
    {
        public int Starts { get; private set; }

        public int Stops { get; private set; }

        public Task<HotspotInfo> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(info);

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            Starts++;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            Stops++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeReader(PcNetwork network, WifiSecret? secret) : IWifiProfileReader
    {
        public bool Fail { get; init; }

        public List<string> SecretsAsked { get; } = [];

        public Task<PcNetwork> GetCurrentAsync(CancellationToken cancellationToken = default) => Task.FromResult(network);

        public Task<WifiSecret?> ReadSecretAsync(string ssid, CancellationToken cancellationToken = default)
        {
            SecretsAsked.Add(ssid);
            return Fail ? throw new InvalidOperationException("netsh falhou") : Task.FromResult(secret);
        }
    }

    private static readonly object[] AlvosComIphone =
    [
        new { id = Iphone, name = "iPhone XR", platform = "ios", kind = "physical", running = true, connected = true },
    ];

    private static async Task<(FakeEngine Engine, EngineSession Session, ConcurrentQueue<(string Method, JsonElement Params)> Calls, HomeViewModel Home)> ConnectAsync(
        object[]? alvos = null, Func<string, JsonElement, object?>? extra = null)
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
                "airplay.start" => new
                {
                    available = true, bonjour = true, running = true, connected = false, streaming = false, client = (string?)null,
                    name = "Mo baile", pin = (string?)null, pid = ReceptorPid, window_title = "Direct3D11 renderer",
                    ports = new { tcp = new[] { 7000, 7001, 7100 }, udp = new[] { 6000, 6001, 7011 } },
                },
                "airplay.stop" => new { stopped = true },
                "stream.start" => new { fps = 15, max_width = 1280, format = "jpeg" },
                "home.summary" => new { state = "daily", environment = new { ready = 1, total = 1, pending = Array.Empty<object>() }, targets = alvos ?? AlvosComIphone, recent = Array.Empty<object>() },
                _ => new { },
            };
        });
        var session = new EngineSession(new FakeConnector(engine), InlineDispatcher.Instance);
        await session.StartAsync();
        await EngineClientTests.WaitUntil(() => session.IsReady);
        if ((alvos ?? AlvosComIphone).Length > 0)
        {
            await session.SelectDeviceAsync("ios", Iphone);
        }

        var home = new HomeViewModel(session);
        await home.RefreshAsync();
        return (engine, session, calls, home);
    }

    private static int Count(ConcurrentQueue<(string Method, JsonElement Params)> calls, string method) => calls.Count(c => c.Method == method);

    private static string TempDir() => Path.Combine(Path.GetTempPath(), "mobaile-guia-" + Guid.NewGuid().ToString("N"));

    // ---- QR ----

    [TestMethod]
    public void Qr_de_wifi_escapa_os_caracteres_do_formato()
    {
        Assert.AreEqual(@"a\;b\,c\:d\\e\""f", WifiQr.Escape("a;b,c:d\\e\"f"));
        Assert.AreEqual(@"WIFI:T:WPA;S:Casa\;PC;P:s3nh\:a\\;;", WifiQr.Payload("Casa;PC", "s3nh:a\\"));
        Assert.AreEqual("WIFI:T:nopass;S:Aberta;;", WifiQr.Payload("Aberta", null));
    }

    [TestMethod]
    public void Qr_gera_matriz_quadrada_com_margem()
    {
        var m = WifiQr.Encode(WifiQr.Payload("Mo baile PC", "12345678"));
        Assert.AreEqual(m.GetLength(0), m.GetLength(1));
        Assert.IsGreaterThanOrEqualTo(29, m.GetLength(0), "versão 1 (21) + margem de 4 dos dois lados");
        Assert.IsFalse(m[0, 0], "a margem é branca");
        Assert.IsTrue(m[4, 4], "canto do padrão de posição");
    }

    // ---- Ciclo do sem fio ----

    [TestMethod]
    public async Task Entrar_no_sem_fio_usa_a_mesma_rede_com_qr_escondido_e_sem_hotspot()
    {
        var (engine, session, calls, home) = await ConnectAsync();
        await using (engine)
        {
            var hotspot = new FakeHotspot(new HotspotInfo(true, false, "MoBaile-PC", "x"));
            var rede = new FakeReader(new PcNetwork(PcNetworkKind.Wifi, "Mel"), new WifiSecret(false, "senha;forte"));
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost() };
            tela.AirPlay.Hotspot = hotspot;
            tela.AirPlay.NetworkReader = rede;
            await tela.OnShownAsync();
            Assert.AreEqual(1, Count(calls, "stream.start"), "começa pelo cabo");

            await tela.SetWirelessAsync(true);

            Assert.AreEqual(1, Count(calls, "stream.stop"), "para o cabo antes");
            var start = calls.Single(c => c.Method == "airplay.start");
            Assert.AreEqual("Mo baile", start.Params.GetProperty("name").GetString());
            Assert.AreEqual(AirPlayPhase.Waiting, tela.AirPlay.Phase);
            Assert.AreEqual("Conecte o iPhone ao Wi-Fi Mel", tela.AirPlay.NetworkHeadline);
            Assert.AreEqual(@"WIFI:T:WPA;S:Mel;P:senha\;forte;;", tela.AirPlay.QrPayload);
            CollectionAssert.AreEqual(new[] { "Mel" }, rede.SecretsAsked);
            Assert.IsTrue(tela.AirPlay.ShowQrPlaceholder, "o QR começa escondido");
            Assert.IsFalse(tela.AirPlay.ShowQr);
            tela.AirPlay.RevealQr();
            Assert.IsTrue(tela.AirPlay.ShowQr);
            Assert.AreEqual(0, hotspot.Starts, "hotspot só como plano B");
            Assert.IsFalse(tela.AirPlay.HasHotspotWarning);
            Assert.IsFalse(tela.AirPlay.HasPin, "o receptor sobe sem código (pin nulo)");
            Assert.IsTrue(tela.ShowAirPlayPanel);
            Assert.AreEqual("AirPlay · esperando o iPhone", tela.DeviceLine);
            Assert.IsFalse(tela.StartCommand.CanExecute(null));
            Assert.IsTrue(tela.StopCommand.CanExecute(null));
        }
    }

    [TestMethod]
    public async Task Rede_aberta_vira_nopass_e_sem_senha_nao_tem_qr()
    {
        var (engine, session, _, home) = await ConnectAsync();
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home);
            tela.AirPlay.NetworkReader = new FakeReader(new PcNetwork(PcNetworkKind.Wifi, "Café"), new WifiSecret(true, null));
            await tela.SetWirelessAsync(true);
            Assert.AreEqual("WIFI:T:nopass;S:Café;;", tela.AirPlay.QrPayload);
        }

        var (engine2, session2, _, home2) = await ConnectAsync();
        await using (engine2)
        {
            var tela = new ScreenViewModel(session2, home2);
            tela.AirPlay.NetworkReader = new FakeReader(new PcNetwork(PcNetworkKind.Wifi, "Mel"), null);
            await tela.SetWirelessAsync(true);
            Assert.IsFalse(tela.AirPlay.HasQr, "sem senha legível, só o texto");
            Assert.AreEqual("Conecte o iPhone ao Wi-Fi Mel", tela.AirPlay.NetworkStep);
        }
    }

    [TestMethod]
    public async Task Pc_no_cabo_pede_o_wifi_do_roteador_e_falha_de_leitura_nao_quebra()
    {
        var (engine, session, _, home) = await ConnectAsync();
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home);
            tela.AirPlay.NetworkReader = new FakeReader(new PcNetwork(PcNetworkKind.Wired), null);
            await tela.SetWirelessAsync(true);
            Assert.AreEqual("Conecte o iPhone ao Wi-Fi da rede do seu roteador (o PC está no cabo)", tela.AirPlay.NetworkHeadline);
            Assert.IsFalse(tela.AirPlay.HasQr);
        }

        var (engine2, session2, _, home2) = await ConnectAsync();
        await using (engine2)
        {
            var tela = new ScreenViewModel(session2, home2);
            tela.AirPlay.NetworkReader = new FakeReader(new PcNetwork(PcNetworkKind.Wifi, "Mel"), null) { Fail = true };
            await tela.SetWirelessAsync(true);
            Assert.AreEqual(AirPlayPhase.Waiting, tela.AirPlay.Phase);
            Assert.IsFalse(tela.AirPlay.HasQr);
            Assert.IsFalse(tela.AirPlay.HasError, "falha ao ler a senha não é erro na tela");
        }
    }

    [TestMethod]
    public async Task Hotspot_e_plano_b_com_aviso_e_volta_para_a_mesma_rede()
    {
        var (engine, session, _, home) = await ConnectAsync();
        await using (engine)
        {
            var hotspot = new FakeHotspot(new HotspotInfo(true, false, "MoBaile-PC", "12345678"));
            var tela = new ScreenViewModel(session, home);
            tela.AirPlay.Hotspot = hotspot;
            tela.AirPlay.NetworkReader = new FakeReader(new PcNetwork(PcNetworkKind.Wifi, "Mel"), new WifiSecret(false, "abc12345"));
            await tela.SetWirelessAsync(true);

            await tela.AirPlay.UseHotspotAsync();
            Assert.IsTrue(tela.AirPlay.UsingHotspot);
            Assert.AreEqual(AirPlayViewModel.HotspotLagNote, tela.AirPlay.HotspotWarning);
            Assert.AreEqual(1, hotspot.Starts);
            Assert.AreEqual("WIFI:T:WPA;S:MoBaile-PC;P:12345678;;", tela.AirPlay.QrPayload);
            Assert.AreEqual("Conecte o iPhone ao hotspot MoBaile-PC", tela.AirPlay.NetworkHeadline);
            Assert.IsTrue(tela.AirPlay.ShowQrPlaceholder, "QR novo começa escondido");

            await tela.AirPlay.UseSameNetworkAsync();
            Assert.IsFalse(tela.AirPlay.UsingHotspot);
            Assert.AreEqual(1, hotspot.Stops, "o Mo baile ligou, o Mo baile desliga");
            Assert.AreEqual("WIFI:T:WPA;S:Mel;P:abc12345;;", tela.AirPlay.QrPayload);
        }
    }

    [TestMethod]
    public async Task Pc_sem_hotspot_avisa_e_fica_na_mesma_rede()
    {
        var (engine, session, _, home) = await ConnectAsync();
        await using (engine)
        {
            var hotspot = new FakeHotspot(new HotspotInfo(false, false, null, null));
            var tela = new ScreenViewModel(session, home);
            tela.AirPlay.Hotspot = hotspot;
            tela.AirPlay.NetworkReader = new FakeReader(new PcNetwork(PcNetworkKind.Wifi, "Mel"), new WifiSecret(false, "abc12345"));
            await tela.SetWirelessAsync(true);
            await tela.AirPlay.UseHotspotAsync();
            Assert.AreEqual(AirPlayViewModel.NoHotspotNote, tela.AirPlay.HotspotNote);
            Assert.IsFalse(tela.AirPlay.UsingHotspot);
            Assert.AreEqual("WIFI:T:WPA;S:Mel;P:abc12345;;", tela.AirPlay.QrPayload);
            Assert.AreEqual(0, hotspot.Starts);
        }
    }

    [TestMethod]
    public async Task Codigo_que_ainda_venha_do_motor_aparece()
    {
        var (engine, session, _, home) = await ConnectAsync(extra: (m, _) =>
            m == "airplay.start" ? new { running = true, name = "Mo baile", pin = "0421", pid = ReceptorPid } : null);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home);
            await tela.SetWirelessAsync(true);
            Assert.IsTrue(tela.AirPlay.HasPin);
            Assert.AreEqual("0 4 2 1", tela.AirPlay.PinDisplay);
        }
    }

    [TestMethod]
    public async Task Sem_fio_nunca_chama_stream_start_e_para_o_stream_ao_entrar()
    {
        var (engine, session, calls, home) = await ConnectAsync();
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home);
            await tela.SetWirelessAsync(true);
            Assert.AreEqual(1, Count(calls, "stream.stop"), "para um stream que a tela nem sabia que existia");
            await tela.OnHiddenAsync();
            await tela.OnShownAsync();
            await tela.SetVisibleAsync(false);
            await tela.SetVisibleAsync(true);
            Assert.AreEqual(0, Count(calls, "stream.start"));
            Assert.AreEqual(0, Count(calls, "stream.resume"));
            Assert.AreEqual(2, Count(calls, "airplay.start"));
        }
    }

    [TestMethod]
    public async Task Conectou_espera_a_imagem_e_streaming_prende_a_janela_pelo_processo()
    {
        var (engine, session, _, home) = await ConnectAsync();
        await using (engine)
        {
            var host = new FakeHost();
            var tela = new ScreenViewModel(session, home) { EmbedHost = host };
            await tela.SetWirelessAsync(true);

            await engine.NotifyAsync("airplay.connected", new { client = "iPhone de Ana" });
            await EngineClientTests.WaitUntil(() => tela.AirPlay.Phase == AirPlayPhase.Connecting);
            Assert.IsFalse(tela.ShowAirPlayPanel, "o QR some quando o iPhone conecta");
            Assert.IsTrue(tela.IsAirPlayConnecting);
            Assert.IsEmpty(host.ProcessAttaches, "a janela só existe quando o vídeo começa");

            await engine.NotifyAsync("airplay.streaming", new { client = "iPhone de Ana", pid = 6060 });
            await EngineClientTests.WaitUntil(() => host.ProcessAttaches.Count == 1);
            Assert.AreEqual(6060, host.ProcessAttaches[0]);
            Assert.AreEqual("Direct3D11 renderer", host.Titles[0], "a janela de vídeo do UxPlay");
            Assert.AreEqual(AirPlayPhase.Streaming, tela.AirPlay.Phase);
            Assert.AreEqual("AirPlay · iPhone de Ana", tela.DeviceLine);

            await engine.NotifyAsync("airplay.disconnected", new { });
            await EngineClientTests.WaitUntil(() => tela.AirPlay.Phase == AirPlayPhase.Waiting);
            Assert.AreEqual(1, host.Detached);
            Assert.IsTrue(tela.ShowAirPlayPanel, "o painel volta");
        }
    }

    [TestMethod]
    public async Task Janela_que_nao_aparece_vira_erro_e_volta_o_painel()
    {
        var (engine, session, _, home) = await ConnectAsync();
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost { Result = false } };
            await tela.SetWirelessAsync(true);
            await engine.NotifyAsync("airplay.streaming", new { client = "iPhone", pid = ReceptorPid });
            await EngineClientTests.WaitUntil(() => tela.AirPlay.HasError);
            Assert.AreEqual(AirPlayViewModel.AttachFailedMessage, tela.AirPlay.Error);
            Assert.IsTrue(tela.ShowAirPlayPanel);
        }
    }

    [TestMethod]
    public async Task Sair_da_pagina_para_o_receptor_e_desliga_o_hotspot_so_se_foi_o_mo_baile()
    {
        var (engine, session, calls, home) = await ConnectAsync();
        await using (engine)
        {
            var nosso = new FakeHotspot(new HotspotInfo(true, false, "Rede", "12345678"));
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost() };
            tela.AirPlay.Hotspot = nosso;
            await tela.SetWirelessAsync(true);
            await tela.AirPlay.UseHotspotAsync();
            await tela.OnHiddenAsync();
            Assert.IsFalse(tela.AirPlay.UsingHotspot);
            Assert.AreEqual(1, Count(calls, "airplay.stop"));
            Assert.AreEqual(1, nosso.Stops, "o Mo baile ligou, o Mo baile desliga");
            Assert.AreEqual(AirPlayPhase.Off, tela.AirPlay.Phase);

            var doDono = new FakeHotspot(new HotspotInfo(true, true, "Rede", "12345678"));
            tela.AirPlay.Hotspot = doDono;
            await tela.OnShownAsync();
            Assert.AreEqual(2, Count(calls, "airplay.start"), "voltar à página religa o sem fio");
            await tela.AirPlay.UseHotspotAsync();
            await tela.SetWirelessAsync(false);
            Assert.AreEqual(2, Count(calls, "airplay.stop"));
            Assert.AreEqual(0, doDono.Starts);
            Assert.AreEqual(0, doDono.Stops, "hotspot que já estava ligado fica ligado");
            Assert.AreEqual(1, Count(calls, "stream.start"), "de volta ao cabo");
        }
    }

    [TestMethod]
    public async Task Erro_do_receptor_aparece_com_o_texto_do_motor()
    {
        const string mensagem = "O Bonjour da Apple não está instalado.";
        var (engine, session, _, home) = await ConnectAsync(extra: (m, _) =>
            m == "airplay.start" ? throw new FakeError("bonjour_missing", mensagem) : null);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home);
            await tela.SetWirelessAsync(true);
            Assert.AreEqual(mensagem, tela.AirPlay.Error);
            Assert.AreEqual(AirPlayPhase.Off, tela.AirPlay.Phase);
            Assert.IsTrue(tela.StartCommand.CanExecute(null), "dá para tentar de novo");
        }
    }

    [TestMethod]
    public async Task Receptor_que_fecha_sozinho_mostra_o_aviso()
    {
        var (engine, session, _, home) = await ConnectAsync();
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost() };
            await tela.SetWirelessAsync(true);
            await engine.NotifyAsync("airplay.exited", new { message = "O receptor AirPlay fechou." });
            await EngineClientTests.WaitUntil(() => tela.AirPlay.Phase == AirPlayPhase.Off);
            Assert.AreEqual("O receptor AirPlay fechou.", tela.AirPlay.ExitMessage);
        }
    }

    // ---- Guia ----

    [TestMethod]
    public void Ponto_do_guia_normaliza_e_prende_na_imagem()
    {
        var p = GuidePoint.FromPixels(585, 1266, 1170, 2532);
        Assert.AreEqual(0.5, p.X, 1e-9);
        Assert.AreEqual(0.5, p.Y, 1e-9);
        var fora = GuidePoint.FromPixels(-10, 3000, 1170, 2532);
        Assert.AreEqual(0, fora.X);
        Assert.AreEqual(1, fora.Y);
    }

    [TestMethod]
    public void Guia_salvo_e_lido_de_volta_igual()
    {
        var dir = TempDir();
        try
        {
            var store = new AirPlayGuideStore(dir);
            Assert.IsNull(store.Load(), "sem guia");
            Assert.HasCount(2, AirPlayGuide.Steps, "sem o passo do código desde a 3.33.1");
            var capturas = Enumerable.Range(1, 2)
                .Select(i => new GuideCapture([0x89, 0x50, (byte)i], 1170, 2532, new GuidePoint(0.1 * i, 0.2 * i)))
                .ToList();
            var quando = new DateTimeOffset(2026, 12, 8, 18, 30, 0, TimeSpan.FromHours(-3));
            File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(dir).FullName, "step3.png"), [9]);
            store.Save(capturas, quando);

            Assert.IsTrue(File.Exists(Path.Combine(dir, "step1.png")));
            Assert.IsFalse(File.Exists(Path.Combine(dir, "step3.png")), "captura do passo antigo sai");
            Assert.IsTrue(File.Exists(Path.Combine(dir, "guia.json")));
            var lido = store.Load();
            Assert.IsNotNull(lido);
            Assert.AreEqual(quando, lido.CapturedAt);
            Assert.HasCount(2, lido.Shots);
            Assert.AreEqual(0.2, lido.Shots[1].Point.X, 1e-9);
            Assert.AreEqual(0.4, lido.Shots[1].Point.Y, 1e-9);
            Assert.AreEqual(1170, lido.Shots[0].Width);
            CollectionAssert.AreEqual(new byte[] { 0x89, 0x50, 2 }, File.ReadAllBytes(lido.Shots[1].ImagePath));

            File.Delete(Path.Combine(dir, "step2.png"));
            Assert.IsNull(store.Load(), "guia incompleto não vale");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void Guia_antigo_de_tres_passos_usa_so_os_dois_primeiros()
    {
        var dir = TempDir();
        try
        {
            Directory.CreateDirectory(dir);
            for (var i = 1; i <= 3; i++)
            {
                File.WriteAllBytes(Path.Combine(dir, $"step{i}.png"), [(byte)i]);
            }

            File.WriteAllText(Path.Combine(dir, "guia.json"), """
                {"captured_at":"2026-12-08T18:30:00-03:00","steps":[
                 {"number":1,"width":1170,"height":2532,"x":0.8,"y":0.1},
                 {"number":2,"width":1170,"height":2532,"x":0.5,"y":0.4},
                 {"number":3,"width":1170,"height":2532,"x":0.5,"y":0.6}]}
                """);
            var lido = new AirPlayGuideStore(dir).Load();
            Assert.IsNotNull(lido);
            Assert.HasCount(2, lido.Shots);
            Assert.AreEqual(0.4, lido.Shots[1].Point.Y, 1e-9);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public async Task Assistente_so_liga_com_iphone_por_cabo()
    {
        var (engine, session, _, home) = await ConnectAsync(alvos: []);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home);
            Assert.IsFalse(tela.CanBuildGuide);
        }

        var (engine2, session2, _, home2) = await ConnectAsync();
        await using (engine2)
        {
            var tela = new ScreenViewModel(session2, home2);
            Assert.IsTrue(tela.CanBuildGuide);
            Assert.AreEqual(Iphone, tela.CableIphone?.Id);
        }
    }

    [TestMethod]
    public async Task Assistente_captura_marca_o_ponto_e_salva_o_guia()
    {
        var png = Convert.ToBase64String([1, 2, 3, 4]);
        var (engine, session, calls, _) = await ConnectAsync(extra: (m, _) =>
            m == "ios_screen.snapshot" ? new { format = "png", image_base64 = png, width = 1000, height = 2000, device_id = Iphone } : null);
        var dir = TempDir();
        await using (engine)
        {
            try
            {
                var assistente = new GuideWizardViewModel(session, new AirPlayGuideStore(dir), Iphone);
                AirPlayGuide? salvo = null;
                assistente.Completed += g => salvo = g;
                Assert.IsFalse(assistente.NextCommand.CanExecute(null));
                for (var i = 0; i < 2; i++)
                {
                    await assistente.CaptureCommand.ExecuteAsync(null);
                    Assert.IsTrue(assistente.HasCapture);
                    assistente.SetPoint(250, 500);
                    Assert.IsTrue(assistente.NextCommand.CanExecute(null));
                    assistente.NextCommand.Execute(null);
                }

                Assert.AreEqual(2, Count(calls, "ios_screen.snapshot"), "dois passos");
                Assert.IsNotNull(salvo);
                Assert.AreEqual(0.25, salvo.Shots[0].Point.X, 1e-9);
                Assert.AreEqual(0.25, salvo.Shots[0].Point.Y, 1e-9);
                Assert.IsNotNull(new AirPlayGuideStore(dir).Load());
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
        }
    }

    [TestMethod]
    public async Task Erro_da_captura_aparece_no_assistente()
    {
        const string mensagem = "Não consegui abrir o túnel com o iPhone.";
        var (engine, session, _, _) = await ConnectAsync(extra: (m, _) =>
            m == "ios_screen.snapshot" ? throw new FakeError("tunnel", mensagem) : null);
        await using (engine)
        {
            var assistente = new GuideWizardViewModel(session, new AirPlayGuideStore(TempDir()), Iphone);
            await assistente.CaptureCommand.ExecuteAsync(null);
            Assert.AreEqual(mensagem, assistente.Error);
            Assert.IsFalse(assistente.HasCapture);
        }
    }

    [TestMethod]
    public void Carrossel_do_guia_da_a_volta()
    {
        var engine = new FakeEngine();
        var session = new EngineSession(new FakeConnector(engine), InlineDispatcher.Instance);
        var airplay = new AirPlayViewModel(session);
        airplay.PreviousGuideStep();
        Assert.AreEqual(1, airplay.GuideIndex);
        airplay.NextGuideStep();
        Assert.AreEqual(0, airplay.GuideIndex);
    }
}
