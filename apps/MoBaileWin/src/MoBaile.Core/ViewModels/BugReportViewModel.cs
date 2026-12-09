using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Esconde o que não pode sair num relato: e-mail, token, senha, CPF, chave longa.</summary>
public static partial class LogMasker
{
    public static string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var t = JwtRegex().Replace(text, "«jwt»");
        t = BearerRegex().Replace(t, "$1 «token»");
        t = SecretAssignRegex().Replace(t, "$1$2«redigido»");
        t = UrlCredentialRegex().Replace(t, "$1«redigido»@");
        t = EmailRegex().Replace(t, "«email»");
        t = CpfRegex().Replace(t, "«cpf»");
        t = LongKeyRegex().Replace(t, "«chave»");
        return t;
    }

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}")]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"(?i)\b(bearer|basic|token)\s+[A-Za-z0-9._~+/=-]{8,}")]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"(?i)\b((?:access_?|refresh_?|api_?|auth_?|x-api-)?(?:token|senha|password|passwd|pwd|secret|segredo|api_?key|apikey|authorization|cookie|session_?id)""?)(\s*[:=]\s*""?)[^\s"",;&}]+")]
    private static partial Regex SecretAssignRegex();

    [GeneratedRegex(@"(?i)\b([a-z][a-z0-9+.-]*://)[^\s/@:]+:[^\s/@]+@")]
    private static partial Regex UrlCredentialRegex();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\b\d{3}\.\d{3}\.\d{3}-\d{2}\b")]
    private static partial Regex CpfRegex();

    [GeneratedRegex(@"\b(?=[A-Za-z0-9_-]*\d)(?=[A-Za-z0-9_-]*[A-Za-z])[A-Za-z0-9_-]{32,}\b")]
    private static partial Regex LongKeyRegex();
}

/// <summary>Área do relato (as do Mac).</summary>
public sealed record ReportArea(string Id, string Label)
{
    public static IReadOnlyList<ReportArea> All { get; } =
    [
        new("home", "Início"), new("screen", "Tela do aparelho"), new("mirror", "Espelho e hierarquia"), new("pageObjects", "Page Objects"),
        new("network", "Rede"), new("analytics", "Analytics"), new("execution", "Execução"), new("report", "Relatório"),
        new("environment", "Ambiente"), new("help", "Ajuda"), new("other", "Outra ou não sei"),
    ];
}

/// <summary>
/// Relatar problema no Windows: o mesmo formulário do Mac, mas sem enviar
/// nada pela rede. Monta um .zip em Documentos\Mo baile\Relatos com o relato,
/// o ambiente, o fim dos logs (mascarados) e, se o dono quiser, a captura da janela.
/// </summary>
public sealed partial class BugReportViewModel : ObservableObject
{
    public const int MaxTitle = 120;
    public const int LogTailLines = 300;

    private readonly EngineSession _session;
    private readonly AppEnvironmentInfo _env;
    private string _title = string.Empty;
    private int _areaIndex = ReportArea.All.Count - 1;
    private string _didWhat = string.Empty;
    private string _expected = string.Empty;
    private string _happened = string.Empty;
    private bool _includeVersion = true;
    private bool _includeDevice = true;
    private bool _includeLogs = true;
    private bool _includeScreenshot;
    private string? _savedPath;
    private string? _error;
    private bool _titleTouched;
    private bool _happenedTouched;

    public BugReportViewModel(EngineSession session, AppEnvironmentInfo environment)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _env = environment ?? throw new ArgumentNullException(nameof(environment));
    }

    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    /// <summary>Captura da janela (PNG), feita pelo app antes de abrir o relato.</summary>
    public byte[]? Screenshot { get; set; }

    public bool HasScreenshot => Screenshot is { Length: > 0 };

    public string Title { get => _title; set { if (SetProperty(ref _title, value)) { _titleTouched = true; RaiseValidation(); } } }

    public int AreaIndex { get => _areaIndex; set => SetProperty(ref _areaIndex, value); }

    public string DidWhat { get => _didWhat; set => SetProperty(ref _didWhat, value); }

    public string Expected { get => _expected; set => SetProperty(ref _expected, value); }

    public string Happened { get => _happened; set { if (SetProperty(ref _happened, value)) { _happenedTouched = true; RaiseValidation(); } } }

    public bool IncludeVersion { get => _includeVersion; set => SetProperty(ref _includeVersion, value); }

    public bool IncludeDevice { get => _includeDevice; set => SetProperty(ref _includeDevice, value); }

    public bool IncludeLogs { get => _includeLogs; set => SetProperty(ref _includeLogs, value); }

    public bool IncludeScreenshot { get => _includeScreenshot; set => SetProperty(ref _includeScreenshot, value); }

    public static IReadOnlyList<ReportArea> Areas => ReportArea.All;

    public string? SavedPath { get => _savedPath; private set { if (SetProperty(ref _savedPath, value)) { OnPropertyChanged(nameof(IsSaved)); } } }

    public bool IsSaved => _savedPath is not null;

    public string? Error { get => _error; private set { if (SetProperty(ref _error, value)) { OnPropertyChanged(nameof(HasError)); } } }

    public bool HasError => !string.IsNullOrEmpty(_error);

    /// <summary>Erro do título, só depois de mexer nele ou de tentar salvar (a janela não abre gritando).</summary>
    public string TitleError => _titleTouched ? RawTitleError : string.Empty;

    public string HappenedError => _happenedTouched ? RawHappenedError : string.Empty;

    private string RawTitleError
    {
        get
        {
            var t = Title.Trim();
            return t.Length == 0 ? "Informe um título. Uma frase curta já ajuda."
                : t.Length > MaxTitle ? $"O título tem {t.Length} caracteres. O limite é {MaxTitle}. Encurte e deixe os detalhes na descrição."
                : string.Empty;
        }
    }

    private string RawHappenedError => Happened.Trim().Length == 0 ? "Conte o que aconteceu. Uma ou duas frases bastam." : string.Empty;

    public bool CanSave => RawTitleError.Length == 0 && RawHappenedError.Length == 0;

    public string TitleCount => $"{Title.Trim().Length}/{MaxTitle}";

    /// <summary>Linhas de ambiente marcadas (o que entra em ambiente.txt e no relato).</summary>
    public IReadOnlyList<string> EnvironmentLines()
    {
        var linhas = new List<string>();
        if (IncludeVersion)
        {
            linhas.Add($"Mo baile {_env.AppVersion} (Windows)");
            linhas.Add(_env.OsDescription);
            linhas.Add($"Motor {_session.EngineVersion ?? "fora do ar"} ({_session.Status})");
            if (_env.PythonPath is { } py)
            {
                linhas.Add($"Python do motor: {py}");
            }
        }

        if (IncludeDevice)
        {
            linhas.Add(_session.DeviceId is { } id
                ? $"Aparelho: {id} ({(_session.Platform == "ios" ? "iOS" : "Android")})"
                : $"Aparelho: nenhum escolhido ({(_session.Platform == "ios" ? "iOS" : "Android")})");
        }

        return linhas;
    }

    /// <summary>O relato em Markdown, o mesmo formato do Mac.</summary>
    public string Markdown()
    {
        static string Ou(string s) => s.Trim().Length == 0 ? "Não informado" : s.Trim();
        var partes = new List<string>
        {
            $"# {Title.Trim()}",
            $"### O que aconteceu\n{Ou(Happened)}",
            $"### O que eu fiz\n{Ou(DidWhat)}",
            $"### O que eu esperava\n{Ou(Expected)}",
            $"### Área\n{Areas[Math.Clamp(AreaIndex, 0, Areas.Count - 1)].Label}",
        };
        var ambiente = EnvironmentLines();
        if (ambiente.Count > 0)
        {
            partes.Add("### Informações do ambiente\n" + string.Join("\n", ambiente.Select(l => $"- {l}")));
        }

        var anexos = AttachmentNames();
        if (anexos.Count > 0)
        {
            partes.Add("### Anexos\n" + string.Join("\n", anexos.Select(a => $"- {a}")));
        }

        partes.Add("_Relato gerado pelo Mo baile no Windows. Nada foi enviado pela rede._");
        return LogMasker.Mask(string.Join("\n\n", partes));
    }

    private List<string> AttachmentNames()
    {
        var nomes = new List<string>();
        if (IncludeLogs)
        {
            nomes.Add("engine-log.txt");
            nomes.Add("app-log.txt");
        }

        if (IncludeScreenshot && HasScreenshot)
        {
            nomes.Add("janela.png");
        }

        return nomes;
    }

    /// <summary>Monta o .zip na pasta de relatos e devolve o caminho. Nada sai da máquina.</summary>
    public async Task<string?> SaveAsync()
    {
        Error = null;
        if (!CanSave)
        {
            _titleTouched = _happenedTouched = true;
            RaiseValidation();
            Error = string.Join(" ", new[] { TitleError, HappenedError }.Where(s => s.Length > 0));
            return null;
        }

        try
        {
            Directory.CreateDirectory(_env.ReportsFolder);
            var nome = $"relato-{Clock().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.zip";
            var caminho = Path.Combine(_env.ReportsFolder, nome);
            var engineLog = IncludeLogs ? await TailAsync(_session.LogPath).ConfigureAwait(true) : null;
            var appLog = IncludeLogs ? await TailAsync(Path.Combine(_env.AppLogFolder, "app.log")).ConfigureAwait(true) : null;
            await using (var arquivo = new FileStream(caminho, FileMode.CreateNew, FileAccess.Write))
            using (var zip = new ZipArchive(arquivo, ZipArchiveMode.Create))
            {
                Add(zip, "relato.md", Markdown());
                Add(zip, "ambiente.txt", LogMasker.Mask(string.Join("\n", EnvironmentLines())) + "\n");
                if (IncludeLogs)
                {
                    Add(zip, "engine-log.txt", LogMasker.Mask(engineLog ?? "(sem log do motor)"));
                    Add(zip, "app-log.txt", LogMasker.Mask(appLog ?? "(sem log do app)"));
                }

                if (IncludeScreenshot && Screenshot is { Length: > 0 } png)
                {
                    var entry = zip.CreateEntry("janela.png", CompressionLevel.NoCompression);
                    await using var s = entry.Open();
                    await s.WriteAsync(png).ConfigureAwait(true);
                }
            }

            SavedPath = caminho;
            return caminho;
        }
        catch (Exception exc) when (exc is IOException or UnauthorizedAccessException)
        {
            Error = $"Não consegui salvar o relato: {exc.Message}";
            return null;
        }
    }

    public void Reset()
    {
        Title = DidWhat = Expected = Happened = string.Empty;
        AreaIndex = Areas.Count - 1;
        _titleTouched = _happenedTouched = false;
        RaiseValidation();
        SavedPath = null;
        Error = null;
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(text);
        s.Write(bytes);
    }

    /// <summary>As últimas linhas do arquivo, lendo junto com quem escreve nele.</summary>
    internal static async Task<string?> TailAsync(string? path, int lines = LogTailLines)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            const int janela = 256 * 1024;
            if (fs.Length > janela)
            {
                fs.Seek(-janela, SeekOrigin.End);
            }

            using var reader = new StreamReader(fs, Encoding.UTF8);
            var texto = await reader.ReadToEndAsync().ConfigureAwait(true);
            var todas = texto.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            return string.Join("\n", todas.Skip(Math.Max(0, todas.Length - lines)));
        }
        catch (Exception exc) when (exc is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void RaiseValidation()
    {
        OnPropertyChanged(nameof(TitleError));
        OnPropertyChanged(nameof(HappenedError));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(TitleCount));
    }
}
