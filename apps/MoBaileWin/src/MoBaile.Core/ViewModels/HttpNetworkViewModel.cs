using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Linha da tabela de Rede e o detalhe dela, já em texto.</summary>
public sealed record HttpRequestRow(ProxyEvent Event)
{
    public long Id => Event.Id;

    public string Method => Event.Method;

    public string Status => HttpTraffic.Status(Event)?.ToString(CultureInfo.InvariantCulture) ?? "—";

    /// <summary><c>none</c>, <c>ok</c> (2xx), <c>redirect</c> (3xx) ou <c>error</c> (4xx, 5xx ou falha).</summary>
    public string StatusKind => HttpTraffic.Status(Event) switch
    {
        null => string.IsNullOrEmpty(Event.Error) ? "none" : "error",
        >= 400 => "error",
        >= 300 => "redirect",
        _ => "ok",
    };

    public string Host => Event.Host;

    public string Path => Event.Path;

    public string Time => Event.Time;

    public string Size => HttpTraffic.FormatSize(HttpTraffic.BodyBytes(Event.ResponseBody));

    public string Duration => Event.DurationMs > 0 ? HttpTraffic.FormatDuration(Event.DurationMs) : "—";

    public bool IsTunnel => HttpTraffic.IsHttpsTunnel(Event);

    /// <summary>A frase que o Narrador lê no lugar das células da linha.</summary>
    public string AccessibleName
    {
        get
        {
            var partes = new List<string>
            {
                $"{Method} {Host}{Path}",
                HttpTraffic.Status(Event) is { } s ? $"status {s}" : "sem status",
                Size,
            };
            if (Event.DurationMs > 0)
            {
                partes.Add(Duration);
            }

            if (!string.IsNullOrEmpty(Event.Error))
            {
                partes.Add("falhou");
            }

            return string.Join(", ", partes);
        }
    }

    // ---- detalhe: Request

    public IReadOnlyList<ParamItem> RequestHeaders => Sorted(Event.RequestHeaders);

    public string RequestHeadersTab => Event.RequestHeaders.Count > 0 ? $"Headers {Event.RequestHeaders.Count}" : "Headers";

    public string RequestHeadersText => HeadersText(Event.RequestHeaders);

    public string RequestBody => Event.RequestBody.Length == 0 ? "Requisição sem corpo." : HttpTraffic.PrettyBody(Event.RequestBody);

    public string RequestBodyCopy => HttpTraffic.PrettyBody(Event.RequestBody);

    // ---- detalhe: Response

    public string ResponseLine => $"{Status} · {Duration}";

    public IReadOnlyList<ParamItem> ResponseHeaders => Sorted(Event.ResponseHeaders);

    public string ResponseHeadersTab => Event.ResponseHeaders.Count > 0 ? $"Headers {Event.ResponseHeaders.Count}" : "Headers";

    public string ResponseHeadersText => HeadersText(Event.ResponseHeaders);

    public string ResponseBody => IsTunnel
        ? $"Túnel HTTPS estabelecido. Conexão criptografada de ponta a ponta: {(Event.StatusCode > 0 ? Event.StatusCode : 200)} Connection Established · {Duration}."
        : Event.ResponseBody.Length == 0 ? "Resposta sem corpo." : HttpTraffic.PrettyBody(Event.ResponseBody);

    public string ResponseBodyCopy => IsTunnel
        ? $"HTTP/1.1 {(Event.StatusCode > 0 ? Event.StatusCode : 200)} Connection Established\nDuration: {Duration}"
        : HttpTraffic.PrettyBody(Event.ResponseBody);

    public string Error => Event.Error ?? string.Empty;

    public bool HasError => !string.IsNullOrEmpty(Event.Error);

    public string Curl => HttpTraffic.Curl(Event);

    private static List<ParamItem> Sorted(IReadOnlyDictionary<string, string> headers) =>
        headers.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => new ParamItem(h.Key, h.Value)).ToList();

    private static string HeadersText(IReadOnlyDictionary<string, string> headers) =>
        string.Join("\n", headers.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => $"{h.Key}: {h.Value}"));
}

/// <summary>Uma causa do diagnóstico, pronta para a tela e para o Narrador.</summary>
public sealed record DiagnosisRow(DiagnosisCause Cause)
{
    public string Title => Cause.Title;

    public string Detail => Cause.Detail;

    public string Fix => Cause.Fix;

    public string AccessibleName => $"{Cause.Title}. {Cause.Detail} {Cause.Fix}";
}

/// <summary>
/// Rede HTTP (a tela "Rede HTTP" do Mac): proxy do motor, leitura do app em
/// debug sem proxy (<c>netlog.*</c>), tabela filtrável, detalhe, cURL, HAR e
/// o "por que não vejo tráfego?". As requisições chegam por <c>proxy.event</c>.
/// <para>
/// No Windows o proxy só alcança o Android (rota reversa do adb). O iPhone por
/// cabo não alcança o proxy do PC, que escuta em 127.0.0.1: com iPhone, o
/// proxy fica desligado e a tela explica; o "iPhone em debug" (CFNetwork pelo
/// cabo) funciona. As conexões do iPhone ficam na tela "Rede do iPhone".
/// </para>
/// </summary>
public sealed class HttpNetworkViewModel : PageViewModel
{
    public const int MaxRows = 1000;

    public const string IosProxyNote =
        "No Windows, o proxy só alcança aparelhos Android (pela rota reversa do adb). O iPhone por cabo não chega ao proxy do PC, que escuta só em 127.0.0.1. "
        + "Para ver as requisições do app em debug, use iPhone em debug (o scheme do Xcode precisa de CFNETWORK_DIAGNOSTICS=3). Para destino e tamanho de todo o tráfego, use Rede do iPhone.";

    private readonly List<HttpRequestRow> _all = [];
    private readonly Dictionary<long, HttpRequestRow> _byId = [];
    private bool _isProxyRunning;
    private bool _isNetlogRunning;
    private string _filter = string.Empty;
    private NetworkScope _scope = NetworkScope.All;
    private HttpRequestRow? _selected;
    private string? _notice;
    private TrafficDiagnosis? _diagnosis;
    private bool _isDiagnosisOpen;
    private bool _loaded;

    public HttpNetworkViewModel(EngineSession session)
        : base(session)
    {
        ToggleProxyCommand = new AsyncRelayCommand(ToggleProxyAsync, () => CanToggleProxy);
        ToggleNetlogCommand = new AsyncRelayCommand(ToggleNetlogAsync, () => CanToggleNetlog);
        ClearCommand = new AsyncRelayCommand(ClearAsync, () => _all.Count > 0);
        DiagnoseCommand = new AsyncRelayCommand(DiagnoseAsync);
        CloseDiagnosisCommand = new RelayCommand(() => IsDiagnosisOpen = false);
        session.Notification += n =>
        {
            if (n.Method == "proxy.event")
            {
                Add(EngineJson.Deserialize<ProxyEvent>(n.Params));
            }
        };
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EngineSession.Platform) or nameof(EngineSession.DeviceId))
            {
                OnPropertyChanged(nameof(IsIos));
                OnPropertyChanged(nameof(NetlogLabel));
                OnPropertyChanged(nameof(NetlogHelp));
                OnPropertyChanged(nameof(EmptyText));
                OnPropertyChanged(nameof(StatusLine));
                NotifyCommands();
            }
        };
    }

    public IAsyncRelayCommand ToggleProxyCommand { get; }

    public IAsyncRelayCommand ToggleNetlogCommand { get; }

    public IAsyncRelayCommand ClearCommand { get; }

    public IAsyncRelayCommand DiagnoseCommand { get; }

    public IRelayCommand CloseDiagnosisCommand { get; }

    public ObservableCollection<HttpRequestRow> Rows { get; } = [];

    public ObservableCollection<DiagnosisRow> DiagnosisCauses { get; } = [];

    public bool IsIos => MirrorViewModel.IsIos(Session.Platform);

    public bool IsProxyRunning
    {
        get => _isProxyRunning;
        private set
        {
            if (SetProperty(ref _isProxyRunning, value))
            {
                OnPropertyChanged(nameof(ProxyLabel));
                OnPropertyChanged(nameof(StatusLine));
                OnPropertyChanged(nameof(EmptyText));
                NotifyCommands();
            }
        }
    }

    public bool IsNetlogRunning
    {
        get => _isNetlogRunning;
        private set
        {
            if (SetProperty(ref _isNetlogRunning, value))
            {
                OnPropertyChanged(nameof(NetlogLabel));
                OnPropertyChanged(nameof(StatusLine));
                OnPropertyChanged(nameof(EmptyText));
                NotifyCommands();
            }
        }
    }

    /// <summary>Com iPhone, o proxy não liga (não alcança o aparelho); se já estava ligado, ainda dá para parar.</summary>
    public bool CanToggleProxy => !IsIos || IsProxyRunning;

    /// <summary>No Android, a leitura precisa de um aparelho na sessão (parar sempre pode).</summary>
    public bool CanToggleNetlog => IsNetlogRunning || IsIos || Session.DeviceId is not null;

    public string ProxyLabel => IsProxyRunning ? "Parar proxy" : "Configurar proxy";

    public string ProxyHelp => IsProxyRunning
        ? "Encerra o proxy e desfaz a rota reversa no aparelho"
        : "Inicia o proxy e configura a rota reversa no aparelho Android (adb reverse)";

    public string NetlogLabel => IsIos
        ? (IsNetlogRunning ? "Parar iPhone em debug" : "iPhone em debug")
        : (IsNetlogRunning ? "Parar app em debug" : "App em debug");

    public string NetlogHelp => IsIos
        ? "Lê pelo cabo as requisições do app em debug, sem proxy nem certificado. No scheme do Xcode, adicione a variável de ambiente CFNETWORK_DIAGNOSTICS=3."
        : "Lê pelo logcat as requisições do app em debug, sem proxy nem certificado, e funciona com o debugger do Android Studio conectado. O build de debug precisa do HttpLoggingInterceptor do OkHttp (nível BODY para ver os corpos).";

    public string StatusLine
    {
        get
        {
            var partes = new List<string> { IsProxyRunning ? "Proxy ligado" : "Proxy desligado" };
            if (IsNetlogRunning)
            {
                partes.Add(IsIos ? "lendo o iPhone em debug" : "lendo o app em debug");
            }

            partes.Add(CountLine);
            return string.Join(" · ", partes);
        }
    }

    public string CountLine => Rows.Count == _all.Count
        ? (_all.Count == 1 ? "1 requisição" : $"{_all.Count} requisições")
        : $"{Rows.Count} de {_all.Count} requisições";

    public int Count => _all.Count;

    public bool HasRows => Rows.Count > 0;

    /// <summary>Há algo capturado (mesmo que o filtro esconda): exportar e limpar ficam ligados.</summary>
    public bool HasCaptured => _all.Count > 0;

    /// <summary>O que a lista vazia diz: desligado, aguardando ou nada casa com o filtro.</summary>
    public string EmptyText => _all.Count == 0
        ? (!IsProxyRunning && !IsNetlogRunning
            ? (IsIos
                ? "Nada capturado. Com iPhone, use iPhone em debug para ler o app em debug pelo cabo. As credenciais são redigidas."
                : "O proxy está desligado. Inicie o proxy para registrar o tráfego HTTP do aparelho, ou leia o app em debug sem proxy com App em debug. As credenciais são redigidas.")
            : "Aguardando tráfego do aparelho…")
        : "Nenhuma requisição corresponde ao filtro ou ao escopo.";

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? string.Empty))
            {
                Rebuild();
            }
        }
    }

    public NetworkScope Scope
    {
        get => _scope;
        set
        {
            if (SetProperty(ref _scope, value))
            {
                OnPropertyChanged(nameof(ScopeIndex));
                Rebuild();
            }
        }
    }

    /// <summary>Índice do escopo para o seletor da tela.</summary>
    public int ScopeIndex
    {
        get => (int)_scope;
        set
        {
            if (value >= 0 && value <= (int)NetworkScope.Slow)
            {
                Scope = (NetworkScope)value;
            }
        }
    }

    public HttpRequestRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => Selected is not null;

    /// <summary>Aviso informativo depois de uma ação (o aparelho recusou, a leitura começou…).</summary>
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

    public TrafficDiagnosis? Diagnosis
    {
        get => _diagnosis;
        private set
        {
            if (SetProperty(ref _diagnosis, value))
            {
                OnPropertyChanged(nameof(DiagnosisSummary));
                OnPropertyChanged(nameof(DiagnosisAllClear));
            }
        }
    }

    public bool IsDiagnosisOpen
    {
        get => _isDiagnosisOpen;
        set => SetProperty(ref _isDiagnosisOpen, value);
    }

    public bool DiagnosisAllClear => Diagnosis is { Causes.Count: 0 };

    public string DiagnosisSummary => Diagnosis is { } d ? Summarize(d) : string.Empty;

    public static string Summarize(TrafficDiagnosis d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var partes = new List<string> { $"proxy {(d.ProxyRunning ? "ligado" : "desligado")}" };
        if (d.DeviceConfigured is { } configurado)
        {
            partes.Add(configurado ? "aparelho configurado" : "aparelho sem proxy");
        }

        if (d.NetlogRunning)
        {
            partes.Add("app em debug ligado");
        }

        partes.Add($"{d.RequestsTotal} requisições");
        partes.Add($"{d.TunnelsTotal} túneis" + (d.TunnelsFailed > 0 ? $" ({d.TunnelsFailed} com erro)" : string.Empty));
        if (d.LastEventAgeS is { } idade)
        {
            partes.Add($"último há {(int)idade} s");
        }

        return string.Join(" · ", partes);
    }

    /// <summary>Ao abrir a tela: o histórico que já está no motor e o estado do proxy e da leitura.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (_loaded || !Session.IsReady)
        {
            return;
        }

        var ok = await GuardAsync(async () =>
        {
            var historico = await Session.CallAsync<ProxyEventList>(
                "proxy.events", new Dictionary<string, object?> { ["limit"] = MaxRows }).ConfigureAwait(true);
            foreach (var e in historico.Events)
            {
                Add(e);
            }

            // O diagnóstico só lê: diz se o proxy e a leitura já estão ligados (outra tela, sessão anterior).
            var estado = await Session.CallAsync<TrafficDiagnosis>("proxy.diagnose").ConfigureAwait(true);
            IsProxyRunning = estado.ProxyRunning;
            IsNetlogRunning = estado.NetlogRunning;
        }).ConfigureAwait(true);
        _loaded = ok;
    }

    /// <summary>
    /// Uma requisição nova entra no topo; a mesma id de novo substitui a linha
    /// (o histórico lido ao abrir e o aviso ao vivo não duplicam). As conexões
    /// do pcap do iPhone usam o mesmo aviso, mas são da "Rede do iPhone".
    /// </summary>
    internal void Add(ProxyEvent proxyEvent)
    {
        if (proxyEvent.Protocol == "pcap")
        {
            return;
        }

        var row = new HttpRequestRow(proxyEvent);
        if (_byId.TryGetValue(proxyEvent.Id, out var antiga))
        {
            _byId[proxyEvent.Id] = row;
            _all[_all.IndexOf(antiga)] = row;
            var visivel = Rows.IndexOf(antiga);
            var casa = Matches(row);
            if (visivel >= 0 && casa)
            {
                Rows[visivel] = row;
            }
            else if (visivel >= 0)
            {
                Rows.RemoveAt(visivel);
            }
            else if (casa)
            {
                Rebuild();
            }

            if (ReferenceEquals(Selected, antiga))
            {
                Selected = casa ? row : null;
            }
        }
        else
        {
            _byId[proxyEvent.Id] = row;
            _all.Insert(0, row);
            if (Matches(row))
            {
                Rows.Insert(0, row);
            }

            if (_all.Count > MaxRows)
            {
                var velha = _all[^1];
                _all.RemoveAt(_all.Count - 1);
                _byId.Remove(velha.Id);
                Rows.Remove(velha);
                if (ReferenceEquals(Selected, velha))
                {
                    Selected = null;
                }
            }
        }

        CountsChanged();
    }

    /// <summary>Todas as requisições capturadas, na ordem em que chegaram (para o HAR).</summary>
    public IReadOnlyList<ProxyEvent> Captured => _all.Select(r => r.Event).Reverse().ToList();

    public string BuildHar() => HttpTraffic.BuildHar(Captured, typeof(HttpNetworkViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0");

    /// <summary>Grava o HAR no caminho escolhido e avisa onde ficou.</summary>
    public async Task<bool> ExportHarAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (_all.Count == 0)
        {
            Notice = "Nenhuma requisição para exportar.";
            return false;
        }

        try
        {
            await File.WriteAllTextAsync(path, BuildHar(), new System.Text.UTF8Encoding(false)).ConfigureAwait(true);
            Notice = $"HAR salvo em {path} ({CountLine}).";
            return true;
        }
        catch (Exception exc) when (exc is IOException or UnauthorizedAccessException)
        {
            Error = $"Não foi possível gravar o HAR: {exc.Message}";
            return false;
        }
    }

    private bool Matches(HttpRequestRow row) => HttpTraffic.InScope(row.Event, Scope) && HttpTraffic.Matches(row.Event, Filter);

    private void Rebuild()
    {
        HomeViewModel.Replace(Rows, _all.Where(Matches).ToList());
        if (Selected is not null && !Rows.Contains(Selected))
        {
            Selected = null;
        }

        CountsChanged();
    }

    private void CountsChanged()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountLine));
        OnPropertyChanged(nameof(StatusLine));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(HasCaptured));
        OnPropertyChanged(nameof(EmptyText));
        ClearCommand.NotifyCanExecuteChanged();
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(CanToggleProxy));
        OnPropertyChanged(nameof(CanToggleNetlog));
        OnPropertyChanged(nameof(ProxyHelp));
        ToggleProxyCommand.NotifyCanExecuteChanged();
        ToggleNetlogCommand.NotifyCanExecuteChanged();
    }

    private Task ToggleProxyAsync() => GuardAsync(async () =>
    {
        Notice = null;
        if (IsProxyRunning)
        {
            var parado = await Session.CallAsync<ProxyState>("proxy.stop").ConfigureAwait(true);
            IsProxyRunning = parado.Running;
            return;
        }

        if (IsIos)
        {
            // Guarda dupla: o botão já fica desligado com iPhone.
            Notice = IosProxyNote;
            return;
        }

        var estado = await Session.CallAsync<ProxyState>(
            "proxy.start", new Dictionary<string, object?> { ["configure_device"] = true }).ConfigureAwait(true);
        IsProxyRunning = estado.Running;
        if (estado.Running && estado.DeviceConfigured == false)
        {
            Notice = Session.DeviceId is null
                ? "Proxy no ar, mas nenhum aparelho Android está escolhido: escolha um no Início e clique em Configurar proxy de novo."
                : "Proxy no ar, mas o aparelho não aceitou a configuração automática. Use Por que não vejo tráfego? para o comando manual.";
        }
    });

    private Task ToggleNetlogAsync() => GuardAsync(async () =>
    {
        Notice = null;
        if (IsNetlogRunning)
        {
            var parado = await Session.CallAsync<NetlogState>("netlog.stop").ConfigureAwait(true);
            IsNetlogRunning = parado.Running;
            return;
        }

        var parametros = new Dictionary<string, object?>();
        if (Session.DeviceId is { } id)
        {
            parametros[IsIos ? "udid" : "device_id"] = id;
        }

        try
        {
            var estado = await Session.CallAsync<NetlogState>("netlog.start", parametros).ConfigureAwait(true);
            IsNetlogRunning = estado.Running;
            if (estado.Running)
            {
                Notice = estado.Source == "okhttp_logcat"
                    ? "Lendo o tráfego do app pelo logcat. O build de debug precisa do HttpLoggingInterceptor do OkHttp."
                    : "Lendo o tráfego do iPhone pelo cabo. O app precisa rodar com CFNETWORK_DIAGNOSTICS=3.";
            }
        }
        catch (EngineException)
        {
            IsNetlogRunning = false;
            throw;
        }
    });

    private Task ClearAsync() => GuardAsync(async () =>
    {
        await Session.CallAsync("proxy.clear").ConfigureAwait(true);
        _all.Clear();
        _byId.Clear();
        Rows.Clear();
        Selected = null;
        Notice = null;
        CountsChanged();
    });

    private Task DiagnoseAsync() => GuardAsync(async () =>
    {
        var d = await Session.CallAsync<TrafficDiagnosis>("proxy.diagnose").ConfigureAwait(true);
        Diagnosis = d;
        IsProxyRunning = d.ProxyRunning;
        IsNetlogRunning = d.NetlogRunning;
        HomeViewModel.Replace(DiagnosisCauses, d.Causes.Select(c => new DiagnosisRow(c)));
        IsDiagnosisOpen = true;
    });
}
