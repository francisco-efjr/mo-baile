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

            OnBootProgress(n);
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

    /// <summary>
    /// Usa um alvo ligado; um emulador desligado (AVD) é ligado pelo <c>emulators.boot</c>
    /// e aparece como aparelho quando terminar de subir (o motor avisa <c>home.changed</c>).
    /// </summary>
    private Task UseTargetAsync(HomeTarget? target)
    {
        if (target is null)
        {
            return Task.CompletedTask;
        }

        return !target.Running && string.Equals(target.Platform, "android", StringComparison.OrdinalIgnoreCase)
            ? BootEmulatorAsync(target.Id)
            : GuardAsync(() => Session.SelectDeviceAsync(target.Platform, target.Id));
    }

    private bool _isBooting;
    private string? _bootStatus;
    private string? _bootToken;

    /// <summary>Um emulador está subindo (o botão fica "Iniciando…").</summary>
    public bool IsBooting
    {
        get => _isBooting;
        private set => SetProperty(ref _isBooting, value);
    }

    public string? BootStatus
    {
        get => _bootStatus;
        private set => SetProperty(ref _bootStatus, value);
    }

    /// <summary>Liga um AVD (<c>emulators.boot</c>); sem nome, o motor usa o primeiro.</summary>
    public async Task BootEmulatorAsync(string? name = null)
    {
        if (IsBooting)
        {
            return;
        }

        IsBooting = true;
        _bootToken = $"emulators.boot-{Guid.NewGuid():N}";
        BootStatus = "Iniciando o emulador…";
        try
        {
            var ok = await GuardAsync(async () =>
            {
                var parameters = new Dictionary<string, object?> { ["progress_token"] = _bootToken };
                if (!string.IsNullOrEmpty(name))
                {
                    parameters["name"] = name;
                }

                var result = await Session.CallAsync<AvdBootResult>("emulators.boot", parameters).ConfigureAwait(true);
                BootStatus = $"Emulador {result.Name} iniciando. Ele aparece em Aparelhos quando terminar de subir.";
            }).ConfigureAwait(true);
            if (!ok)
            {
                BootStatus = null;
            }
        }
        finally
        {
            _bootToken = null;
            IsBooting = false;
        }
    }

    private void OnBootProgress(EngineNotification n)
    {
        if (n.Method != "$/progress" || _bootToken is not { } token)
        {
            return;
        }

        var progress = EngineJson.Deserialize<ProgressNotice>(n.Params);
        if (progress.Token.ValueKind == System.Text.Json.JsonValueKind.String && progress.Token.GetString() == token
            && !string.IsNullOrWhiteSpace(progress.Message))
        {
            BootStatus = progress.Message + "…";
        }
    }

    /// <summary>
    /// Reabrir um recente cujo arquivo sumiu: sai da lista (<c>home.forget_recent</c>).
    /// Devolve se o arquivo ainda existe.
    /// </summary>
    public async Task<bool> CheckRecentAsync(RecentItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (File.Exists(item.Path) || Directory.Exists(item.Path))
        {
            return true;
        }

        await GuardAsync(async () =>
        {
            await Session.CallAsync<System.Text.Json.JsonElement>(
                "home.forget_recent", new Dictionary<string, object?> { ["path"] = item.Path }).ConfigureAwait(true);
            Recent.Remove(item);
        }).ConfigureAwait(true);
        Error = $"{item.Title} não existe mais e saiu da lista.";
        return false;
    }

    internal static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
