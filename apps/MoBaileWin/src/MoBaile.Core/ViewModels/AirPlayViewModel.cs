using System.Text;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Em que pé está o iPhone sem fio.</summary>
public enum AirPlayPhase
{
    /// <summary>Receptor desligado.</summary>
    Off,

    /// <summary>Subindo o receptor e o hotspot.</summary>
    Starting,

    /// <summary>Receptor no ar, esperando o iPhone (painel com QR, passos e código).</summary>
    Waiting,

    /// <summary>O iPhone conectou; o vídeo ainda não começou.</summary>
    Connecting,

    /// <summary>Vídeo chegando: a janela do receptor está presa na área da imagem.</summary>
    Streaming,
}

/// <summary>
/// iPhone sem cabo (AirPlay) na Tela do aparelho.
/// <list type="number">
/// <item><c>airplay.start {name: "Mo baile"}</c> sobe o receptor e devolve o código (PIN) e o processo.</item>
/// <item>O hotspot do Windows é lido (nome e senha do dono, sem alterar) e ligado se estiver
/// desligado; o QR <c>WIFI:</c> põe o iPhone nessa rede. Sem hotspot, vale a mesma rede Wi-Fi.</item>
/// <item><c>airplay.connected</c> esconde o QR ("esperando a imagem"); <c>airplay.streaming</c>
/// prende a janela do receptor (pelo processo, a maior janela visível) na área da imagem.</item>
/// <item><c>airplay.disconnected</c> solta a janela e volta o painel; <c>airplay.exited</c> mostra o texto do motor.</item>
/// </list>
/// Sair do modo sem fio: <c>airplay.stop</c>, e o hotspot só é desligado se foi o Mo baile que ligou.
/// </summary>
public sealed class AirPlayViewModel : PageViewModel
{
    public const string ReceiverName = "Mo baile";
    /// <summary>Janela de vídeo do UxPlay (d3d11videosink); sem ela, vale a maior janela do processo.</summary>
    public const string DefaultWindowTitle = "Direct3D11 renderer";
    public static readonly TimeSpan AttachTimeout = TimeSpan.FromSeconds(15);
    public const string NoHotspotNote = "Este PC não consegue criar hotspot; use a mesma rede Wi-Fi";
    public const string FirewallNote = "Na primeira vez o Windows pergunta se libera o Mo baile na rede: escolha Permitir.";
    public const string AttachFailedMessage =
        "O iPhone conectou, mas a imagem não apareceu em 15 s. Pare o espelhamento no iPhone e tente de novo.";

    private AirPlayPhase _phase;
    private string? _pin;
    private int _pid;
    private string _windowTitle = DefaultWindowTitle;
    private string? _client;
    private string? _ssid;
    private string? _qrPayload;
    private bool[,]? _qrModules;
    private string? _hotspotNote;
    private string? _exitMessage;
    private bool _weStartedHotspot;
    private CancellationTokenSource? _attachCts;
    private int _guideIndex;
    private AirPlayGuide? _guide;

    public AirPlayViewModel(EngineSession session)
        : base(session)
    {
        session.Notification += OnNotification;
    }

    /// <summary>Quem prende a janela do receptor (o mesmo do scrcpy).</summary>
    public IEmbeddedWindowHost? EmbedHost { get; set; }

    /// <summary>Hotspot do Windows. Sem ele (testes, Core puro), vale a mesma rede Wi-Fi.</summary>
    public IHotspotService? Hotspot { get; set; }

    /// <summary>Onde o guia com as capturas do iPhone fica salvo.</summary>
    public AirPlayGuideStore? GuideStore { get; set; }

    public AirPlayPhase Phase
    {
        get => _phase;
        private set
        {
            if (SetProperty(ref _phase, value))
            {
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(IsConnecting));
                OnPropertyChanged(nameof(IsStreaming));
                OnPropertyChanged(nameof(ShowPanel));
                OnPropertyChanged(nameof(IsStarting));
                OnPropertyChanged(nameof(StatusLine));
            }
        }
    }

    /// <summary>O receptor está no ar (de subindo até vídeo).</summary>
    public bool IsActive => Phase != AirPlayPhase.Off;

    public bool IsStarting => Phase == AirPlayPhase.Starting;

    public bool IsConnecting => Phase == AirPlayPhase.Connecting;

    public bool IsStreaming => Phase == AirPlayPhase.Streaming;

    /// <summary>Painel com QR, passos e código: enquanto o iPhone não conectou.</summary>
    public bool ShowPanel => Phase is AirPlayPhase.Off or AirPlayPhase.Starting or AirPlayPhase.Waiting;

    public string? Pin
    {
        get => _pin;
        private set
        {
            if (SetProperty(ref _pin, value))
            {
                OnPropertyChanged(nameof(PinDisplay));
                OnPropertyChanged(nameof(HasPin));
                OnPropertyChanged(nameof(PinAccessibleName));
            }
        }
    }

    public bool HasPin => !string.IsNullOrEmpty(Pin);

    /// <summary>Código com os dígitos espaçados ("1 2 3 4"), para ler de longe.</summary>
    public string PinDisplay => SpaceDigits(Pin);

    public string PinAccessibleName => HasPin ? $"Código do AirPlay: {PinDisplay}" : "Código do AirPlay ainda não disponível";

    public int Pid => _pid;

    public string? Client
    {
        get => _client;
        private set
        {
            if (SetProperty(ref _client, value))
            {
                OnPropertyChanged(nameof(StatusLine));
            }
        }
    }

    /// <summary>Barra do topo: "AirPlay · iPhone de Fulano".</summary>
    public string StatusLine => Phase switch
    {
        AirPlayPhase.Streaming or AirPlayPhase.Connecting => $"AirPlay · {(string.IsNullOrWhiteSpace(Client) ? "iPhone" : Client)}",
        AirPlayPhase.Waiting => "AirPlay · esperando o iPhone",
        AirPlayPhase.Starting => "AirPlay · ligando o receptor…",
        _ => "AirPlay · desligado",
    };

    public string? Ssid
    {
        get => _ssid;
        private set => SetProperty(ref _ssid, value);
    }

    /// <summary>Texto do QR de Wi-Fi; nulo sem hotspot.</summary>
    public string? QrPayload
    {
        get => _qrPayload;
        private set
        {
            if (SetProperty(ref _qrPayload, value))
            {
                QrModules = value is null ? null : WifiQr.Encode(value);
                OnPropertyChanged(nameof(HasQr));
                OnPropertyChanged(nameof(QrAccessibleName));
            }
        }
    }

    public bool[,]? QrModules
    {
        get => _qrModules;
        private set => SetProperty(ref _qrModules, value);
    }

    public bool HasQr => QrPayload is not null;

    public string QrAccessibleName => HasQr ? $"QR da rede Wi-Fi {Ssid}: aponte a câmera do iPhone" : "Sem QR de Wi-Fi";

    /// <summary>Aviso sobre o hotspot (sem hotspot, falha ao ligar).</summary>
    public string? HotspotNote
    {
        get => _hotspotNote;
        private set
        {
            if (SetProperty(ref _hotspotNote, value))
            {
                OnPropertyChanged(nameof(HasHotspotNote));
            }
        }
    }

    public bool HasHotspotNote => !string.IsNullOrEmpty(HotspotNote);

    /// <summary>O receptor fechou sozinho (<c>airplay.exited</c>), com o texto do motor.</summary>
    public string? ExitMessage
    {
        get => _exitMessage;
        private set
        {
            if (SetProperty(ref _exitMessage, value))
            {
                OnPropertyChanged(nameof(HasExitMessage));
            }
        }
    }

    public bool HasExitMessage => !string.IsNullOrEmpty(ExitMessage);

    /// <summary>O hotspot foi ligado pelo Mo baile (e só então é desligado ao sair).</summary>
    public bool WeStartedHotspot => _weStartedHotspot;

    // ---- Guia com capturas ----

    public AirPlayGuide? Guide
    {
        get => _guide;
        private set
        {
            if (SetProperty(ref _guide, value))
            {
                OnPropertyChanged(nameof(HasGuide));
                OnPropertyChanged(nameof(CurrentGuideShot));
                GuideIndex = 0;
            }
        }
    }

    public bool HasGuide => Guide is not null;

    public int GuideIndex
    {
        get => _guideIndex;
        private set
        {
            if (SetProperty(ref _guideIndex, value))
            {
                OnPropertyChanged(nameof(CurrentGuideShot));
            }
        }
    }

    public AirPlayGuideShot? CurrentGuideShot => Guide is { } g && GuideIndex < g.Shots.Count ? g.Shots[GuideIndex] : null;

    public void ReloadGuide() => Guide = GuideStore?.Load();

    /// <summary>Usa o guia recém-salvo pelo assistente.</summary>
    public void UseGuide(AirPlayGuide guide) => Guide = guide;

    public void NextGuideStep() => GoToGuideStep(GuideIndex + 1);

    public void PreviousGuideStep() => GoToGuideStep(GuideIndex - 1);

    /// <summary>Vai ao passo (dá a volta nas pontas).</summary>
    public void GoToGuideStep(int index)
    {
        var count = Guide?.Shots.Count ?? AirPlayGuide.Steps.Count;
        GuideIndex = ((index % count) + count) % count;
    }

    // ---- Ciclo ----

    /// <summary>Liga o receptor e o hotspot. Erro do motor (por exemplo, Bonjour ausente) vai para <see cref="PageViewModel.Error"/>.</summary>
    public async Task StartAsync()
    {
        if (IsActive && Phase != AirPlayPhase.Starting)
        {
            return;
        }

        ExitMessage = null;
        Phase = AirPlayPhase.Starting;
        AirPlayStarted? started = null;
        var ok = await GuardAsync(async () =>
        {
            started = await Session.CallAsync<AirPlayStarted>(
                "airplay.start",
                new Dictionary<string, object?> { ["name"] = ReceiverName }).ConfigureAwait(true);
        }).ConfigureAwait(true);
        if (!ok || started is null)
        {
            Phase = AirPlayPhase.Off;
            return;
        }

        Pin = started.PinText;
        _pid = started.Pid;
        _windowTitle = string.IsNullOrWhiteSpace(started.WindowTitle) ? DefaultWindowTitle : started.WindowTitle;
        OnPropertyChanged(nameof(Pid));
        await PrepareHotspotAsync().ConfigureAwait(true);
        if (Phase != AirPlayPhase.Starting)
        {
            return; // parou enquanto ligava o hotspot
        }

        Phase = AirPlayPhase.Waiting;
        if (started.Streaming)
        {
            OnConnected(started.Client);
            await AttachAsync(started.Client, started.Pid).ConfigureAwait(true);
        }
        else if (started.Connected)
        {
            OnConnected(started.Client);
        }
    }

    /// <summary>Desliga o receptor e, se foi o Mo baile que ligou, o hotspot.</summary>
    public async Task StopAsync()
    {
        CancelAttach();
        var wasActive = IsActive;
        if (Phase == AirPlayPhase.Streaming)
        {
            EmbedHost?.Detach();
        }

        Phase = AirPlayPhase.Off;
        Client = null;
        if (wasActive)
        {
            await GuardAsync(() => Session.CallAsync("airplay.stop")).ConfigureAwait(true);
        }

        await StopHotspotIfOursAsync().ConfigureAwait(true);
    }

    private async Task PrepareHotspotAsync()
    {
        QrPayload = null;
        Ssid = null;
        HotspotNote = null;
        if (Hotspot is not { } hotspot)
        {
            HotspotNote = NoHotspotNote;
            return;
        }

        try
        {
            var info = await hotspot.GetAsync().ConfigureAwait(true);
            if (!info.Capable || string.IsNullOrEmpty(info.Ssid))
            {
                HotspotNote = NoHotspotNote;
                return;
            }

            if (!info.IsOn)
            {
                await hotspot.StartAsync().ConfigureAwait(true);
                _weStartedHotspot = true;
                OnPropertyChanged(nameof(WeStartedHotspot));
            }

            Ssid = info.Ssid;
            QrPayload = WifiQr.Payload(info.Ssid, info.Passphrase);
        }
        catch (Exception exc) when (exc is not OperationCanceledException)
        {
            HotspotNote = $"Não consegui ligar o hotspot ({exc.Message.Trim()}); use a mesma rede Wi-Fi";
        }
    }

    private async Task StopHotspotIfOursAsync()
    {
        if (!_weStartedHotspot || Hotspot is not { } hotspot)
        {
            return;
        }

        _weStartedHotspot = false;
        OnPropertyChanged(nameof(WeStartedHotspot));
        try
        {
            await hotspot.StopAsync().ConfigureAwait(true);
        }
        catch (Exception exc) when (exc is not OperationCanceledException)
        {
            HotspotNote = $"Não consegui desligar o hotspot ({exc.Message.Trim()}).";
        }
    }

    private void OnConnected(string? client)
    {
        Client = client;
        if (Phase is AirPlayPhase.Waiting or AirPlayPhase.Starting)
        {
            Phase = AirPlayPhase.Connecting;
        }
    }

    private async Task AttachAsync(string? client, int pid)
    {
        if (!string.IsNullOrWhiteSpace(client))
        {
            Client = client;
        }

        if (pid > 0)
        {
            _pid = pid;
            OnPropertyChanged(nameof(Pid));
        }

        CancelAttach();
        Phase = AirPlayPhase.Streaming;
        if (EmbedHost is not { } host || _pid <= 0)
        {
            return;
        }

        var cts = _attachCts = new CancellationTokenSource();
        bool attached;
        try
        {
            attached = await host.AttachToProcessAsync(_pid, _windowTitle, AttachTimeout, cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested || Phase != AirPlayPhase.Streaming)
        {
            return;
        }

        if (!attached)
        {
            Error = AttachFailedMessage;
            Phase = AirPlayPhase.Waiting;
        }
    }

    private void CancelAttach()
    {
        _attachCts?.Cancel();
        _attachCts = null;
    }

    private void OnNotification(EngineNotification n)
    {
        if (!IsActive || !n.Method.StartsWith("airplay.", StringComparison.Ordinal))
        {
            return;
        }

        switch (n.Method)
        {
            case "airplay.connected":
                Error = null;
                OnConnected(EngineJson.Deserialize<AirPlayConnected>(n.Params).Client);
                break;
            case "airplay.streaming":
                var streaming = EngineJson.Deserialize<AirPlayStreaming>(n.Params);
                Error = null;
                if (!string.IsNullOrWhiteSpace(streaming.WindowTitle))
                {
                    _windowTitle = streaming.WindowTitle;
                }

                _ = AttachAsync(streaming.Client, streaming.Pid);
                break;
            case "airplay.disconnected":
                CancelAttach();
                if (Phase == AirPlayPhase.Streaming)
                {
                    EmbedHost?.Detach();
                }

                Client = null;
                Phase = AirPlayPhase.Waiting;
                break;
            case "airplay.exited":
                CancelAttach();
                if (Phase == AirPlayPhase.Streaming)
                {
                    EmbedHost?.Detach();
                }

                ExitMessage = EngineJson.Deserialize<AirPlayExited>(n.Params).Message;
                Client = null;
                Phase = AirPlayPhase.Off;
                break;
        }
    }

    internal static string SpaceDigits(string? pin)
    {
        if (string.IsNullOrEmpty(pin))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(pin.Length * 2);
        foreach (var c in pin.Trim())
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(c);
        }

        return builder.ToString();
    }
}
