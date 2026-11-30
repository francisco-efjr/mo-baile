using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;
using MoBaile.Core.Mirror;

namespace MoBaile.Core.ViewModels;

/// <summary>Um quadro pronto para desenhar: bytes da imagem e tamanhos.</summary>
public sealed record MirrorFrame(byte[] Image, string Format, int Width, int Height, int SourceWidth, int SourceHeight, string? DeviceId);

/// <summary>
/// Espelho Android e hierarquia. O quadro chega pela notificação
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

    public MirrorViewModel(EngineSession session)
        : base(session)
    {
        StartCommand = new AsyncRelayCommand(StartAsync);
        StopCommand = new AsyncRelayCommand(StopAsync);
        RefreshHierarchyCommand = new AsyncRelayCommand(RefreshHierarchyAsync);
        SendTextCommand = new AsyncRelayCommand(SendTextAsync, () => !string.IsNullOrEmpty(TextToSend));
        session.NotificationOffUiThread += OnNotificationOffUi;
        session.Notification += n =>
        {
            if (n.Method == "stream.settled" && IsStreaming)
            {
                _ = RefreshHierarchyAsync();
            }
        };
    }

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
            }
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
            Error = "Escolha um aparelho Android no Início antes de ligar o espelho.";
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

    private Task StopAsync() => GuardAsync(async () =>
    {
        await Session.CallAsync("stream.stop").ConfigureAwait(true);
        IsStreaming = false;
    });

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
        if (notification.Method != "stream.frame")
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
