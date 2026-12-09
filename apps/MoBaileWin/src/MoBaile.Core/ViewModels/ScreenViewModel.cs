using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Um aparelho na lista da Tela do aparelho: "nome · tipo", do mesmo alvo do Início.</summary>
public sealed record DeviceChoice(HomeTarget Target)
{
    public string Label => string.IsNullOrWhiteSpace(Target.Name) ? $"{Target.Id} · {Target.KindLabel}" : $"{Target.Name} · {Target.KindLabel}";

    public override string ToString() => Label;
}

/// <summary>De onde vem a imagem da Tela do aparelho.</summary>
public enum ScreenMode
{
    /// <summary>Desligada.</summary>
    None,

    /// <summary>Android: o scrcpy, preso dentro da página como janela filha.</summary>
    Scrcpy,

    /// <summary>iPhone, ou Android sem scrcpy: quadros do <c>stream.frame</c>.</summary>
    Frames,
}

/// <summary>
/// Tela do aparelho: só mostra a tela, sem hierarquia, inspetor nem
/// WebDriverAgent.
/// <list type="bullet">
/// <item><b>Android</b>: <c>scrcpy.start</c> com <c>embed: true</c> (60 fps,
/// até 1920 px, sem controle por padrão); a janela do scrcpy fica presa na área
/// da imagem pelo <see cref="IEmbeddedWindowHost"/>. Sem scrcpy instalado, cai
/// para os quadros do <c>stream.start</c>.</item>
/// <item><b>iPhone</b>: <c>stream.start</c> (15 fps, até 1280 px). Sem WDA,
/// o motor manda capturas (<c>source: "ios_screenshot"</c>).</item>
/// </list>
/// Sair da tela para tudo (<c>scrcpy.stop</c> ou <c>stream.stop</c>).
/// </summary>
public sealed class ScreenViewModel : PageViewModel
{
    public const int Fps = 15;
    public const int MaxWidth = 1280;
    public const int ScrcpyFps = 60;
    public const int ScrcpyMaxSize = 1920;
    public static readonly TimeSpan AttachTimeout = TimeSpan.FromSeconds(10);
    public const string ScreenshotSource = "ios_screenshot";
    public const string ScreenshotCaption = "iPhone sem WebDriverAgent: imagem por capturas (alguns quadros por segundo)";
    public const string ScrcpyMissingNote = "scrcpy não encontrado; usando capturas";

    private readonly HomeViewModel? _home;
    private readonly Lock _frameGate = new();
    private MirrorFrame? _pendingFrame;
    private bool _framePosted;
    private volatile bool _isStreaming;
    private MirrorFrame? _frame;
    private double _liveFps;
    private string? _source;
    private string? _streamError;
    private string? _scrcpyNote;
    private long _framesShown;
    private ScreenMode _mode;
    private bool _controlWithMouse;

    public ScreenViewModel(EngineSession session, HomeViewModel? home = null)
        : base(session)
    {
        _home = home;
        AirPlay = new AirPlayViewModel(session);
        StartCommand = new AsyncRelayCommand(StartAsync, () => IsWireless ? !AirPlay.IsActive : !IsStreaming && !NoDeviceForOs);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsWireless ? AirPlay.IsActive : IsStreaming && !NoDeviceForOs);
        AirPlay.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AirPlayViewModel.Phase) or nameof(AirPlayViewModel.Client))
            {
                OnPropertyChanged(nameof(DeviceLine));
                OnPropertyChanged(nameof(ShowAirPlayPanel));
                OnPropertyChanged(nameof(IsAirPlayConnecting));
                OnPropertyChanged(nameof(IsEmbedded));
                StartCommand.NotifyCanExecuteChanged();
                StopCommand.NotifyCanExecuteChanged();
            }
        };
        RefreshDevicesCommand = new AsyncRelayCommand(RefreshDevicesAsync);
        _selectedOs = MirrorViewModel.IsIos(session.Platform) ? Ios : Android;
        if (home is not null)
        {
            home.Targets.CollectionChanged += (_, _) => RebuildDevices();
        }

        RebuildDevices();
        session.NotificationOffUiThread += OnNotificationOffUi;
        session.Notification += OnNotification;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EngineSession.DeviceId) or nameof(EngineSession.Platform))
            {
                OnPropertyChanged(nameof(DeviceLine));
                OnPropertyChanged(nameof(HasDevice));
                OnPropertyChanged(nameof(IsAndroid));
                SyncFromSession();
                OnPropertyChanged(nameof(NoDeviceForOs));
                StartCommand.NotifyCanExecuteChanged();
                StopCommand.NotifyCanExecuteChanged();
            }
        };
    }

    public const string Android = "android";
    public const string Ios = "ios";

    private string _selectedOs;
    private DeviceChoice? _selectedDevice;
    private bool _syncing;

    public IAsyncRelayCommand StartCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    /// <summary>Relê os aparelhos (o mesmo <c>home.summary</c> do Início).</summary>
    public IAsyncRelayCommand RefreshDevicesCommand { get; }

    /// <summary>Aparelhos do sistema escolhido, dos mesmos alvos do Início.</summary>
    public System.Collections.ObjectModel.ObservableCollection<DeviceChoice> Devices { get; } = [];

    /// <summary><c>android</c> ou <c>ios</c>. Trocar escolhe o primeiro aparelho desse sistema, ou para a vista se não há nenhum.</summary>
    public string SelectedOs
    {
        get => _selectedOs;
        set => _ = SetOsAsync(value);
    }

    public bool IsAndroidOs
    {
        get => SelectedOs == Android;
        set
        {
            if (value)
            {
                SelectedOs = Android;
            }
        }
    }

    public bool IsIosOs
    {
        get => SelectedOs == Ios;
        set
        {
            if (value)
            {
                SelectedOs = Ios;
            }
        }
    }

    /// <summary>Aparelho escolhido na lista. Escolher troca o aparelho da sessão (o mesmo do Início).</summary>
    public DeviceChoice? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (_syncing || value is null || Equals(value, _selectedDevice))
            {
                return;
            }

            _ = SelectDeviceAsync(value);
        }
    }

    /// <summary>"Nenhum iPhone conectado" quando o sistema escolhido não tem aparelho.</summary>
    public string? EmptyOsLine => Devices.Count > 0 ? null : SelectedOs == Ios ? "Nenhum iPhone conectado" : "Nenhum Android conectado";

    public bool HasEmptyOsLine => EmptyOsLine is not null;

    public async Task SetOsAsync(string os)
    {
        os = os == Ios ? Ios : Android;
        if (os == _selectedOs)
        {
            return;
        }

        if (IsWireless)
        {
            await LeaveWirelessAsync().ConfigureAwait(true);
        }

        _selectedOs = os;
        OnPropertyChanged(nameof(SelectedOs));
        OnPropertyChanged(nameof(IsAndroidOs));
        OnPropertyChanged(nameof(IsIosOs));
        RebuildDevices();
        if (Devices.Count == 0)
        {
            await StopViewAsync().ConfigureAwait(true);
            return;
        }

        var current = Devices.FirstOrDefault(d => d.Target.Id == Session.DeviceId);
        if (current is null)
        {
            await SelectDeviceAsync(Devices[0]).ConfigureAwait(true);
        }
        else if (!IsStreaming)
        {
            // Voltou para o sistema do aparelho da sessão: religa a vista dele.
            await StartCoreAsync(!MirrorViewModel.IsIos(current.Target.Platform)).ConfigureAwait(true);
        }
    }

    /// <summary>Troca o aparelho da sessão (como o Início) e liga a vista certa para ele.</summary>
    public async Task SelectDeviceAsync(DeviceChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (IsWireless)
        {
            await LeaveWirelessAsync().ConfigureAwait(true);
        }

        SetSelectedSilently(choice);
        await StopViewAsync().ConfigureAwait(true);
        var ok = await GuardAsync(() => Session.SelectDeviceAsync(choice.Target.Platform, choice.Target.Id)).ConfigureAwait(true);
        if (ok)
        {
            await StartCoreAsync(!MirrorViewModel.IsIos(choice.Target.Platform)).ConfigureAwait(true);
        }
    }

    private Task StopViewAsync() => IsStreaming ? StopAsync() : Task.CompletedTask;

    private async Task RefreshDevicesAsync()
    {
        if (_home is not null)
        {
            await _home.RefreshAsync().ConfigureAwait(true);
        }

        RebuildDevices();
    }

    private void RebuildDevices()
    {
        var targets = _home?.Targets ?? [];
        var os = _selectedOs;
        var choices = targets
            .Where(t => (MirrorViewModel.IsIos(t.Platform) ? Ios : Android) == os)
            .Select(t => new DeviceChoice(t))
            .ToList();
        _syncing = true;
        try
        {
            HomeViewModel.Replace(Devices, choices);
        }
        finally
        {
            _syncing = false;
        }

        SetSelectedSilently(Devices.FirstOrDefault(d => d.Target.Id == Session.DeviceId));
        OnPropertyChanged(nameof(EmptyOsLine));
        OnPropertyChanged(nameof(HasEmptyOsLine));
        OnPropertyChanged(nameof(NoDeviceForOs));
        OnPropertyChanged(nameof(DeviceLine));
        OnPropertyChanged(nameof(IsAndroid));
        OnPropertyChanged(nameof(CanBuildGuide));
        OnPropertyChanged(nameof(CableIphone));
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// O sistema escolhido no topo não tem aparelho (e o da sessão é do outro
    /// sistema): a barra mostra o aviso e Ligar/Parar ficam desligados.
    /// </summary>
    public bool NoDeviceForOs =>
        !IsWireless && _home is not null && Devices.Count == 0 &&
        (Session.DeviceId is null || (MirrorViewModel.IsIos(Session.Platform) ? Ios : Android) != SelectedOs);

    /// <summary>O Início trocou o aparelho: a barra acompanha.</summary>
    private void SyncFromSession()
    {
        if (Session.DeviceId is null)
        {
            return;
        }

        var os = MirrorViewModel.IsIos(Session.Platform) ? Ios : Android;
        if (os != _selectedOs)
        {
            _selectedOs = os;
            OnPropertyChanged(nameof(SelectedOs));
            OnPropertyChanged(nameof(IsAndroidOs));
            OnPropertyChanged(nameof(IsIosOs));
            RebuildDevices();
        }
        else
        {
            SetSelectedSilently(Devices.FirstOrDefault(d => d.Target.Id == Session.DeviceId) ?? _selectedDevice);
        }
    }

    private void SetSelectedSilently(DeviceChoice? choice)
    {
        _syncing = true;
        try
        {
            _selectedDevice = choice;
            OnPropertyChanged(nameof(SelectedDevice));
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>Quem prende a janela do scrcpy (ou do receptor AirPlay) na página. Sem ele (testes, Core puro), nada é preso.</summary>
    public IEmbeddedWindowHost? EmbedHost
    {
        get => _embedHost;
        set
        {
            _embedHost = value;
            AirPlay.EmbedHost = value;
        }
    }

    private IEmbeddedWindowHost? _embedHost;
    private bool _wireless;

    /// <summary>iPhone sem cabo (AirPlay): receptor, hotspot, QR e guia.</summary>
    public AirPlayViewModel AirPlay { get; }

    /// <summary>iPhone: "Sem fio (AirPlay)" em vez de "Pelo cabo".</summary>
    public bool IsWireless
    {
        get => _wireless;
        set => _ = SetWirelessAsync(value);
    }

    public bool IsCable
    {
        get => !_wireless;
        set => _ = SetWirelessAsync(!value);
    }

    /// <summary>Painel do sem fio (QR, passos, código) à vista: modo sem fio e o iPhone ainda não conectou.</summary>
    public bool ShowAirPlayPanel => IsWireless && AirPlay.ShowPanel;

    /// <summary>O iPhone conectou e a imagem ainda não chegou ("esperando a imagem").</summary>
    public bool IsAirPlayConnecting => IsWireless && AirPlay.IsConnecting;

    /// <summary>Há iPhone por cabo para capturar as telas do guia.</summary>
    public bool CanBuildGuide => CableIphone is not null;

    /// <summary>O iPhone por cabo que o assistente do guia usa.</summary>
    public HomeTarget? CableIphone => _home?.Targets.FirstOrDefault(t =>
        MirrorViewModel.IsIos(t.Platform) && t.Connected && t.Kind.Equals("physical", StringComparison.OrdinalIgnoreCase));

    /// <summary>Troca a fonte do iPhone: cabo (stream do motor) ou sem fio (AirPlay).</summary>
    public async Task SetWirelessAsync(bool wireless)
    {
        if (wireless == _wireless)
        {
            return;
        }

        if (wireless)
        {
            // Para o stream do cabo sempre, mesmo que esta tela não saiba dele (subindo,
            // ou ligado antes): sem aparelho na sessão, o motor reclamaria a cada quadro.
            SetWirelessFlag(true);
            await StopCableStreamAsync().ConfigureAwait(true);
            await AirPlay.StartAsync().ConfigureAwait(true);
            return;
        }

        await LeaveWirelessAsync().ConfigureAwait(true);
        if (HasDevice && !IsAndroid && !NoDeviceForOs)
        {
            await StartCoreAsync(android: false).ConfigureAwait(true);
        }
    }

    private async Task StopCableStreamAsync()
    {
        var mode = Mode;
        IsStreaming = false;
        Mode = ScreenMode.None;
        LiveFps = 0;
        if (mode == ScreenMode.Scrcpy)
        {
            EmbedHost?.Detach();
            await GuardAsync(() => Session.CallAsync("scrcpy.stop")).ConfigureAwait(true);
        }

        await GuardAsync(() => Session.CallAsync("stream.stop")).ConfigureAwait(true);
    }

    private async Task LeaveWirelessAsync()
    {
        await AirPlay.StopAsync().ConfigureAwait(true);
        SetWirelessFlag(false);
    }

    private void SetWirelessFlag(bool wireless)
    {
        _wireless = wireless;
        OnPropertyChanged(nameof(IsWireless));
        OnPropertyChanged(nameof(IsCable));
        OnPropertyChanged(nameof(ShowAirPlayPanel));
        OnPropertyChanged(nameof(IsAirPlayConnecting));
        OnPropertyChanged(nameof(IsEmbedded));
        OnPropertyChanged(nameof(NoDeviceForOs));
        OnPropertyChanged(nameof(DeviceLine));
        OnPropertyChanged(nameof(IsAndroid));
        OnPropertyChanged(nameof(FpsLine));
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Quadro novo pronto (thread da interface). A tela troca a imagem.</summary>
    public event Action<MirrorFrame>? FrameReady;

    public bool HasDevice => Session.DeviceId is not null;

    public bool IsAndroid => HasDevice && !NoDeviceForOs && !MirrorViewModel.IsIos(Session.Platform);

    /// <summary>"iPhone · nome (id)" ou o que houver.</summary>
    public string DeviceLine
    {
        get
        {
            if (IsWireless)
            {
                return AirPlay.StatusLine;
            }

            if (NoDeviceForOs)
            {
                return EmptyOsLine!;
            }

            if (Session.DeviceId is not { } id)
            {
                return "Nenhum aparelho escolhido. Escolha um no Início.";
            }

            var plataforma = MirrorViewModel.IsIos(Session.Platform) ? "iPhone" : "Android";
            var nome = _home?.Targets.FirstOrDefault(t => t.Id == id)?.Name;
            return string.IsNullOrWhiteSpace(nome) || nome == id ? $"{plataforma} · {id}" : $"{plataforma} · {nome} ({id})";
        }
    }

    public ScreenMode Mode
    {
        get => _mode;
        private set
        {
            if (SetProperty(ref _mode, value))
            {
                OnPropertyChanged(nameof(IsEmbedded));
                OnPropertyChanged(nameof(FpsLine));
            }
        }
    }

    /// <summary>A área da imagem é de uma janela presa (scrcpy ou receptor AirPlay) ou do painel sem fio: a imagem do quadro fica escondida.</summary>
    public bool IsEmbedded => Mode == ScreenMode.Scrcpy || IsWireless;

    public bool IsStreaming
    {
        get => _isStreaming;
        private set
        {
            if (_isStreaming != value)
            {
                _isStreaming = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FpsLine));
                StartCommand.NotifyCanExecuteChanged();
                StopCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Android: o mouse controla o aparelho. Mudar com o scrcpy ligado reinicia o scrcpy.</summary>
    public bool ControlWithMouse
    {
        get => _controlWithMouse;
        set => _ = SetControlAsync(value);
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

    public string FpsLine => IsWireless ? string.Empty : Mode == ScreenMode.Scrcpy && IsStreaming
        ? $"scrcpy · {ScrcpyFps} fps"
        : IsStreaming || LiveFps > 0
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

    /// <summary>Aviso do motor (<c>stream.error</c> ou <c>scrcpy.exited</c>), em português, como veio.</summary>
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

    /// <summary>Android sem scrcpy: aviso de que a imagem vem por capturas.</summary>
    public string? ScrcpyNote
    {
        get => _scrcpyNote;
        private set
        {
            if (SetProperty(ref _scrcpyNote, value))
            {
                OnPropertyChanged(nameof(HasScrcpyNote));
            }
        }
    }

    public bool HasScrcpyNote => !string.IsNullOrEmpty(ScrcpyNote);

    /// <summary>A tela abriu: liga sozinha se há aparelho escolhido.</summary>
    public Task OnShownAsync()
    {
        AirPlay.ReloadGuide();
        if (IsWireless)
        {
            return AirPlay.IsActive ? Task.CompletedTask : AirPlay.StartAsync();
        }

        return HasDevice && !IsStreaming ? StartAsync() : Task.CompletedTask;
    }

    /// <summary>Saiu da tela: para o scrcpy ou o stream (o Espelho liga o dele quando precisar).</summary>
    public Task OnHiddenAsync()
    {
        EmbedHost?.SetVisible(false);
        if (IsWireless)
        {
            return AirPlay.IsActive || AirPlay.WeStartedHotspot ? AirPlay.StopAsync() : Task.CompletedTask;
        }

        return IsStreaming ? StopAsync() : Task.CompletedTask;
    }

    /// <summary>Janela minimizada: esconde o scrcpy, ou o motor para de capturar.</summary>
    public Task SetVisibleAsync(bool visible)
    {
        if (IsWireless)
        {
            if (AirPlay.IsStreaming)
            {
                EmbedHost?.SetVisible(visible);
            }

            return Task.CompletedTask;
        }

        if (!IsStreaming)
        {
            return Task.CompletedTask;
        }

        if (Mode == ScreenMode.Scrcpy)
        {
            EmbedHost?.SetVisible(visible);
            return Task.CompletedTask;
        }

        return GuardAsync(() => Session.CallAsync(visible ? "stream.resume" : "stream.pause"));
    }

    /// <summary>Liga ou desliga o controle pelo mouse; com o scrcpy ligado, reinicia com o novo valor.</summary>
    public async Task SetControlAsync(bool value)
    {
        if (_controlWithMouse == value)
        {
            return;
        }

        _controlWithMouse = value;
        OnPropertyChanged(nameof(ControlWithMouse));
        if (Mode == ScreenMode.Scrcpy && IsStreaming)
        {
            await StopAsync().ConfigureAwait(true);
            await StartAsync().ConfigureAwait(true);
        }
    }

    private Task StartAsync()
    {
        if (IsWireless)
        {
            return AirPlay.StartAsync();
        }

        if (Session.DeviceId is null)
        {
            Error = "Escolha um aparelho no Início para ver a tela dele.";
            return Task.CompletedTask;
        }

        return StartCoreAsync(IsAndroid);
    }

    /// <summary>Liga a vista certa. <paramref name="android"/> vem de fora quando o aparelho acabou de ser trocado.</summary>
    private async Task StartCoreAsync(bool android)
    {
        StreamError = null;
        if (!android)
        {
            ScrcpyNote = null;
        }

        if (android && await StartScrcpyAsync().ConfigureAwait(true))
        {
            return;
        }

        if (HasError || IsWireless)
        {
            return; // no sem fio a imagem é do receptor AirPlay: nada de stream.start
        }

        await GuardAsync(async () =>
        {
            var started = await Session.CallAsync<StreamStarted>(
                "stream.start",
                new Dictionary<string, object?> { ["fps"] = Fps, ["max_width"] = MaxWidth }).ConfigureAwait(true);
            if (IsWireless)
            {
                // Trocou para o sem fio enquanto o stream subia: desfaz.
                await Session.CallAsync("stream.stop").ConfigureAwait(true);
                return;
            }

            Source = started.Source;
            Mode = ScreenMode.Frames;
            IsStreaming = true;
        }).ConfigureAwait(true);
    }

    /// <summary>Android: sobe o scrcpy embutido. Devolve falso quando não há scrcpy (aí vale o stream de quadros).</summary>
    private async Task<bool> StartScrcpyAsync()
    {
        var handled = false;
        await GuardAsync(async () =>
        {
            var status = await Session.CallAsync<ScrcpyStatus>("scrcpy.status").ConfigureAwait(true);
            if (!status.Available)
            {
                ScrcpyNote = ScrcpyMissingNote;
                return;
            }

            ScrcpyNote = null;
            handled = true;
            var started = await Session.CallAsync<ScrcpyStarted>(
                "scrcpy.start",
                new Dictionary<string, object?>
                {
                    ["embed"] = true,
                    ["control"] = ControlWithMouse,
                    ["fps"] = ScrcpyFps,
                    ["max_size"] = ScrcpyMaxSize,
                }).ConfigureAwait(true);
            Source = null;
            Mode = ScreenMode.Scrcpy;
            IsStreaming = true;
            if (EmbedHost is { } host && !string.IsNullOrEmpty(started.WindowTitle))
            {
                var attached = await host.AttachAsync(started.WindowTitle, started.Pid, AttachTimeout).ConfigureAwait(true);
                if (!attached)
                {
                    await Session.CallAsync("scrcpy.stop").ConfigureAwait(true);
                    IsStreaming = false;
                    Mode = ScreenMode.None;
                    throw new EngineException(
                        EngineFailure.NotStarted,
                        "O scrcpy abriu, mas a janela dele não apareceu em 10 s para ficar dentro do Mo baile. Clique em Ligar de novo.");
                }
            }
        }).ConfigureAwait(true);
        return handled;
    }

    private Task StopAsync() => IsWireless ? AirPlay.StopAsync() : StopCoreAsync();

    private Task StopCoreAsync() => GuardAsync(async () =>
    {
        var mode = Mode;
        IsStreaming = false;
        Mode = ScreenMode.None;
        if (mode == ScreenMode.Scrcpy)
        {
            EmbedHost?.Detach();
            await Session.CallAsync("scrcpy.stop").ConfigureAwait(true);
        }
        else
        {
            await Session.CallAsync("stream.stop").ConfigureAwait(true);
        }

        LiveFps = 0;
    });

    private bool IsForThisDevice(string? deviceId) => deviceId is null || Session.DeviceId is null || deviceId == Session.DeviceId;

    private void OnNotification(EngineNotification n)
    {
        if (n.Method == "stream.error")
        {
            var error = EngineJson.Deserialize<StreamErrorNotice>(n.Params);
            if (IsForThisDevice(error.DeviceId))
            {
                StreamError = error.Message;
            }
        }
        else if (n.Method == "scrcpy.exited")
        {
            var exited = EngineJson.Deserialize<ScrcpyExited>(n.Params);
            if (IsForThisDevice(exited.DeviceId))
            {
                StreamError = exited.Message;
                if (Mode == ScreenMode.Scrcpy)
                {
                    EmbedHost?.Detach();
                    IsStreaming = false;
                    Mode = ScreenMode.None;
                }
            }
        }
    }

    private void OnNotificationOffUi(EngineNotification notification)
    {
        if (notification.Method != "stream.frame" || !_isStreaming || _mode != ScreenMode.Frames)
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
