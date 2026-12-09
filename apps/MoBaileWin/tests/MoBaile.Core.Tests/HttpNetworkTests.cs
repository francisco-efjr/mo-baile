using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Rede HTTP no Windows: proxy (só Android), app em debug, lista, filtros, detalhe, cURL e HAR.</summary>
[TestClass]
public sealed class HttpNetworkTests
{
    internal static async Task<(FakeEngine Engine, EngineSession Session, ConcurrentQueue<(string Method, JsonElement Params)> Calls)> ConnectAsync(
        string platform, string? deviceId, Func<string, JsonElement, object?> handler)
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
        if (deviceId is not null)
        {
            await session.SelectDeviceAsync(platform, deviceId);
        }

        return (engine, session, calls);
    }

    internal static int Count(ConcurrentQueue<(string Method, JsonElement Params)> calls, string method) => calls.Count(c => c.Method == method);

    private static object Event(long id, string method = "GET", int status = 200, string host = "api.exemplo.com.br", string path = "/v1/x",
        string contentType = "application/json", string responseBody = "{\"ok\":true}", double durationMs = 120, string? error = null,
        string protocol = "HTTP/1.1", bool tunnel = false, string requestBody = "") => new
        {
            id,
            timestamp = 1757030000.5 + id,
            time = "14:32:10.123",
            method,
            url = $"https://{host}{path}",
            host,
            path,
            status_code = status,
            status_text = status == 200 ? "OK" : string.Empty,
            request_headers = new Dictionary<string, string> { ["Accept"] = "*/*", ["Authorization"] = "«redigido» (32 chars)" },
            request_body = requestBody,
            response_headers = new Dictionary<string, string> { ["Content-Type"] = contentType },
            response_body = responseBody,
            duration_ms = durationMs,
            protocol,
            is_tunnel = tunnel,
            error,
            request_bytes = 0,
            response_bytes = 0,
            body_truncated = false,
        };

    private static object? DefaultHandler(string method) => method switch
    {
        "proxy.start" => new { running = true, started = true, device_configured = true },
        "proxy.stop" => new { running = false },
        "netlog.start" => new { running = true, device_id = "emulator-5554", raw_log = (string?)null, source = "okhttp_logcat" },
        "netlog.stop" => new { running = false },
        "proxy.clear" => new { cleared = true },
        "proxy.events" => new { events = Array.Empty<object>(), total = 0 },
        "proxy.diagnose" => new
        {
            platform = "android", proxy_running = false, device_configured = (bool?)null, netlog_running = false,
            requests_total = 0, tunnels_total = 0, tunnels_failed = 0, tunnels_active = 0, last_event_age_s = (double?)null,
            causes = new[] { new { code = "proxy_stopped", title = "O proxy está desligado", detail = "Nenhuma captura ligada.", fix = "Clique em Configurar Proxy." } },
        },
        _ => new { },
    };

    [TestMethod]
    public async Task Proxy_liga_com_configure_device_e_desliga()
    {
        var (engine, session, calls) = await ConnectAsync("android", "emulator-5554", (m, _) => DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            Assert.IsTrue(rede.CanToggleProxy);
            Assert.AreEqual("Configurar proxy", rede.ProxyLabel);
            await rede.ToggleProxyCommand.ExecuteAsync(null);
            Assert.IsFalse(rede.HasError, rede.Error);
            Assert.IsTrue(rede.IsProxyRunning);
            Assert.AreEqual("Parar proxy", rede.ProxyLabel);
            Assert.IsTrue(calls.Single(c => c.Method == "proxy.start").Params.GetProperty("configure_device").GetBoolean());
            await rede.ToggleProxyCommand.ExecuteAsync(null);
            Assert.IsFalse(rede.IsProxyRunning);
            Assert.AreEqual(1, Count(calls, "proxy.stop"));
        }
    }

    [TestMethod]
    public async Task Proxy_que_o_aparelho_recusa_avisa()
    {
        var (engine, session, _) = await ConnectAsync("android", "emulator-5554", (m, _) =>
            m == "proxy.start" ? new { running = true, started = true, device_configured = false } : DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            await rede.ToggleProxyCommand.ExecuteAsync(null);
            Assert.IsTrue(rede.IsProxyRunning);
            Assert.IsTrue(rede.HasNotice);
            StringAssert.Contains(rede.Notice, "não aceitou", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Iphone_nao_liga_o_proxy_mas_le_o_app_em_debug_pelo_udid()
    {
        const string udid = "00008110-001A2B3C4D5E6F70";
        var (engine, session, calls) = await ConnectAsync("ios", udid, (m, _) =>
            m == "netlog.start" ? new { running = true, device_id = udid, raw_log = "C:\\logs\\cfnetwork.log", source = "cfnetwork" } : DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            Assert.IsTrue(rede.IsIos);
            Assert.IsFalse(rede.CanToggleProxy, "com iPhone o proxy fica desligado");
            Assert.IsFalse(rede.ToggleProxyCommand.CanExecute(null));
            StringAssert.Contains(HttpNetworkViewModel.IosProxyNote, "127.0.0.1", StringComparison.Ordinal);
            Assert.AreEqual("iPhone em debug", rede.NetlogLabel);
            Assert.IsTrue(rede.CanToggleNetlog);

            await rede.ToggleNetlogCommand.ExecuteAsync(null);
            Assert.IsFalse(rede.HasError, rede.Error);
            Assert.IsTrue(rede.IsNetlogRunning);
            Assert.AreEqual("Parar iPhone em debug", rede.NetlogLabel);
            Assert.AreEqual(udid, calls.Single(c => c.Method == "netlog.start").Params.GetProperty("udid").GetString());
            StringAssert.Contains(rede.Notice, "CFNETWORK_DIAGNOSTICS=3", StringComparison.Ordinal);
            Assert.AreEqual(0, Count(calls, "proxy.start"));

            await rede.ToggleNetlogCommand.ExecuteAsync(null);
            Assert.IsFalse(rede.IsNetlogRunning);
        }
    }

    [TestMethod]
    public async Task Android_le_o_app_em_debug_pelo_aparelho_da_sessao()
    {
        var (engine, session, calls) = await ConnectAsync("android", "emulator-5554", (m, _) => DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            Assert.AreEqual("App em debug", rede.NetlogLabel);
            await rede.ToggleNetlogCommand.ExecuteAsync(null);
            Assert.IsTrue(rede.IsNetlogRunning);
            Assert.AreEqual("emulator-5554", calls.Single(c => c.Method == "netlog.start").Params.GetProperty("device_id").GetString());
            StringAssert.Contains(rede.Notice, "logcat", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Android_sem_aparelho_nao_le_o_app_em_debug()
    {
        var (engine, session, _) = await ConnectAsync("android", null, (m, _) => DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            Assert.IsFalse(rede.CanToggleNetlog);
            Assert.IsFalse(rede.ToggleNetlogCommand.CanExecute(null));
        }
    }

    [TestMethod]
    public async Task Leitura_que_falha_mostra_o_erro_do_motor()
    {
        var (engine, session, _) = await ConnectAsync("android", "emulator-5554", (m, _) =>
            m == "netlog.start" ? throw new FakeError("device_not_found", "Selecione um aparelho Android.") : DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            await rede.ToggleNetlogCommand.ExecuteAsync(null);
            Assert.IsFalse(rede.IsNetlogRunning);
            Assert.AreEqual("Selecione um aparelho Android.", rede.Error);
        }
    }

    [TestMethod]
    public async Task Eventos_entram_no_topo_e_a_mesma_id_substitui()
    {
        var (engine, session, _) = await ConnectAsync("android", "emulator-5554", (m, _) => DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            await engine.NotifyAsync("proxy.event", Event(1, path: "/primeira"));
            await engine.NotifyAsync("proxy.event", Event(2, path: "/segunda"));
            await EngineClientTests.WaitUntil(() => rede.Rows.Count == 2);
            Assert.AreEqual("/segunda", rede.Rows[0].Path, "a mais nova fica em cima");

            rede.Selected = rede.Rows[1];
            await engine.NotifyAsync("proxy.event", Event(1, path: "/primeira", status: 500));
            await EngineClientTests.WaitUntil(() => { try { return rede.Selected?.Status == "500" && rede.Rows.ToArray().Any(r => r.Status == "500"); } catch (InvalidOperationException) { return false; } });
            Assert.AreEqual(2, rede.Count, "a mesma id não duplica");
            Assert.AreEqual("500", rede.Selected?.Status, "a seleção acompanha a linha nova");

            // Conexões do pcap do iPhone são da "Rede do iPhone".
            await engine.NotifyAsync("proxy.event", Event(3, method: "CONNECT", protocol: "pcap", tunnel: true));
            await engine.NotifyAsync("proxy.event", Event(4));
            await EngineClientTests.WaitUntil(() => rede.Rows.Count == 3);
            Assert.IsFalse(rede.Rows.Any(r => r.Id == 3));
            Assert.AreEqual("3 requisições", rede.CountLine);
        }
    }

    [TestMethod]
    public async Task Abrir_a_tela_le_o_historico_e_o_estado_sem_duplicar()
    {
        var (engine, session, calls) = await ConnectAsync("android", "emulator-5554", (m, _) => m switch
        {
            "proxy.events" => new { events = new[] { Event(1), Event(2) }, total = 2 },
            "proxy.diagnose" => new { proxy_running = true, netlog_running = true, requests_total = 2, causes = Array.Empty<object>() },
            _ => DefaultHandler(m),
        });
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            await engine.NotifyAsync("proxy.event", Event(2));
            await EngineClientTests.WaitUntil(() => rede.Count == 1);
            await rede.EnsureLoadedAsync();
            Assert.IsFalse(rede.HasError, rede.Error);
            Assert.AreEqual(2, rede.Count);
            Assert.IsTrue(rede.IsProxyRunning);
            Assert.IsTrue(rede.IsNetlogRunning);
            Assert.AreEqual(1000, calls.Single(c => c.Method == "proxy.events").Params.GetProperty("limit").GetInt32());
            await rede.EnsureLoadedAsync();
            Assert.AreEqual(1, Count(calls, "proxy.events"), "lê o histórico uma vez só");
        }
    }

    [TestMethod]
    public async Task Escopo_e_busca_com_tokens_filtram()
    {
        var (engine, session, _) = await ConnectAsync("android", "emulator-5554", (m, _) => DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            rede.Add(EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(1, path: "/simulação", method: "POST", status: 422))));
            rede.Add(EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(2, path: "/logo.png", contentType: "image/png", responseBody: "x"))));
            rede.Add(EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(3, path: "/lenta", durationMs: 2500))));
            rede.Add(EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(4, host: "cdn.outro.com", status: 0, error: "timeout", responseBody: ""))));

            rede.Scope = NetworkScope.Media;
            CollectionAssert.AreEqual(new long[] { 2 }, rede.Rows.Select(r => r.Id).ToArray());
            rede.Scope = NetworkScope.Errors;
            CollectionAssert.AreEquivalent(new long[] { 1, 4 }, rede.Rows.Select(r => r.Id).ToArray());
            rede.Scope = NetworkScope.Slow;
            CollectionAssert.AreEqual(new long[] { 3 }, rede.Rows.Select(r => r.Id).ToArray());
            rede.Scope = NetworkScope.Api;
            Assert.AreEqual(3, rede.Rows.Count);
            Assert.AreEqual("3 de 4 requisições", rede.CountLine);

            rede.Scope = NetworkScope.All;
            rede.Filter = "simulacao 422";
            CollectionAssert.AreEqual(new long[] { 1 }, rede.Rows.Select(r => r.Id).ToArray(), "sem acento casa com acento");
            rede.Filter = "status:4xx método:post";
            CollectionAssert.AreEqual(new long[] { 1 }, rede.Rows.Select(r => r.Id).ToArray());
            rede.Filter = "host:cdn";
            CollectionAssert.AreEqual(new long[] { 4 }, rede.Rows.Select(r => r.Id).ToArray());
            rede.Filter = "tipo:imagem";
            CollectionAssert.AreEqual(new long[] { 2 }, rede.Rows.Select(r => r.Id).ToArray());
            rede.Filter = "authorization";
            Assert.AreEqual(4, rede.Rows.Count, "a busca olha os headers");
            rede.Filter = "nada-disso";
            Assert.AreEqual(0, rede.Rows.Count);
            Assert.AreEqual("Nenhuma requisição corresponde ao filtro ou ao escopo.", rede.EmptyText);
        }
    }

    [TestMethod]
    public void Detalhe_da_requisicao_e_da_resposta()
    {
        var e = EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(7, method: "POST", requestBody: "{\"valor\":28.4,\"b\":[]}", responseBody: "{\"parcelas\":12}")));
        var row = new HttpRequestRow(e);
        Assert.AreEqual("Headers 2", row.RequestHeadersTab);
        Assert.AreEqual("Accept: */*\nAuthorization: «redigido» (32 chars)", row.RequestHeadersText);
        Assert.AreEqual("{\n  \"valor\": 28.4,\n  \"b\": []\n}", row.RequestBody, "o número fica como veio");
        Assert.AreEqual("200 · 120 ms", row.ResponseLine);
        Assert.AreEqual("{\n  \"parcelas\": 12\n}", row.ResponseBody);
        Assert.AreEqual("ok", row.StatusKind);
        Assert.AreEqual("POST api.exemplo.com.br/v1/x, status 200, 15 B, 120 ms", row.AccessibleName);

        var tunel = new HttpRequestRow(EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(8, method: "CONNECT", tunnel: true, responseBody: "", durationMs: 40))));
        Assert.IsTrue(tunel.IsTunnel);
        StringAssert.StartsWith(tunel.ResponseBody, "Túnel HTTPS estabelecido", StringComparison.Ordinal);
        Assert.AreEqual("HTTP/1.1 200 Connection Established\nDuration: 40 ms", tunel.ResponseBodyCopy);

        var falha = new HttpRequestRow(EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(9, status: 0, error: "timeout", responseBody: "", durationMs: 0))));
        Assert.IsTrue(falha.HasError);
        Assert.AreEqual("—", falha.Status);
        Assert.AreEqual("error", falha.StatusKind);
        Assert.AreEqual("Resposta sem corpo.", falha.ResponseBody);
        Assert.AreEqual("Requisição sem corpo.", falha.RequestBody);
    }

    [TestMethod]
    public void Curl_escapa_tudo_o_que_vem_do_app()
    {
        var e = new ProxyEvent
        {
            Method = "POST",
            Url = "https://api.x.com/a?b='c'",
            RequestHeaders = new Dictionary<string, string> { ["X-B"] = "it's", ["Accept"] = "*/*" },
            RequestBody = "{\"n\":\"o'k\"}",
        };
        Assert.AreEqual(
            "curl -X POST 'https://api.x.com/a?b='\\''c'\\''' \\\n  -H 'Accept: */*' \\\n  -H 'X-B: it'\\''s' \\\n  --data-raw '{\"n\":\"o'\\''k\"}'",
            HttpTraffic.Curl(e));
        Assert.AreEqual("curl -X 'GE T;rm' ''", HttpTraffic.Curl(new ProxyEvent { Method = "GE T;rm" }), "método estranho vai entre aspas");
    }

    [TestMethod]
    public void Json_invalido_ou_texto_fica_como_veio()
    {
        Assert.AreEqual("{nao é json", HttpTraffic.PrettyBody("{nao é json"));
        Assert.AreEqual("ola", HttpTraffic.PrettyBody("ola"));
        Assert.AreEqual("[\n  1,\n  {\n    \"a\": \"x,y:{z}\"\n  }\n]", HttpTraffic.PrettyBody("[1,{\"a\":\"x,y:{z}\"}]"));
    }

    [TestMethod]
    public async Task Exportar_har_grava_o_trafego_na_ordem_em_que_chegou()
    {
        var (engine, session, _) = await ConnectAsync("android", "emulator-5554", (m, _) => DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            var vazio = Path.Combine(Path.GetTempPath(), $"mobaile-vazio-{Guid.NewGuid():N}.har");
            Assert.IsFalse(await rede.ExportHarAsync(vazio));
            Assert.IsFalse(File.Exists(vazio));

            rede.Add(EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(1, method: "POST", requestBody: "{\"valor\":1000}", path: "/primeira"))));
            rede.Add(EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(2, path: "/segunda", status: 404, error: "x"))));
            var arquivo = Path.Combine(Path.GetTempPath(), $"mobaile-{Guid.NewGuid():N}.har");
            try
            {
                Assert.IsTrue(await rede.ExportHarAsync(arquivo));
                using var har = JsonDocument.Parse(await File.ReadAllTextAsync(arquivo));
                var log = har.RootElement.GetProperty("log");
                Assert.AreEqual("1.2", log.GetProperty("version").GetString());
                Assert.AreEqual("Mo baile", log.GetProperty("creator").GetProperty("name").GetString());
                var entradas = log.GetProperty("entries");
                Assert.AreEqual(2, entradas.GetArrayLength());
                var primeira = entradas[0];
                Assert.AreEqual("https://api.exemplo.com.br/primeira", primeira.GetProperty("request").GetProperty("url").GetString());
                Assert.AreEqual("POST", primeira.GetProperty("request").GetProperty("method").GetString());
                Assert.AreEqual("{\"valor\":1000}", primeira.GetProperty("request").GetProperty("postData").GetProperty("text").GetString());
                Assert.AreEqual(120, primeira.GetProperty("time").GetInt64());
                Assert.AreEqual("2025-09-04T23:53:21.500Z", primeira.GetProperty("startedDateTime").GetString());
                Assert.AreEqual(404, entradas[1].GetProperty("response").GetProperty("status").GetInt32());
                Assert.AreEqual("application/json", entradas[1].GetProperty("response").GetProperty("content").GetProperty("mimeType").GetString());
                StringAssert.Contains(rede.Notice, "HAR salvo", StringComparison.Ordinal);
            }
            finally
            {
                File.Delete(arquivo);
            }
        }
    }

    [TestMethod]
    public async Task Limpar_esvazia_a_lista_e_o_motor()
    {
        var (engine, session, calls) = await ConnectAsync("android", "emulator-5554", (m, _) => DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            Assert.IsFalse(rede.ClearCommand.CanExecute(null));
            rede.Add(EngineJson.Deserialize<ProxyEvent>(JsonSerializer.SerializeToElement(Event(1))));
            rede.Selected = rede.Rows[0];
            Assert.IsTrue(rede.ClearCommand.CanExecute(null));
            await rede.ClearCommand.ExecuteAsync(null);
            Assert.AreEqual(1, Count(calls, "proxy.clear"));
            Assert.AreEqual(0, rede.Count);
            Assert.IsNull(rede.Selected);
            StringAssert.StartsWith(rede.EmptyText, "O proxy está desligado", StringComparison.Ordinal);
        }
    }

    [TestMethod]
    public async Task Diagnostico_abre_com_as_causas_e_o_resumo()
    {
        var (engine, session, _) = await ConnectAsync("android", "emulator-5554", (m, _) => DefaultHandler(m));
        await using (engine)
        {
            var rede = new HttpNetworkViewModel(session);
            await rede.DiagnoseCommand.ExecuteAsync(null);
            Assert.IsTrue(rede.IsDiagnosisOpen);
            Assert.AreEqual(1, rede.DiagnosisCauses.Count);
            Assert.AreEqual("O proxy está desligado", rede.DiagnosisCauses[0].Title);
            Assert.AreEqual("proxy desligado · 0 requisições · 0 túneis", rede.DiagnosisSummary);
            Assert.IsFalse(rede.DiagnosisAllClear);
            rede.CloseDiagnosisCommand.Execute(null);
            Assert.IsFalse(rede.IsDiagnosisOpen);
        }

        Assert.AreEqual(
            "proxy ligado · aparelho sem proxy · app em debug ligado · 3 requisições · 5 túneis (2 com erro) · último há 12 s",
            HttpNetworkViewModel.Summarize(new TrafficDiagnosis
            {
                ProxyRunning = true, DeviceConfigured = false, NetlogRunning = true, RequestsTotal = 3, TunnelsTotal = 5, TunnelsFailed = 2, LastEventAgeS = 12.7,
            }));
    }

    [TestMethod]
    public void Contrato_das_fixtures_do_motor()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "engine_payloads.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var raiz = doc.RootElement;
        var evento = EngineJson.Deserialize<ProxyEvent>(raiz.GetProperty("notif_proxy.event").GetProperty("params"));
        Assert.AreEqual(7, evento.Id);
        Assert.AreEqual("POST", evento.Method);
        Assert.AreEqual(200, evento.StatusCode);
        Assert.AreEqual("application/json", evento.RequestHeaders["Content-Type"]);
        Assert.AreEqual(182.7, evento.DurationMs, 0.001);
        var diag = EngineJson.Deserialize<TrafficDiagnosis>(raiz.GetProperty("proxy.diagnose").GetProperty("result"));
        Assert.IsFalse(diag.ProxyRunning);
        Assert.IsNull(diag.DeviceConfigured);
        Assert.AreEqual("proxy_stopped", diag.Causes.Single().Code);
        var lista = EngineJson.Deserialize<ProxyEventList>(raiz.GetProperty("proxy.events").GetProperty("result"));
        Assert.IsTrue(lista.Total >= lista.Events.Count);
    }
}
