using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Abas da página Logs do aparelho.</summary>
public enum DeviceLogTab
{
    Live,
    Crashes,
    Collect,
}

/// <summary>
/// Logs do aparelho: o syslog do iPhone (os_trace, ou go-ios de reserva) e o
/// logcat do Android, ao vivo e filtrados no motor; relatórios de falha; e a
/// coleta completa (logarchive do iPhone, bug report do Android).
/// <list type="bullet">
/// <item><c>devlog.entries</c> chega em lotes; os lotes que chegam juntos viram
/// uma só entrega na thread da interface (nunca uma por registro).</item>
/// <item>Mudar o filtro espera 300 ms parado e chama <c>devlog.filter</c>, que
/// devolve os últimos registros que passam; a lista é trocada por eles.</item>
/// <item>Sair da página não para a captura; fechar o app para (o motor desce).</item>
/// </list>
/// </summary>
public sealed class DeviceLogViewModel : PageViewModel
{
    /// <summary>Teto da lista na tela (o mesmo anel do motor).</summary>
    public const int MaxEntries = 100_000;
    public static readonly TimeSpan FilterDebounce = TimeSpan.FromMilliseconds(300);
    public const int DefaultCollectMinutes = 30;

    private readonly Lock _pendingGate = new();
    private List<DevLogEntry> _pending = [];
    private bool _pendingPosted;
    private long _pendingMatched = -1;
    private long _pendingTotal = -1;
    private long _pendingDropped = -1;

    private bool _isRunning;
    private string? _source;
    private long _total;
    private long _matched;
    private long _dropped;
    private string? _stoppedMessage;
    private string? _filterError;
    private string _minLevel = "debug";
    private string _processFilter = string.Empty;
    private string _textFilter = string.Empty;
    private bool _useRegex;
    private string _subsystemFilter = string.Empty;
    private string _excludeFilter = string.Empty;
    private CancellationTokenSource? _filterCts;
    private bool _isFollowing = true;
    private int _newCount;
    private DevLogEntry? _selected;
    private string? _savedPath;
    private string? _savedNotice;
    private DeviceLogTab _tab;
    private bool _crashesLoaded;
    private CrashReport? _selectedCrash;
    private string? _crashPreview;
    private bool _crashTruncated;
    private string? _pulledFolder;
    private bool _isCollecting;
    private string? _collectProgress;
    private double? _collectPercent;
    private string? _collectedPath;
    private int _collectMinutes = DefaultCollectMinutes;
    private CancellationTokenSource? _collectCts;
    private string? _collectToken;

    public DeviceLogViewModel(EngineSession session)
        : base(session)
    {
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsRunning && Session.DeviceId is not null);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsRunning);
        ClearCommand = new AsyncRelayCommand(ClearAsync);
        RefreshCrashesCommand = new AsyncRelayCommand(LoadCrashesAsync);
        CollectCommand = new AsyncRelayCommand(CollectAsync, () => !IsCollecting && Session.DeviceId is not null);
        CancelCollectCommand = new AsyncRelayCommand(CancelCollectAsync, () => IsCollecting);
        session.NotificationOffUiThread += OnNotificationOffUi;
        session.Notification += OnNotification;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EngineSession.DeviceId) or nameof(EngineSession.Platform))
            {
                OnPropertyChanged(nameof(DeviceLine));
                OnPropertyChanged(nameof(IsIos));
                OnPropertyChanged(nameof(IsAndroid));
                OnPropertyChanged(nameof(HasDevice));
                OnPropertyChanged(nameof(CollectTitle));
                OnPropertyChanged(nameof(CollectNote));
                StartCommand.NotifyCanExecuteChanged();
                CollectCommand.NotifyCanExecuteChanged();
                _crashesLoaded = false;
            }
        };
    }

    /// <summary>Espera do filtro (os testes trocam por uma controlada).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    public IAsyncRelayCommand StartCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    public IAsyncRelayCommand ClearCommand { get; }

    public IAsyncRelayCommand RefreshCrashesCommand { get; }

    public IAsyncRelayCommand CollectCommand { get; }

    public IAsyncRelayCommand CancelCollectCommand { get; }

    /// <summary>Registros na tela (lotes viram uma notificação só).</summary>
    public RangeCollection<DevLogEntry> Entries { get; } = new();

    /// <summary>Lote novo entrou na lista (a tela rola até o fim se estiver seguindo).</summary>
    public event Action<int>? EntriesAppended;

    // ---- Aparelho e estado ----

    public bool HasDevice => Session.DeviceId is not null;

    public bool IsIos => MirrorViewModel.IsIos(Session.Platform);

    public bool IsAndroid => HasDevice && !IsIos;

    public string DeviceLine => Session.DeviceId is { } id
        ? $"{(IsIos ? "iPhone" : "Android")} · {id}"
        : "Nenhum aparelho escolhido. Escolha um no Início ou na Tela do aparelho.";

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                StartCommand.NotifyCanExecuteChanged();
                StopCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(StatusLine));
            }
        }
    }

    /// <summary>os_trace, go_ios ou logcat.</summary>
    public string? Source
    {
        get => _source;
        private set
        {
            if (SetProperty(ref _source, value))
            {
                OnPropertyChanged(nameof(StatusLine));
            }
        }
    }

    public long Total
    {
        get => _total;
        private set
        {
            if (SetProperty(ref _total, value))
            {
                OnPropertyChanged(nameof(StatusLine));
            }
        }
    }

    public long Matched
    {
        get => _matched;
        private set
        {
            if (SetProperty(ref _matched, value))
            {
                OnPropertyChanged(nameof(StatusLine));
            }
        }
    }

    public long Dropped
    {
        get => _dropped;
        private set
        {
            if (SetProperty(ref _dropped, value))
            {
                OnPropertyChanged(nameof(StatusLine));
            }
        }
    }

    /// <summary>"os_trace · 12.345 registros · 1.200 no filtro · 0 descartados".</summary>
    public string StatusLine
    {
        get
        {
            var fonte = Source switch
            {
                "os_trace" => "os_trace",
                "go_ios" => "go-ios (reserva)",
                "archive" => "Arquivo coletado",
                "logcat" => "logcat",
                null => IsRunning ? "ligando" : "parado",
                _ => Source,
            };
            var line = $"{fonte} · {DevLogFormat.Number(Total)} registros · {DevLogFormat.Number(Matched)} no filtro";
            return Dropped > 0 ? $"{line} · {DevLogFormat.Number(Dropped)} descartados" : line;
        }
    }

    /// <summary>A captura caiu sozinha (<c>devlog.stopped</c>), com o que fazer.</summary>
    public string? StoppedMessage
    {
        get => _stoppedMessage;
        private set
        {
            if (SetProperty(ref _stoppedMessage, value))
            {
                OnPropertyChanged(nameof(HasStoppedMessage));
            }
        }
    }

    public bool HasStoppedMessage => !string.IsNullOrEmpty(StoppedMessage);

    // ---- Filtro ----

    public IReadOnlyList<string> Levels => DevLogLevels.All;

    public string MinLevel
    {
        get => _minLevel;
        set
        {
            if (SetProperty(ref _minLevel, DevLogLevels.All.Contains(value) ? value : "debug"))
            {
                ScheduleFilter();
            }
        }
    }

    public string ProcessFilter
    {
        get => _processFilter;
        set
        {
            if (SetProperty(ref _processFilter, value ?? string.Empty))
            {
                ScheduleFilter();
            }
        }
    }

    public string TextFilter
    {
        get => _textFilter;
        set
        {
            if (SetProperty(ref _textFilter, value ?? string.Empty))
            {
                ScheduleFilter();
            }
        }
    }

    /// <summary>O texto vale como expressão regular (no motor).</summary>
    public bool UseRegex
    {
        get => _useRegex;
        set
        {
            if (SetProperty(ref _useRegex, value))
            {
                ScheduleFilter();
            }
        }
    }

    public string SubsystemFilter
    {
        get => _subsystemFilter;
        set
        {
            if (SetProperty(ref _subsystemFilter, value ?? string.Empty))
            {
                ScheduleFilter();
            }
        }
    }

    public string ExcludeFilter
    {
        get => _excludeFilter;
        set
        {
            if (SetProperty(ref _excludeFilter, value ?? string.Empty))
            {
                ScheduleFilter();
            }
        }
    }

    /// <summary>Filtro recusado pelo motor (por exemplo, expressão regular inválida).</summary>
    public string? FilterError
    {
        get => _filterError;
        private set
        {
            if (SetProperty(ref _filterError, value))
            {
                OnPropertyChanged(nameof(HasFilterError));
            }
        }
    }

    public bool HasFilterError => !string.IsNullOrEmpty(FilterError);

    /// <summary>O filtro como o motor espera: só o que foi preenchido.</summary>
    public Dictionary<string, object?> BuildFilter()
    {
        var filter = new Dictionary<string, object?>();
        if (_minLevel != "debug")
        {
            filter["min_level"] = _minLevel;
        }

        static string? Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        if (Clean(_processFilter) is { } process)
        {
            if (int.TryParse(process, out var pid))
            {
                filter["pid"] = pid;
            }
            else
            {
                filter["process"] = process;
            }
        }

        if (!string.IsNullOrEmpty(_textFilter))
        {
            filter[_useRegex ? "regex" : "text"] = _textFilter;
        }

        if (Clean(_subsystemFilter) is { } subsystem)
        {
            filter["subsystem"] = subsystem;
        }

        if (Clean(_excludeFilter) is { } exclude)
        {
            filter["exclude"] = exclude;
        }

        return filter;
    }

    private void ScheduleFilter()
    {
        _filterCts?.Cancel();
        var cts = _filterCts = new CancellationTokenSource();
        _ = ApplyFilterAfterDelayAsync(cts.Token);
    }

    private async Task ApplyFilterAfterDelayAsync(CancellationToken token)
    {
        try
        {
            await Delay(FilterDebounce, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!token.IsCancellationRequested)
        {
            await ApplyFilterAsync(token).ConfigureAwait(true);
        }
    }

    /// <summary>Manda o filtro já (sem esperar) e troca a lista pelos registros que passam.</summary>
    public async Task ApplyFilterAsync(CancellationToken token = default)
    {
        try
        {
            var result = await Session.CallAsync<DevLogFilterResult>(
                "devlog.filter",
                new Dictionary<string, object?> { ["filter"] = BuildFilter() },
                token).ConfigureAwait(true);
            if (token.IsCancellationRequested)
            {
                return;
            }

            FilterError = null;
            DiscardPending();
            Entries.ReplaceAll(result.Entries);
            Matched = result.Matched;
            Total = result.Total;
            NewCount = 0;
            Selected = null;
            if (IsFollowing)
            {
                EntriesAppended?.Invoke(result.Entries.Count);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (EngineException exc)
        {
            FilterError = exc.Message;
        }
    }

    // ---- Seguir o fim ----

    /// <summary>A lista acompanha o fim. Rolar para cima pausa; "N novos ↓" volta.</summary>
    public bool IsFollowing
    {
        get => _isFollowing;
        set
        {
            if (SetProperty(ref _isFollowing, value) && value)
            {
                NewCount = 0;
            }
        }
    }

    /// <summary>Registros que chegaram enquanto o dono olhava mais acima.</summary>
    public int NewCount
    {
        get => _newCount;
        private set
        {
            if (SetProperty(ref _newCount, value))
            {
                OnPropertyChanged(nameof(NewPill));
                OnPropertyChanged(nameof(HasNewPill));
            }
        }
    }

    public bool HasNewPill => !IsFollowing && NewCount > 0;

    public string NewPill => NewCount == 1 ? "1 novo ↓" : $"{DevLogFormat.Number(NewCount)} novos ↓";

    /// <summary>O dono rolou para longe do fim: para de seguir.</summary>
    public void UserScrolledAway()
    {
        IsFollowing = false;
        OnPropertyChanged(nameof(HasNewPill));
    }

    /// <summary>Voltou ao fim (rolou até lá, clicou na pílula ou ligou Seguir).</summary>
    public void ResumeFollowing()
    {
        IsFollowing = true;
        OnPropertyChanged(nameof(HasNewPill));
    }

    // ---- Seleção ----

    public DevLogEntry? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(SelectedDetails));
            }
        }
    }

    public bool HasSelection => Selected is not null;

    /// <summary>Todos os campos do registro escolhido, para ler e copiar.</summary>
    public string SelectedDetails => Selected is { } e ? Describe(e) : string.Empty;

    public static string Describe(DevLogEntry e)
    {
        var b = new StringBuilder();
        b.Append("Hora: ").AppendLine(e.Time);
        b.Append("Nível: ").Append(e.LevelLabel).Append(" (").Append(e.Level).AppendLine(")");
        b.Append("Processo: ").AppendLine(e.ProcessLabel);
        if (e.Tid is { } tid)
        {
            b.Append("Thread: ").AppendLine(tid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrEmpty(e.Subsystem))
        {
            b.Append("Subsistema: ").AppendLine(e.Subsystem);
        }

        if (!string.IsNullOrEmpty(e.Category))
        {
            b.Append("Categoria: ").AppendLine(e.Category);
        }

        if (!string.IsNullOrEmpty(e.Tag))
        {
            b.Append("Tag: ").AppendLine(e.Tag);
        }

        b.AppendLine().Append(e.Message);
        return b.ToString();
    }

    /// <summary>Linha de log como no arquivo .log (para copiar a seleção).</summary>
    public static string FormatLine(DevLogEntry e) =>
        $"{e.Time} {e.Level,-7} {e.ProcessLabel} {(string.IsNullOrEmpty(e.Origin) ? string.Empty : $"[{e.Origin}] ")}{e.Message}";

    public static string FormatLines(IEnumerable<DevLogEntry> entries) => string.Join(Environment.NewLine, entries.Select(FormatLine));

    // ---- Ações ----

    private async Task StartAsync()
    {
        StoppedMessage = null;
        await GuardAsync(async () =>
        {
            var started = await Session.CallAsync<DevLogStarted>(
                "devlog.start",
                new Dictionary<string, object?> { ["filter"] = BuildFilter() }).ConfigureAwait(true);
            if (LoadedFile is not null)
            {
                // Volta do arquivo para o ao vivo: a lista recomeça.
                LoadedFile = null;
                DiscardPending();
                Entries.Clear();
                Selected = null;
            }

            Source = started.Source;
            IsRunning = started.Running;
        }).ConfigureAwait(true);
    }

    private Task StopAsync() => GuardAsync(async () =>
    {
        var stopped = await Session.CallAsync<DevLogStoppedResult>("devlog.stop").ConfigureAwait(true);
        IsRunning = false;
        Total = stopped.Total;
    });

    private Task ClearAsync() => GuardAsync(async () =>
    {
        await Session.CallAsync("devlog.clear").ConfigureAwait(true);
        DiscardPending();
        Entries.Clear();
        Total = 0;
        Matched = 0;
        Dropped = 0;
        NewCount = 0;
        Selected = null;
    });

    /// <summary>Caminho do último arquivo salvo.</summary>
    public string? SavedPath
    {
        get => _savedPath;
        private set => SetProperty(ref _savedPath, value);
    }

    public string? SavedNotice
    {
        get => _savedNotice;
        private set
        {
            if (SetProperty(ref _savedNotice, value))
            {
                OnPropertyChanged(nameof(HasSavedNotice));
            }
        }
    }

    public bool HasSavedNotice => !string.IsNullOrEmpty(SavedNotice);

    /// <summary>Salva o que passa no filtro em <c>.log</c> ou <c>.jsonl</c> (o motor escolhe a pasta).</summary>
    public async Task SaveAsync(string format)
    {
        format = format == "jsonl" ? "jsonl" : "log";
        await GuardAsync(async () =>
        {
            var saved = await Session.CallAsync<DevLogSaved>(
                "devlog.save",
                new Dictionary<string, object?> { ["format"] = format, ["only_filtered"] = true }).ConfigureAwait(true);
            SavedPath = saved.Path;
            SavedNotice = $"{DevLogFormat.Number(saved.Count)} registros ({DevLogFormat.Bytes(saved.Bytes)}) em {saved.Path}";
        }).ConfigureAwait(true);
    }

    public void DismissSaved() => SavedNotice = null;

    // ---- Abas ----

    public DeviceLogTab Tab
    {
        get => _tab;
        set
        {
            if (SetProperty(ref _tab, value))
            {
                OnPropertyChanged(nameof(IsLiveTab));
                OnPropertyChanged(nameof(IsCrashesTab));
                OnPropertyChanged(nameof(IsCollectTab));
                if (value == DeviceLogTab.Crashes && !_crashesLoaded && HasDevice)
                {
                    _ = LoadCrashesAsync();
                }
            }
        }
    }

    public bool IsLiveTab => Tab == DeviceLogTab.Live;

    public bool IsCrashesTab => Tab == DeviceLogTab.Crashes;

    public bool IsCollectTab => Tab == DeviceLogTab.Collect;

    // ---- Falhas ----

    public ObservableCollection<CrashReport> Crashes { get; } = [];

    public bool HasCrashes => Crashes.Count > 0;

    public CrashReport? SelectedCrash
    {
        get => _selectedCrash;
        set
        {
            if (SetProperty(ref _selectedCrash, value))
            {
                CrashPreview = null;
                CrashTruncated = false;
                if (value is not null)
                {
                    _ = ReadCrashAsync(value);
                }
            }
        }
    }

    public string? CrashPreview
    {
        get => _crashPreview;
        private set => SetProperty(ref _crashPreview, value);
    }

    public bool CrashTruncated
    {
        get => _crashTruncated;
        private set => SetProperty(ref _crashTruncated, value);
    }

    public string? PulledFolder
    {
        get => _pulledFolder;
        private set
        {
            if (SetProperty(ref _pulledFolder, value))
            {
                OnPropertyChanged(nameof(HasPulledFolder));
            }
        }
    }

    public bool HasPulledFolder => !string.IsNullOrEmpty(PulledFolder);

    public string? PulledNotice { get; private set; }

    public async Task LoadCrashesAsync()
    {
        var ok = await GuardAsync(async () =>
        {
            var list = await Session.CallAsync<CrashList>("crash.list").ConfigureAwait(true);
            HomeViewModel.Replace(Crashes, list.Reports.OrderByDescending(r => r.Modified, StringComparer.Ordinal).ToList());
            OnPropertyChanged(nameof(HasCrashes));
        }).ConfigureAwait(true);
        _crashesLoaded = ok;
    }

    private async Task ReadCrashAsync(CrashReport report)
    {
        await GuardAsync(async () =>
        {
            var text = await Session.CallAsync<CrashText>(
                "crash.read",
                new Dictionary<string, object?> { ["path"] = report.Path }).ConfigureAwait(true);
            if (!ReferenceEquals(SelectedCrash, report))
            {
                return;
            }

            CrashPreview = text.Text;
            CrashTruncated = text.Truncated;
        }).ConfigureAwait(true);
    }

    /// <summary>Copia os relatórios escolhidos para o PC.</summary>
    public async Task PullCrashesAsync(IReadOnlyList<CrashReport> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);
        if (reports.Count == 0)
        {
            return;
        }

        await GuardAsync(async () =>
        {
            var pulled = await Session.CallAsync<CrashPulled>(
                "crash.pull",
                new Dictionary<string, object?> { ["paths"] = reports.Select(r => r.Path).ToArray() }).ConfigureAwait(true);
            PulledNotice = $"{pulled.Files.Count} relatório(s) em {pulled.Folder}";
            OnPropertyChanged(nameof(PulledNotice));
            PulledFolder = pulled.Folder;
        }).ConfigureAwait(true);
    }

    // ---- Coletar ----

    public string CollectTitle => IsIos ? "Arquivo de log do aparelho" : "Bug report completo";

    public string CollectNote => IsIos
        ? "O mesmo conteúdo do `log collect` no Mac: um .tar do /var/db/diagnostics, para abrir no Console ou no `log show`."
        : "O `adb bugreport` inteiro (logs, estado do sistema, falhas) num .zip. Leva alguns minutos.";

    public int CollectMinutes
    {
        get => _collectMinutes;
        set => SetProperty(ref _collectMinutes, Math.Clamp(value, 1, 24 * 60));
    }

    public bool IsCollecting
    {
        get => _isCollecting;
        private set
        {
            if (SetProperty(ref _isCollecting, value))
            {
                CollectCommand.NotifyCanExecuteChanged();
                CancelCollectCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string? CollectProgress
    {
        get => _collectProgress;
        private set => SetProperty(ref _collectProgress, value);
    }

    /// <summary>0 a 100 quando o motor diz; nulo é progresso sem fim conhecido.</summary>
    public double? CollectPercent
    {
        get => _collectPercent;
        private set
        {
            if (SetProperty(ref _collectPercent, value))
            {
                OnPropertyChanged(nameof(IsCollectIndeterminate));
                OnPropertyChanged(nameof(CollectPercentValue));
            }
        }
    }

    public bool IsCollectIndeterminate => CollectPercent is null;

    public double CollectPercentValue => CollectPercent ?? 0;

    public string? CollectedPath
    {
        get => _collectedPath;
        private set
        {
            if (SetProperty(ref _collectedPath, value))
            {
                OnPropertyChanged(nameof(HasCollectedPath));
            }
        }
    }

    public bool HasCollectedPath => !string.IsNullOrEmpty(CollectedPath);

    public string? CollectedNotice { get; private set; }

    public const string NotConvertedNote = "Arquivo salvo; para ler, abra no Mac (Console) ou atualize o Mo baile";

    /// <summary>O arquivo coletado virou um .jsonl que abre na lista.</summary>
    public string? CollectedJsonlPath
    {
        get => _collectedJsonl;
        private set
        {
            if (SetProperty(ref _collectedJsonl, value))
            {
                OnPropertyChanged(nameof(CanOpenCollected));
            }
        }
    }

    public bool CanOpenCollected => !string.IsNullOrEmpty(CollectedJsonlPath);

    /// <summary>Coletou, mas não deu para converter (só abre no Mac).</summary>
    public bool CollectedNotConverted => HasCollectedPath && IsIosCollect && !CanOpenCollected;

    private bool IsIosCollect { get; set; }

    private string? _collectedJsonl;

    /// <summary>Abre um .jsonl (coletado ou salvo) na lista, no lugar do ao vivo; Iniciar volta ao vivo.</summary>
    public async Task LoadFileAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        StoppedMessage = null;
        var ok = await GuardAsync(async () =>
        {
            if (IsRunning)
            {
                await Session.CallAsync("devlog.stop").ConfigureAwait(true);
                IsRunning = false;
            }

            var loaded = await Session.CallAsync<DevLogLoaded>(
                "devlog.load", new Dictionary<string, object?> { ["path"] = path }).ConfigureAwait(true);
            DiscardPending();
            Entries.ReplaceAll(loaded.Entries);
            Source = loaded.Source ?? "archive";
            Total = loaded.Total;
            Matched = loaded.Entries.Count;
            Dropped = 0;
            NewCount = 0;
            Selected = null;
            LoadedFile = path;
        }).ConfigureAwait(true);
        if (ok)
        {
            Tab = DeviceLogTab.Live;
            if (IsFollowing)
            {
                EntriesAppended?.Invoke(Entries.Count);
            }
        }
    }

    /// <summary>Arquivo aberto na lista (nulo no ao vivo).</summary>
    public string? LoadedFile
    {
        get => _loadedFile;
        private set => SetProperty(ref _loadedFile, value);
    }

    private string? _loadedFile;

    public Task OpenCollectedAsync() => CollectedJsonlPath is { } path ? LoadFileAsync(path) : Task.CompletedTask;

    private async Task CollectAsync()
    {
        using var cancel = new CancellationTokenSource();
        _collectCts = cancel;
        _collectToken = $"collect-{Guid.NewGuid():N}";
        CollectedPath = null;
        CollectedJsonlPath = null;
        CollectPercent = null;
        var ios = IsIos;
        IsIosCollect = ios;
        CollectProgress = ios ? "Pedindo o arquivo de log ao iPhone…" : "Pedindo o bug report ao Android…";
        IsCollecting = true;
        try
        {
            await GuardAsync(async () =>
            {
                var parameters = new Dictionary<string, object?> { ["progress_token"] = _collectToken };
                if (ios)
                {
                    parameters["minutes"] = CollectMinutes;
                }

                var result = await Session.CallAsync<CollectResult>(
                    ios ? "logarchive.collect" : "bugreport.collect", parameters, cancel.Token).ConfigureAwait(true);
                CollectedNotice = result.Converted && result.Count is { } count
                    ? $"{DevLogFormat.Bytes(result.Bytes)} em {result.Path} · {DevLogFormat.Number(count)} registros legíveis"
                    : $"{DevLogFormat.Bytes(result.Bytes)} em {result.Path}";
                OnPropertyChanged(nameof(CollectedNotice));
                CollectedJsonlPath = result.Converted ? result.JsonlPath : null;
                CollectedPath = result.Path;
                OnPropertyChanged(nameof(CollectedNotConverted));
                CollectProgress = "Pronto.";
            }).ConfigureAwait(true);
        }
        finally
        {
            _collectCts = null;
            _collectToken = null;
            IsCollecting = false;
            if (cancel.IsCancellationRequested)
            {
                CollectProgress = "Cancelado. Nada foi salvo.";
            }
        }
    }

    private async Task CancelCollectAsync()
    {
        if (_collectCts is { } cancel)
        {
            await cancel.CancelAsync().ConfigureAwait(true);
        }
    }

    // ---- Notificações ----

    private void OnNotification(EngineNotification n)
    {
        if (n.Method == "devlog.stopped")
        {
            StoppedMessage = EngineJson.Deserialize<DevLogStoppedNotice>(n.Params).Message;
            IsRunning = false;
        }
        else if (n.Method == "$/progress" && _collectToken is { } token)
        {
            var progress = EngineJson.Deserialize<ProgressNotice>(n.Params);
            if (progress.Token.ValueKind == System.Text.Json.JsonValueKind.String && progress.Token.GetString() == token)
            {
                if (!string.IsNullOrWhiteSpace(progress.Message))
                {
                    CollectProgress = progress.Message;
                }

                CollectPercent = progress.Percent;
            }
        }
    }

    /// <summary>Lotes chegam na thread de leitura: junta e entrega uma vez na thread da interface.</summary>
    private void OnNotificationOffUi(EngineNotification notification)
    {
        if (notification.Method != "devlog.entries")
        {
            return;
        }

        var batch = EngineJson.Deserialize<DevLogEntriesNotice>(notification.Params);
        bool post;
        lock (_pendingGate)
        {
            _pending.AddRange(batch.Entries);
            _pendingMatched = batch.Matched;
            _pendingTotal = batch.Total;
            _pendingDropped = batch.Dropped;
            post = !_pendingPosted;
            _pendingPosted = true;
        }

        if (post)
        {
            Session.Dispatcher.Post(DeliverPending);
        }
    }

    private void DiscardPending()
    {
        lock (_pendingGate)
        {
            _pending = [];
        }
    }

    /// <summary>Entregas feitas na interface (uma por grupo de lotes que chegou junto).</summary>
    public int Deliveries { get; private set; }

    private void DeliverPending()
    {
        List<DevLogEntry> items;
        long matched, total, dropped;
        lock (_pendingGate)
        {
            items = _pending;
            _pending = [];
            _pendingPosted = false;
            (matched, total, dropped) = (_pendingMatched, _pendingTotal, _pendingDropped);
        }

        Deliveries++;
        if (matched >= 0)
        {
            Matched = matched;
            Total = total;
            Dropped = dropped;
        }

        if (items.Count == 0)
        {
            return;
        }

        if (items.Count > MaxEntries)
        {
            items = items.GetRange(items.Count - MaxEntries, MaxEntries);
        }

        var overflow = Entries.Count + items.Count - MaxEntries;
        if (overflow > 0)
        {
            Entries.RemoveFirst(overflow);
        }

        Entries.AddRange(items);
        if (!IsFollowing)
        {
            NewCount += items.Count;
        }

        EntriesAppended?.Invoke(items.Count);
    }
}
