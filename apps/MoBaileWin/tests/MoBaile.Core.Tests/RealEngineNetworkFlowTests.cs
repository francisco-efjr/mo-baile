using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.Tests;

/// <summary>
/// Rede HTTP e fluxos com o motor Python de verdade: os DTOs novos decodificam
/// o que o motor responde, e o Python do app tem o PyYAML (Maestro). Sem
/// Python na máquina, inconclusivo.
/// </summary>
[TestClass]
public sealed class RealEngineNetworkFlowTests
{
    [TestMethod]
    [Timeout(120_000, CooperativeCancellation = true)]
    public async Task Motor_real_responde_rede_e_fluxo_nos_dtos_do_windows()
    {
        EngineLaunch launch;
        try
        {
            launch = new EngineLocator().Locate(AppContext.BaseDirectory);
        }
        catch (EngineException exc) when (exc.Failure == EngineFailure.NotStarted)
        {
            Assert.Inconclusive(exc.Message);
            return;
        }

        var logs = Directory.CreateTempSubdirectory("mobaile-logs-");
        var env = new Dictionary<string, string>(launch.Environment) { ["MOBAILE_LOG_DIR"] = logs.FullName };
        var process = EngineProcess.Start(launch with { Environment = env });
        try
        {
            var client = process.Client;
            var hello = await client.HelloAsync(EngineLocator.ClientName).WaitAsync(TimeSpan.FromSeconds(60));
            foreach (var metodo in new[] { "proxy.start", "proxy.stop", "proxy.events", "proxy.clear", "proxy.diagnose", "netlog.start", "netlog.stop",
                "codegen.steps", "flow.run", "flow.stop", "flow.status", "flow.maestro_export", "flow.maestro_run" })
            {
                Assert.IsTrue(hello.Methods.ContainsKey(metodo), $"o motor não anuncia {metodo}, que o app do Windows usa");
            }

            var eventos = await client.CallAsync<ProxyEventList>("proxy.events", new Dictionary<string, object?> { ["limit"] = 1000 });
            Assert.AreEqual(0, eventos.Total);
            var diag = await client.CallAsync<TrafficDiagnosis>("proxy.diagnose");
            Assert.IsFalse(diag.ProxyRunning);
            Assert.IsTrue(diag.Causes.Any(c => c.Code == "proxy_stopped"));

            var passos = await client.CallAsync<RecordedStepList>("codegen.steps");
            Assert.IsEmpty(passos.Steps);
            var status = await client.CallAsync<FlowStatus>("flow.status");
            Assert.IsFalse(status.Running);
            var exportar = await Assert.ThrowsExactlyAsync<EngineException>(() =>
                client.CallAsync<MaestroExport>("flow.maestro_export", new Dictionary<string, object?> { ["save"] = true }));
            Assert.AreEqual("invalid_input", exportar.Code);

            // PyYAML no Python do motor: sem ele, o Maestro não lê o flow.
            var resumo = await client.CallAsync<MaestroFlowSummary>("flow.maestro_check", new Dictionary<string, object?>
            {
                ["yaml"] = "appId: br.app\nname: login\n---\n- launchApp\n- tapOn: Entrar\n",
            });
            Assert.IsTrue(resumo.Valid);
            Assert.AreEqual("br.app", resumo.AppId);
            Assert.HasCount(2, resumo.Steps);
        }
        finally
        {
            await process.StopAsync();
        }
    }
}
