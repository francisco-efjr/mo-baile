using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.Tests;

/// <summary>
/// Ponta a ponta com o motor Python de verdade, pelo mesmo caminho do app:
/// <see cref="EngineLocator"/> acha o <c>engine/src</c> do repositório,
/// <see cref="EngineProcess"/> sobe o processo sem janela, e o cliente faz o
/// handshake. No job do Windows do CI, é a prova de que o motor sobe lá.
/// Sem Python na máquina, o teste fica inconclusivo (não passa calado).
/// </summary>
[TestClass]
public sealed class RealEngineTests
{
    [TestMethod]
    [Timeout(120_000, CooperativeCancellation = true)]
    public async Task Motor_real_sobe_responde_e_desce_sem_sobrar_processo()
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
        var pid = process.ProcessId;
        try
        {
            var hello = await process.Client.HelloAsync(EngineLocator.ClientName).WaitAsync(TimeSpan.FromSeconds(60));
            Assert.AreEqual(File.ReadAllText(FindUp("VERSION")).Trim(), hello.EngineVersion);
            StringAssert.StartsWith(hello.LogPath, logs.FullName, StringComparison.Ordinal);

            var setup = await process.Client.CallAsync<SetupCheck>("setup.check");
            Assert.IsNotEmpty(setup.Groups);
            Assert.AreEqual(OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux", setup.System);

            // Acento ida e volta pelo stdio: no Windows o padrão seria cp1252.
            var erro = await Assert.ThrowsExactlyAsync<EngineException>(() =>
                process.Client.CallAsync("report.spec", new Dictionary<string, object?> { ["path"] = Path.Combine(logs.FullName, "não-existe-ção.json") }));
            Assert.AreEqual(EngineFailure.Domain, erro.Failure);
            StringAssert.Contains(erro.Message, "ção", StringComparison.Ordinal);
        }
        finally
        {
            await process.StopAsync();
        }

        Assert.IsTrue(process.HasExited, "StopAsync voltou sem o processo sair");
        Assert.IsFalse(IsAlive(pid), "o motor continuou de pé depois do StopAsync");
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string FindUp(string name)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, name)))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return Path.Combine(dir ?? throw new FileNotFoundException(name), name);
    }
}
