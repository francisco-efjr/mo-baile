using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Gravar a tela do Android (<c>recording.*</c>): o motor usa o <c>screenrecord</c> e
/// traz o MP4 ao parar. No iPhone não existe no Windows (o motor grava pelo
/// <c>simctl</c>, que só há no Mac).
/// </summary>
public sealed class ScreenRecordingViewModel : PageViewModel
{
    private readonly Func<DateTimeOffset> _clock;
    private bool _isRecording;
    private bool _busy;
    private DateTimeOffset? _startedAt;
    private int? _limitSeconds;
    private string? _savedPath;
    private string? _savedLine;
    private string _elapsedText = "0:00";

    public ScreenRecordingViewModel(EngineSession session, Func<DateTimeOffset>? clock = null)
        : base(session)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
        StartCommand = new AsyncRelayCommand(StartAsync, () => CanStart);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsRecording && !_busy);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EngineSession.Platform) or nameof(EngineSession.DeviceId))
            {
                RaiseAvailability();
            }
        };
    }

    public IAsyncRelayCommand StartCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    /// <summary>
    /// Para onde o vídeo vai depois de pronto (no Windows, Documentos\Mo baile\Gravações).
    /// Nulo deixa onde o motor gravou.
    /// </summary>
    public string? RecordingsDir { get; set; }

    /// <summary>Nulo quando dá para gravar; senão, o porquê.</summary>
    public string? UnavailableReason => Session.DeviceId is null
        ? "Escolha um aparelho Android no Início para gravar a tela."
        : MirrorViewModel.IsIos(Session.Platform)
            ? "Gravar a tela do iPhone não existe no Windows: o motor grava pelo simctl, que só há no Mac."
            : null;

    public bool IsAvailable => UnavailableReason is null;

    public bool CanStart => IsAvailable && !IsRecording && !_busy;

    public bool IsRecording
    {
        get => _isRecording;
        private set
        {
            if (SetProperty(ref _isRecording, value))
            {
                RaiseAvailability();
            }
        }
    }

    /// <summary>"1:05 de 3:00", atualizado por <see cref="Tick"/>.</summary>
    public string ElapsedText
    {
        get => _elapsedText;
        private set => SetProperty(ref _elapsedText, value);
    }

    public string? SavedPath
    {
        get => _savedPath;
        private set
        {
            if (SetProperty(ref _savedPath, value))
            {
                OnPropertyChanged(nameof(SavedFolder));
                OnPropertyChanged(nameof(HasSaved));
            }
        }
    }

    public string? SavedFolder => SavedPath is null ? null : PathText.DirectoryName(SavedPath);

    public bool HasSaved => SavedPath is not null;

    public string? SavedLine
    {
        get => _savedLine;
        private set => SetProperty(ref _savedLine, value);
    }

    private void RaiseAvailability()
    {
        OnPropertyChanged(nameof(UnavailableReason));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(CanStart));
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        RaiseAvailability();
    }

    public async Task StartAsync()
    {
        if (!CanStart)
        {
            return;
        }

        SetBusy(true);
        try
        {
            await GuardAsync(async () =>
            {
                var started = await Session.CallAsync<RecordingState>("recording.start").ConfigureAwait(true);
                _startedAt = _clock();
                _limitSeconds = started.LimitS;
                SavedPath = null;
                SavedLine = null;
                IsRecording = started.Recording;
                Tick();
            }).ConfigureAwait(true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    public async Task StopAsync()
    {
        if (!IsRecording || _busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var ok = await GuardAsync(async () =>
            {
                var result = await Session.CallAsync<RecordingResult>("recording.stop").ConfigureAwait(true);
                IsRecording = false;
                var path = result.Path is null ? null : MoveToRecordings(result.Path);
                SavedPath = path;
                SavedLine = path is null ? null : string.Create(
                    CultureInfo.GetCultureInfo("pt-BR"),
                    $"{PathText.FileName(path)} · {Clock(result.DurationS)} · {result.SizeBytes / 1024.0 / 1024.0:0.0} MB");
            }).ConfigureAwait(true);
            if (!ok)
            {
                // Erro ou prazo estourado não provam que parou: pergunta ao motor.
                await RefreshAsync().ConfigureAwait(true);
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary><c>recording.status</c>: retoma o estado (gravação que começou antes de abrir a tela).</summary>
    public async Task RefreshAsync()
    {
        try
        {
            var status = await Session.CallAsync<RecordingState>("recording.status").ConfigureAwait(true);
            if (status.Recording && !IsRecording)
            {
                _startedAt = _clock() - TimeSpan.FromSeconds(status.ElapsedS);
            }

            IsRecording = status.Recording;
        }
        catch (EngineException)
        {
            // Mantém o último estado conhecido.
        }
    }

    /// <summary>
    /// Chamado a cada segundo pela tela. No limite do Android o <c>screenrecord</c> para
    /// sozinho, mas o vídeo ainda está no aparelho: o stop é que o traz.
    /// </summary>
    public void Tick()
    {
        if (!IsRecording || _startedAt is not { } start)
        {
            return;
        }

        var elapsed = (_clock() - start).TotalSeconds;
        ElapsedText = _limitSeconds is { } limit ? $"{Clock(elapsed)} de {Clock(limit)}" : Clock(elapsed);
        if (_limitSeconds is { } max && elapsed >= max + 1 && !_busy)
        {
            _ = StopAsync();
        }
    }

    private static string Clock(double seconds)
    {
        var s = (int)Math.Max(0, Math.Floor(seconds));
        return $"{s / 60}:{s % 60:00}";
    }

    private string MoveToRecordings(string path)
    {
        if (RecordingsDir is not { } dir || !File.Exists(path))
        {
            return path;
        }

        try
        {
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, Path.GetFileName(path));
            for (var n = 2; File.Exists(target); n++)
            {
                target = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(path)}-{n}{Path.GetExtension(path)}");
            }

            File.Move(path, target);
            return target;
        }
        catch (Exception exc) when (exc is IOException or UnauthorizedAccessException)
        {
            // O vídeo continua onde o motor gravou; melhor que perder.
            return path;
        }
    }
}

/// <summary>
/// Escuta passiva (<c>passive.*</c>): cada toque feito direto no Android vira passo do
/// Page Object, como o clique no Espelho. No iPhone não existe no Windows. No Windows o
/// motor lê só o toque no aparelho (<c>getevent</c>); o clique na janela do scrcpy não
/// entra (no Mac isso usa o Quartz).
/// </summary>
public sealed class PassiveListenViewModel : PageViewModel
{
    private readonly PageObjectState _pageObjects;
    private bool _isListening;
    private string? _status;
    private int _steps;

    public PassiveListenViewModel(EngineSession session, PageObjectState pageObjects)
        : base(session)
    {
        _pageObjects = pageObjects;
        StartCommand = new AsyncRelayCommand(StartAsync, () => CanStart);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsListening);
        session.Notification += OnNotification;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EngineSession.Platform) or nameof(EngineSession.DeviceId))
            {
                // A escuta é do aparelho anterior: desliga em vez de seguir ouvindo outro.
                if (IsListening)
                {
                    _ = StopAsync();
                }

                RaiseAvailability();
            }
        };
    }

    public IAsyncRelayCommand StartCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    public string? UnavailableReason => Session.DeviceId is null
        ? "Escolha um aparelho Android no Início para escutar os toques."
        : MirrorViewModel.IsIos(Session.Platform)
            ? "A escuta passiva não existe no iPhone pelo Windows: no Mac ela observa o Simulator, que não há aqui. Grave pelo Espelho."
            : null;

    public bool IsAvailable => UnavailableReason is null;

    public bool CanStart => IsAvailable && !IsListening;

    public bool IsListening
    {
        get => _isListening;
        private set
        {
            if (SetProperty(ref _isListening, value))
            {
                RaiseAvailability();
            }
        }
    }

    /// <summary>Passos gravados desde que ligou.</summary>
    public int Steps
    {
        get => _steps;
        private set => SetProperty(ref _steps, value);
    }

    public string? Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private void RaiseAvailability()
    {
        OnPropertyChanged(nameof(UnavailableReason));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(CanStart));
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    public Task StartAsync() => !CanStart ? Task.CompletedTask : GuardAsync(async () =>
    {
        var state = await Session.CallAsync<PassiveState>("passive.start").ConfigureAwait(true);
        IsListening = state.Listening;
        Steps = 0;
        Status = state.Screen.Count == 2
            ? $"Escutando os toques no aparelho ({state.Screen[0]}×{state.Screen[1]}). Cada toque vira passo."
            : "Escutando os toques no aparelho. Cada toque vira passo.";
    });

    public Task StopAsync() => GuardAsync(async () =>
    {
        try
        {
            await Session.CallAsync<PassiveState>("passive.stop").ConfigureAwait(true);
        }
        finally
        {
            IsListening = false;
            Status = Steps == 1 ? "Escuta desligada · 1 passo gravado." : $"Escuta desligada · {Steps} passos gravados.";
        }
    });

    private void OnNotification(EngineNotification n)
    {
        switch (n.Method)
        {
            case "passive.step":
                var step = EngineJson.Deserialize<CodegenRecordResult>(n.Params);
                _pageObjects.Append(step);
                Steps++;
                Status = "Do aparelho: " + PageObjectState.Summarize(step);
                break;
            case "passive.skipped":
                Status = "Toque não virou passo: " + EngineJson.Deserialize<PassiveSkipped>(n.Params).Reason;
                break;
            case "passive.text":
                // O texto não aparece: pode ser senha.
                Status = "Texto digitado guardado no último passo.";
                break;
        }
    }
}
