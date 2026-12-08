using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Linha da lista de conexões, já em texto.</summary>
public sealed record PcapRow(PcapConnection Connection)
{
    /// <summary>O melhor nome do destino: host, SNI, nome do DNS ou o IP.</summary>
    public string Destination => FirstText(Connection.Host, Connection.Sni, Connection.DnsName, Connection.Ip) ?? "?";

    public string Port => Connection.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public string Kind => Connection.Kind ?? Connection.Transport ?? string.Empty;

    public string Process => Connection.Process ?? string.Empty;

    public string Traffic => $"↑ {IosNetworkViewModel.FormatBytes(Connection.BytesUp)}  ↓ {IosNetworkViewModel.FormatBytes(Connection.BytesDown)}";

    public string Packets => Connection.Packets == 1 ? "1 pacote" : $"{Connection.Packets} pacotes";

    public string LastSeen => IosNetworkViewModel.FormatTime(Connection.LastSeen);

    public string Detail => string.Join("  ·  ", new[] { Kind, Process, Traffic, Packets, LastSeen }.Where(s => s.Length > 0));

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}

/// <summary>Linha da lista de DNS.</summary>
public sealed record PcapDnsRow(PcapDns Dns)
{
    public string Name => Dns.Name;

    public string Detail => string.Join("  ·  ", new[]
    {
        Dns.Count == 1 ? "1 consulta" : $"{Dns.Count} consultas",
        Dns.Answers.Count == 0 ? string.Empty : string.Join(", ", Dns.Answers.Take(3)),
        IosNetworkViewModel.FormatTime(Dns.LastSeen),
    }.Where(s => s.Length > 0));
}

/// <summary>
/// Rede do iPhone por cabo (ADR 0010): captura pelo <c>pcapd</c> do próprio
/// aparelho com <c>ios_pcap.start</c>/<c>ios_pcap.stop</c> e, enquanto roda,
/// lê <c>ios_pcap.summary</c> a cada 2 s. Mostra destino, nome e tamanho; o
/// conteúdo HTTPS fica cifrado.
/// </summary>
public sealed class IosNetworkViewModel : PageViewModel
{
    public const int SummaryLimit = 500;

    public const string PrivacyNote = "Mostra destino, nome e tamanho do tráfego. O conteúdo HTTPS fica cifrado.";

    private CancellationTokenSource? _polling;
    private bool _isCapturing;
    private string _process = string.Empty;
    private PcapState? _state;

    public IosNetworkViewModel(EngineSession session)
        : base(session)
    {
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsCapturing);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsCapturing);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EngineSession.Platform))
            {
                OnPropertyChanged(nameof(IsAvailable));
            }
        };
    }

    public IAsyncRelayCommand StartCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    /// <summary>Intervalo entre as leituras do resumo. Os testes encurtam.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>A tela só aparece com um iPhone escolhido.</summary>
    public bool IsAvailable => MirrorViewModel.IsIos(Session.Platform);

    public ObservableCollection<PcapRow> Connections { get; } = [];

    public ObservableCollection<PcapDnsRow> Dns { get; } = [];

    /// <summary>Filtro opcional: nome do processo (ou PID) do app no iPhone.</summary>
    public string Process
    {
        get => _process;
        set => SetProperty(ref _process, value);
    }

    public bool IsCapturing
    {
        get => _isCapturing;
        private set
        {
            if (SetProperty(ref _isCapturing, value))
            {
                StartCommand.NotifyCanExecuteChanged();
                StopCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public PcapState? State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(HeaderLine));
                OnPropertyChanged(nameof(CaptureError));
                OnPropertyChanged(nameof(HasCaptureError));
            }
        }
    }

    public string HeaderLine => State is null
        ? "Escolha o iPhone no Início e clique em Capturar."
        : $"{(State.Running ? "Capturando" : "Parado")} · {State.Packets} pacotes · {FormatBytes(State.Bytes)} · "
          + $"{Connections.Count} {(Connections.Count == 1 ? "conexão" : "conexões")} · {Dns.Count} {(Dns.Count == 1 ? "nome" : "nomes")} no DNS";

    /// <summary>Erro que a própria captura relatou (o aparelho saiu, o serviço caiu…).</summary>
    public string? CaptureError => State?.Error;

    public bool HasCaptureError => !string.IsNullOrEmpty(CaptureError);

    public static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"{bytes / 1024.0:0.#} kB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"{bytes / (1024.0 * 1024):0.#} MB"),
        _ => string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"{bytes / (1024.0 * 1024 * 1024):0.##} GB"),
    };

    /// <summary>Hora local de um instante em segundos desde 1970, ou vazio.</summary>
    public static string FormatTime(double? epochSeconds) => epochSeconds is { } s and > 0
        ? DateTimeOffset.FromUnixTimeMilliseconds((long)(s * 1000)).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
        : string.Empty;

    private async Task StartAsync()
    {
        var parameters = new Dictionary<string, object?>();
        if (IsAvailable && Session.DeviceId is { } udid)
        {
            parameters["udid"] = udid;
        }

        if (!string.IsNullOrWhiteSpace(Process))
        {
            parameters["process"] = Process.Trim();
        }

        var ok = await GuardAsync(async () =>
        {
            var state = await Session.CallAsync<PcapState>("ios_pcap.start", parameters).ConfigureAwait(true);
            Apply(state, keepLists: false);
            IsCapturing = state.Running;
        }).ConfigureAwait(true);
        if (ok && IsCapturing)
        {
            StartPolling();
        }
    }

    private async Task StopAsync()
    {
        StopPolling();
        await GuardAsync(async () =>
        {
            var state = await Session.CallAsync<PcapState>("ios_pcap.stop").ConfigureAwait(true);
            Apply(state, keepLists: true);
            IsCapturing = false;
        }).ConfigureAwait(true);
    }

    /// <summary>Uma leitura do resumo. O laço de 2 s chama esta; os testes também.</summary>
    public Task PollOnceAsync() => GuardAsync(async () =>
    {
        var state = await Session.CallAsync<PcapState>(
            "ios_pcap.summary",
            new Dictionary<string, object?> { ["limit"] = SummaryLimit }).ConfigureAwait(true);
        Apply(state, keepLists: false);
        if (!state.Running)
        {
            IsCapturing = false;
            StopPolling();
        }
    });

    private void StartPolling()
    {
        StopPolling();
        var cancel = new CancellationTokenSource();
        _polling = cancel;
        _ = PollLoopAsync(cancel.Token);
    }

    private void StopPolling()
    {
        _polling?.Cancel();
        _polling?.Dispose();
        _polling = null;
    }

    private async Task PollLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(PollInterval, token).ConfigureAwait(true);
                await PollOnceAsync().ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // Parou: nada a mostrar.
        }
    }

    private void Apply(PcapState state, bool keepLists)
    {
        // Ao parar, o motor devolve só o estado: a última lista fica à vista.
        if (!keepLists)
        {
            HomeViewModel.Replace(Connections, state.Connections.Select(c => new PcapRow(c)));
            HomeViewModel.Replace(Dns, state.Dns.Select(d => new PcapDnsRow(d)));
        }

        State = state;
        OnPropertyChanged(nameof(HeaderLine));
    }
}
