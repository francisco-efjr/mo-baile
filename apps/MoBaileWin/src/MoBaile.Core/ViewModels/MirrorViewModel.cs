using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.Mirror;

namespace MoBaile.Core.ViewModels;

/// <summary>Um quadro pronto para desenhar: bytes da imagem e tamanhos.</summary>
public sealed record MirrorFrame(byte[] Image, string Format, int Width, int Height, int SourceWidth, int SourceHeight, string? DeviceId);

/// <summary>
/// Espelho e hierarquia (Android e iPhone por cabo). No iPhone, antes do
/// espelho, o WebDriverAgent precisa estar de pé: <c>wda.status</c> e, se
/// preciso, <c>wda.start</c> (minutos, com progresso e Cancelar). O quadro chega pela notificação
/// <c>stream.frame</c> e é decodificado fora da thread da interface; se a tela
/// ainda desenha o anterior, só o mais novo espera (nunca fila de quadros
/// velhos). O toque vira coordenada do aparelho pela <see cref="Projection"/>.
/// </summary>
public sealed class MirrorViewModel : PageViewModel
{
    private readonly Lock _frameGate = new();
    private MirrorFrame? _pendingFrame;
    private bool _framePosted;
    private MirrorFrame? _frame;
    private bool _isStreaming;
    private int _deviceWidth;
    private int _deviceHeight;
    private UiElement? _selected;
    private string _textToSend = string.Empty;
    private string _filter = string.Empty;
    private long _framesShown;
    private CancellationTokenSource? _wdaCancel;
    private string? _wdaProgressToken;
    private string? _wdaProgress;
    private bool _isStartingWda;
    private string? _signatureNote;

    public MirrorViewModel(EngineSession session)
        : this(session, new PageObjectState())
    {
    }

    /// <param name="pageObjects">O Page Object da sessão, o mesmo da tela Page Objects.</param>
    public MirrorViewModel(EngineSession session, PageObjectState pageObjects)
        : base(session)
    {
        PageObjects = pageObjects ?? throw new ArgumentNullException(nameof(pageObjects));
        RecordSelectedCommand = new AsyncRelayCommand(RecordSelectedAsync, () => Selected?.Center() is not null && Session.DeviceId is not null);
        StartCommand = new AsyncRelayCommand(StartAsync);
        StopCommand = new AsyncRelayCommand(StopAsync);
        RefreshHierarchyCommand = new AsyncRelayCommand(RefreshHierarchyAsync);
        SendTextCommand = new AsyncRelayCommand(SendTextAsync, () => !string.IsNullOrEmpty(TextToSend));
        CancelWdaCommand = new AsyncRelayCommand(CancelWdaAsync, () => IsStartingWda);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EngineSession.DeviceId))
            {
                RecordSelectedCommand.NotifyCanExecuteChanged();
            }
        };
        session.NotificationOffUiThread += OnNotificationOffUi;
        session.Notification += n =>
        {
            if (n.Method == "stream.settled" && IsStreaming)
            {
                _ = RefreshHierarchyAsync();
            }
            else if (n.Method == "$/progress" && _wdaProgressToken is { } token)
            {
                var progress = EngineJson.Deserialize<ProgressNotice>(n.Params);
                if (progress.Token.ValueKind == System.Text.Json.JsonValueKind.String && progress.Token.GetString() == token
                    && !string.IsNullOrWhiteSpace(progress.Message))
                {
                    WdaProgress = progress.Message;
                }
            }
        };
    }

    /// <summary>Interrompe um <c>wda.start</c> em andamento (o motor para o lançador com <c>wda.stop</c>).</summary>
    public IAsyncRelayCommand CancelWdaCommand { get; }

    public bool IsStartingWda
    {
        get => _isStartingWda;
        private set
        {
            if (SetProperty(ref _isStartingWda, value))
            {
                CancelWdaCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>O que o motor está fazendo para subir o WDA no iPhone (texto do <c>$/progress</c>).</summary>
    public string? WdaProgress
    {
        get => _wdaProgress;
        private set => SetProperty(ref _wdaProgress, value);
    }

    /// <summary>Aviso não bloqueante de quando a assinatura do WDA vence, ou nulo.</summary>
    public string? SignatureNote
    {
        get => _signatureNote;
        private set => SetProperty(ref _signatureNote, value);
    }

    public static bool IsIos(string? platform) => string.Equals(platform, "ios", StringComparison.OrdinalIgnoreCase);

    /// <summary>Texto do aviso da assinatura, como a tela mostra.</summary>
    public static string? SignatureText(int? daysLeft, bool warning) => daysLeft switch
    {
        { } n => $"A assinatura do WebDriverAgent vence em {n} {(n == 1 ? "dia" : "dias")}. Assine de novo no Impactor ou no Sideloadly.",
        null when warning => "A assinatura do WebDriverAgent vence em breve. Assine de novo no Impactor ou no Sideloadly.",
        _ => null,
    };

    public IAsyncRelayCommand StartCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    public IAsyncRelayCommand RefreshHierarchyCommand { get; }

    public IAsyncRelayCommand SendTextCommand { get; }

    /// <summary>Quadro novo pronto (thread da interface). A tela troca a imagem.</summary>
    public event Action<MirrorFrame>? FrameReady;

    public ObservableCollection<UiElement> Elements { get; } = [];

    public ObservableCollection<UiElement> FilteredElements { get; } = [];

    public MirrorFrame? Frame
    {
        get => _frame;
        private set => SetProperty(ref _frame, value);
    }

    public bool IsStreaming
    {
        get => _isStreaming;
        private set => SetProperty(ref _isStreaming, value);
    }

    public int DeviceWidth => _deviceWidth > 0 ? _deviceWidth : Frame?.SourceWidth ?? 0;

    public int DeviceHeight => _deviceHeight > 0 ? _deviceHeight : Frame?.SourceHeight ?? 0;

    public long FramesShown => Interlocked.Read(ref _framesShown);

    public UiElement? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(SelectedSummary));
                OnPropertyChanged(nameof(HasSelected));
                OnPropertyChanged(nameof(SelectedAttributes));
                RecordSelectedCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasSelected => Selected is not null;

    /// <summary>Atributos do elemento escolhido, na ordem do painel do Mac.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> SelectedAttributes => Selected?.AttributeRows() ?? [];

    /// <summary>O Page Object da sessão (o Gravar como passo escreve nele).</summary>
    public PageObjectState PageObjects { get; }

    /// <summary>Grava o elemento escolhido como passo e toca nele (como no Mac).</summary>
    public IAsyncRelayCommand RecordSelectedCommand { get; }

    /// <summary>
    /// <c>codegen.record</c> no centro do elemento, com a estratégia do Page Object;
    /// o código entra nos dois editores e o toque leva o aparelho à tela seguinte.
    /// Grava primeiro, toca depois: o motor resolve o elemento na árvore da tela atual.
    /// </summary>
    private async Task RecordSelectedAsync()
    {
        if (Selected?.Center() is not { } center)
        {
            return;
        }

        var recorded = await GuardAsync(async () =>
        {
            var result = await Session.CallAsync<CodegenRecordResult>(
                "codegen.record",
                new Dictionary<string, object?> { ["x"] = center.X, ["y"] = center.Y, ["strategy"] = PageObjects.Strategy }).ConfigureAwait(true);
            PageObjects.Append(result);
            if (result.Element is { } element)
            {
                Selected = element;
            }
        }).ConfigureAwait(true);
        if (recorded)
        {
            await GuardAsync(() => Session.CallAsync(
                "input.tap", new Dictionary<string, object?> { ["x"] = center.X, ["y"] = center.Y })).ConfigureAwait(true);
        }
    }

    public string SelectedSummary => Selected is null
        ? "Toque no espelho ou escolha um elemento na lista."
        : string.Join("\n", new[]
        {
            Selected.DisplayName,
            string.IsNullOrEmpty(Selected.ResourceId) ? null : $"id: {Selected.ResourceId}",
            string.IsNullOrEmpty(Selected.Text) ? null : $"texto: {Selected.Text}",
            string.IsNullOrEmpty(Selected.ContentDesc) ? null : $"descrição: {Selected.ContentDesc}",
            $"classe: {Selected.ClassName}",
            Selected.Bounds.Count == 4 ? $"limites: [{string.Join(", ", Selected.Bounds)}]" : null,
        }.Where(s => !string.IsNullOrEmpty(s)));

    public string TextToSend
    {
        get => _textToSend;
        set
        {
            if (SetProperty(ref _textToSend, value))
            {
                SendTextCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                ApplyFilter();
            }
        }
    }

    private async Task StartAsync()
    {
        if (Session.DeviceId is null)
        {
            Error = "Escolha um aparelho no Início antes de ligar o espelho.";
            return;
        }

        if (IsIos(Session.Platform) && !await EnsureWdaAsync().ConfigureAwait(true))
        {
            return;
        }

        await GuardAsync(async () =>
        {
            var size = await Session.CallAsync<ScreenSize>("screen.size").ConfigureAwait(true);
            _deviceWidth = size.Width;
            _deviceHeight = size.Height;
            await Session.CallAsync<StreamStarted>("stream.start").ConfigureAwait(true);
            IsStreaming = true;
        }).ConfigureAwait(true);
        if (IsStreaming)
        {
            await RefreshHierarchyAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// iPhone: confere o WDA e, se não está de pé, sobe com <c>wda.start</c>.
    /// O erro do motor aparece como veio (já diz o que fazer).
    /// </summary>
    private async Task<bool> EnsureWdaAsync()
    {
        var running = false;
        var ok = await GuardAsync(async () =>
        {
            var status = await Session.CallAsync<WdaStatus>("wda.status").ConfigureAwait(true);
            SignatureNote = SignatureText(status.SignatureDaysLeft, status.SignatureWarning);
            running = status.WdaRunning;
        }).ConfigureAwait(true);
        if (!ok || running)
        {
            return ok;
        }

        using var cancel = new CancellationTokenSource();
        _wdaCancel = cancel;
        _wdaProgressToken = $"wda-{Guid.NewGuid():N}";
        WdaProgress = "Preparando o WebDriverAgent no iPhone. Pode levar alguns minutos…";
        IsStartingWda = true;
        try
        {
            return await GuardAsync(async () =>
            {
                var started = await Session.CallAsync<WdaStarted>(
                    "wda.start",
                    new Dictionary<string, object?> { ["udid"] = Session.DeviceId, ["progress_token"] = _wdaProgressToken },
                    cancel.Token).ConfigureAwait(true);
                SignatureNote = SignatureText(started.SignatureDaysLeft, started.SignatureWarning) ?? SignatureNote;
                WdaProgress = started.Message;
            }).ConfigureAwait(true);
        }
        finally
        {
            _wdaCancel = null;
            _wdaProgressToken = null;
            IsStartingWda = false;
            if (cancel.IsCancellationRequested)
            {
                WdaProgress = "Cancelado. O WebDriverAgent não foi ligado.";
            }
        }
    }

    private async Task CancelWdaAsync()
    {
        if (_wdaCancel is not { } cancel)
        {
            return;
        }

        await cancel.CancelAsync().ConfigureAwait(true);
        try
        {
            // Fila rápida: para o lançador mesmo com o wda.start ainda rodando.
            await Session.CallAsync("wda.stop").ConfigureAwait(true);
        }
        catch (EngineException exc)
        {
            Error = exc.Message;
        }
    }

    private Task StopAsync() => GuardAsync(async () =>
    {
        await Session.CallAsync("stream.stop").ConfigureAwait(true);
        IsStreaming = false;
    });

    /// <summary>Saiu da tela do Espelho: para o stream, para a Tela do aparelho poder ligar o dela.</summary>
    public Task OnHiddenAsync() => IsStreaming ? StopAsync() : Task.CompletedTask;

    /// <summary>A janela foi minimizada ou ficou coberta: o motor para de capturar.</summary>
    public Task SetVisibleAsync(bool visible) => !IsStreaming
        ? Task.CompletedTask
        : GuardAsync(() => Session.CallAsync(visible ? "stream.resume" : "stream.pause"));

    private Task RefreshHierarchyAsync() => GuardAsync(async () =>
    {
        var dump = await Session.CallAsync<HierarchyDump>("hierarchy.dump").ConfigureAwait(true);
        HomeViewModel.Replace(Elements, dump.Elements);
        ApplyFilter();
    });

    /// <summary>Toque no espelho: em pontos da caixa onde o quadro é desenhado.</summary>
    public Task TapAsync(double x, double y, double boxWidth, double boxHeight)
    {
        var frame = Frame;
        if (frame is null)
        {
            return Task.CompletedTask;
        }

        var fitted = Projection.Fit(boxWidth, boxHeight, frame.Width, frame.Height);
        var point = Projection.ToDevice(x, y, fitted, DeviceWidth, DeviceHeight);
        if (point is null)
        {
            return Task.CompletedTask;
        }

        return GuardAsync(() => Session.CallAsync(
            "input.tap",
            new Dictionary<string, object?> { ["x"] = point.Value.X, ["y"] = point.Value.Y }));
    }

    /// <summary>Inspeciona sem tocar: o menor elemento sob o ponto.</summary>
    public Task InspectAsync(double x, double y, double boxWidth, double boxHeight)
    {
        var frame = Frame;
        if (frame is null)
        {
            return Task.CompletedTask;
        }

        var fitted = Projection.Fit(boxWidth, boxHeight, frame.Width, frame.Height);
        var point = Projection.ToDevice(x, y, fitted, DeviceWidth, DeviceHeight);
        if (point is null)
        {
            return Task.CompletedTask;
        }

        return GuardAsync(async () =>
        {
            var found = await Session.CallAsync<ElementAt>(
                "hierarchy.element_at",
                new Dictionary<string, object?> { ["x"] = point.Value.X, ["y"] = point.Value.Y }).ConfigureAwait(true);
            Selected = found.Element;
        });
    }

    private Task SendTextAsync() => GuardAsync(async () =>
    {
        await Session.CallAsync("input.text", new Dictionary<string, object?> { ["text"] = TextToSend }).ConfigureAwait(true);
        TextToSend = string.Empty;
    });

    /// <summary>Contorno do elemento escolhido, na caixa do espelho.</summary>
    public ViewRect? HighlightIn(double boxWidth, double boxHeight)
    {
        if (Selected is null || Frame is null)
        {
            return null;
        }

        var fitted = Projection.Fit(boxWidth, boxHeight, Frame.Width, Frame.Height);
        return Projection.ToView(Selected.Bounds, fitted, DeviceWidth, DeviceHeight);
    }

    private void ApplyFilter()
    {
        var term = Filter.Trim();
        var items = term.Length == 0
            ? Elements
            : Elements.Where(e =>
                e.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || e.ResourceId.Contains(term, StringComparison.OrdinalIgnoreCase)
                || e.Text.Contains(term, StringComparison.OrdinalIgnoreCase)
                || e.ContentDesc.Contains(term, StringComparison.OrdinalIgnoreCase)
                || e.ClassName.Contains(term, StringComparison.OrdinalIgnoreCase));
        HomeViewModel.Replace(FilteredElements, items.ToList());
    }

    private void OnNotificationOffUi(EngineNotification notification)
    {
        // Quadro do stream da Tela do aparelho não é deste espelho.
        if (notification.Method != "stream.frame" || !IsStreaming)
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
        bool post;
        lock (_frameGate)
        {
            _pendingFrame = frame;
            post = !_framePosted;
            _framePosted = true;
        }

        if (post)
        {
            Session.Dispatcher.Post(DeliverFrame);
        }
    }

    private void DeliverFrame()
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
        Interlocked.Increment(ref _framesShown);
        OnPropertyChanged(nameof(DeviceWidth));
        OnPropertyChanged(nameof(DeviceHeight));
        FrameReady?.Invoke(frame);
    }
}
