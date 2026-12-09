using System.Collections.ObjectModel;
using System.ComponentModel;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Operação da aba que trava trocar de projeto (a do Mac: loading, opening, inspecting, configuring, trusting).</summary>
public enum ExecOperation
{
    None,
    Loading,
    Opening,
    Inspecting,
    Configuring,
    Trusting,
}

/// <summary>
/// Diálogo pendente: "Confiar neste projeto?" (<see cref="IsTrust"/>) ou
/// "Rodar mesmo assim?" (hub não confirmado). A confiança mostra o que vai rodar.
/// </summary>
public sealed record ExecConfirmation
{
    public bool IsTrust { get; init; }

    /// <summary>Confiança: true repete o <c>run.start</c>; false chama <c>project.trust</c> e refaz o doctor.</summary>
    public bool ThenRun { get; init; }
    public string ProjectId { get; init; } = string.Empty;
    public string ProjectName { get; init; } = string.Empty;
    public string? Interpreter { get; init; }
    public string? Entry { get; init; }
    public string? WorkingDir { get; init; }
    public string? Message { get; init; }

    /// <summary>Hub: o <c>run.start</c> que pediu a confirmação já levava <c>trusted: true</c>.</summary>
    public bool Trusted { get; init; }

    public string Title => IsTrust ? "Confiar neste projeto?" : "Rodar mesmo assim?";

    public string ConfirmLabel => !IsTrust ? "Rodar mesmo assim" : ThenRun ? "Confiar e rodar" : "Confiar e verificar";

    public string Body => IsTrust
        ? $"Rodar executa o código de {ProjectName} nesta máquina, com as suas permissões, como o PyCharm faz. Confie só em projetos que você conhece."
        : "Não consegui provar que a config ativa roda só nesta máquina. Rodar mesmo assim?";
}

/// <summary>
/// Aba Execução: o projeto de automação do dono (pasta com o <c>main</c>), a
/// leitura do <c>main</c>, o interpretador, o doctor, a confiança e a execução
/// com console ao vivo, como o <c>EngineSession</c> do Mac faz.
/// </summary>
public sealed class ExecutionViewModel : PageViewModel
{
    public const int ConsoleLimit = 5000;

    private bool _loadedOnce;
    private ExecOperation _operation;
    private string? _currentProjectId;
    private ExecInspection? _inspection;
    private ExecDoctor? _doctor;
    private bool _doctorRunning;
    private string? _doctorProgress;
    private string? _doctorToken;
    private int _progressSequence;
    private CancellationTokenSource? _doctorCts;
    private Task? _doctorTask;
    private int _droppedLines;
    private string? _activeRunId;
    private DateTimeOffset _runStartedAt;
    private string? _runFolder;
    private string? _runDeviceId;
    private string? _runVideoWarning;
    private bool _starting;
    private string? _adoptedRunId;
    private bool _stopping;
    private ExecRunFinished? _lastResult;
    private bool _recordVideo = true;
    private bool _useSessionDevice;
    private ExecConfirmation? _confirmation;
    private string? _notice;
    private string _elapsedText = "00:00";

    public ExecutionViewModel(EngineSession session)
        : base(session)
    {
        session.Notification += OnNotification;
        session.PropertyChanged += OnSessionChanged;
    }

    /// <summary>Relógio da contagem do tempo decorrido (os testes trocam).</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    /// <summary>Recentes: o aberto mais recentemente primeiro.</summary>
    public ObservableCollection<ExecProject> Projects { get; } = [];

    /// <summary>Console da execução: as últimas <see cref="ConsoleLimit"/> linhas.</summary>
    public ObservableCollection<ConsoleLine> Console { get; } = [];

    public ExecOperation Operation
    {
        get => _operation;
        private set
        {
            if (SetProperty(ref _operation, value))
            {
                RaiseDerived();
            }
        }
    }

    public ExecProject? CurrentProject =>
        (_currentProjectId is { } id ? Projects.FirstOrDefault(p => p.Id == id) : null) ?? _inspection?.Project;

    public bool HasProject => CurrentProject is not null;

    public ExecInspection? Inspection
    {
        get => _inspection;
        private set
        {
            if (SetProperty(ref _inspection, value))
            {
                Candidates = value?.Interpreter.Candidates.Select(c => new CandidateRow(c)).ToList() ?? [];
                Configs = value?.Configs.Select(c => new ConfigRow(c)).ToList() ?? [];
                Suites = value?.Suites.Select((s, i) => new SuiteRow(i + 1, s)).ToList() ?? [];
                OnPropertyChanged(nameof(Candidates));
                OnPropertyChanged(nameof(Configs));
                OnPropertyChanged(nameof(Suites));
                RaiseDerived();
            }
        }
    }

    public bool HasInspection => _inspection is not null;

    public IReadOnlyList<CandidateRow> Candidates { get; private set; } = [];

    public IReadOnlyList<ConfigRow> Configs { get; private set; } = [];

    public IReadOnlyList<SuiteRow> Suites { get; private set; } = [];

    public IReadOnlyList<ExecProblem> Problems => _inspection?.Problems ?? [];

    public bool HasProblems => Problems.Count > 0;

    public string ProblemsText => string.Join("\n", Problems.Select(p =>
        p.File is { } f ? $"{f}{(p.Line is { } l ? $":{l}" : string.Empty)}: {p.Message}" : p.Message));

    public string EntryText => _inspection is not { } i
        ? string.Empty
        : i.Entry.Found && i.Entry.File is { } f
            ? f + (i.Entry.Function is { } fn ? $" → {fn}()" : string.Empty)
            : "Não achei o arquivo de entrada (main.py, run.py ou __main__.py na raiz).";

    public string InterpreterText => _inspection?.Interpreter is not { } it
        ? string.Empty
        : it.Path is { } p
            ? p + (it.Exists ? string.Empty : " (esse caminho não existe nesta máquina)")
            : "Nenhum interpretador encontrado na run configuration, no SDK do PyCharm nem em .venv/venv.";

    public string InterpreterSourceText => ExecutionText.InterpreterSource(_inspection?.Interpreter.Source);

    public bool IsManualInterpreter => _inspection?.Interpreter.IsManual == true;

    public string WorkingDirText => _inspection?.WorkingDir ?? _inspection?.Project.Root ?? string.Empty;

    public string ActiveConfigText => _inspection?.ActiveConfig is { } a ? $"ativa: {a}" : "nenhuma config ativa";

    public string HubText => _inspection is { } i
        ? ExecutionText.HubLabel(i.RunHub) + (i.HubReason is { Length: > 0 } r ? $" · {r}" : string.Empty)
        : string.Empty;

    public string UnusedSuitesText => _inspection is { UnusedSuites.Count: > 0 } i
        ? "Definidas e não chamadas pelo main: " + string.Join(", ", i.UnusedSuites)
        : string.Empty;

    public string SuitesHeader => _inspection is { } i
        ? $"{i.Suites.Sum(s => s.Runs.Count)} execuções, {i.Suites.Sum(s => s.Runs.Count(r => !r.Found))} sem feature"
        : string.Empty;

    // --- Doctor ---

    public ExecDoctor? Doctor
    {
        get => _doctor;
        private set
        {
            if (SetProperty(ref _doctor, value))
            {
                DoctorRows = value?.Checks.Select(c => new DoctorRow(c)).ToList() ?? [];
                OnPropertyChanged(nameof(DoctorRows));
                OnPropertyChanged(nameof(DoctorSummaryText));
                OnPropertyChanged(nameof(DoctorNeedsTrust));
                OnPropertyChanged(nameof(DoctorReadyText));
            }
        }
    }

    public IReadOnlyList<DoctorRow> DoctorRows { get; private set; } = [];

    public string DoctorSummaryText => _doctor is { } d ? ExecutionText.DoctorSummary(d.Summary) : string.Empty;

    public string DoctorReadyText => _doctor is not { } d ? string.Empty : d.Ready ? "Pronto para rodar" : "Ainda falta algo";

    /// <summary>Alguma checagem esperou a confiança e o projeto ainda não é confiável.</summary>
    public bool DoctorNeedsTrust => _doctor?.NeedsTrust == true && CurrentProject?.Trusted != true;

    public bool DoctorRunning
    {
        get => _doctorRunning;
        private set
        {
            if (SetProperty(ref _doctorRunning, value))
            {
                RaiseDerived();
            }
        }
    }

    public string? DoctorProgress
    {
        get => _doctorProgress;
        private set => SetProperty(ref _doctorProgress, value);
    }

    // --- Execução ---

    public bool IsRunning => _activeRunId is not null;

    public string? ActiveRunId => _activeRunId;

    public bool Starting
    {
        get => _starting;
        private set
        {
            if (SetProperty(ref _starting, value))
            {
                RaiseDerived();
            }
        }
    }

    public bool Stopping
    {
        get => _stopping;
        private set
        {
            if (SetProperty(ref _stopping, value))
            {
                RaiseDerived();
            }
        }
    }

    public string? RunFolder => _runFolder;

    public string RunVideoWarning => _runVideoWarning ?? string.Empty;

    public bool HasRunVideoWarning => IsRunning && !string.IsNullOrEmpty(_runVideoWarning);

    public string RunningText => IsRunning
        ? $"Rodando{(CurrentProject is { } p ? $" {p.Name}" : string.Empty)} em {_runDeviceId ?? "aparelho escolhido pelo motor"}{(Stopping ? " · parando…" : string.Empty)}"
        : string.Empty;

    public string ElapsedText
    {
        get => _elapsedText;
        private set => SetProperty(ref _elapsedText, value);
    }

    public ExecRunFinished? LastResult
    {
        get => _lastResult;
        private set
        {
            if (SetProperty(ref _lastResult, value))
            {
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(HasResult));
            }
        }
    }

    public ExecResultSummary? Summary => _lastResult is { } r ? new ExecResultSummary(r) : null;

    public bool HasResult => _lastResult is not null && !IsRunning;

    public bool RecordVideo
    {
        get => _recordVideo;
        set => SetProperty(ref _recordVideo, value);
    }

    /// <summary>Rodar no aparelho escolhido no app; desligado, o motor decide (o <c>udid</c> da config ativa).</summary>
    public bool UseSessionDevice
    {
        get => _useSessionDevice;
        set
        {
            if (SetProperty(ref _useSessionDevice, value))
            {
                OnPropertyChanged(nameof(TargetText));
            }
        }
    }

    public string? TargetDeviceId => _useSessionDevice ? Session.DeviceId : null;

    public bool HasSessionDevice => !string.IsNullOrEmpty(Session.DeviceId);

    public string SessionDeviceLabel => HasSessionDevice ? $"Usar o aparelho do app ({Session.DeviceId})" : "Nenhum aparelho escolhido no app";

    public string TargetText
    {
        get
        {
            if (TargetDeviceId is { } alvo)
            {
                return alvo;
            }

            var udid = _inspection?.ActiveConfiguration?.Values.TryGetValue("udid", out var v) == true ? EngineJson.Display(v) : null;
            return udid is { Length: > 0 } and not "dinâmico" ? $"Automático ({udid})" : "Automático";
        }
    }

    /// <summary>A execução mira o iPhone: no Windows não há gravação de tela do iPhone.</summary>
    public bool IsIosRun
    {
        get
        {
            var plataforma = _inspection?.ActiveConfiguration?.Platform;
            return plataforma == "ios" || (plataforma is null && Session.Platform == "ios");
        }
    }

    public string IosVideoNote => "Execução no iPhone sai sem vídeo: no Windows não há gravação da tela do iPhone. O console e o resumo continuam.";

    public ExecConfirmation? Confirmation
    {
        get => _confirmation;
        private set => SetProperty(ref _confirmation, value);
    }

    /// <summary>Aviso curto do que acabou de acontecer (a barra de status do Mac).</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    public int DroppedLines => _droppedLines;

    public string DroppedNotice => _droppedLines switch
    {
        0 => string.Empty,
        1 => "1 linha antiga descartada",
        _ => $"{_droppedLines.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))} linhas antigas descartadas",
    };

    public bool HasConsole => Console.Count > 0;

    /// <summary>Por que o Rodar está bloqueado, ou nulo.</summary>
    public string? RunBlockReason => ExecutionText.RunBlockReason(_inspection, Session.IsReady, _operation != ExecOperation.None || _starting);

    public string RunBlockText => IsRunning ? string.Empty : RunBlockReason ?? string.Empty;

    public bool CanRun => !IsRunning && !_starting && _operation == ExecOperation.None && RunBlockReason is null;

    public bool CanStop => IsRunning && !_stopping;

    /// <summary>Trocar ou esquecer o projeto: nada rodando nem começando.</summary>
    public bool ProjectFree => Session.IsReady && !IsRunning && !_starting && _operation == ExecOperation.None;

    public bool CanForget => ProjectFree && CurrentProject is not null;

    public bool CanConfigure => HasInspection && ProjectFree;

    public bool CanDoctor => HasInspection && !DoctorRunning && !IsRunning && !_starting;

    /// <summary>Por que trocar de projeto está travado, ou vazio.</summary>
    public string ProjectLockText => IsRunning ? "Espere a execução terminar (ou pare) para trocar de projeto."
        : _starting ? "Espere a execução começar."
        : _operation == ExecOperation.Trusting ? "Aguarde: marcando o projeto como confiável."
        : _operation != ExecOperation.None ? "Aguarde: lendo o projeto."
        : string.Empty;

    public string OperationText => _operation switch
    {
        ExecOperation.Loading => "Carregando os projetos…",
        ExecOperation.Opening => "Abrindo o projeto…",
        ExecOperation.Inspecting => "Lendo o main…",
        ExecOperation.Configuring => "Trocando o interpretador…",
        ExecOperation.Trusting => "Marcando como confiável…",
        _ => _starting ? "Começando a execução…" : string.Empty,
    };

    public bool IsWorking => _operation != ExecOperation.None || _starting;

    // ------------------------------------------------------------- carga

    /// <summary>Primeira visita: <c>project.list</c>, o mais recente aberto, <c>run.status</c>, leitura e doctor do que faltar.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (!Session.IsReady)
        {
            return;
        }

        if (!_loadedOnce)
        {
            Operation = ExecOperation.Loading;
            try
            {
                var lista = await Session.CallAsync<ExecProjectList>("project.list").ConfigureAwait(true);
                Projects.Clear();
                foreach (var p in lista.Projects)
                {
                    Projects.Add(p);
                }

                _loadedOnce = true;
            }
            catch (EngineException exc)
            {
                Error = exc.Message;
                return;
            }
            finally
            {
                Operation = ExecOperation.None;
            }

            if (_currentProjectId is null && Projects.Count > 0)
            {
                Select(Projects[0]);
            }
        }

        await RefreshRunStatusAsync().ConfigureAwait(true);
        if (_currentProjectId is null || _operation != ExecOperation.None)
        {
            return;
        }

        if (_inspection is null)
        {
            await InspectAsync().ConfigureAwait(true);
        }

        if (_inspection is not null && _doctor is null && !DoctorRunning)
        {
            await RunDoctorAsync().ConfigureAwait(true);
        }
    }

    // ------------------------------------------------------------- projeto

    /// <summary>Abre uma pasta (Abrir projeto… ou um recente): registro, leitura do main e doctor.</summary>
    public async Task OpenProjectAsync(string path)
    {
        if (!ProjectFree || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        Operation = ExecOperation.Opening;
        Error = null;
        await CancelDoctorAsync().ConfigureAwait(true);
        try
        {
            var aberto = await Session.CallAsync<ExecProjectResult>("project.open", new Dictionary<string, object?> { ["path"] = path }).ConfigureAwait(true);
            if (aberto.Project is not { } projeto)
            {
                return;
            }

            _loadedOnce = true;
            Operation = ExecOperation.None;
            Select(projeto);
            Notice = $"Projeto {projeto.Name} aberto";
        }
        catch (EngineException exc)
        {
            Error = exc.Message;
            return;
        }
        finally
        {
            Operation = ExecOperation.None;
        }

        await InspectAsync().ConfigureAwait(true);
        await RunDoctorAsync().ConfigureAwait(true);
    }

    /// <summary>Tira o projeto da lista. Nada na pasta do projeto é apagado.</summary>
    public async Task ForgetCurrentAsync()
    {
        if (CurrentProject is not { } projeto || !ProjectFree)
        {
            return;
        }

        await CancelDoctorAsync().ConfigureAwait(true);
        try
        {
            await Session.CallAsync<ExecForgotten>("project.forget", new Dictionary<string, object?> { ["project_id"] = projeto.Id }).ConfigureAwait(true);
            if (Projects.FirstOrDefault(p => p.Id == projeto.Id) is { } item)
            {
                Projects.Remove(item);
            }

            _currentProjectId = null;
            Inspection = null;
            Doctor = null;
            Error = null;
            LastResult = null;
            ClearConsole();
            RaiseDerived();
            Notice = $"{projeto.Name} saiu da lista. A pasta do projeto não foi tocada.";
        }
        catch (EngineException exc)
        {
            Error = exc.Message;
        }
    }

    public async Task InspectAsync()
    {
        if (_currentProjectId is not { } id)
        {
            return;
        }

        Operation = ExecOperation.Inspecting;
        try
        {
            var leitura = await Session.CallAsync<ExecInspection>("project.inspect", new Dictionary<string, object?> { ["project_id"] = id }).ConfigureAwait(true);
            if (_currentProjectId == id)
            {
                Inspection = leitura;
                UpsertKeepingOrder(leitura.Project);
            }
        }
        catch (EngineException exc)
        {
            Error = exc.Message;
        }
        finally
        {
            Operation = ExecOperation.None;
        }
    }

    /// <summary>Escolha manual do interpretador (caminho) ou volta à detecção (nulo). Refaz o doctor.</summary>
    public async Task ConfigureInterpreterAsync(string? interpreter)
    {
        if (_currentProjectId is not { } id || !ProjectFree)
        {
            return;
        }

        Operation = ExecOperation.Configuring;
        Error = null;
        await CancelDoctorAsync().ConfigureAwait(true);
        try
        {
            var leitura = await Session.CallAsync<ExecInspection>("project.configure",
                new Dictionary<string, object?> { ["project_id"] = id, ["interpreter"] = interpreter }).ConfigureAwait(true);
            if (_currentProjectId != id)
            {
                return;
            }

            Inspection = leitura;
            UpsertKeepingOrder(leitura.Project);
            Notice = leitura.Interpreter.IsManual
                ? $"Interpretador escolhido: {leitura.Interpreter.Path}"
                : "Interpretador volta a ser o detectado";
        }
        catch (EngineException exc)
        {
            Error = exc.Message;
            return;
        }
        finally
        {
            Operation = ExecOperation.None;
        }

        await RunDoctorAsync().ConfigureAwait(true);
    }

    // ------------------------------------------------------------- doctor

    /// <summary>Pré-requisitos, com o progresso do motor. O doctor em voo é cancelado e refeito.</summary>
    public async Task RunDoctorAsync()
    {
        await CancelDoctorAsync().ConfigureAwait(true);
        if (_currentProjectId is not { } id || !Session.IsReady)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _doctorCts = cts;
        var tarefa = PerformDoctorAsync(id, cts.Token);
        _doctorTask = tarefa;
        await tarefa.ConfigureAwait(true);
        if (ReferenceEquals(_doctorTask, tarefa))
        {
            _doctorTask = null;
            _doctorCts = null;
        }

        cts.Dispose();
    }

    /// <summary>Cancela o doctor em voo (o motor recebe <c>$/cancelRequest</c>) e espera ele soltar o estado.</summary>
    public async Task CancelDoctorAsync()
    {
        if (_doctorTask is not { } tarefa)
        {
            return;
        }

        try
        {
            await _doctorCts!.CancelAsync().ConfigureAwait(true);
        }
        catch (ObjectDisposedException)
        {
        }

        await tarefa.ConfigureAwait(true);
        if (ReferenceEquals(_doctorTask, tarefa))
        {
            _doctorTask = null;
            _doctorCts = null;
        }
    }

    private async Task PerformDoctorAsync(string id, CancellationToken token)
    {
        _progressSequence++;
        var progresso = $"project.doctor-{_progressSequence}";
        _doctorToken = progresso;
        DoctorRunning = true;
        DoctorProgress = "Conferindo o projeto…";
        try
        {
            var p = new Dictionary<string, object?> { ["project_id"] = id, ["progress_token"] = progresso };
            if (TargetDeviceId is { } alvo)
            {
                p["device_id"] = alvo;
            }

            var resultado = await Session.CallAsync<ExecDoctor>("project.doctor", p, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested && _currentProjectId == id)
            {
                Doctor = resultado;
                if (resultado.Trusted)
                {
                    MarkTrusted(id);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (EngineException exc)
        {
            if (!token.IsCancellationRequested)
            {
                Error = exc.Message;
            }
        }
        finally
        {
            if (_doctorToken == progresso)
            {
                _doctorToken = null;
                DoctorRunning = false;
                DoctorProgress = null;
            }
        }
    }

    // ------------------------------------------------------------- confiança

    /// <summary>"Confiar no projeto e verificar": abre o mesmo diálogo do Rodar, com a leitura de agora.</summary>
    public async Task RequestTrustForDoctorAsync()
    {
        if (_inspection is null || !ProjectFree)
        {
            return;
        }

        await RequestFreshTrustAsync(null, thenRun: false).ConfigureAwait(true);
    }

    /// <summary>Relê o projeto: o motor grava a impressão do que roda no momento da confirmação, e o diálogo mostra isso.</summary>
    private async Task RequestFreshTrustAsync(string? message, bool thenRun)
    {
        await CancelDoctorAsync().ConfigureAwait(true);
        await InspectAsync().ConfigureAwait(true);
        if (_inspection is not { } i)
        {
            return;
        }

        Confirmation = new ExecConfirmation
        {
            IsTrust = true,
            ThenRun = thenRun,
            ProjectId = i.Project.Id,
            ProjectName = i.Project.Name,
            Interpreter = i.Interpreter.Path,
            Entry = i.Entry.File ?? i.Project.Entry,
            WorkingDir = i.WorkingDir ?? i.Project.Root,
            Message = message,
        };
    }

    /// <summary>O dono confirmou o diálogo.</summary>
    public async Task ConfirmAsync(ExecConfirmation pedido)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        Confirmation = null;
        if (!pedido.IsTrust)
        {
            await StartRunAsync(pedido.Trusted, allowUnknownHub: true).ConfigureAwait(true);
        }
        else if (pedido.ThenRun)
        {
            await StartRunAsync(trusted: true).ConfigureAwait(true);
        }
        else
        {
            await TrustAsync(pedido.ProjectId).ConfigureAwait(true);
        }
    }

    public void CancelConfirmation() => Confirmation = null;

    /// <summary><c>project.trust</c> e o doctor de novo, com as checagens que esperavam a confiança.</summary>
    public async Task TrustAsync(string projectId)
    {
        Operation = ExecOperation.Trusting;
        try
        {
            var confiado = await Session.CallAsync<ExecProjectResult>("project.trust", new Dictionary<string, object?> { ["project_id"] = projectId }).ConfigureAwait(true);
            if (confiado.Project is { } p)
            {
                UpsertKeepingOrder(p);
            }
            else
            {
                MarkTrusted(projectId);
            }

            Notice = "Projeto marcado como confiável";
        }
        catch (EngineException exc)
        {
            Error = exc.Message;
            return;
        }
        finally
        {
            Operation = ExecOperation.None;
        }

        await RunDoctorAsync().ConfigureAwait(true);
    }

    // ------------------------------------------------------------- execução

    /// <summary>
    /// Roda o <c>main</c>. Projeto não confiável abre o diálogo e repete com
    /// <c>trusted: true</c>; hub não confirmado pede confirmação e repete com
    /// <c>allow_unknown_hub: true</c>.
    /// </summary>
    public async Task StartRunAsync(bool trusted = false, bool allowUnknownHub = false)
    {
        if (_inspection is not { } leitura || IsRunning || _starting || _operation != ExecOperation.None)
        {
            return;
        }

        Starting = true;
        _adoptedRunId = null;
        Error = null;
        LastResult = null;
        ClearConsole();
        var p = new Dictionary<string, object?> { ["project_id"] = leitura.Project.Id, ["record_video"] = _recordVideo };
        if (TargetDeviceId is { } alvo)
        {
            p["device_id"] = alvo;
        }

        if (trusted)
        {
            p["trusted"] = true;
        }

        if (allowUnknownHub)
        {
            p["allow_unknown_hub"] = true;
        }

        try
        {
            var inicio = await Session.CallAsync<ExecRunStarted>("run.start", p).ConfigureAwait(true);
            Starting = false;
            if (trusted)
            {
                MarkTrusted(leitura.Project.Id);
            }

            // Execução que falha na hora pode terminar antes desta resposta.
            if (_lastResult?.RunId == inicio.RunId)
            {
                return;
            }

            _adoptedRunId = null;
            SetActiveRun(inicio.RunId, inicio.StartedAt, inicio.Folder, inicio.DeviceId, inicio.Video?.Warning);
            Notice = $"Rodando {leitura.Project.Name}…";
        }
        catch (EngineException exc) when (exc.Code == "project_not_trusted")
        {
            Starting = false;
            await RequestFreshTrustAsync(exc.Message, thenRun: true).ConfigureAwait(true);
        }
        catch (EngineException exc) when (exc.Code == "hub_unknown")
        {
            Starting = false;
            Confirmation = new ExecConfirmation { IsTrust = false, Message = exc.Message, Trusted = trusted, ProjectId = leitura.Project.Id, ProjectName = leitura.Project.Name };
        }
        catch (EngineException exc)
        {
            Starting = false;
            Error = exc.Message;
        }
    }

    /// <summary>Para a execução; o <c>run.finished</c> chega depois com <c>cancelled</c>.</summary>
    public async Task StopRunAsync()
    {
        if (!IsRunning || _stopping)
        {
            return;
        }

        Stopping = true;
        Notice = "Parando a execução…";
        try
        {
            var parada = await Session.CallAsync<ExecRunStopped>("run.stop").ConfigureAwait(true);
            if (!parada.Running && !parada.Stopped)
            {
                // Já tinha acabado e o aviso se perdeu.
                SetActiveRun(null, null, null, null, null);
                Stopping = false;
            }
        }
        catch (EngineException exc)
        {
            Stopping = false;
            Error = exc.Message;
        }
    }

    /// <summary><c>run.status</c>: acerta o "rodando" com o motor (aviso perdido, motor que reiniciou).</summary>
    public async Task RefreshRunStatusAsync()
    {
        if (_starting || !Session.IsReady)
        {
            return;
        }

        ExecRunStatus status;
        try
        {
            status = await Session.CallAsync<ExecRunStatus>("run.status").ConfigureAwait(true);
        }
        catch (EngineException)
        {
            return;
        }

        if (_starting)
        {
            return;
        }

        if (status.Running && status.Run is { } ativa)
        {
            if (_activeRunId != ativa.RunId)
            {
                SetActiveRun(ativa.RunId, ativa.StartedAt, ativa.Folder, ativa.DeviceId, null);
            }

            Stopping = ativa.Stopping;
        }
        else if (IsRunning)
        {
            SetActiveRun(null, null, null, null, null);
            Stopping = false;
            if (status.Last is { } ultimo)
            {
                LastResult = ultimo;
            }
        }
        else if (_lastResult is null && status.Last is { } ultimo)
        {
            LastResult = ultimo;
        }
    }

    /// <summary>Atualiza o tempo decorrido (a página chama a cada segundo).</summary>
    public void Tick()
    {
        if (IsRunning)
        {
            ElapsedText = ExecutionText.Elapsed((Clock() - _runStartedAt).TotalSeconds);
        }
    }

    public void DismissResult() => LastResult = null;

    public void DismissError() => Error = null;

    public string ConsoleText => string.Join(Environment.NewLine, Console.Select(l => l.Text));

    // ------------------------------------------------------------- avisos do motor

    private void OnNotification(EngineNotification n)
    {
        switch (n.Method)
        {
            case "run.log":
                {
                    var linha = EngineJson.Deserialize<ExecRunLog>(n.Params);
                    if (AcceptsRun(linha.RunId))
                    {
                        AppendConsole(linha.Line);
                    }

                    break;
                }

            case "run.finished":
                {
                    var fim = EngineJson.Deserialize<ExecRunFinished>(n.Params);
                    if (AcceptsRun(fim.RunId))
                    {
                        ApplyFinished(fim);
                    }

                    break;
                }

            case "$/progress" when _doctorToken is { } token:
                {
                    var progresso = EngineJson.Deserialize<ProgressNotice>(n.Params);
                    if (progresso.Token.ValueKind == System.Text.Json.JsonValueKind.String && progresso.Token.GetString() == token
                        && !string.IsNullOrWhiteSpace(progresso.Message))
                    {
                        DoctorProgress = progresso.Message;
                    }

                    break;
                }

            default:
                break;
        }
    }

    /// <summary>
    /// A linha ou o fim é desta execução? Com a execução conhecida, só o
    /// <c>run_id</c> dela; durante o <c>run.start</c>, adota o primeiro que
    /// chegar. Sem <c>run_id</c> (motor antigo), aceita.
    /// </summary>
    private bool AcceptsRun(string? runId)
    {
        if (runId is null)
        {
            return true;
        }

        if (_activeRunId is { } ativa)
        {
            return ativa == runId;
        }

        if (!_starting)
        {
            return false;
        }

        if (_adoptedRunId is { } adotado)
        {
            return adotado == runId;
        }

        _adoptedRunId = runId;
        return true;
    }

    private void ApplyFinished(ExecRunFinished fim)
    {
        SetActiveRun(null, null, null, null, null);
        Stopping = false;
        LastResult = fim;
        var resumo = new ExecResultSummary(fim);
        Notice = resumo.Message.Length > 0 ? $"{resumo.Title}: {resumo.Message}" : $"Execução: {resumo.Title.ToLowerInvariant()}";
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EngineSession.Status))
        {
            if (!Session.IsReady)
            {
                LostWithEngine();
            }
            else if (!_loadedOnce)
            {
                // A aba abriu antes do motor subir: carrega quando ele fica pronto.
                _ = EnsureLoadedAsync();
            }

            RaiseDerived();
        }
        else if (e.PropertyName is nameof(EngineSession.DeviceId) or nameof(EngineSession.Platform))
        {
            OnPropertyChanged(nameof(HasSessionDevice));
            OnPropertyChanged(nameof(SessionDeviceLabel));
            OnPropertyChanged(nameof(TargetText));
            OnPropertyChanged(nameof(IsIosRun));
        }
    }

    /// <summary>Queda do motor: a execução morreu junto. A aba não pode continuar dizendo "rodando".</summary>
    private void LostWithEngine()
    {
        Starting = false;
        Stopping = false;
        _adoptedRunId = null;
        _doctorToken = null;
        DoctorRunning = false;
        DoctorProgress = null;
        if (_activeRunId is not { } ativa)
        {
            return;
        }

        var duracao = (Clock() - _runStartedAt).TotalSeconds;
        var pasta = _runFolder;
        SetActiveRun(null, null, null, null, null);
        LastResult = new ExecRunFinished
        {
            RunId = ativa,
            Status = "indeterminate",
            Folder = pasta,
            Message = "O motor encerrou durante a execução. Confira o console.log na pasta da execução.",
            DurationS = duracao,
        };
    }

    // ------------------------------------------------------------- estado

    private void SetActiveRun(string? runId, double? startedAt, string? folder, string? deviceId, string? videoWarning)
    {
        _activeRunId = runId;
        _runStartedAt = startedAt is { } s ? DateTimeOffset.FromUnixTimeMilliseconds((long)(s * 1000)) : Clock();
        _runFolder = folder;
        _runDeviceId = deviceId;
        _runVideoWarning = videoWarning;
        ElapsedText = runId is null ? "00:00" : ExecutionText.Elapsed((Clock() - _runStartedAt).TotalSeconds);
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(ActiveRunId));
        OnPropertyChanged(nameof(RunFolder));
        OnPropertyChanged(nameof(RunVideoWarning));
        OnPropertyChanged(nameof(HasRunVideoWarning));
        OnPropertyChanged(nameof(HasResult));
        RaiseDerived();
    }

    /// <summary>Troca de projeto: o que era do anterior sai da tela.</summary>
    private void Select(ExecProject projeto)
    {
        if (_currentProjectId != projeto.Id)
        {
            Inspection = null;
            Doctor = null;
            Error = null;
            if (!IsRunning)
            {
                LastResult = null;
                ClearConsole();
            }
        }

        _currentProjectId = projeto.Id;
        if (Projects.FirstOrDefault(p => p.Id == projeto.Id) is { } antigo)
        {
            Projects.Remove(antigo);
        }

        Projects.Insert(0, projeto);
        RaiseDerived();
    }

    private void UpsertKeepingOrder(ExecProject projeto)
    {
        var i = Projects.ToList().FindIndex(p => p.Id == projeto.Id);
        if (i >= 0)
        {
            Projects[i] = projeto;
        }
        else
        {
            Projects.Insert(0, projeto);
        }

        RaiseDerived();
    }

    private void MarkTrusted(string id)
    {
        var i = Projects.ToList().FindIndex(p => p.Id == id);
        if (i >= 0 && !Projects[i].Trusted)
        {
            Projects[i] = Projects[i] with { Trusted = true };
        }

        RaiseDerived();
    }

    private void AppendConsole(string line)
    {
        var limpa = line.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ');
        Console.Add(new ConsoleLine(limpa, ExecutionText.Tone(limpa)));
        if (Console.Count > ConsoleLimit)
        {
            Console.RemoveAt(0);
            _droppedLines++;
            OnPropertyChanged(nameof(DroppedLines));
            OnPropertyChanged(nameof(DroppedNotice));
        }

        if (Console.Count == 1)
        {
            OnPropertyChanged(nameof(HasConsole));
        }
    }

    private void ClearConsole()
    {
        Console.Clear();
        _droppedLines = 0;
        OnPropertyChanged(nameof(DroppedLines));
        OnPropertyChanged(nameof(DroppedNotice));
        OnPropertyChanged(nameof(HasConsole));
    }

    private void RaiseDerived()
    {
        foreach (var nome in DerivedNames)
        {
            OnPropertyChanged(nome);
        }
    }

    private static readonly string[] DerivedNames =
    [
        nameof(CurrentProject), nameof(HasProject), nameof(HasInspection), nameof(Problems), nameof(HasProblems), nameof(ProblemsText),
        nameof(EntryText), nameof(InterpreterText), nameof(InterpreterSourceText), nameof(IsManualInterpreter), nameof(WorkingDirText),
        nameof(ActiveConfigText), nameof(HubText), nameof(UnusedSuitesText), nameof(SuitesHeader), nameof(DoctorNeedsTrust),
        nameof(RunningText), nameof(RunBlockReason), nameof(RunBlockText), nameof(CanRun), nameof(CanStop), nameof(ProjectFree),
        nameof(CanForget), nameof(CanConfigure), nameof(CanDoctor), nameof(ProjectLockText), nameof(OperationText), nameof(IsWorking),
        nameof(TargetText), nameof(IsIosRun), nameof(HasResult),
    ];
}
