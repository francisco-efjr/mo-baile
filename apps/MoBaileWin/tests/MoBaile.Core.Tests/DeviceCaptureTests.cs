using System.Text.Json;
using MoBaile.Core.Dto;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Gravação de tela, escuta passiva e extras do Início (emulador, recentes).</summary>
[TestClass]
public sealed class DeviceCaptureTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"mb-capture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_dir, recursive: true);

    [TestMethod]
    public async Task Grava_a_tela_conta_o_tempo_e_leva_o_video_para_gravacoes()
    {
        var engineVideo = Path.Combine(_dir, "Movies", "mobaile-android-1.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(engineVideo)!);
        var (engine, session, calls) = await AnalyticsReportParityTests.ConnectAsync(extra: (m, _) => m switch
        {
            "recording.start" => new { recording = true, path = engineVideo, platform = "android", limit_s = 180 },
            "recording.stop" => Stop(engineVideo),
            _ => null,
        });
        await using (engine)
        {
            var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
            var rec = new ScreenRecordingViewModel(session, () => now) { RecordingsDir = Path.Combine(_dir, "Gravações") };
            Assert.IsTrue(rec.CanStart);
            await rec.StartCommand.ExecuteAsync(null);
            Assert.IsTrue(rec.IsRecording);
            Assert.IsFalse(rec.StartCommand.CanExecute(null));
            now = now.AddSeconds(65);
            rec.Tick();
            Assert.AreEqual("1:05 de 3:00", rec.ElapsedText);

            await rec.StopCommand.ExecuteAsync(null);
            Assert.IsFalse(rec.IsRecording);
            Assert.AreEqual(Path.Combine(_dir, "Gravações", "mobaile-android-1.mp4"), rec.SavedPath);
            Assert.IsTrue(File.Exists(rec.SavedPath));
            Assert.IsFalse(File.Exists(engineVideo), "movido, não copiado");
            StringAssert.Contains(rec.SavedLine, "0:12");
            Assert.AreEqual(Path.Combine(_dir, "Gravações"), rec.SavedFolder);
            Assert.AreEqual(1, calls.Count(c => c.Method == "recording.stop"));
        }

        static object Stop(string video)
        {
            File.WriteAllBytes(video, new byte[2048]);
            return new { recording = false, path = video, size_bytes = 2048, duration_s = 12.4 };
        }
    }

    [TestMethod]
    public async Task No_limite_do_android_para_sozinho_para_trazer_o_video()
    {
        var (engine, session, calls) = await AnalyticsReportParityTests.ConnectAsync(extra: (m, _) => m switch
        {
            "recording.start" => new { recording = true, path = "x.mp4", platform = "android", limit_s = 180 },
            "recording.stop" => new { recording = false, path = (string?)null, size_bytes = 0, duration_s = 0 },
            _ => null,
        });
        await using (engine)
        {
            var now = DateTimeOffset.UnixEpoch;
            var rec = new ScreenRecordingViewModel(session, () => now);
            await rec.StartAsync();
            now = now.AddSeconds(182);
            rec.Tick();
            await EngineClientTests.WaitUntil(() => !rec.IsRecording);
            Assert.AreEqual(1, calls.Count(c => c.Method == "recording.stop"));
        }
    }

    [TestMethod]
    public async Task No_iphone_gravar_e_escutar_nao_existem_e_dizem_por_que()
    {
        var (engine, session, calls) = await AnalyticsReportParityTests.ConnectAsync(platform: "ios", device: "00008110-AAA");
        await using (engine)
        {
            var rec = new ScreenRecordingViewModel(session);
            var passive = new PassiveListenViewModel(session, new PageObjectState());
            Assert.IsFalse(rec.CanStart);
            StringAssert.Contains(rec.UnavailableReason, "simctl");
            Assert.IsFalse(passive.CanStart);
            StringAssert.Contains(passive.UnavailableReason, "iPhone");
            await rec.StartAsync();
            await passive.StartAsync();
            Assert.IsFalse(calls.Any(c => c.Method is "recording.start" or "passive.start"));
        }
    }

    [TestMethod]
    public async Task Escuta_passiva_poe_o_toque_no_page_object()
    {
        var (engine, session, calls) = await AnalyticsReportParityTests.ConnectAsync(extra: (m, _) => m switch
        {
            "passive.start" => new { listening = true, platform = "android", screen = new[] { 1080, 2400 } },
            "passive.stop" => new { listening = false },
            _ => null,
        });
        await using (engine)
        {
            var pageObjects = new PageObjectState();
            var passive = new PassiveListenViewModel(session, pageObjects);
            await passive.StartCommand.ExecuteAsync(null);
            Assert.IsTrue(passive.IsListening);
            StringAssert.Contains(passive.Status, "1080×2400");

            await engine.NotifyAsync("passive.step", new
            {
                var_name = "btn_entrar", object_code = "BTN_ENTRAR = (By.ID, \"entrar\")", action_code = "def tocar_entrar(self): ...",
                step_count = 1, step_num = 1, strategy = "id",
            });
            await EngineClientTests.WaitUntil(() => passive.Steps == 1);
            StringAssert.Contains(pageObjects.LocatorsCode, "BTN_ENTRAR");
            StringAssert.Contains(passive.Status, "btn_entrar");

            await engine.NotifyAsync("passive.text", new { field = "senha", text = "segredo123" });
            await EngineClientTests.WaitUntil(() => passive.Status?.Contains("Texto", StringComparison.Ordinal) == true);
            Assert.IsFalse(passive.Status!.Contains("segredo123", StringComparison.Ordinal), "texto digitado não aparece");

            await engine.NotifyAsync("passive.skipped", new { x = 10, y = 20, reason = "sem hierarquia carregada" });
            await EngineClientTests.WaitUntil(() => passive.Status?.EndsWith("sem hierarquia carregada", StringComparison.Ordinal) == true);

            await passive.StopCommand.ExecuteAsync(null);
            Assert.IsFalse(passive.IsListening);
            Assert.AreEqual("Escuta desligada · 1 passo gravado.", passive.Status);
            Assert.AreEqual(1, calls.Count(c => c.Method == "passive.stop"));
        }
    }

    [TestMethod]
    public async Task Inicio_liga_o_emulador_desligado_e_esquece_recente_que_sumiu()
    {
        var (engine, session, calls) = await AnalyticsReportParityTests.ConnectAsync(extra: (m, _) => m switch
        {
            "emulators.boot" => new { name = "Pixel_10", starting = true },
            "home.forget_recent" => new { removed = true },
            _ => null,
        });
        await using (engine)
        {
            var home = new HomeViewModel(session);
            var avd = new HomeTarget { Id = "Pixel_10", Name = "Pixel 10", Platform = "android", Kind = "emulator", Running = false };
            Assert.AreEqual("Iniciar emulador", HomeText.TargetAction(avd, booting: false));
            Assert.AreEqual("Emulador Android · desligado", HomeText.TargetDetail(avd));
            await home.UseTargetCommand.ExecuteAsync(avd);
            var boot = calls.Single(c => c.Method == "emulators.boot").Params;
            Assert.AreEqual("Pixel_10", boot.GetProperty("name").GetString());
            Assert.IsTrue(boot.GetProperty("progress_token").GetString()!.StartsWith("emulators.boot", StringComparison.Ordinal));
            Assert.IsFalse(calls.Any(c => c.Method == "session.select_device" && c.Params.GetProperty("device_id").GetString() == "Pixel_10"));
            StringAssert.Contains(home.BootStatus, "Pixel_10 iniciando");
            Assert.IsFalse(home.IsBooting);

            var gone = new RecentItem { Kind = "report", Title = "App", Path = Path.Combine(_dir, "sumiu.json") };
            home.Recent.Add(gone);
            Assert.IsFalse(await home.CheckRecentAsync(gone));
            Assert.AreEqual(gone.Path, calls.Single(c => c.Method == "home.forget_recent").Params.GetProperty("path").GetString());
            Assert.IsEmpty(home.Recent);
            var kept = new RecentItem { Kind = "report", Title = "Existe", Path = _dir };
            Assert.IsTrue(await home.CheckRecentAsync(kept));
        }
    }

    [TestMethod]
    public void Textos_do_inicio()
    {
        var phone = new HomeTarget { Id = "R58", Name = "Galaxy", Platform = "android", Kind = "physical", Running = true, Connected = true, Capabilities = new() { Tap = true } };
        Assert.AreEqual("Aparelho Android pelo cabo · conectado · tudo pronto", HomeText.TargetDetail(phone), "Android pelo cabo não é iPhone");
        Assert.AreEqual("Usar este aparelho", HomeText.TargetAction(phone, booting: true));
        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        Assert.AreEqual("agora há pouco", HomeText.RelativeDate(1_000_000 - 20, now));
        Assert.AreEqual("há 3 h", HomeText.RelativeDate(1_000_000 - (3 * 3600) - 5, now));
        Assert.AreEqual("ontem", HomeText.RelativeDate(1_000_000 - 90_000, now));
        Assert.AreEqual("report", HomeText.RecentPage("report"));
        Assert.AreEqual("Galaxy · Android pelo cabo", HomeText.CurrentDevice("R58", "android", [phone]));
    }
}
