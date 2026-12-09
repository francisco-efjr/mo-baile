using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Estado da execução, como o selo do Mac: Pronto, Em execução, Concluído, Falha.</summary>
public enum FlowRunState
{
    Idle,
    Running,
    Passed,
    Failed,
}

/// <summary>O que está rodando: os passos gravados ou um flow do Maestro (.yaml).</summary>
public enum FlowRunSource
{
    RecordedSteps,
    Maestro,
}

/// <summary>Estado de um passo gravado durante a execução.</summary>
public enum FlowStepState
{
    Pending,
    Running,
    Passed,
    Failed,
}

/// <summary>Linha da estrutura do fluxo; o estado muda enquanto roda.</summary>
public sealed partial class FlowStepRow(int number, RecordedStep step) : ObservableObject
{
    private FlowStepState _state;

    public int Number { get; } = number;

    public RecordedStep Step { get; } = step;

    public string NumberText => Number.ToString(CultureInfo.InvariantCulture);

    public string Action => Step.ActionType;

    public bool IsPosition => Step.Strategy is "position" or "coords" || Step.ElementName == "position";

    public string Element
    {
        get
        {
            if (IsPosition)
            {
                return Step.Coords.Count == 2 ? $"toque em {(int)Step.Coords[0]}, {(int)Step.Coords[1]}" : "toque por coordenada";
            }

            return Step.ElementName.Length == 0 ? Step.LocatorValue : Step.ElementName;
        }
    }

    public string Strategy => Step.Strategy switch
    {
        "id" => "ID",
        "xpath" => "XPath",
        _ => "Coords",
    };

    public string Selector => IsPosition && Step.Coords.Count == 2
        ? $"x: {(int)Step.Coords[0]}, y: {(int)Step.Coords[1]}"
        : Step.LocatorValue;

    /// <summary>O texto digitado nunca aparece: no máximo seis pontos.</summary>
    public string MaskedInput => string.IsNullOrEmpty(Step.InputText) ? string.Empty : new string('•', Math.Min(Step.InputText.Length, 6));

    public string Summary => $"{Action} {Element}";

    public FlowStepState State
    {
        get => _state;
        set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public string StateText => State switch
    {
        FlowStepState.Passed => "aprovado",
        FlowStepState.Failed => "falhou",
        FlowStepState.Running => "em execução",
        _ => "pendente",
    };

    public string AccessibleName => $"Passo {Number}: {Summary}, {Strategy}, {StateText}"
        + (MaskedInput.Length > 0 ? ", texto digitado oculto" : string.Empty);
}

/// <summary>Uma linha do console do runner: hora, prefixo (RUN, PASS, FAIL, STOP) e texto.</summary>
public sealed record FlowLogLine(DateTimeOffset At, string Prefix, string Message)
{
    public string Time => At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public string PrefixText => $"[{Prefix}]";

    public string Text => $"{Time} [{Prefix}] {Message}";
}

/// <summary>
/// As contas do andamento (<c>FlowRunProgress</c> do Mac). O total vem do
/// <c>flow.step</c>; antes do primeiro, nos passos gravados, é o número deles.
/// No flow do Maestro os passos gravados não são o que roda: ficam sem destaque.
/// </summary>
public readonly record struct FlowRunProgress(FlowRunState RunState, int CurrentStep, int ReportedTotal, FlowRunSource Source, int RecordedCount)
{
    public int Total => ReportedTotal > 0 ? ReportedTotal : Source == FlowRunSource.RecordedSteps ? RecordedCount : 0;

    /// <summary>Concluídos. Numa parada, os anteriores ao atual (o atual pode ter parado no meio).</summary>
    public int Approved => RunState == FlowRunState.Passed ? Total : Math.Min(Math.Max(0, CurrentStep - 1), Total);

    public int CurrentDisplay => Math.Min(Math.Max(CurrentStep, RunState == FlowRunState.Passed ? Total : 0), Total);

    public double Fraction => Total > 0 ? (double)Approved / Total : 0;

    public FlowStepState StateOf(int number)
    {
        if (Source != FlowRunSource.RecordedSteps)
        {
            return FlowStepState.Pending;
        }

        return RunState switch
        {
            FlowRunState.Passed => FlowStepState.Passed,
            FlowRunState.Running => number < CurrentStep ? FlowStepState.Passed : number == CurrentStep ? FlowStepState.Running : FlowStepState.Pending,
            FlowRunState.Failed => number < CurrentStep ? FlowStepState.Passed : number == CurrentStep ? FlowStepState.Failed : FlowStepState.Pending,
            _ => number < CurrentStep ? FlowStepState.Passed : FlowStepState.Pending,
        };
    }
}

/// <summary>
/// Execução de fluxo (a sheet "Executar fluxo" e a "Estrutura do fluxo" do
/// Mac): os passos gravados (<c>codegen.steps</c>), rodar (<c>flow.run</c>) ou
/// um flow do Maestro (<c>flow.maestro_run</c>), parar, o console do runner
/// (<c>flow.log</c>), o andamento (<c>flow.step</c>) e o fim
/// (<c>flow.finished</c>), exportar como flow do Maestro e copiar o resumo.
/// Android pelo localizador; iPhone por coordenada, pelo WebDriverAgent.
/// </summary>
public sealed class FlowRunnerViewModel : PageViewModel
{
    public const int MaxLogLines = 5000;

    public const string IosNote =
        "No iPhone, os passos gravados rodam por coordenada, pelo WebDriverAgent: ligue o espelho do iPhone antes (ele sobe o WDA). Abrir o app do zero só vale no Android.";

    private FlowRunState _runState;
    private FlowRunSource _source;
    private int _currentStep;
    private int _reportedTotal;
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _lastLogAt;
    private bool _launchApp;
    private string _flowName = "fluxo";
    private string? _notice;
    private string? _exportedPath;
    private string? _runningFile;

    public FlowRunnerViewModel(EngineSession session)
        : base(session)
    {
        RefreshStepsCommand = new AsyncRelayCommand(RefreshStepsAsync);
        RunCommand = new AsyncRelayCommand(RunAsync, () => CanRun);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsRunning);
        ExportMaestroCommand = new AsyncRelayCommand(ExportMaestroAsync, () => Steps.Count > 0);
        session.Notification += OnNotification;
        Steps.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanExport));
        Log.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasLog));
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EngineSession.Platform))
            {
                OnPropertyChanged(nameof(IsIos));
                OnPropertyChanged(nameof(DeviceLine));
            }
            else if (e.PropertyName == nameof(EngineSession.DeviceId))
            {
                OnPropertyChanged(nameof(DeviceLine));
                OnPropertyChanged(nameof(CanRun));
                OnPropertyChanged(nameof(CanRunMaestro));
                RunCommand.NotifyCanExecuteChanged();
            }
        };
    }

    public IAsyncRelayCommand RefreshStepsCommand { get; }

    public IAsyncRelayCommand RunCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    public IAsyncRelayCommand ExportMaestroCommand { get; }

    /// <summary>Relógio do resumo de tempo. Os testes fixam.</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    public ObservableCollection<FlowStepRow> Steps { get; } = [];

    public ObservableCollection<FlowLogLine> Log { get; } = [];

    public bool IsIos => MirrorViewModel.IsIos(Session.Platform);

    public string DeviceLine => Session.DeviceId is { } id
        ? $"{(IsIos ? "iPhone" : "Android")} {id}{(IsIos ? " · por coordenada (WDA)" : " · pelo localizador")}"
        : "Nenhum aparelho escolhido: escolha um no Início.";

    public FlowRunState RunState
    {
        get => _runState;
        private set
        {
            if (_runState == value)
            {
                return;
            }

            // Os passos mudam antes do estado: quem lê RunState (outra thread,
            // um teste) já encontra o destaque final, nunca o meio da troca.
            var p = new FlowRunProgress(value, _currentStep, _reportedTotal, Source, Steps.Count);
            foreach (var row in Steps)
            {
                row.State = p.StateOf(row.Number);
            }

            if (SetProperty(ref _runState, value))
            {
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(Badge));
                OnPropertyChanged(nameof(CanRun));
                OnPropertyChanged(nameof(CanRunMaestro));
                RunCommand.NotifyCanExecuteChanged();
                StopCommand.NotifyCanExecuteChanged();
                ProgressChanged();
            }
        }
    }

    public FlowRunSource Source
    {
        get => _source;
        private set => SetProperty(ref _source, value);
    }

    public bool IsRunning => RunState == FlowRunState.Running;

    /// <summary>Há passos gravados: exportar e copiar o resumo ficam ligados.</summary>
    public bool CanExport => Steps.Count > 0;

    public bool HasLog => Log.Count > 0;

    public bool CanRun => !IsRunning && Steps.Count > 0 && Session.DeviceId is not null;

    /// <summary>Flow do Maestro: não depende de passos gravados, só do aparelho.</summary>
    public bool CanRunMaestro => !IsRunning && Session.DeviceId is not null;

    public string Badge => RunState switch
    {
        FlowRunState.Running => "Em execução",
        FlowRunState.Passed => "Concluído",
        FlowRunState.Failed => "Falha",
        _ => "Pronto",
    };

    /// <summary>Abre o app gravado do zero antes do primeiro passo (Android, runner de localizador).</summary>
    public bool LaunchApp
    {
        get => _launchApp;
        set => SetProperty(ref _launchApp, value);
    }

    /// <summary>Nome do flow exportado (vira o nome do arquivo em Documentos\Mo baile\flows).</summary>
    public string FlowName
    {
        get => _flowName;
        set => SetProperty(ref _flowName, value ?? string.Empty);
    }

    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    /// <summary>Arquivo do último flow exportado, para abrir a pasta.</summary>
    public string? ExportedPath
    {
        get => _exportedPath;
        private set
        {
            if (SetProperty(ref _exportedPath, value))
            {
                OnPropertyChanged(nameof(HasExportedPath));
            }
        }
    }

    public bool HasExportedPath => !string.IsNullOrEmpty(ExportedPath);

    public FlowRunProgress Progress => new(RunState, _currentStep, _reportedTotal, Source, Steps.Count);

    public double ProgressPercent => Progress.Fraction * 100;

    public string ProgressText
    {
        get
        {
            var p = Progress;
            if (p.Total == 0)
            {
                return IsRunning ? "começando…" : string.Empty;
            }

            return $"passo {p.CurrentDisplay} de {p.Total}";
        }
    }

    public string StepsLine => Steps.Count == 1 ? "1 passo gravado" : $"{Steps.Count} passos gravados";

    public string RunTitle => Source == FlowRunSource.Maestro && _runningFile is not null
        ? $"Flow do Maestro · {_runningFile}"
        : "Passos gravados";

    /// <summary>"2 aprovados · 0 falhas · tempo 3,4 s": conta o que aconteceu de fato.</summary>
    public string SummaryLine
    {
        get
        {
            var aprovados = Progress.Approved;
            var falhas = RunState == FlowRunState.Failed ? 1 : 0;
            var segundos = 0.0;
            if (_startedAt is { } inicio)
            {
                var fim = IsRunning ? Clock() : _lastLogAt ?? inicio;
                segundos = Math.Max(0, (fim - inicio).TotalSeconds);
            }

            var tempo = segundos.ToString("0.0", CultureInfo.GetCultureInfo("pt-BR"));
            return $"{aprovados} {(aprovados == 1 ? "aprovado" : "aprovados")} · {falhas} {(falhas == 1 ? "falha" : "falhas")} · tempo {tempo} s";
        }
    }

    /// <summary>O relógio da tela avisa a cada segundo enquanto roda: o tempo do resumo anda.</summary>
    public void Tick()
    {
        if (IsRunning)
        {
            OnPropertyChanged(nameof(SummaryLine));
        }
    }

    /// <summary>Resumo para copiar: "1. click Continuar", um por linha.</summary>
    public string CopySummary() => string.Join("\n", Steps.Select(s => $"{s.Number}. {s.Summary}"));

    /// <summary>O console inteiro, para copiar.</summary>
    public string LogText() => string.Join("\n", Log.Select(l => l.Text));

    /// <summary>Ao abrir a tela: os passos gravados e se já há uma execução em andamento.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (!Session.IsReady)
        {
            return;
        }

        await RefreshStepsAsync().ConfigureAwait(true);
        await GuardAsync(async () =>
        {
            var status = await Session.CallAsync<FlowStatus>("flow.status").ConfigureAwait(true);
            if (status.Running && !IsRunning)
            {
                // Começou fora desta tela (outra sessão do motor): mostra como rodando.
                _startedAt ??= Clock();
                RunState = FlowRunState.Running;
            }
            else if (!status.Running && IsRunning)
            {
                RunState = FlowRunState.Idle;
            }
        }).ConfigureAwait(true);
    }

    private Task RefreshStepsAsync() => GuardAsync(async () =>
    {
        var lista = await Session.CallAsync<RecordedStepList>("codegen.steps").ConfigureAwait(true);
        HomeViewModel.Replace(Steps, lista.Steps.Select((s, i) => new FlowStepRow(i + 1, s)));
        OnPropertyChanged(nameof(StepsLine));
        OnPropertyChanged(nameof(CanRun));
        RunCommand.NotifyCanExecuteChanged();
        ExportMaestroCommand.NotifyCanExecuteChanged();
        ProgressChanged();
    });

    private void BeginRun(FlowRunSource source, string? file)
    {
        Log.Clear();
        _currentStep = 0;
        _reportedTotal = 0;
        _lastLogAt = null;
        _runningFile = file;
        Source = source;
        _startedAt = Clock();
        Notice = null;
        OnPropertyChanged(nameof(RunTitle));
        RunState = FlowRunState.Running;
        ProgressChanged();
    }

    private async Task RunAsync()
    {
        BeginRun(FlowRunSource.RecordedSteps, null);
        var parametros = new Dictionary<string, object?>();
        if (LaunchApp && !IsIos)
        {
            parametros["launch_app"] = true;
        }

        var ok = await GuardAsync(async () =>
        {
            var inicio = await Session.CallAsync<FlowRunStarted>("flow.run", parametros).ConfigureAwait(true);
            if (IsRunning)
            {
                Notice = $"Executando {inicio.Steps} {(inicio.Steps == 1 ? "passo" : "passos")} pelo runner {(inicio.Runner == "coordinates" ? "de coordenadas" : "de localizador")}…";
            }
        }).ConfigureAwait(true);
        if (!ok && IsRunning)
        {
            RunState = FlowRunState.Failed;
        }
    }

    /// <summary>Roda um flow do Maestro (.yaml) no aparelho, pelo runner do motor e sem rede.</summary>
    public async Task RunMaestroAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (IsRunning)
        {
            return;
        }

        BeginRun(FlowRunSource.Maestro, System.IO.Path.GetFileName(path));
        var ok = await GuardAsync(async () =>
        {
            var resumo = await Session.CallAsync<MaestroFlowSummary>(
                "flow.maestro_run", new Dictionary<string, object?> { ["path"] = path }).ConfigureAwait(true);
            if (resumo.Steps.Count > 0 && _reportedTotal == 0)
            {
                _reportedTotal = resumo.Steps.Count;
                ProgressChanged();
            }

            if (IsRunning)
            {
                Notice = $"Rodando {System.IO.Path.GetFileName(path)}…";
            }
        }).ConfigureAwait(true);
        if (!ok && IsRunning)
        {
            RunState = FlowRunState.Failed;
        }
    }

    private Task StopAsync() => GuardAsync(async () =>
    {
        await Session.CallAsync("flow.stop").ConfigureAwait(true);
        Notice = "Interrupção pedida: para depois do passo atual.";
    });

    private Task ExportMaestroAsync() => GuardAsync(async () =>
    {
        var nome = string.IsNullOrWhiteSpace(FlowName) ? "fluxo" : FlowName.Trim();
        var exportado = await Session.CallAsync<MaestroExport>(
            "flow.maestro_export", new Dictionary<string, object?> { ["save"] = true, ["name"] = nome }).ConfigureAwait(true);
        ExportedPath = exportado.Path;
        var arquivo = exportado.Path is { } p ? $"flows\\{System.IO.Path.GetFileName(p)}" : "flows";
        Notice = exportado.Variables.Count == 0
            ? $"Flow salvo em {arquivo}."
            : $"Flow salvo em {arquivo} · pede {string.Join(", ", exportado.Variables)} em env.";
    });

    private void OnNotification(EngineNotification n)
    {
        switch (n.Method)
        {
            case "flow.log":
                Append("RUN", EngineJson.Deserialize<FlowLogNotice>(n.Params).Line);
                break;
            case "flow.step":
                // Só durante a execução: um aviso atrasado não move o destaque de uma que terminou.
                if (IsRunning)
                {
                    var passo = EngineJson.Deserialize<FlowStepNotice>(n.Params);
                    _currentStep = passo.Index;
                    _reportedTotal = passo.Total;
                    ProgressChanged();
                }

                break;
            case "flow.finished":
                var fim = EngineJson.Deserialize<FlowFinishedNotice>(n.Params);

                // Parar não é falhar: volta ao ocioso, com a parada no log.
                var estado = fim.Cancelled ? FlowRunState.Idle : fim.Success ? FlowRunState.Passed : FlowRunState.Failed;
                var prefixo = fim.Cancelled ? "STOP" : fim.Success ? "PASS" : "FAIL";

                // Log e aviso antes do estado: o estado final é o último a mudar,
                // e quem espera por ele já encontra o resto pronto.
                Notice = fim.Message;
                Append(prefixo, fim.Message);
                RunState = estado;
                ProgressChanged();
                break;
        }
    }

    private void Append(string prefix, string message)
    {
        var agora = Clock();
        _lastLogAt = agora;
        Log.Add(new FlowLogLine(agora, prefix, message));
        while (Log.Count > MaxLogLines)
        {
            Log.RemoveAt(0);
        }

        OnPropertyChanged(nameof(SummaryLine));
    }

    private void ProgressChanged()
    {
        var p = Progress;
        foreach (var row in Steps)
        {
            row.State = p.StateOf(row.Number);
        }

        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(SummaryLine));
    }
}
