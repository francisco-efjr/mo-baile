using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Tela do aparelho: scrcpy embutido no Android e a escolha de sistema e aparelho.</summary>
[TestClass]
public sealed class ScrcpyScreenTests
{
    private const string Emulador = "emulator-5554";
    private const string Iphone = "00008110-001A2B3C4D5E6F70";

    private sealed class FakeHost : IEmbeddedWindowHost
    {
        public List<(string Title, int Pid)> Attached { get; } = [];

        public int Detached { get; private set; }

        public bool Result { get; set; } = true;

        public List<bool> Visible { get; } = [];

        public Task<bool> AttachAsync(string windowTitle, int processId, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Attached.Add((windowTitle, processId));
            return Task.FromResult(Result);
        }

        public Task<bool> AttachToProcessAsync(int processId, string? preferredTitle, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Attached.Add((string.Empty, processId));
            return Task.FromResult(Result);
        }

        public void Detach() => Detached++;

        public void SetVisible(bool visible) => Visible.Add(visible);
    }

    private static readonly object[] Alvos =
    [
        new { id = Emulador, name = "Pixel 8", platform = "android", kind = "emulator", running = true, connected = true },
        new { id = "R58M", name = "Galaxy", platform = "android", kind = "physical", running = true, connected = true },
        new { id = Iphone, name = "iPhone XR", platform = "ios", kind = "physical", running = true, connected = true },
    ];

    private static async Task<(FakeEngine Engine, EngineSession Session, ConcurrentQueue<(string Method, JsonElement Params)> Calls, HomeViewModel Home)> ConnectAsync(
        string platform, string deviceId, bool scrcpyAvailable = true, object[]? alvos = null)
    {
        var calls = new ConcurrentQueue<(string, JsonElement)>();
        var engine = new FakeEngine((m, p) =>
        {
            if (m == "engine.hello")
            {
                return FakeEngine.Hello();
            }

            calls.Enqueue((m, p));
            return m switch
            {
                "session.select_device" => new { platform = p.GetProperty("platform").GetString(), device_id = p.GetProperty("device_id").GetString() },
                "scrcpy.status" => new { available = scrcpyAvailable, running = false },
                "scrcpy.start" => new { started = true, running = true, device_id = Emulador, pid = 4242, window_title = "MoBaile-scrcpy-1", embed = true, control = p.GetProperty("control").GetBoolean() },
                "stream.start" => new { fps = 15, max_width = 1280, format = "jpeg" },
                "home.summary" => new { state = "daily", environment = new { ready = 1, total = 1, pending = Array.Empty<object>() }, targets = alvos ?? Alvos, recent = Array.Empty<object>() },
                _ => new { },
            };
        });
        var session = new EngineSession(new FakeConnector(engine), InlineDispatcher.Instance);
        await session.StartAsync();
        await EngineClientTests.WaitUntil(() => session.IsReady);
        await session.SelectDeviceAsync(platform, deviceId);
        var home = new HomeViewModel(session);
        await home.RefreshAsync();
        return (engine, session, calls, home);
    }

    private static int Count(ConcurrentQueue<(string Method, JsonElement Params)> calls, string method) => calls.Count(c => c.Method == method);

    [TestMethod]
    public async Task Android_usa_o_scrcpy_embutido_e_nunca_o_stream()
    {
        var (engine, session, calls, home) = await ConnectAsync("android", Emulador);
        await using (engine)
        {
            var host = new FakeHost();
            var tela = new ScreenViewModel(session, home) { EmbedHost = host };
            await tela.OnShownAsync();
            Assert.IsFalse(tela.HasError, tela.Error);
            Assert.IsTrue(tela.IsEmbedded);
            Assert.AreEqual(0, Count(calls, "stream.start"));
            var start = calls.Single(c => c.Method == "scrcpy.start").Params;
            Assert.IsTrue(start.GetProperty("embed").GetBoolean());
            Assert.IsFalse(start.GetProperty("control").GetBoolean(), "sem controle por padrão");
            Assert.AreEqual(60, start.GetProperty("fps").GetInt32());
            Assert.AreEqual(1920, start.GetProperty("max_size").GetInt32());
            CollectionAssert.AreEqual(new[] { ("MoBaile-scrcpy-1", 4242) }, host.Attached);
            Assert.AreEqual("scrcpy · 60 fps", tela.FpsLine);

            await tela.OnHiddenAsync();
            Assert.AreEqual(1, Count(calls, "scrcpy.stop"));
            Assert.AreEqual(0, Count(calls, "stream.stop"));
            Assert.AreEqual(1, host.Detached);
            Assert.IsFalse(tela.IsStreaming);
        }
    }

    [TestMethod]
    public async Task Iphone_continua_no_stream_start()
    {
        var (engine, session, calls, home) = await ConnectAsync("ios", Iphone);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost() };
            await tela.OnShownAsync();
            Assert.AreEqual(1, Count(calls, "stream.start"));
            Assert.AreEqual(0, Count(calls, "scrcpy.status") + Count(calls, "scrcpy.start"));
            Assert.AreEqual(ScreenMode.Frames, tela.Mode);
        }
    }

    [TestMethod]
    public async Task Scrcpy_exited_aparece_e_solta_a_janela()
    {
        const string mensagem = "O scrcpy fechou: o aparelho foi desconectado.";
        var (engine, session, _, home) = await ConnectAsync("android", Emulador);
        await using (engine)
        {
            var host = new FakeHost();
            var tela = new ScreenViewModel(session, home) { EmbedHost = host };
            await tela.OnShownAsync();
            await engine.NotifyAsync("scrcpy.exited", new { device_id = Emulador, message = mensagem });
            await EngineClientTests.WaitUntil(() => tela.HasStreamError);
            Assert.AreEqual(mensagem, tela.StreamError);
            Assert.IsFalse(tela.IsStreaming);
            Assert.AreEqual(1, host.Detached);
        }
    }

    [TestMethod]
    public async Task Sem_scrcpy_cai_para_as_capturas_com_aviso()
    {
        var (engine, session, calls, home) = await ConnectAsync("android", Emulador, scrcpyAvailable: false);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost() };
            await tela.OnShownAsync();
            Assert.AreEqual(ScreenViewModel.ScrcpyMissingNote, tela.ScrcpyNote);
            Assert.AreEqual(0, Count(calls, "scrcpy.start"));
            Assert.AreEqual(1, Count(calls, "stream.start"));
            Assert.AreEqual(ScreenMode.Frames, tela.Mode);
        }
    }

    [TestMethod]
    public async Task Controlar_com_o_mouse_reinicia_o_scrcpy_com_o_controle_trocado()
    {
        var (engine, session, calls, home) = await ConnectAsync("android", Emulador);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost() };
            await tela.OnShownAsync();
            await tela.SetControlAsync(true);
            Assert.AreEqual(1, Count(calls, "scrcpy.stop"));
            var starts = calls.Where(c => c.Method == "scrcpy.start").Select(c => c.Params.GetProperty("control").GetBoolean()).ToList();
            CollectionAssert.AreEqual(new[] { false, true }, starts);
            Assert.IsTrue(tela.IsEmbedded);
        }
    }

    [TestMethod]
    public async Task Janela_do_scrcpy_que_nao_aparece_vira_erro_e_para()
    {
        var (engine, session, calls, home) = await ConnectAsync("android", Emulador);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost { Result = false } };
            await tela.OnShownAsync();
            Assert.IsTrue(tela.HasError);
            Assert.IsFalse(tela.IsStreaming);
            Assert.AreEqual(1, Count(calls, "scrcpy.stop"));
            Assert.AreEqual(0, Count(calls, "stream.start"), "falha da janela não cai para capturas");
        }
    }

    [TestMethod]
    public async Task Lista_so_os_aparelhos_do_sistema_escolhido()
    {
        var (engine, session, _, home) = await ConnectAsync("android", Emulador);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home);
            Assert.AreEqual(ScreenViewModel.Android, tela.SelectedOs);
            CollectionAssert.AreEqual(new[] { "Pixel 8", "Galaxy" }, tela.Devices.Select(d => d.Target.Name).ToList());
            Assert.AreEqual($"Pixel 8 · {tela.Devices[0].Target.KindLabel}", tela.Devices[0].Label);
            Assert.AreEqual(Emulador, tela.SelectedDevice?.Target.Id, "começa no aparelho da sessão");
            Assert.IsNull(tela.EmptyOsLine);
        }
    }

    [TestMethod]
    public async Task Escolher_aparelho_troca_a_sessao_e_liga_a_vista_certa()
    {
        var (engine, session, calls, home) = await ConnectAsync("android", Emulador);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost() };
            await tela.OnShownAsync();
            var antes = calls.Count;
            await tela.SelectDeviceAsync(tela.Devices.Single(d => d.Target.Id == "R58M"));
            var depois = calls.Skip(antes).Select(c => c.Method).ToList();
            CollectionAssert.AreEqual(new[] { "scrcpy.stop", "session.select_device", "scrcpy.status", "scrcpy.start" }, depois);
            Assert.AreEqual("R58M", session.DeviceId, "o Início e a barra de status veem a troca");
        }
    }

    [TestMethod]
    public async Task Trocar_de_android_para_iphone_para_o_scrcpy_e_liga_o_stream()
    {
        var (engine, session, calls, home) = await ConnectAsync("android", Emulador);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost() };
            await tela.OnShownAsync();
            var antes = calls.Count;
            await tela.SetOsAsync(ScreenViewModel.Ios);
            var depois = calls.Skip(antes).Select(c => c.Method).ToList();
            CollectionAssert.AreEqual(new[] { "scrcpy.stop", "session.select_device", "stream.start" }, depois);
            Assert.AreEqual("ios", session.Platform);
            Assert.AreEqual(Iphone, session.DeviceId);
            Assert.AreEqual(ScreenMode.Frames, tela.Mode);
            Assert.AreEqual(Iphone, tela.SelectedDevice?.Target.Id);
        }
    }

    [TestMethod]
    public async Task Sistema_sem_aparelho_avisa_e_para_a_vista()
    {
        var soAndroid = new object[] { new { id = Emulador, name = "Pixel 8", platform = "android", kind = "emulator", running = true, connected = true } };
        var (engine, session, calls, home) = await ConnectAsync("android", Emulador, alvos: soAndroid);
        await using (engine)
        {
            var tela = new ScreenViewModel(session, home) { EmbedHost = new FakeHost() };
            await tela.OnShownAsync();
            await tela.SetOsAsync(ScreenViewModel.Ios);
            Assert.AreEqual("Nenhum iPhone conectado", tela.EmptyOsLine);
            Assert.IsEmpty(tela.Devices);
            Assert.IsFalse(tela.IsStreaming);
            Assert.AreEqual(1, Count(calls, "scrcpy.stop"));
            Assert.AreEqual(1, Count(calls, "session.select_device"), "só a escolha inicial");
            Assert.IsTrue(tela.NoDeviceForOs);
            Assert.AreEqual("Nenhum iPhone conectado", tela.DeviceLine, "não mostra o Android da sessão");
            Assert.IsFalse(tela.StartCommand.CanExecute(null), "Ligar desligado");
            Assert.IsFalse(tela.StopCommand.CanExecute(null), "Parar desligado");
            Assert.IsFalse(tela.IsAndroid, "Controlar com o mouse escondido");

            // Voltar para o Android religa o scrcpy do aparelho da sessão.
            await tela.SetOsAsync(ScreenViewModel.Android);
            Assert.IsNull(tela.EmptyOsLine);
            Assert.IsFalse(tela.NoDeviceForOs);
            Assert.IsTrue(tela.IsAndroid);
            Assert.IsTrue(tela.StopCommand.CanExecute(null));
            Assert.IsTrue(tela.IsStreaming);
            Assert.AreEqual(ScreenMode.Scrcpy, tela.Mode);
            Assert.AreEqual(2, Count(calls, "scrcpy.start"));
        }
    }
}
