using System.Text.Json;
using MoBaile.Core.ViewModels;

namespace MoBaile.Core.Tests;

/// <summary>Importar prints no Windows: OCR no app (falso aqui), <c>ocr_lines</c> para o <c>report.import</c>.</summary>
[TestClass]
public sealed class PrintImportTests
{
    private string _folder = null!;

    [TestInitialize]
    public void Setup()
    {
        _folder = Path.Combine(Path.GetTempPath(), $"mb-prints-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_folder);
        foreach (var name in new[] { "b.jpg", "A.PNG", "c.jpeg", "d.heic", "e.tiff", ".oculto.png", "notas.txt" })
        {
            File.WriteAllBytes(Path.Combine(_folder, name), [1]);
        }

        Directory.CreateDirectory(Path.Combine(_folder, "pasta.png"));
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_folder, recursive: true);

    private sealed class FakeOcr(Func<string, CancellationToken, Task<OcrPage>> read, string? unavailable = null) : IOcrService
    {
        public List<string> Read { get; } = [];

        public string? UnavailableReason => unavailable;

        public string? LanguageName => "Português (Brasil)";

        public Task<OcrPage> ReadAsync(string path, CancellationToken cancellationToken)
        {
            Read.Add(Path.GetFileName(path));
            return read(path, cancellationToken);
        }
    }

    private static OcrPage Page(string text) =>
        new(1000, 2000, [new OcrTextLine(text, [new OcrBox(100, 200, 50, 20), new OcrBox(160, 198, 40, 30)])]);

    [TestMethod]
    public void Caixa_e_a_uniao_das_palavras_sobre_o_tamanho_da_imagem()
    {
        var page = new OcrPage(1000, 2000,
        [
            new OcrTextLine("  login  ", [new OcrBox(100, 200, 50, 20), new OcrBox(160, 198, 40, 30)]),
            new OcrTextLine("   ", [new OcrBox(0, 0, 10, 10)]),
            new OcrTextLine("sem palavra", []),
            new OcrTextLine("fora", [new OcrBox(-10, 1990, 2000, 50)]),
        ]);
        var lines = PrintOcr.Normalize(page);
        Assert.HasCount(2, lines);
        Assert.AreEqual("login", lines[0]["t"]);
        Assert.AreEqual(0.1, (double)lines[0]["x"], 1e-9);
        Assert.AreEqual(0.099, (double)lines[0]["y"], 1e-9);
        Assert.AreEqual(0.1, (double)lines[0]["w"], 1e-9, "de 100 a 200 px");
        Assert.AreEqual(0.015, (double)lines[0]["h"], 1e-9, "de 198 a 228 px");
        Assert.AreEqual(1.0, lines[0]["c"]);
        foreach (var key in new[] { "x", "y", "w", "h" })
        {
            var v = (double)lines[1][key];
            Assert.IsTrue(v is >= 0 and <= 1, $"{key} fica entre 0 e 1");
        }

        Assert.IsLessThanOrEqualTo(1.0, (double)lines[1]["y"] + (double)lines[1]["h"]);
        Assert.IsEmpty(PrintOcr.Normalize(new OcrPage(0, 0, page.Lines)), "imagem sem tamanho não vira caixa");
    }

    [TestMethod]
    public void Lista_as_imagens_como_o_motor()
    {
        CollectionAssert.AreEqual(
            new[] { "A.PNG", "b.jpg", "c.jpeg", "d.heic", "e.tiff" },
            PrintOcr.ListImages(_folder).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public async Task Importa_com_ocr_lines_de_todos_os_prints_e_abre_o_rascunho()
    {
        var (engine, session, calls) = await AnalyticsReportParityTests.ConnectAsync(platform: "ios", device: "00008110-AAA");
        await using (engine)
        {
            var report = new ReportViewModel(session);
            var import = report.Import;
            Assert.AreEqual("ios", import.Platform, "segue a plataforma da sessão");
            Assert.IsFalse(import.CanImport, "sem OCR");
            var ocr = new FakeOcr((path, _) => path.EndsWith(".heic", StringComparison.Ordinal)
                ? throw new InvalidOperationException("formato sem decodificador")
                : Task.FromResult(Page(Path.GetFileNameWithoutExtension(path))));
            import.Ocr = ocr;
            import.PrintsDir = _folder;
            Assert.AreEqual(Path.GetFileName(_folder), import.Projeto, "projeto sugerido pelo nome da pasta");
            Assert.IsTrue(import.CanImport);

            await import.ImportCommand.ExecuteAsync(null);
            Assert.IsNull(import.Error);
            CollectionAssert.AreEqual(new[] { "A.PNG", "b.jpg", "c.jpeg", "d.heic", "e.tiff" }, ocr.Read.ToArray());
            var p = calls.Single(c => c.Method == "report.import").Params;
            Assert.AreEqual(_folder, p.GetProperty("prints_dir").GetString());
            Assert.AreEqual("ios", p.GetProperty("platform").GetString());
            Assert.AreEqual(Path.GetFileName(_folder), p.GetProperty("projeto").GetString());
            var sent = p.GetProperty("ocr_lines");
            Assert.AreEqual(5, sent.EnumerateObject().Count(), "todo print da pasta tem entrada");
            var a = sent.EnumerateObject().Single(e => e.Name.EndsWith("A.PNG", StringComparison.Ordinal)).Value[0];
            Assert.AreEqual("A", a.GetProperty("t").GetString());
            Assert.AreEqual(0.1, a.GetProperty("x").GetDouble(), 1e-9);
            Assert.AreEqual(1.0, a.GetProperty("c").GetDouble());
            var heic = sent.EnumerateObject().Single(e => e.Name.EndsWith("d.heic", StringComparison.Ordinal)).Value;
            Assert.AreEqual(JsonValueKind.Array, heic.ValueKind);
            Assert.AreEqual(0, heic.GetArrayLength(), "print ilegível vai vazio, sem derrubar os outros");
            Assert.HasCount(1, import.Warnings);

            Assert.AreEqual(100, import.ProgressValue);
            Assert.HasCount(1, import.Doubts, "só os cards com dúvida");
            StringAssert.Contains(import.ResultLine, "1 dúvidas");
            await EngineClientTests.WaitUntil(() => report.Editor.IsLoaded);
            Assert.AreEqual(AnalyticsReportParityTests.Spec, report.SpecPath, "o rascunho vira a spec aberta");
            Assert.IsTrue(report.ExportChecklistCommand.CanExecute(null));
        }
    }

    [TestMethod]
    public async Task Sem_idioma_de_ocr_explica_e_nao_importa()
    {
        var (engine, session, calls) = await AnalyticsReportParityTests.ConnectAsync();
        await using (engine)
        {
            var import = new ReportViewModel(session).Import;
            import.Ocr = new FakeOcr((_, _) => Task.FromResult(Page("x")), unavailable: "Instale um idioma com OCR.");
            import.PrintsDir = _folder;
            Assert.IsFalse(import.CanImport);
            Assert.AreEqual("Instale um idioma com OCR.", import.OcrUnavailable);
            await import.ImportAsync();
            Assert.AreEqual("Instale um idioma com OCR.", import.Error);
            Assert.IsFalse(calls.Any(c => c.Method == "report.import"));
        }
    }

    [TestMethod]
    public async Task Cancelar_no_meio_do_ocr_nao_chama_o_motor()
    {
        var (engine, session, calls) = await AnalyticsReportParityTests.ConnectAsync();
        await using (engine)
        {
            var import = new ReportViewModel(session).Import;
            import.Ocr = new FakeOcr(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Page("x");
            });
            import.PrintsDir = _folder;
            var running = import.ImportAsync();
            await EngineClientTests.WaitUntil(() => import.IsImporting && import.ProgressText?.StartsWith("Lendo o print 1 de 5", StringComparison.Ordinal) == true);
            Assert.IsTrue(import.CancelCommand.CanExecute(null));
            await import.CancelCommand.ExecuteAsync(null);
            await running;
            Assert.IsFalse(import.IsImporting);
            Assert.AreEqual("Importação cancelada. Nada foi gravado.", import.ProgressText);
            Assert.IsNull(import.Error);
            Assert.IsFalse(calls.Any(c => c.Method == "report.import"));
        }
    }
}
