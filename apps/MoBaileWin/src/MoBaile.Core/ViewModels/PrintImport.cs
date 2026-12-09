using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Retângulo em pixels da imagem que o OCR leu (origem no canto de cima, à esquerda).</summary>
public sealed record OcrBox(double X, double Y, double Width, double Height);

/// <summary>Uma linha lida pelo OCR, com a caixa de cada palavra.</summary>
public sealed record OcrTextLine(string Text, IReadOnlyList<OcrBox> Words);

/// <summary>O que o OCR leu num print; <see cref="Width"/> e <see cref="Height"/> são os pixels que ele viu.</summary>
public sealed record OcrPage(double Width, double Height, IReadOnlyList<OcrTextLine> Lines);

/// <summary>
/// OCR dos prints no próprio app (no Windows, o Windows.Media.Ocr). O motor recebe o
/// texto pronto em <c>ocr_lines</c> e não precisa do Vision do macOS.
/// </summary>
public interface IOcrService
{
    /// <summary>Nulo quando dá para ler; senão, o que fazer (instalar um idioma com OCR).</summary>
    string? UnavailableReason { get; }

    /// <summary>Idioma que o OCR vai usar, para mostrar.</summary>
    string? LanguageName { get; }

    Task<OcrPage> ReadAsync(string path, CancellationToken cancellationToken);
}

/// <summary>Os prints que o motor importa e a conversão do OCR para o <c>ocr_lines</c>.</summary>
public static class PrintOcr
{
    /// <summary>Iguais ao <c>IMAGE_SUFFIXES</c> do motor: print sem texto faz o motor recusar a importação.</summary>
    public static IReadOnlyList<string> ImageSuffixes { get; } = [".png", ".jpg", ".jpeg", ".heic", ".tiff"];

    /// <summary>Limites do motor (<c>MAX_PRINTS</c>, <c>MAX_OCR_LINES_PER_PRINT</c>, <c>MAX_OCR_TEXT</c>).</summary>
    public const int MaxPrints = 300;
    public const int MaxLinesPerPrint = 2000;
    public const int MaxText = 2000;

    /// <summary>As imagens da pasta como o motor as vê: só arquivos, sem os ocultos com ponto, em ordem.</summary>
    public static IReadOnlyList<string> ListImages(string folder) =>
        Directory.EnumerateFiles(folder)
            .Where(p => !Path.GetFileName(p).StartsWith('.')
                && ImageSuffixes.Contains(Path.GetExtension(p).ToLowerInvariant()))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Uma linha do <c>ocr_lines</c> por linha do OCR: a caixa é a união das palavras,
    /// dividida pelo tamanho da imagem (0 a 1, <c>y</c> do topo). O Windows não dá
    /// confiança por linha: vai 1.0.
    /// </summary>
    public static List<Dictionary<string, object>> Normalize(OcrPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var lines = new List<Dictionary<string, object>>();
        if (page.Width <= 0 || page.Height <= 0)
        {
            return lines;
        }

        foreach (var line in page.Lines)
        {
            var text = line.Text.Trim();
            if (text.Length == 0 || line.Words.Count == 0)
            {
                continue;
            }

            var left = line.Words.Min(w => w.X);
            var top = line.Words.Min(w => w.Y);
            var right = line.Words.Max(w => w.X + w.Width);
            var bottom = line.Words.Max(w => w.Y + w.Height);
            var x = Clamp(left / page.Width);
            var y = Clamp(top / page.Height);
            lines.Add(new Dictionary<string, object>
            {
                ["t"] = text.Length > MaxText ? text[..MaxText] : text,
                ["x"] = x,
                ["y"] = y,
                ["w"] = Math.Min(Clamp((right - left) / page.Width), 1 - x),
                ["h"] = Math.Min(Clamp((bottom - top) / page.Height), 1 - y),
                ["c"] = 1.0,
            });
            if (lines.Count == MaxLinesPerPrint)
            {
                break;
            }
        }

        return lines;
    }

    private static double Clamp(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
}

/// <summary>
/// Importar prints (RE-02) no Windows: lê cada print com o OCR do sistema e manda o
/// texto ao <c>report.import</c> em <c>ocr_lines</c>. O motor monta o rascunho da spec,
/// a revisão (dúvidas do OCR) e o checklist.
/// </summary>
public sealed class ReportImportViewModel : PageViewModel
{
    private IOcrService? _ocr;
    private string? _printsDir;
    private string _projeto = string.Empty;
    private string _platform = "android";
    private bool _isImporting;
    private string? _progressText;
    private double _progressValue;
    private ReportImportResult? _result;
    private CancellationTokenSource? _cts;

    public ReportImportViewModel(EngineSession session)
        : base(session)
    {
        ImportCommand = new AsyncRelayCommand(ImportAsync, () => CanImport);
        CancelCommand = new AsyncRelayCommand(CancelAsync, () => IsImporting);
        if (MirrorViewModel.IsIos(session.Platform))
        {
            _platform = "ios";
        }
    }

    /// <summary>Importou: o rascunho da spec, para o Relatório abrir.</summary>
    public event Action<ReportImportResult>? Imported;

    public IAsyncRelayCommand ImportCommand { get; }

    public IAsyncRelayCommand CancelCommand { get; }

    /// <summary>O OCR do app (no Windows, posto pela tela). Sem ele não há importação.</summary>
    public IOcrService? Ocr
    {
        get => _ocr;
        set
        {
            if (SetProperty(ref _ocr, value))
            {
                OnPropertyChanged(nameof(OcrUnavailable));
                OnPropertyChanged(nameof(HasOcrUnavailable));
                Refresh();
            }
        }
    }

    public string? OcrUnavailable => Ocr is null ? "O OCR não está disponível neste app." : Ocr.UnavailableReason;

    public bool HasOcrUnavailable => OcrUnavailable is not null;

    public string? PrintsDir
    {
        get => _printsDir;
        set
        {
            if (SetProperty(ref _printsDir, value))
            {
                if (string.IsNullOrWhiteSpace(Projeto) && value is not null)
                {
                    Projeto = PathText.FileName(value.TrimEnd('\\', '/'));
                }

                Refresh();
            }
        }
    }

    public string Projeto
    {
        get => _projeto;
        set => SetProperty(ref _projeto, value ?? string.Empty);
    }

    /// <summary><c>android</c> ou <c>ios</c>.</summary>
    public string Platform
    {
        get => _platform;
        set => SetProperty(ref _platform, value == "ios" ? "ios" : "android");
    }

    public bool IsImporting
    {
        get => _isImporting;
        private set
        {
            if (SetProperty(ref _isImporting, value))
            {
                Refresh();
            }
        }
    }

    public string? ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    /// <summary>0 a 100.</summary>
    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public ReportImportResult? Result
    {
        get => _result;
        private set
        {
            if (SetProperty(ref _result, value))
            {
                OnPropertyChanged(nameof(HasResult));
                OnPropertyChanged(nameof(ResultLine));
            }
        }
    }

    public bool HasResult => Result is not null;

    public string? ResultLine => Result is not { } r ? null
        : r.DoubtsTotal == 0 ? $"Rascunho com {r.Review.Count} cards, sem dúvidas do OCR · {PathText.FileName(r.SpecPath)}"
        : $"Rascunho com {r.Review.Count} cards e {r.DoubtsTotal} dúvidas para conferir · {PathText.FileName(r.SpecPath)}";

    /// <summary>Os cards com dúvida do OCR, para conferir antes de auditar.</summary>
    public ObservableCollection<ImportReviewItem> Doubts { get; } = [];

    /// <summary>Prints que o OCR não conseguiu abrir (foram como vazios).</summary>
    public ObservableCollection<string> Warnings { get; } = [];

    public bool CanImport => !IsImporting && !string.IsNullOrEmpty(PrintsDir) && Ocr is { UnavailableReason: null };

    private void Refresh()
    {
        OnPropertyChanged(nameof(CanImport));
        ImportCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    public async Task ImportAsync()
    {
        if (Ocr is not { UnavailableReason: null } ocr)
        {
            Error = OcrUnavailable;
            return;
        }

        if (PrintsDir is not { } folder)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsImporting = true;
        Result = null;
        Doubts.Clear();
        Warnings.Clear();
        ProgressValue = 0;
        try
        {
            await GuardAsync(async () =>
            {
                IReadOnlyList<string> images;
                try
                {
                    images = PrintOcr.ListImages(folder);
                }
                catch (Exception exc) when (exc is IOException or UnauthorizedAccessException)
                {
                    Error = $"Não deu para ler a pasta {folder}: {exc.Message}";
                    return;
                }

                if (images.Count == 0)
                {
                    Error = $"Nenhuma imagem em {folder}. Use os prints dos cards em PNG ou JPG.";
                    return;
                }

                if (images.Count > PrintOcr.MaxPrints)
                {
                    Error = $"{images.Count} imagens em {folder}; o limite é {PrintOcr.MaxPrints} prints por spec.";
                    return;
                }

                var ocrLines = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < images.Count; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var name = PathText.FileName(images[i]);
                    ProgressText = $"Lendo o print {i + 1} de {images.Count} · {name}";
                    ProgressValue = 90.0 * i / images.Count;
                    try
                    {
                        ocrLines[images[i]] = PrintOcr.Normalize(await ocr.ReadAsync(images[i], cts.Token).ConfigureAwait(true));
                    }
                    catch (Exception exc) when (exc is not OperationCanceledException)
                    {
                        // Sem texto o card sai vazio e a revisão aponta; não derruba os outros prints.
                        Warnings.Add($"{name}: {exc.Message}");
                        ocrLines[images[i]] = new List<object>();
                    }
                }

                ProgressText = "Montando o rascunho da spec…";
                ProgressValue = 92;
                var parameters = new Dictionary<string, object?>
                {
                    ["prints_dir"] = folder,
                    ["platform"] = Platform,
                    ["ocr_lines"] = ocrLines,
                };
                if (!string.IsNullOrWhiteSpace(Projeto))
                {
                    parameters["projeto"] = Projeto.Trim();
                }

                var result = await Session.CallAsync<ReportImportResult>("report.import", parameters, cts.Token).ConfigureAwait(true);
                Result = result;
                HomeViewModel.Replace(Doubts, result.Review.Where(r => r.Doubts.Count > 0).ToList());
                ProgressValue = 100;
                ProgressText = "Rascunho da spec gravado.";
                Imported?.Invoke(result);
            }).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Cancelar não é erro.
        }
        finally
        {
            _cts = null;
            IsImporting = false;
            if (cts.IsCancellationRequested)
            {
                ProgressText = "Importação cancelada. Nada foi gravado.";
                ProgressValue = 0;
            }
        }
    }

    private async Task CancelAsync()
    {
        if (_cts is { } cts)
        {
            await cts.CancelAsync().ConfigureAwait(true);
        }
    }
}
