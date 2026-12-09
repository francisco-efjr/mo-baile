using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Um parâmetro do evento em texto. Tipo próprio: o XAML não aceita genérico em x:DataType.</summary>
public sealed record ParamItem(string Key, string Value);

/// <summary>Uma origem do tagueamento no seletor: automático, o Android da sessão ou um iPhone por cabo.</summary>
public sealed record AnalyticsSourceOption(string Value, string Label, bool Enabled, string? Detail = null);

/// <summary>Linha da tabela de eventos: o evento e os parâmetros já em texto.</summary>
public sealed record AnalyticsRow(AnalyticsEvent Event, IReadOnlyList<ParamItem> Parameters)
{
    public string Name => Event.EventName;

    public string Time => Event.Time;

    public string Screen => Parameters.FirstOrDefault(p => p.Key is "screen_name" or "ga_screen" or "firebase_screen")?.Value ?? string.Empty;

    public string Summary => string.Join("  ·  ", Parameters.Take(4).Select(p => $"{p.Key}={p.Value}"));
}

/// <summary>
/// Escuta do tagueamento no Android (logcat do Firebase). Os eventos chegam
/// por <c>analytics.event</c>; a lista guarda os últimos 5.000, o mais novo em cima.
/// </summary>
public sealed class AnalyticsViewModel : PageViewModel
{
    public const int MaxRows = 5000;

    private bool _isListening;
    private string _package = string.Empty;
    private string _filter = string.Empty;
    private AnalyticsRow? _selected;
    private readonly List<AnalyticsRow> _all = [];

    public AnalyticsViewModel(EngineSession session)
        : base(session)
    {
        StartCommand = new AsyncRelayCommand(StartAsync);
        StopCommand = new AsyncRelayCommand(StopAsync);
        ClearCommand = new AsyncRelayCommand(ClearAsync);
        RefreshSourcesCommand = new AsyncRelayCommand(RefreshSourcesAsync);
        RebuildSources([]);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EngineSession.Platform) or nameof(EngineSession.DeviceId))
            {
                SourceValue = "auto";
                RebuildSources(_iosDevices);
            }
        };
        session.Notification += n =>
        {
            if (n.Method == "analytics.event")
            {
                Add(EngineJson.Deserialize<AnalyticsEvent>(n.Params));
            }
        };
    }

    public IAsyncRelayCommand StartCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    public IAsyncRelayCommand ClearCommand { get; }

    public IAsyncRelayCommand RefreshSourcesCommand { get; }

    // ---- Origem do tagueamento (sem simulador: no Windows não existe) ----

    private IReadOnlyList<AnalyticsIosDevice> _iosDevices = [];
    private string _sourceValue = "auto";
    private string? _iosHint;

    /// <summary>Automático, o Android da sessão ou cada iPhone por cabo (<c>analytics.ios_devices</c>).</summary>
    public ObservableCollection<AnalyticsSourceOption> Sources { get; } = [];

    /// <summary><c>auto</c>, <c>android</c> ou o UDID de um iPhone (vai como <c>ios_source</c>).</summary>
    public string SourceValue
    {
        get => _sourceValue;
        set => SetProperty(ref _sourceValue, string.IsNullOrEmpty(value) ? "auto" : value);
    }

    /// <summary>iPhone por cabo indisponível (falta o pymobiledevice3): o que fazer.</summary>
    public string? IosHint
    {
        get => _iosHint;
        private set
        {
            if (SetProperty(ref _iosHint, value))
            {
                OnPropertyChanged(nameof(HasIosHint));
            }
        }
    }

    public bool HasIosHint => !string.IsNullOrEmpty(IosHint);

    private bool SessionIsIos => MirrorViewModel.IsIos(Session.Platform);

    /// <summary>Relê os iPhones por cabo (só com um iPhone na sessão: a escuta segue a plataforma dela).</summary>
    public async Task RefreshSourcesAsync()
    {
        if (!SessionIsIos)
        {
            IosHint = null;
            RebuildSources([]);
            return;
        }

        await GuardAsync(async () =>
        {
            var list = await Session.CallAsync<AnalyticsIosDevices>("analytics.ios_devices").ConfigureAwait(true);
            IosHint = list.Available ? null : list.Hint;
            RebuildSources(list.Devices);
        }).ConfigureAwait(true);
    }

    private void RebuildSources(IReadOnlyList<AnalyticsIosDevice> devices)
    {
        _iosDevices = devices;
        var options = new List<AnalyticsSourceOption>
        {
            new("auto", SessionIsIos ? "Automático (iPhone da sessão)" : "Automático (aparelho da sessão)", true),
        };
        if (!SessionIsIos && Session.DeviceId is { } android)
        {
            options.Add(new("android", $"Android · {android}", true));
        }

        foreach (var d in devices)
        {
            var version = string.IsNullOrEmpty(d.IosVersion) ? string.Empty : $" · iOS {d.IosVersion}";
            var problem = d.Problem is null ? string.Empty : " (indisponível)";
            options.Add(new(d.Udid, $"iPhone por cabo · {d.Name}{version}{problem}", d.Problem is null, d.Problem));
        }

        HomeViewModel.Replace(Sources, options);
        // O iPhone escolhido saiu: volta ao automático em vez de apontar para o nada.
        if (!options.Any(o => o.Value == SourceValue && o.Enabled))
        {
            SourceValue = "auto";
        }
    }

    // ---- Copiar e exportar ----

    /// <summary>A tabela em TSV, como o Mac (para colar no Google Planilhas), na ordem de chegada.</summary>
    public string BuildTsv()
    {
        var b = new StringBuilder("Hora\tPlataforma\tOrigem\tNome do Evento\tParâmetros Principais\tJSON dos Parâmetros");
        foreach (var row in Enumerable.Reverse(_all))
        {
            var e = row.Event;
            var main = string.Join(", ", row.Parameters.Take(4).Select(p => $"{p.Key}: {p.Value}"));
            var json = JsonSerializer.Serialize(new SortedDictionary<string, JsonElement>(e.Params.ToDictionary(), StringComparer.Ordinal));
            b.Append('\n').Append(Clean(e.Time)).Append('\t').Append(e.Platform.ToUpperInvariant()).Append('\t').Append(Clean(e.Tag))
                .Append('\t').Append(Clean(e.EventName)).Append('\t').Append(Clean(main)).Append('\t').Append(Clean(json));
        }

        return b.ToString();

        // Tab ou quebra dentro do valor quebraria a coluna da planilha.
        static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }

    /// <summary>
    /// <c>analytics.events</c> inteiro (não só o que está na tela) no formato do
    /// <c>log_obtido.json</c> do Mac, que o Relatório também lê.
    /// </summary>
    public async Task<string?> BuildExportJsonAsync()
    {
        string? json = null;
        await GuardAsync(async () =>
        {
            var events = await Session.CallAsync<AnalyticsEvents>(
                "analytics.events", new Dictionary<string, object?> { ["limit"] = 1_000_000 }).ConfigureAwait(true);
            var items = events.Events.Select(e => new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = e.Id,
                ["time_str"] = e.Time,
                ["tag"] = e.Tag,
                ["event_name"] = e.EventName,
                ["params"] = new SortedDictionary<string, JsonElement>(e.Params.ToDictionary(), StringComparer.Ordinal),
                ["raw_log"] = e.RawLog ?? string.Empty,
                ["platform"] = e.Platform,
            }).ToList();
            json = JsonSerializer.Serialize(items, ExportOptions);
        }).ConfigureAwait(true);
        return json;
    }

    private static readonly JsonSerializerOptions ExportOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public ObservableCollection<AnalyticsRow> Rows { get; } = [];

    public bool IsListening
    {
        get => _isListening;
        private set => SetProperty(ref _isListening, value);
    }

    /// <summary>Pacote do app (opcional): sem ele, todos os eventos do aparelho.</summary>
    public string Package
    {
        get => _package;
        set => SetProperty(ref _package, value);
    }

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                Rebuild();
            }
        }
    }

    public AnalyticsRow? Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    public int Count => _all.Count;

    public string CountLine => Count == 1 ? "1 evento" : $"{Count} eventos";

    public static AnalyticsRow ToRow(AnalyticsEvent analyticsEvent)
    {
        ArgumentNullException.ThrowIfNull(analyticsEvent);
        var parameters = analyticsEvent.Params
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new ParamItem(p.Key, EngineJson.Display(p.Value)))
            .ToList();
        return new AnalyticsRow(analyticsEvent, parameters);
    }

    internal void Add(AnalyticsEvent analyticsEvent)
    {
        var row = ToRow(analyticsEvent);
        _all.Insert(0, row);
        if (_all.Count > MaxRows)
        {
            _all.RemoveAt(_all.Count - 1);
        }

        if (Matches(row))
        {
            Rows.Insert(0, row);
            if (Rows.Count > MaxRows)
            {
                Rows.RemoveAt(Rows.Count - 1);
            }
        }

        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountLine));
    }

    private bool Matches(AnalyticsRow row)
    {
        var term = Filter.Trim();
        return term.Length == 0
            || row.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || row.Parameters.Any(p => p.Value.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    private void Rebuild() => HomeViewModel.Replace(Rows, _all.Where(Matches).ToList());

    private Task StartAsync() => GuardAsync(async () =>
    {
        var parameters = new Dictionary<string, object?>();
        if (!string.IsNullOrWhiteSpace(Package))
        {
            parameters["package"] = Package.Trim();
        }

        if (SessionIsIos && SourceValue != "android")
        {
            parameters["ios_source"] = SourceValue;
        }

        var started = await Session.CallAsync<AnalyticsStarted>("analytics.start", parameters).ConfigureAwait(true);
        IsListening = started.Running;
    });

    private Task StopAsync() => GuardAsync(async () =>
    {
        await Session.CallAsync("analytics.stop").ConfigureAwait(true);
        IsListening = false;
    });

    private Task ClearAsync() => GuardAsync(async () =>
    {
        await Session.CallAsync("analytics.clear").ConfigureAwait(true);
        _all.Clear();
        Rows.Clear();
        Selected = null;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountLine));
    });
}
