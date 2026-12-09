using System.IO.Compression;
using System.Text.Json;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Ajustes (preferências guardadas), paleta de comandos e relato de problema no Windows.</summary>
[TestClass]
public sealed class SettingsPaletteBugReportTests
{
    // ------------------------------------------------------------- preferências

    [TestMethod]
    public void Preferencias_tem_o_padrao_do_mac_e_gravam_cada_mudanca()
    {
        var store = new MemorySettingsStore();
        var s = new AppSettings(store);
        Assert.AreEqual(ThemePreference.System, s.Theme);
        Assert.IsTrue(s.RecordVideo, "gravar vídeo vem ligado, como no Mac");
        Assert.IsFalse(s.FlowLaunchApp);
        Assert.IsFalse(s.ReduceMotion);
        Assert.AreEqual("auto", s.PerfPreference);
        Assert.IsFalse(s.WelcomeShown);

        var mudou = new List<string?>();
        s.PropertyChanged += (_, e) => mudou.Add(e.PropertyName);
        s.Theme = ThemePreference.Dark;
        s.Theme = ThemePreference.Dark;
        s.ReduceMotion = true;
        s.PerfPreference = "turbo";
        Assert.AreEqual(3, store.Saves, "valor igual não grava de novo");
        CollectionAssert.AreEqual(new[] { nameof(AppSettings.Theme), nameof(AppSettings.ReduceMotion), nameof(AppSettings.PerfPreference) }, mudou);
        Assert.AreEqual("escuro", store.Values[AppSettings.ThemeKey].GetString());
        Assert.AreEqual("auto", new AppSettings(store).PerfPreference, "valor desconhecido vira automático");

        var relida = new AppSettings(store);
        Assert.AreEqual(ThemePreference.Dark, relida.Theme);
        Assert.IsTrue(relida.ReduceMotion);

        relida.Reset();
        Assert.IsEmpty(store.Values);
        Assert.AreEqual(ThemePreference.System, relida.Theme);
    }

    [TestMethod]
    public void Arquivo_json_sobrevive_a_reabertura_e_arquivo_quebrado_vale_como_vazio()
    {
        var pasta = Directory.CreateTempSubdirectory("mobaile-settings-");
        try
        {
            var caminho = Path.Combine(pasta.FullName, "sub", "settings.json");
            var s = new AppSettings(new JsonFileSettingsStore(caminho));
            s.FlowLaunchApp = true;
            s.RememberCommand("go:home");
            s.RememberCommand("exec:run");
            s.RememberCommand("go:home");
            var relida = new AppSettings(new JsonFileSettingsStore(caminho));
            Assert.IsTrue(relida.FlowLaunchApp);
            CollectionAssert.AreEqual(new[] { "go:home", "exec:run" }, relida.RecentCommands.ToArray());

            File.WriteAllText(caminho, "{ quebrado");
            Assert.IsFalse(new AppSettings(new JsonFileSettingsStore(caminho)).FlowLaunchApp);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Ajustes_leem_motor_e_desempenho_e_mandam_a_preferencia()
    {
        var (engine, session, calls) = await HttpNetworkTests.ConnectAsync("android", null, (m, p) => m switch
        {
            "engine.info" => new
            {
                version = "3.33.1", platform = "android", adb_path = @"C:\sdk\adb.exe", adb_available = true, scrcpy_available = false,
                wda_url = "http://127.0.0.1:8100", proxy = new { host = "127.0.0.1", port = 8899, running = false }, log_path = @"C:\logs\engine.log",
            },
            "perf.status" => new { profile = "completo", reason = "sinais_normais", preference = "auto" },
            "perf.set_preference" => new { profile = p.GetProperty("preference").GetString(), reason = "manual", preference = p.GetProperty("preference").GetString() },
            _ => null,
        });
        await using var _s = session;
        await using var _e = engine;
        var store = new MemorySettingsStore();
        var vm = new SettingsViewModel(session, new AppSettings(store), new AppEnvironmentInfo { AppVersion = "3.33.1", PythonPath = @"C:\py\python.exe", AppLogFolder = @"C:\logs" });
        await vm.RefreshAsync();
        Assert.AreEqual("Em uso: Completo · máquina folgada", vm.PerfText);
        Assert.HasCount(3, vm.Tools);
        Assert.IsTrue(vm.Tools[0].Available);
        Assert.AreEqual("scrcpy: não encontrado. Sem scrcpy, a execução sai sem vídeo.", vm.Tools[1].AccessibleName);
        Assert.IsTrue(vm.Folders.Any(f => f.Label == "Log do motor" && f.Path == @"C:\logs"));
        StringAssert.Contains(vm.ConnectionText, "127.0.0.1:8899");

        vm.PerfIndex = 3;
        await EngineClientTests.WaitUntil(() => HttpNetworkTests.Count(calls, "perf.set_preference") == 1);
        await EngineClientTests.WaitUntil(() => vm.PerfText.StartsWith("Em uso: Leve", StringComparison.Ordinal));
        Assert.AreEqual("leve", store.Values[AppSettings.PerfPreferenceKey].GetString());

        vm.ThemeIndex = 1;
        Assert.AreEqual(ThemePreference.Light, vm.Settings.Theme);

        var diag = vm.DiagnosticsText();
        StringAssert.Contains(diag, "Mo baile 3.33.1 (Windows)");
        StringAssert.Contains(diag, "aparelho: nenhum");
    }

    // ------------------------------------------------------------- paleta

    private static List<PaletteCommand> Commands(List<string> ran, Func<bool>? stopAvailable = null) =>
    [
        new() { Id = "go:home", Title = "Início", Group = "Ir para", Execute = () => { ran.Add("home"); return Task.CompletedTask; } },
        new() { Id = "go:execution", Title = "Execução", Group = "Ir para", Keywords = "projeto main behave", Execute = () => { ran.Add("exec"); return Task.CompletedTask; } },
        new() { Id = "net:har", Title = "Exportar HAR…", Group = "Rede HTTP", Keywords = "salvar requisições", Execute = () => { ran.Add("har"); return Task.CompletedTask; } },
        new() { Id = "log:stop", Title = "Parar a captura de logs", Group = "Logs do aparelho", IsAvailable = stopAvailable ?? (() => false), Execute = () => { ran.Add("stop"); return Task.CompletedTask; } },
        new() { Id = "log:start", Title = "Iniciar a captura de logs", Group = "Logs do aparelho", Keywords = "logcat", Execute = () => { ran.Add("start"); return Task.CompletedTask; } },
    ];

    [TestMethod]
    public void Busca_aproximada_ignora_acento_e_prefere_comeco_de_palavra()
    {
        Assert.IsNotNull(FuzzyMatcher.Score("execucao", "Execução"));
        Assert.IsNotNull(FuzzyMatcher.Score("exhar", "Exportar HAR…"));
        Assert.IsNull(FuzzyMatcher.Score("xyz", "Exportar HAR…"));
        Assert.IsGreaterThan(FuzzyMatcher.Score("ini", "Logs: reiniciar")!.Value, FuzzyMatcher.Score("ini", "Iniciar a captura")!.Value, "começo de palavra vale mais");
    }

    [TestMethod]
    public async Task Paleta_acha_pelas_palavras_chave_pula_o_indisponivel_e_lembra_o_recente()
    {
        var ran = new List<string>();
        var settings = new AppSettings(new MemorySettingsStore());
        var vm = new CommandPaletteViewModel(Commands(ran), settings);
        Assert.HasCount(5, vm.Results);

        vm.Query = "logcat";
        Assert.AreEqual("Iniciar a captura de logs", vm.Selected!.Title);

        vm.Query = "captura";
        Assert.AreEqual("Iniciar a captura de logs", vm.Results[0].Title, "o disponível vem antes");
        Assert.IsFalse(vm.Results[1].Available);
        StringAssert.Contains(vm.Results[1].AccessibleName, "indisponível agora");
        Assert.IsFalse(await vm.ExecuteAsync(vm.Results[1]));
        vm.Move(1);
        vm.Move(1);
        Assert.AreEqual(0, vm.SelectedIndex, "↓ no último volta ao primeiro");
        vm.Move(-1);
        Assert.AreEqual(1, vm.SelectedIndex);

        vm.Query = "har";
        Assert.IsTrue(await vm.ExecuteSelectedAsync());
        CollectionAssert.AreEqual(new[] { "har" }, ran);

        vm.Query = "nada disso";
        Assert.IsTrue(vm.IsEmpty);
        Assert.AreEqual("Nenhum comando com esse nome.", vm.StatusText);
        Assert.IsFalse(await vm.ExecuteSelectedAsync());

        var nova = new CommandPaletteViewModel(Commands(ran), settings);
        Assert.AreEqual("Exportar HAR…", nova.Results[0].Title);
        StringAssert.StartsWith(nova.Results[0].Group, "Recente");
    }

    // ------------------------------------------------------------- relato

    [TestMethod]
    public void Mascara_tira_email_token_senha_jwt_cpf_e_chave()
    {
        var texto = "user=ana.silva@empresa.com.br Authorization: Bearer abcDEF123456789xyz senha=hunter2 "
            + "token\":\"s3cr3t\" jwt eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U "
            + "cpf 123.456.789-09 chave a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8 https://joao:pw123@hub.local/wd/hub";
        var m = LogMasker.Mask(texto);
        foreach (var vazado in new[] { "ana.silva@", "abcDEF123456789xyz", "hunter2", "s3cr3t", "eyJhbGci", "123.456.789-09", "a1b2c3d4e5f6", "pw123", "joao" })
        {
            Assert.DoesNotContain(vazado, m, $"vazou {vazado}: {m}");
        }

        StringAssert.Contains(m, "«email»");
        StringAssert.Contains(m, "hub.local/wd/hub");
        Assert.AreEqual("Feature: Login ok", LogMasker.Mask("Feature: Login ok"));
    }

    [TestMethod]
    public async Task Relato_valida_e_salva_zip_com_logs_mascarados_e_captura()
    {
        var pasta = Directory.CreateTempSubdirectory("mobaile-relato-");
        try
        {
            var logs = Directory.CreateDirectory(Path.Combine(pasta.FullName, "logs"));
            await File.WriteAllLinesAsync(Path.Combine(logs.FullName, "app.log"), Enumerable.Range(0, 400).Select(i => $"linha {i}").Append("erro com qa@empresa.com"));
            var (engine, session, _) = await HttpNetworkTests.ConnectAsync("android", "emulator-5554", (_, _) => null);
            await using var _s = session;
            await using var _e = engine;
            var env = new AppEnvironmentInfo { AppVersion = "3.33.1", DocumentsFolder = Path.Combine(pasta.FullName, "Mo baile"), AppLogFolder = logs.FullName };
            var vm = new BugReportViewModel(session, env) { Clock = () => new DateTimeOffset(2026, 12, 9, 14, 30, 5, TimeSpan.Zero) };

            Assert.IsFalse(vm.CanSave);
            Assert.AreEqual(string.Empty, vm.TitleError, "a janela não abre com erro");
            Assert.IsNull(await vm.SaveAsync());
            StringAssert.Contains(vm.HappenedError, "Conte o que aconteceu");
            StringAssert.Contains(vm.Error, "Informe um título");
            vm.Title = new string('a', 121);
            StringAssert.Contains(vm.TitleError, "121 caracteres");
            vm.Title = "A Rede HTTP fica vazia";
            vm.Happened = "Liguei o proxy e nada apareceu. Meu e-mail: eu@exemplo.com";
            vm.AreaIndex = 4;
            vm.IncludeScreenshot = true;
            vm.Screenshot = [0x89, 0x50, 0x4E, 0x47];
            Assert.IsTrue(vm.CanSave);

            var caminho = await vm.SaveAsync();
            Assert.IsNotNull(caminho);
            Assert.AreEqual(Path.Combine(env.ReportsFolder, "relato-20261209-143005.zip"), caminho);
            Assert.IsTrue(vm.IsSaved);
            using var zip = ZipFile.OpenRead(caminho);
            CollectionAssert.AreEquivalent(new[] { "relato.md", "ambiente.txt", "engine-log.txt", "app-log.txt", "janela.png" }, zip.Entries.Select(e => e.FullName).ToArray());
            string Ler(string nome)
            {
                using var r = new StreamReader(zip.GetEntry(nome)!.Open());
                return r.ReadToEnd();
            }

            var relato = Ler("relato.md");
            StringAssert.Contains(relato, "# A Rede HTTP fica vazia");
            StringAssert.Contains(relato, "### Área\nRede");
            StringAssert.Contains(relato, "Aparelho: emulator-5554 (Android)");
            StringAssert.Contains(relato, "Nada foi enviado pela rede");
            Assert.DoesNotContain("eu@exemplo.com", relato);
            var appLog = Ler("app-log.txt");
            Assert.DoesNotContain("linha 50\n", appLog, "só o fim do log");
            StringAssert.Contains(appLog, "linha 399");
            Assert.DoesNotContain("qa@empresa.com", appLog);
            StringAssert.Contains(Ler("ambiente.txt"), "Mo baile 3.33.1 (Windows)");

            vm.Reset();
            Assert.IsFalse(vm.IsSaved);
            Assert.AreEqual(string.Empty, vm.Title);
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Relato_sem_logs_nem_versao_leva_so_o_texto()
    {
        var pasta = Directory.CreateTempSubdirectory("mobaile-relato-");
        try
        {
            var (engine, session, _) = await HttpNetworkTests.ConnectAsync("ios", null, (_, _) => null);
            await using var _s = session;
            await using var _e = engine;
            var vm = new BugReportViewModel(session, new AppEnvironmentInfo { DocumentsFolder = pasta.FullName, AppLogFolder = pasta.FullName })
            {
                Title = "x",
                Happened = "y",
                IncludeLogs = false,
                IncludeVersion = false,
                IncludeDevice = false,
                IncludeScreenshot = true,
            };
            using var zip = ZipFile.OpenRead((await vm.SaveAsync())!);
            CollectionAssert.AreEquivalent(new[] { "relato.md", "ambiente.txt" }, zip.Entries.Select(e => e.FullName).ToArray(), "captura marcada mas não tirada não entra");
        }
        finally
        {
            pasta.Delete(recursive: true);
        }
    }
}
