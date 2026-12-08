using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Tela do aparelho: só mostra a tela do Android ou do iPhone, sem toque,
/// hierarquia, inspetor nem WebDriverAgent. Liga com <c>stream.start</c>
/// (15 fps, até 1280 px), desenha cada <c>stream.frame</c> do aparelho
/// escolhido e para com <c>stream.stop</c> ao sair da tela. No iPhone sem WDA
/// o motor manda capturas de tela (<c>source: "ios_screenshot"</c>).
/// </summary>
public sealed class ScreenViewModel : PageViewModel
{
    public const int Fps = 15;
    public const int MaxWidth = 1280;
    public const string ScreenshotSource = "ios_screenshot";
    public const string ScreenshotCaption = "iPhone sem WebDriverAgent: imagem por capturas (alguns quadros por segundo)";

    private readonly HomeViewModel? _home;
    private readonly Lock _frameGate = new();
    private MirrorFrame? _pendingFrame;
    private bool _framePosted;
    private volatile bool _isStreaming;
    private MirrorFrame? _frame;
    private double _liveFps;
    private string? _source;
    private string? _streamError;
    private long _framesShown;

    public ScreenViewModel(EngineSession session, HomeViewModel? home = null)
        : base(session)
    {
        _home = home;
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsStreaming);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsStreaming);
        session.NotificationOffUiThread += OnNotificationOffUi;
        session.Notification += n =>
        {
            if (n.Method == "stream.error")
            {
                var error = EngineJson.Deserialize<StreamErrorNotice>(n.Params);
                if (error.DeviceId is null || Session.DeviceId is null || error.DeviceId == Session.DeviceId)
                {
                    StreamError = error.Message;
                }
            }
        };
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EngineSession.DeviceId) or nameof(EngineSession.Platform))
            {
                OnPropertyChanged(nameof(DeviceLine));
                OnPropertyChanged(nameof(HasDevice));
            }
        };
    }

    public IAsyncRelayCommand StartCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    /// <summary>Quadro novo pronto (thread da interface). A tela troca a imagem.</summary>
    public event Action<MirrorFrame>? FrameReady;

    public bool HasDevice => Session.DeviceId is not null;

    /// <summary>"iPhone · nome (id)" ou o que houver.</summary>
    public string DeviceLine
    {
        get
        {
            if (Session.DeviceId is not { } id)
            {
                return "Nenhum aparelho escolhido. Escolha um no Início.";
            }

            var plataforma = MirrorViewModel.IsIos(Session.Platform) ? "iPhone" : "Android";
            var nome = _home?.Targets.FirstOrDefault(t => t.Id == id)?.Name;
            return string.IsNullOrWhiteSpace(nome) || nome == id ? $"{plataforma} · {id}" : $"{plataforma} · {nome} ({id})";
        }
    }

    public bool IsStreaming
    {
        get => _isStreaming;
        private set
        {
            if (_isStreaming != value)
            {
                _isStreaming = value;
                OnPropertyChanged();
                StartCommand.NotifyCanExecuteChanged();
                StopCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public MirrorFrame? Frame
    {
        get => _frame;
        private set => SetProperty(ref _frame, value);
    }

    public long FramesShown => Interlocked.Read(ref _framesShown);

    /// <summary>Quadros por segundo que o motor mede (<c>fps</c> do <c>stream.frame</c>).</summary>
    public double LiveFps
    {
        get => _liveFps;
        private set
        {
            if (SetProperty(ref _liveFps, value))
            {
                OnPropertyChanged(nameof(FpsLine));
            }
        }
    }

    public string FpsLine => IsStreaming || LiveFps > 0
        ? string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"{LiveFps:0.#} fps")
        : string.Empty;

    /// <summary>De onde vêm os quadros (<c>source</c> do <c>stream.start</c>).</summary>
    public string? Source
    {
        get => _source;
        private set
        {
            if (SetProperty(ref _source, value))
            {
                OnPropertyChanged(nameof(SourceCaption));
            }
        }
    }

    public string? SourceCaption => Source == ScreenshotSource ? ScreenshotCaption : null;

    /// <summary>Aviso do motor (<c>stream.error</c>), em português, como veio.</summary>
    public string? StreamError
    {
        get => _streamError;
        private set
        {
            if (SetProperty(ref _streamError, value))
            {
                OnPropertyChanged(nameof(HasStreamError));
            }
        }
    }

    public bool HasStreamError => !string.IsNullOrEmpty(StreamError);

    /// <summary>A tela abriu: liga sozinha se há aparelho escolhido.</summary>
    public Task OnShownAsync() => HasDevice && !IsStreaming ? StartAsync() : Task.CompletedTask;

    /// <summary>Saiu da tela: para o stream (o Espelho liga o dele quando precisar).</summary>
    public Task OnHiddenAsync() => IsStreaming ? StopAsync() : Task.CompletedTask;

    /// <summary>Janela minimizada: o motor para de capturar.</summary>
    public Task SetVisibleAsync(bool visible) => !IsStreaming
        ? Task.CompletedTask
        : GuardAsync(() => Session.CallAsync(visible ? "stream.resume" : "stream.pause"));

    private async Task StartAsync()
    {
        if (Session.DeviceId is null)
        {
            Error = "Escolha um aparelho no Início para ver a tela dele.";
            return;
        }

        StreamError = null;
        await GuardAsync(async () =>
        {
            var started = await Session.CallAsync<StreamStarted>(
                "stream.start",
                new Dictionary<string, object?> { ["fps"] = Fps, ["max_width"] = MaxWidth }).ConfigureAwait(true);
            Source = started.Source;
            IsStreaming = true;
            OnPropertyChanged(nameof(FpsLine));
        }).ConfigureAwait(true);
    }

    private Task StopAsync() => GuardAsync(async () =>
    {
        IsStreaming = false;
        await Session.CallAsync("stream.stop").ConfigureAwait(true);
        LiveFps = 0;
        OnPropertyChanged(nameof(FpsLine));
    });

    private void OnNotificationOffUi(EngineNotification notification)
    {
        if (notification.Method != "stream.frame" || !_isStreaming)
        {
            return;
        }

        var raw = EngineJson.Deserialize<StreamFrame>(notification.Params);
        if (string.IsNullOrEmpty(raw.ImageBase64) || (Session.DeviceId is { } current && raw.DeviceId is { } from && from != current))
        {
            return;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(raw.ImageBase64);
        }
        catch (FormatException)
        {
            return;
        }

        var frame = new MirrorFrame(bytes, raw.Format, raw.Width, raw.Height, raw.SourceWidth, raw.SourceHeight, raw.DeviceId);
        var fps = raw.Fps;
        bool post;
        lock (_frameGate)
        {
            _pendingFrame = frame;
            post = !_framePosted;
            _framePosted = true;
        }

        if (post)
        {
            Session.Dispatcher.Post(() => DeliverFrame(fps));
        }
    }

    private void DeliverFrame(double fps)
    {
        MirrorFrame? frame;
        lock (_frameGate)
        {
            frame = _pendingFrame;
            _pendingFrame = null;
            _framePosted = false;
        }

        if (frame is null)
        {
            return;
        }

        Frame = frame;
        if (fps > 0)
        {
            LiveFps = fps;
        }

        Interlocked.Increment(ref _framesShown);
        FrameReady?.Invoke(frame);
    }
}
