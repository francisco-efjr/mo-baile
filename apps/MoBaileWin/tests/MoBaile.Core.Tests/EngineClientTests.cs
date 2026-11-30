using System.Text.Json;
using MoBaile.Core.Engine;

namespace MoBaile.Core.Tests;

[TestClass]
public sealed class EngineClientTests
{
    private static async Task<T> Within<T>(Task<T> task, int seconds = 10) => await task.WaitAsync(TimeSpan.FromSeconds(seconds));

    [TestMethod]
    public async Task Hello_adota_a_tabela_de_prazos_do_motor()
    {
        await using var engine = new FakeEngine((m, _) => m == "engine.hello" ? FakeEngine.Hello(timeout: 42) : new { });
        var hello = await Within(engine.Client.HelloAsync("teste"));
        Assert.AreEqual("9.9.9", hello.EngineVersion);
        Assert.AreEqual(TimeSpan.FromSeconds(42), engine.Client.TimeoutFor("lento.metodo"));
        Assert.AreEqual(EngineClient.DefaultTimeout, engine.Client.TimeoutFor("desconhecido"));
        var enviado = JsonDocument.Parse(engine.Received.First()).RootElement;
        Assert.AreEqual(EngineClient.ProtocolVersion, enviado.GetProperty("params").GetProperty("protocol_version").GetInt32());
    }

    [TestMethod]
    public async Task Hello_recusa_protocolo_diferente()
    {
        await using var engine = new FakeEngine((_, _) => FakeEngine.Hello(protocol: 99));
        var exc = await Assert.ThrowsExactlyAsync<EngineException>(() => engine.Client.HelloAsync("teste"));
        Assert.IsTrue(exc.IsIncompatibleProtocol);
    }

    [TestMethod]
    public async Task Erro_de_dominio_vira_excecao_com_o_codigo_estavel()
    {
        await using var engine = new FakeEngine((_, _) => throw new FakeError("invalid_input", "Coordenada x fora da faixa: -1"));
        var exc = await Assert.ThrowsExactlyAsync<EngineException>(() => engine.Client.CallAsync("input.tap"));
        Assert.AreEqual(EngineFailure.Domain, exc.Failure);
        Assert.AreEqual("invalid_input", exc.Code);
        Assert.AreEqual("Coordenada x fora da faixa: -1", exc.Message);
    }

    [TestMethod]
    public async Task Cancelamento_pelo_motor_nao_e_erro()
    {
        await using var engine = new FakeEngine((_, _) => throw new FakeError("request_cancelled", "cancelado", EngineClient.RequestCancelledCode));
        await Assert.ThrowsAsync<OperationCanceledException>(() => engine.Client.CallAsync("hierarchy.dump"));
    }

    [TestMethod]
    public async Task Prazo_estourado_avisa_o_motor_com_cancelRequest()
    {
        await using var engine = new FakeEngine((m, _) => m == "engine.hello" ? FakeEngine.Hello(timeout: 0.2) : null);
        await Within(engine.Client.HelloAsync("teste"));
        var exc = await Assert.ThrowsExactlyAsync<EngineException>(() => engine.Client.CallAsync("lento.metodo"));
        Assert.AreEqual(EngineFailure.Timeout, exc.Failure);
        await WaitUntil(() => engine.Received.Any(l => l.Contains("$/cancelRequest", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Quem_chamou_cancela_e_o_motor_recebe_cancelRequest()
    {
        await using var engine = new FakeEngine((_, _) => null);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAsync<OperationCanceledException>(() => engine.Client.CallAsync("hierarchy.dump", cancellationToken: cts.Token));
        await WaitUntil(() => engine.Received.Any(l => l.Contains("$/cancelRequest", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Motor_que_morre_falha_os_pendentes_e_avisa_uma_vez()
    {
        await using var engine = new FakeEngine((_, _) => null);
        var avisos = 0;
        engine.Client.Terminated += _ => Interlocked.Increment(ref avisos);
        var pendente = engine.Client.CallAsync("hierarchy.dump");
        await WaitUntil(() => !engine.Received.IsEmpty);
        engine.CloseOutput();
        var exc = await Assert.ThrowsExactlyAsync<EngineException>(() => pendente);
        Assert.AreEqual(EngineFailure.Terminated, exc.Failure);
        await WaitUntil(() => Volatile.Read(ref avisos) == 1);
        Assert.IsTrue(engine.Client.IsTerminated);
        var depois = await Assert.ThrowsExactlyAsync<EngineException>(() => engine.Client.CallAsync("engine.info"));
        Assert.AreEqual(EngineFailure.Terminated, depois.Failure);
    }

    [TestMethod]
    public async Task Notificacoes_chegam_na_ordem()
    {
        await using var engine = new FakeEngine();
        var recebidas = new List<string>();
        engine.Client.NotificationReceived += n =>
        {
            lock (recebidas)
            {
                recebidas.Add(n.Params.GetProperty("n").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        };
        for (var i = 0; i < 50; i++)
        {
            await engine.NotifyAsync("analytics.event", new { n = i });
        }

        await WaitUntil(() =>
        {
            lock (recebidas)
            {
                return recebidas.Count == 50;
            }
        });
        CollectionAssert.AreEqual(Enumerable.Range(0, 50).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList(), recebidas);
    }

    [TestMethod]
    public async Task Mensagem_sai_em_uma_linha_com_LF_e_acento_legivel()
    {
        await using var engine = new FakeEngine((_, p) => new { eco = p.GetProperty("text").GetString() });
        var resultado = await Within(engine.Client.CallAsync("input.text", new Dictionary<string, object?> { ["text"] = "ação \"aspas\"\nlinha" }));
        Assert.AreEqual("ação \"aspas\"\nlinha", resultado.GetProperty("eco").GetString());
        var linha = engine.Received.Single();
        StringAssert.Contains(linha, "ação", StringComparison.Ordinal);
        Assert.IsFalse(linha.Contains('\r', StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Linha_que_nao_e_protocolo_nao_derruba_a_conexao()
    {
        await using var engine = new FakeEngine((_, _) => new { ok = true });
        engine.Client.Route("isto não é json");
        engine.Client.Route("[1,2,3]");
        var resultado = await Within(engine.Client.CallAsync("engine.info"));
        Assert.IsTrue(resultado.GetProperty("ok").GetBoolean());
    }

    [TestMethod]
    public async Task Chamadas_concorrentes_recebem_cada_uma_a_sua_resposta()
    {
        await using var engine = new FakeEngine((_, p) => new { n = p.GetProperty("n").GetInt32() });
        var chamadas = Enumerable.Range(0, 40)
            .Select(i => engine.Client.CallAsync("engine.info", new Dictionary<string, object?> { ["n"] = i }))
            .ToArray();
        var respostas = await Task.WhenAll(chamadas).WaitAsync(TimeSpan.FromSeconds(10));
        CollectionAssert.AreEqual(Enumerable.Range(0, 40).ToArray(), respostas.Select(r => r.GetProperty("n").GetInt32()).ToArray());
    }

    internal static async Task WaitUntil(Func<bool> condition, int seconds = 10)
    {
        var limite = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > limite)
            {
                Assert.Fail("A condição não aconteceu no prazo.");
            }

            await Task.Delay(20);
        }
    }
}
