using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Tela do aparelho: só mostra a tela, Android e iPhone, sem WDA.</summary>
[TestClass]
public sealed class ScreenViewModelTests
{
    private const string Iphone = "00008110-001A2B3C4D5E6F70";

    private static async Task<(FakeEngine Engine, EngineSession Session, ConcurrentQueue<(string Method, JsonElement Params)> Calls)> ConnectAsync(
        string platform, string deviceId, string? source = null)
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
                "session.select_device" => new { platform, device_id = deviceId },
                "stream.start" => new { fps = 15, max_width = 1280, format = "jpeg", source },
                _ => new { },
            };
        });
        var session = new EngineSession(new FakeConnector(engine), InlineDispatcher.Instance);
        await session.StartAsync();
        await EngineClientTests.WaitUntil(() => session.IsReady);
        await session.SelectDeviceAsync(platform, deviceId);
        return (engine, session, calls);
    }

    private static object Frame(string deviceId, double fps = 14.5) => new
    {
        format = "jpeg",
        image_base64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
        width = 640,
        height = 1386,
        source_width = 1170,
        source_height = 2532,
        device_id = deviceId,
        fps,
    };

    [TestMethod]
    public async Task Iphone_liga_a_tela_sem_chamar_o_wda()
    {
        var (engine, session, calls) = await ConnectAsync("ios", Iphone, source: ScreenViewModel.ScreenshotSource);
        await using (engine)
        {
            var tela = new ScreenViewModel(session);
            await tela.OnShownAsync();
            Assert.IsFalse(tela.HasError, tela.Error);
            Assert.IsTrue(tela.IsStreaming);
            Assert.IsFalse(calls.Any(c => c.Method.StartsWith("wda.", StringComparison.Ordinal)), "a Tela do aparelho nunca chama o WDA");
            var start = calls.Single(c => c.Method == "stream.start").Params;
            Assert.AreEqual(15, start.GetProperty("fps").GetInt32());
            Assert.AreEqual(1280, start.GetProperty("max_width").GetInt32());
            Assert.AreEqual(ScreenViewModel.ScreenshotCaption, tela.SourceCaption);
            StringAssert.StartsWith(tela.DeviceLine, "iPhone · ", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Android_desenha_so_os_quadros_do_aparelho_escolhido_e_mostra_o_fps()
    {
        var (engine, session, _) = await ConnectAsync("android", "emulator-5554");
        await using (engine)
        {
            var tela = new ScreenViewModel(session);
            var quadros = 0;
            tela.FrameReady += _ => Interlocked.Increment(ref quadros);
            await tela.StartCommand.ExecuteAsync(null);
            Assert.IsNull(tela.SourceCaption);
            await engine.NotifyAsync("stream.frame", Frame("outro-aparelho", fps: 3));
            await engine.NotifyAsync("stream.frame", Frame("emulator-5554"));
            await EngineClientTests.WaitUntil(() => Volatile.Read(ref quadros) >= 1);
            await Task.Delay(100);
            Assert.AreEqual(1, Volatile.Read(ref quadros), "quadro de outro aparelho não aparece");
            Assert.AreEqual("emulator-5554", tela.Frame?.DeviceId);
            Assert.AreEqual(14.5, tela.LiveFps);
            Assert.AreEqual("14,5 fps", tela.FpsLine);
        }
    }

    [TestMethod]
    public async Task Stream_error_aparece_como_o_motor_escreveu()
    {
        const string mensagem = "O iPhone bloqueou a tela. Desbloqueie para a imagem voltar.";
        var (engine, session, _) = await ConnectAsync("ios", Iphone);
        await using (engine)
        {
            var tela = new ScreenViewModel(session);
            await tela.OnShownAsync();
            await engine.NotifyAsync("stream.error", new { device_id = "outro-aparelho", message = "não é deste" });
            await engine.NotifyAsync("stream.error", new { device_id = Iphone, message = mensagem });
            await EngineClientTests.WaitUntil(() => tela.HasStreamError);
            Assert.AreEqual(mensagem, tela.StreamError);
        }
    }

    [TestMethod]
    public async Task Sair_da_tela_para_o_stream_e_sem_aparelho_nao_liga()
    {
        var (engine, session, calls) = await ConnectAsync("android", "emulator-5554");
        await using (engine)
        {
            var tela = new ScreenViewModel(session);
            await tela.OnShownAsync();
            await tela.OnHiddenAsync();
            Assert.IsFalse(tela.IsStreaming);
            Assert.AreEqual(1, calls.Count(c => c.Method == "stream.stop"));
            // Quadro que chega depois de parar não é desenhado.
            var quadros = 0;
            tela.FrameReady += _ => Interlocked.Increment(ref quadros);
            await engine.NotifyAsync("stream.frame", Frame("emulator-5554"));
            await Task.Delay(100);
            Assert.AreEqual(0, Volatile.Read(ref quadros));
        }

        var sem = new FakeEngine((m, _) => m == "engine.hello" ? FakeEngine.Hello() : new { });
        await using (sem)
        {
            var sessao = new EngineSession(new FakeConnector(sem), InlineDispatcher.Instance);
            await sessao.StartAsync();
            var tela = new ScreenViewModel(sessao);
            await tela.OnShownAsync();
            Assert.IsFalse(tela.IsStreaming);
            Assert.IsFalse(tela.HasError, "sem aparelho, a tela só espera");
            StringAssert.Contains(tela.DeviceLine, "Nenhum aparelho", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Espelho_para_o_stream_ao_sair_e_ignora_quadros_quando_parado()
    {
        var (engine, session, calls) = await ConnectAsync("android", "emulator-5554");
        await using (engine)
        {
            var espelho = new MirrorViewModel(session);
            var quadros = 0;
            espelho.FrameReady += _ => Interlocked.Increment(ref quadros);
            await engine.NotifyAsync("stream.frame", Frame("emulator-5554"));
            await Task.Delay(100);
            Assert.AreEqual(0, Volatile.Read(ref quadros), "quadro da Tela do aparelho não vai para o Espelho parado");
            await espelho.StartCommand.ExecuteAsync(null);
            await espelho.OnHiddenAsync();
            Assert.AreEqual(1, calls.Count(c => c.Method == "stream.stop"));
        }
    }
}
