using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Paridade com o Mac: origem e exportação do Analytics; editor de card e de spec do Relatório.</summary>
[TestClass]
public sealed class AnalyticsReportParityTests
{
    internal const string Spec = @"C:\specs\app.json";

    private static object Card(int index, string evento = "login", object? param = null) => new
    {
        card_index = index, cards = 2, secao = "Entrada", titulo = $"Card {index + 1}", evento, print = $"p{index}.png",
        @params = new object[] { new { key = "screen_name", value = "home" }, new { key = "items", value = param ?? new[] { new { item_id = "1" } } } },
        variacoes = new object[] { new object[] { new { key = "method", value = "[google|email]" } } },
        obs = "nota", obs_por_fluxo = false, params_por_fluxo = Array.Empty<string>(),
    };

    private static object SpecSummary() => new
    {
        path = Spec, projeto = "App", plataforma = "android", cards = 2, variants = 3,
        fluxos = Array.Empty<object>(), sections = new[] { "Entrada" },
    };

    internal static async Task<(FakeEngine Engine, EngineSession Session, ConcurrentQueue<(string Method, JsonElement Params)> Calls)> ConnectAsync(
        string platform = "android", string device = "emulator-5554", Func<string, JsonElement, object?>? extra = null)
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
                "session.select_device" => new { platform, device_id = device },
                "analytics.ios_devices" => new
                {
                    available = true,
                    devices = new object[]
                    {
                        new { udid = "00008110-AAA", name = "iPhone do Edson", ios_version = "18.1", connection = "USB", problem = (string?)null },
                        new { udid = "00008110-BBB", name = "iPhone travado", ios_version = "17.0", connection = "USB", problem = (string?)"Desbloqueie o iPhone." },
                    },
                },
                "analytics.start" => new { running = true, source = "ios_device", device_id = device },
                "analytics.events" => new
                {
                    events = new object[]
                    {
                        new { id = 1, time = "10:00:00", timestamp = 1.0, platform = "android", tag = "FA", event_name = "login", @params = new { method = "google", value = 10 }, raw_log = "linha" },
                    },
                },
                "report.spec" => SpecSummary(),
                "report.cards" or "report.cards_update" => new
                {
                    path = Spec, projeto = "App", spec_error = (string?)"card 2: o evento não pode ficar vazio.", prints_dir = @"C:\specs\prints",
                    fluxos = Array.Empty<object>(), cards = new[] { Card(0), Card(1, evento: "") }, spec = SpecSummary(),
                },
                "report.card" => Card(p.GetProperty("card_index").GetInt32()),
                "report.card_update" => new { spec = SpecSummary(), card = Card(p.GetProperty("card_index").GetInt32(), evento: "login_ok") },
                "report.import" => new
                {
                    spec_path = Spec, review_path = @"C:\specs\app.revisao.md", checklist_path = @"C:\specs\app.checklist.md",
                    spec = (object?)null, spec_error = "card 2: o evento não pode ficar vazio.",
                    review = new object[]
                    {
                        new { print = @"C:\prints\a.png", @event = "login", doubts = Array.Empty<string>() },
                        new { print = @"C:\prints\b.jpg", @event = (string?)null, doubts = new[] { "Evento não lido" } },
                    },
                    doubts_total = 1,
                },
                "report.checklist_export" => new { path = @"C:\specs\app-checklist.html", name = "app-checklist.html", bytes = 900, total = 8, done = 3 },
                _ => new { },
            };
        });
        var session = new EngineSession(new FakeConnector(engine), InlineDispatcher.Instance);
        await session.StartAsync();
        await EngineClientTests.WaitUntil(() => session.IsReady);
        await session.SelectDeviceAsync(platform, device);
        return (engine, session, calls);
    }

    // ---- Analytics ----

    [TestMethod]
    public async Task Origem_no_iphone_lista_os_iphones_por_cabo_sem_simulador_e_vai_no_start()
    {
        var (engine, session, calls) = await ConnectAsync(platform: "ios", device: "00008110-AAA");
        await using (engine)
        {
            var analytics = new AnalyticsViewModel(session);
            await analytics.RefreshSourcesAsync();
            CollectionAssert.AreEqual(
                new[] { "auto", "00008110-AAA", "00008110-BBB" }, analytics.Sources.Select(s => s.Value).ToArray());
            Assert.IsFalse(analytics.Sources.Any(s => s.Label.Contains("imulador", StringComparison.Ordinal)), "no Windows não há simulador");
            Assert.IsFalse(analytics.Sources[2].Enabled, "iPhone com problema não pode ser escolhido");
            StringAssert.Contains(analytics.Sources[1].Label, "iPhone do Edson · iOS 18.1");

            analytics.SourceValue = "00008110-AAA";
            await analytics.StartCommand.ExecuteAsync(null);
            Assert.AreEqual("00008110-AAA", calls.Single(c => c.Method == "analytics.start").Params.GetProperty("ios_source").GetString());
        }
    }

    [TestMethod]
    public async Task Origem_no_android_nao_pede_iphones_e_nao_manda_ios_source()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var analytics = new AnalyticsViewModel(session);
            await analytics.RefreshSourcesAsync();
            CollectionAssert.AreEqual(new[] { "auto", "android" }, analytics.Sources.Select(s => s.Value).ToArray());
            Assert.IsFalse(calls.Any(c => c.Method == "analytics.ios_devices"));
            await analytics.StartCommand.ExecuteAsync(null);
            Assert.IsFalse(calls.Single(c => c.Method == "analytics.start").Params.TryGetProperty("ios_source", out _));
        }
    }

    [TestMethod]
    public async Task Iphone_sem_pymobiledevice_mostra_a_dica()
    {
        var (engine, session, _) = await ConnectAsync(platform: "ios", device: "00008110-AAA", extra: (m, _) =>
            m == "analytics.ios_devices" ? new { available = false, devices = Array.Empty<object>(), hint = "Instale o pymobiledevice3." } : null);
        await using (engine)
        {
            var analytics = new AnalyticsViewModel(session) { SourceValue = "00008110-AAA" };
            await analytics.RefreshSourcesAsync();
            Assert.AreEqual("Instale o pymobiledevice3.", analytics.IosHint);
            Assert.AreEqual("auto", analytics.SourceValue, "o iPhone que sumiu volta ao automático");
        }
    }

    [TestMethod]
    public async Task Copiar_tsv_na_ordem_de_chegada_e_exportar_json_como_o_mac()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var analytics = new AnalyticsViewModel(session);
            await engine.NotifyAsync("analytics.event", new { id = 1, time = "10:00:00", platform = "android", tag = "FA", event_name = "login", @params = new { method = "google" } });
            await engine.NotifyAsync("analytics.event", new { id = 2, time = "10:00:05", platform = "android", tag = "FA", event_name = "purchase", @params = new { value = 10, currency = "BRL\tX" } });
            await EngineClientTests.WaitUntil(() => analytics.Count == 2);

            var lines = analytics.BuildTsv().Split('\n');
            Assert.AreEqual("Hora\tPlataforma\tOrigem\tNome do Evento\tParâmetros Principais\tJSON dos Parâmetros", lines[0]);
            Assert.AreEqual("10:00:00\tANDROID\tFA\tlogin\tmethod: google\t{\"method\":\"google\"}", lines[1]);
            StringAssert.StartsWith(lines[2], "10:00:05\tANDROID\tFA\tpurchase\tcurrency: BRL X, value: 10\t");
            Assert.AreEqual(6, lines[2].Split('\t').Length, "tab no valor não quebra a coluna");

            var json = await analytics.BuildExportJsonAsync();
            Assert.AreEqual(1_000_000, calls.Single(c => c.Method == "analytics.events").Params.GetProperty("limit").GetInt32());
            using var doc = JsonDocument.Parse(json!);
            var first = doc.RootElement[0];
            CollectionAssert.AreEqual(
                new[] { "event_name", "id", "params", "platform", "raw_log", "tag", "time_str" },
                first.EnumerateObject().Select(p => p.Name).ToArray(), "chaves do log_obtido.json, em ordem");
            Assert.AreEqual(10, first.GetProperty("params").GetProperty("value").GetInt32());
        }
    }

    // ---- Relatório: regras de valor e o card ----

    [TestMethod]
    public void Regras_de_valor_iguais_ao_mac()
    {
        Assert.AreEqual(7, ReportValueRules.Rules.Count);
        Assert.AreEqual("[opção1|opção2]", ReportValueRules.Rules[3].Apply(string.Empty));
        Assert.AreEqual("[avulso|opção2]", ReportValueRules.Rules[3].Apply("avulso"));
        Assert.AreEqual("re:abc", ReportValueRules.Rules[4].Apply("abc"));
        Assert.AreEqual("re:abc", ReportValueRules.Rules[4].Apply("re:abc"));
        Assert.AreEqual("app:{fluxo}", ReportValueRules.Rules[5].Apply("app:"));
        Assert.AreEqual(("[numro]", (string?)"[numero]"), ReportValueRules.UnknownToken("[numro]"));
        Assert.AreEqual(("[xyz]", (string?)null), ReportValueRules.UnknownToken("valor [xyz]"));
        Assert.IsNull(ReportValueRules.UnknownToken("[preenchido]"));
        Assert.IsNull(ReportValueRules.UnknownToken("re:[abc]"), "colchete de expressão regular não é regra");
        Assert.AreEqual(3, ReportValueRules.Distance("kitten", "sitting"));
    }

    [TestMethod]
    public void Card_aponta_problemas_campo_a_campo_e_monta_o_rpc()
    {
        var card = new CardDraft(EngineJson.Deserialize<ReportCardPayload>(JsonSerializer.SerializeToElement(Card(0), new JsonSerializerOptions())));
        Assert.IsFalse(card.HasProblems);
        Assert.IsTrue(card.Params[1].IsJson, "items vira JSON para editar");
        Assert.AreEqual("[google|email]", card.Variacoes[0].Fields[0].Value);
        var original = card.Signature;

        var extra = card.AddParam();
        Assert.IsFalse(card.HasProblems, "linha em branco não é problema");
        extra.Key = "screen_name";
        extra.Value = "outra";
        Assert.IsTrue(extra.HasKeyIssue);
        StringAssert.Contains(card.ProblemsText, "params: O parâmetro screen_name aparece duas vezes.");
        extra.Key = "valor";
        extra.Value = "[numro]";
        Assert.IsFalse(card.HasProblems, "regra desconhecida só avisa");
        Assert.AreEqual("[numro] não é uma regra. Quis dizer [numero]?", extra.ValueIssue);
        card.Params[1].Value = "[{quebrado";
        Assert.IsTrue(card.Params[1].ValueBlocking);
        Assert.ThrowsExactly<InvalidOperationException>(() => card.ToRpc());
        card.Params[1].Value = "[{\"item_id\":\"2\"}]";
        card.Evento = " ";
        StringAssert.Contains(card.ProblemsText, "O evento não pode ficar vazio.");
        card.Evento = "login";
        Assert.AreNotEqual(original, card.Signature);

        card.AddParam(); // em branco: sai do RPC
        var rpc = JsonSerializer.SerializeToElement(card.ToRpc());
        Assert.AreEqual(3, rpc.GetProperty("params").GetArrayLength());
        Assert.AreEqual(JsonValueKind.Array, rpc.GetProperty("params")[1].GetProperty("value").ValueKind, "JSON vai como JSON");
        Assert.AreEqual("[numro]", rpc.GetProperty("params")[2].GetProperty("value").GetString());
        Assert.AreEqual("nota", rpc.GetProperty("obs").GetString());
    }

    [TestMethod]
    public async Task Editor_de_spec_grava_so_os_cards_alterados_e_reaudita()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var report = new ReportViewModel(session);
            await report.OpenSpecAsync(Spec);
            var editor = report.Editor;
            Assert.AreEqual(2, editor.Cards.Count);
            Assert.IsTrue(editor.HasSpecError);
            Assert.AreEqual(1, editor.InvalidCardIndex, "o card que o motor aponta");
            Assert.AreSame(editor.Cards[1], editor.Selected, "abre no card inválido");
            Assert.AreEqual(@"C:\specs\prints\p1.png", editor.SelectedPrintPath);
            Assert.IsFalse(editor.IsDirty);

            editor.Cards[0].Titulo = "Novo título";
            Assert.IsTrue(editor.IsDirty);
            Assert.IsTrue(editor.CanSave);
            editor.Cards[1].Secao = "Outra"; // card inválido mexido: agora barra o Salvar
            Assert.IsFalse(editor.CanSave);
            editor.Cards[1].Evento = "logout";
            Assert.IsTrue(editor.CanSave);
            Assert.AreEqual("2 cards alterados.", editor.DirtyLine);

            editor.Search = "logout";
            Assert.AreEqual(1, editor.FilteredCards.Count);

            await editor.SaveCommand.ExecuteAsync(null);
            var cards = calls.Single(c => c.Method == "report.cards_update").Params.GetProperty("cards");
            Assert.AreEqual(2, cards.GetArrayLength());
            Assert.AreEqual("Novo título", cards[0].GetProperty("card").GetProperty("titulo").GetString());
            Assert.AreEqual("2 cards gravados na spec.", editor.Notice);
            Assert.IsFalse(editor.IsDirty, "relido do disco");
        }
    }

    [TestMethod]
    public async Task Inspector_do_card_abre_pelo_resultado_grava_e_atualiza_a_spec()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var report = new ReportViewModel(session);
            await report.OpenSpecAsync(Spec);
            var inspector = report.Inspector;
            await inspector.OpenAsync(Spec, 0);
            Assert.IsTrue(inspector.IsOpen);
            Assert.IsFalse(inspector.CanSave);
            inspector.Card!.Evento = "login_ok";
            Assert.IsTrue(inspector.CanSave);
            await inspector.SaveCommand.ExecuteAsync(null);
            var update = calls.Single(c => c.Method == "report.card_update").Params;
            Assert.AreEqual(0, update.GetProperty("card_index").GetInt32());
            Assert.AreEqual("login_ok", update.GetProperty("card").GetProperty("evento").GetString());
            Assert.IsFalse(inspector.IsDirty);
            Assert.AreEqual("login_ok", inspector.Card!.Evento);
        }
    }

    [TestMethod]
    public async Task Checklist_exporta_da_spec_aberta()
    {
        var (engine, session, calls) = await ConnectAsync();
        await using (engine)
        {
            var report = new ReportViewModel(session);
            Assert.IsFalse(report.ExportChecklistCommand.CanExecute(null), "sem spec aberta");
            await report.OpenSpecAsync(Spec);
            await report.ExportChecklistCommand.ExecuteAsync(null);
            Assert.AreEqual(Spec, calls.Single(c => c.Method == "report.checklist_export").Params.GetProperty("spec_path").GetString());
            Assert.AreEqual("Checklist: 3 de 8 conferidos · app-checklist.html", report.ChecklistLine);
        }
    }
}
