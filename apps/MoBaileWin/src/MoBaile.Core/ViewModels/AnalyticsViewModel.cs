using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Um parâmetro do evento em texto. Tipo próprio: o XAML não aceita genérico em x:DataType.</summary>
public sealed record ParamItem(string Key, string Value);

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
