using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>
/// Aba Execução com o motor Python de verdade, numa pasta de projeto e num
/// registro temporários: os DTOs do Windows decodificam project.* e run.*, e
/// o motor recusa rodar projeto não confiável. Sem Python, inconclusivo.
/// </summary>
[TestClass]
public sealed class RealEngineExecutionTests
{
    [TestMethod]
    [Timeout(120_000, CooperativeCancellation = true)]
    public async Task Motor_real_abre_le_recusa_sem_confianca_e_esquece_o_projeto()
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

        var raiz = Directory.CreateTempSubdirectory("mobaile-exec-");
        var projeto = Directory.CreateDirectory(Path.Combine(raiz.FullName, "app_behave"));
        await File.WriteAllTextAsync(Path.Combine(projeto.FullName, "main.py"),
            "from base import init, executar\n\n\ndef main():\n    init(config_local)\n    executar('login', 'entrar')\n\n\nif __name__ == '__main__':\n    main()\n");
        var env = new Dictionary<string, string>(launch.Environment)
        {
            ["MOBAILE_LOG_DIR"] = Directory.CreateDirectory(Path.Combine(raiz.FullName, "logs")).FullName,
            ["MOBAILE_DATA_DIR"] = Directory.CreateDirectory(Path.Combine(raiz.FullName, "dados")).FullName,
        };
        var process = EngineProcess.Start(launch with { Environment = env });
        try
        {
            var client = process.Client;
            var hello = await client.HelloAsync(EngineLocator.ClientName).WaitAsync(TimeSpan.FromSeconds(60));
            foreach (var metodo in new[] { "project.open", "project.list", "project.forget", "project.inspect", "project.doctor", "project.configure", "project.trust", "run.start", "run.stop", "run.status" })
            {
                Assert.IsTrue(hello.Methods.ContainsKey(metodo), $"o motor não anuncia {metodo}, que o app do Windows usa");
            }

            var aberto = await client.CallAsync<ExecProjectResult>("project.open", new Dictionary<string, object?> { ["path"] = projeto.FullName });
            Assert.IsNotNull(aberto.Project);
            Assert.AreEqual("app_behave", aberto.Project.Name);
            Assert.IsFalse(aberto.Project.Trusted);
            var id = aberto.Project.Id;

            var lista = await client.CallAsync<ExecProjectList>("project.list");
            Assert.AreEqual(id, lista.Projects.Single().Id);

            var leitura = await client.CallAsync<ExecInspection>("project.inspect", new Dictionary<string, object?> { ["project_id"] = id });
            Assert.AreEqual("main.py", leitura.Entry.File);
            Assert.IsTrue(leitura.Entry.Found);
            Assert.IsNotNull(ExecutionText.RunBlockReason(leitura, engineReady: true, busy: false), "sem config definida, o Rodar fica travado com motivo");

            // Interpretador manual e volta à detecção.
            var python = launch.Python;
            var manual = await client.CallAsync<ExecInspection>("project.configure", new Dictionary<string, object?> { ["project_id"] = id, ["interpreter"] = python });
            Assert.IsTrue(manual.Interpreter.IsManual);
            Assert.IsTrue(manual.Interpreter.Exists);
            var detectado = await client.CallAsync<ExecInspection>("project.configure", new Dictionary<string, object?> { ["project_id"] = id, ["interpreter"] = null });
            Assert.IsFalse(detectado.Interpreter.IsManual);

            var semConfianca = await Assert.ThrowsExactlyAsync<EngineException>(() =>
                client.CallAsync<ExecRunStarted>("run.start", new Dictionary<string, object?> { ["project_id"] = id, ["record_video"] = false }));
            Assert.AreEqual("project_not_trusted", semConfianca.Code);

            var status = await client.CallAsync<ExecRunStatus>("run.status");
            Assert.IsFalse(status.Running);
            var parada = await client.CallAsync<ExecRunStopped>("run.stop");
            Assert.IsFalse(parada.Running);

            var esquecido = await client.CallAsync<ExecForgotten>("project.forget", new Dictionary<string, object?> { ["project_id"] = id });
            Assert.IsTrue(esquecido.Removed);
            Assert.IsTrue(File.Exists(Path.Combine(projeto.FullName, "main.py")), "esquecer não toca a pasta do projeto");
            Assert.IsEmpty((await client.CallAsync<ExecProjectList>("project.list")).Projects);
        }
        finally
        {
            await process.StopAsync();
            try
            {
                raiz.Delete(recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
