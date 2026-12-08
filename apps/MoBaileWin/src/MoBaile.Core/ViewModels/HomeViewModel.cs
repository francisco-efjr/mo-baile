using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Tela Início: ambiente, alvos e recentes, do <c>home.summary</c>. Relê
/// quando o motor avisa <c>home.changed</c>; não faz polling.
/// </summary>
public sealed class HomeViewModel : PageViewModel
{
    private HomeSummary? _summary;

    public HomeViewModel(EngineSession session)
        : base(session)
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        UseTargetCommand = new AsyncRelayCommand<HomeTarget>(UseTargetAsync);
        session.Notification += n =>
        {
            if (n.Method == "home.changed")
            {
                _ = RefreshAsync();
            }
        };
    }

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand<HomeTarget> UseTargetCommand { get; }

    public ObservableCollection<HomeTarget> Targets { get; } = [];

    public ObservableCollection<PendingItem> Pending { get; } = [];

    public ObservableCollection<RecentItem> Recent { get; } = [];

    public ObservableCollection<string> WhatsNew { get; } = [];

    public HomeSummary? Summary
    {
        get => _summary;
        private set
        {
            if (SetProperty(ref _summary, value))
            {
                OnPropertyChanged(nameof(IsFirstRun));
                OnPropertyChanged(nameof(EnvironmentLine));
                OnPropertyChanged(nameof(HasTargets));
                OnPropertyChanged(nameof(WhatsNewTitle));
            }
        }
    }

    public bool IsFirstRun => Summary?.State == "first_run";

    public bool HasTargets => Targets.Count > 0;

    public string EnvironmentLine => Summary is null
        ? "Lendo o ambiente…"
        : Summary.Environment.Pending.Count == 0
            ? $"Ambiente pronto: {Summary.Environment.Ready} de {Summary.Environment.Total} itens obrigatórios."
            : $"{Summary.Environment.Ready} de {Summary.Environment.Total} itens obrigatórios prontos. Falta: {string.Join(", ", Summary.Environment.Pending.Select(p => p.Title))}.";

    public string? WhatsNewTitle => Summary?.WhatsNew is { } n ? $"Novidades da {n.Version}" : null;

    /// <summary>
    /// Componentes que só existem no Mac (o simulador iOS vem com o Xcode). No
    /// Windows o iOS é o iPhone físico por cabo (ADR 0010): o resto aparece.
    /// </summary>
    public static readonly IReadOnlySet<string> MacOnlyComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "xcode" };

    /// <summary>No Windows só o simulador iOS fica de fora; o iPhone por cabo aparece.</summary>
    public static bool IsSupportedOnWindows(HomeTarget target) =>
        target is not null
        && !(string.Equals(target.Platform, "ios", StringComparison.OrdinalIgnoreCase)
             && string.Equals(target.Kind, "simulator", StringComparison.OrdinalIgnoreCase));

    public Task RefreshAsync() => GuardAsync(async () =>
    {
        var summary = await Session.CallAsync<HomeSummary>("home.summary").ConfigureAwait(true);
        Replace(Targets, summary.Targets.Where(IsSupportedOnWindows));
        Replace(Pending, summary.Environment.Pending.Where(p => !MacOnlyComponents.Contains(p.Id)));
        Replace(Recent, summary.Recent);
        Replace(WhatsNew, summary.WhatsNew?.Items ?? []);
        Summary = summary;
        OnPropertyChanged(nameof(HasTargets));
    });

    private Task UseTargetAsync(HomeTarget? target) => target is null
        ? Task.CompletedTask
        : GuardAsync(() => Session.SelectDeviceAsync(target.Platform, target.Id));

    internal static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
