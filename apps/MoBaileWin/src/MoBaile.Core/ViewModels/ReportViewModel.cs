using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Aba Relatório: spec do Figma + log (arquivo ou a escuta da sessão) →
/// auditoria → HTML, Markdown, TSV e board. A regra é toda do motor
/// (<c>services/report</c>); aqui só se escolhe e se mostra.
/// </summary>
public sealed class ReportViewModel : PageViewModel
{
    private string? _specPath;
    private string? _logPath;
    private bool _useSession;
    private ReportSpec? _spec;
    private AuditReport? _report;
    private ReportExport? _export;
    private string _statusFilter = "todos";

    public ReportViewModel(EngineSession session)
        : base(session)
    {
        AuditCommand = new AsyncRelayCommand(AuditAsync, CanAudit);
        ExportCommand = new AsyncRelayCommand(ExportAsync, () => Report is not null);
    }

    public IAsyncRelayCommand AuditCommand { get; }

    public IAsyncRelayCommand ExportCommand { get; }

    public ObservableCollection<AuditResult> Results { get; } = [];

    public string? SpecPath
    {
        get => _specPath;
        private set => SetProperty(ref _specPath, value);
    }

    public string? LogPath
    {
        get => _logPath;
        private set
        {
            if (SetProperty(ref _logPath, value))
            {
                AuditCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Auditar o que a escuta de Analytics capturou, em vez de um arquivo.</summary>
    public bool UseSession
    {
        get => _useSession;
        set
        {
            if (SetProperty(ref _useSession, value))
            {
                AuditCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public ReportSpec? Spec
    {
        get => _spec;
        private set
        {
            if (SetProperty(ref _spec, value))
            {
                OnPropertyChanged(nameof(SpecLine));
                AuditCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public AuditReport? Report
    {
        get => _report;
        private set
        {
            if (SetProperty(ref _report, value))
            {
                OnPropertyChanged(nameof(SummaryLine));
                OnPropertyChanged(nameof(HasReport));
                ExportCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public ReportExport? Export
    {
        get => _export;
        private set
        {
            if (SetProperty(ref _export, value))
            {
                OnPropertyChanged(nameof(ExportLine));
            }
        }
    }

    public bool HasReport => Report is not null;

    /// <summary><c>todos</c>, <c>ok</c>, <c>error</c> ou <c>missing</c>.</summary>
    public string StatusFilter
    {
        get => _statusFilter;
        set
        {
            if (SetProperty(ref _statusFilter, value))
            {
                ApplyFilter();
            }
        }
    }

    public string SpecLine => Spec is null
        ? "Escolha a spec-modelo (.json) do Figma."
        : $"{Spec.Projeto} · {Spec.Plataforma} · {Spec.Cards} cards, {Spec.Variants} variações";

    public string SummaryLine => Report is null
        ? string.Empty
        : string.Create(
            System.Globalization.CultureInfo.GetCultureInfo("pt-BR"),
            $"{Report.Summary.ComplianceRate:0.#}% conforme · {Report.Summary.Ok} ok · {Report.Summary.Divergent} divergentes · {Report.Summary.Missing} não disparados · {Report.Summary.Extras} extras");

    public string? ExportLine => Export is null ? null : $"{Export.Files.Count} arquivos em {Export.Directory}";

    public string? HtmlPath => Export?.Files.FirstOrDefault(f => f.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase))?.Path;

    private bool CanAudit() => Spec is not null && (UseSession || !string.IsNullOrEmpty(LogPath));

    public Task OpenSpecAsync(string path) => GuardAsync(async () =>
    {
        var spec = await Session.CallAsync<ReportSpec>("report.spec", new Dictionary<string, object?> { ["path"] = path }).ConfigureAwait(true);
        SpecPath = path;
        Spec = spec;
        Report = null;
        Export = null;
        Results.Clear();
    });

    public void UseLog(string path)
    {
        LogPath = path;
        UseSession = false;
    }

    private Task AuditAsync() => GuardAsync(async () =>
    {
        var parameters = new Dictionary<string, object?>
        {
            ["spec_path"] = SpecPath,
            ["source"] = UseSession ? "session" : "file",
        };
        if (!UseSession)
        {
            parameters["log_path"] = LogPath;
        }

        Report = await Session.CallAsync<AuditReport>("report.audit", parameters).ConfigureAwait(true);
        Export = null;
        ApplyFilter();
    });

    private Task ExportAsync() => GuardAsync(async () =>
    {
        Export = await Session.CallAsync<ReportExport>("report.export").ConfigureAwait(true);
        OnPropertyChanged(nameof(HtmlPath));
    });

    private void ApplyFilter()
    {
        var all = Report?.Results ?? [];
        HomeViewModel.Replace(Results, StatusFilter == "todos" ? all : all.Where(r => r.Status == StatusFilter).ToList());
    }
}
