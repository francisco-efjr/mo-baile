using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Controls;

/// <summary>
/// Carrossel do guia do AirPlay. Avança sozinho a cada 4 s (para com o mouse
/// em cima ou o foco dentro), tem pontos e setas, e respeita "Efeitos de
/// animação" desligado: sem pulsar, sem viagem, troca seca.
/// </summary>
public sealed partial class GuideCarousel : UserControl
{
    public static readonly TimeSpan AdvanceEvery = TimeSpan.FromSeconds(4);

    private readonly DispatcherTimer _timer = new() { Interval = AdvanceEvery };
    private readonly List<BitmapImage?> _images = [];
    private AirPlayViewModel? _viewModel;
    private Storyboard? _pulse;
    private bool _hover;
    private bool _focus;
    private bool _showingA = true;
    private int _shown = -1;
    private double _ringSize = 220;

    public GuideCarousel()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => _viewModel?.NextGuideStep();
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _pulse?.Stop();
        };
    }

    public AirPlayViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelChanged;
            }

            _viewModel = value;
            if (value is not null)
            {
                value.PropertyChanged += OnViewModelChanged;
            }

            _ = LoadAsync();
        }
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AirPlayViewModel.Guide))
        {
            _ = LoadAsync();
        }
        else if (e.PropertyName == nameof(AirPlayViewModel.GuideIndex))
        {
            Show(_viewModel!.GuideIndex, animate: true);
            UpdateTimer(restart: true);
        }
    }

    private async Task LoadAsync()
    {
        _images.Clear();
        _shown = -1;
        BuildDots();
        if (_viewModel?.Guide is not { } guide || guide.Shots.Count == 0)
        {
            UpdateTimer();
            return;
        }

        var first = guide.Shots[0];
        if (first.Width > 0 && first.Height > 0)
        {
            Shot.Width = first.Width;
            Shot.Height = first.Height;
        }

        // Proporções de um iPhone: cantos e anel seguem a largura da captura.
        ShotClip.CornerRadius = new CornerRadius(Shot.Width * 0.1);
        _ringSize = Shot.Width * 0.19;
        Ring.Width = Ring.Height = _ringSize;
        Pulse.StrokeThickness = Math.Max(4, _ringSize * 0.065);

        foreach (var shot in guide.Shots)
        {
            _images.Add(await LoadImageAsync(shot.ImagePath));
        }

        StartPulse();
        Show(_viewModel.GuideIndex, animate: false);
        UpdateTimer(restart: true);
    }

    private static async Task<BitmapImage?> LoadImageAsync(string path)
    {
        try
        {
            // Pelo fluxo, e não pela URI: refazer o guia grava no mesmo arquivo e a URI ficaria no cache.
            var bitmap = new BitmapImage();
            await using var file = File.OpenRead(path);
            await bitmap.SetSourceAsync(file.AsRandomAccessStream());
            return bitmap;
        }
        catch (Exception exc) when (exc is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Services.AppLog.Write($"Captura do guia não abriu ({path}): {exc.Message}");
            return null;
        }
    }

    private void Show(int index, bool animate)
    {
        if (_viewModel?.Guide is not { } guide || index < 0 || index >= guide.Shots.Count || index >= _images.Count)
        {
            return;
        }

        var shot = guide.Shots[index];
        var step = shot.Step;
        StepTitle.Text = step.Label;
        StepTap.Text = step.Tap;
        AutomationProperties.SetName(Shot, $"Captura do iPhone, {step.AccessibleName}. {step.Tap}.");
        UpdateDots(index);

        var x = (shot.Point.X * Shot.Width) - (_ringSize / 2);
        var y = (shot.Point.Y * Shot.Height) - (_ringSize / 2);
        var incoming = _showingA ? ImageB : ImageA;
        var outgoing = _showingA ? ImageA : ImageB;
        var first = _shown < 0;
        _shown = index;

        if (first || !animate || !Motion.Enabled)
        {
            outgoing.Source = _images[index];
            outgoing.Opacity = 1;
            incoming.Opacity = 0;
            RingMove.X = x;
            RingMove.Y = y;
            return;
        }

        // A imagem nova esmaece por cima da velha enquanto o anel viaja até o novo ponto.
        incoming.Source = _images[index];
        _showingA = !_showingA;
        var story = new Storyboard();
        story.Children.Add(Motion.To(incoming, "Opacity", 1, 360, Motion.EaseInOut, from: 0));
        story.Children.Add(Motion.To(outgoing, "Opacity", 0, 360, Motion.EaseInOut));
        story.Children.Add(Motion.To(RingMove, "X", x, 700, Motion.EaseInOut));
        story.Children.Add(Motion.To(RingMove, "Y", y, 700, Motion.EaseInOut));
        story.Begin();
    }

    private void StartPulse()
    {
        _pulse?.Stop();
        if (!Motion.Enabled)
        {
            PulseScale.ScaleX = PulseScale.ScaleY = 1;
            Pulse.Opacity = 1;
            return;
        }

        _pulse = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        _pulse.Children.Add(Motion.To(PulseScale, "ScaleX", 1.3, 1400, Motion.EaseOut, from: 0.55));
        _pulse.Children.Add(Motion.To(PulseScale, "ScaleY", 1.3, 1400, Motion.EaseOut, from: 0.55));
        _pulse.Children.Add(Motion.To(Pulse, "Opacity", 0, 1400, Motion.EaseOut, from: 1));
        _pulse.Begin();
    }

    private void BuildDots()
    {
        Dots.Children.Clear();
        var count = _viewModel?.Guide?.Shots.Count ?? 0;
        for (var i = 0; i < count; i++)
        {
            var index = i;
            var step = AirPlayGuide.Steps[i];
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Padding = new Thickness(6),
                MinWidth = 0,
                MinHeight = 0,
                Content = new Rectangle { Width = 8, Height = 8, RadiusX = 4, RadiusY = 4 },
            };
            AutomationProperties.SetName(button, step.AccessibleName);
            ToolTipService.SetToolTip(button, step.Label);
            button.Click += (_, _) => _viewModel?.GoToGuideStep(index);
            Dots.Children.Add(button);
        }

        PrevButton.Visibility = NextButton.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateDots(int index)
    {
        for (var i = 0; i < Dots.Children.Count; i++)
        {
            if (Dots.Children[i] is Button { Content: Rectangle dot } button)
            {
                var current = i == index;
                dot.Width = current ? 20 : 8;
                dot.Fill = (Brush)Application.Current.Resources[current ? "AccentFillColorDefaultBrush" : "ControlStrongFillColorDefaultBrush"];
                AutomationProperties.SetItemStatus(button, current ? "passo atual" : string.Empty);
            }
        }
    }

    private void UpdateTimer(bool restart = false)
    {
        var run = IsLoaded && !_hover && !_focus && (_viewModel?.Guide?.Shots.Count ?? 0) > 1;
        if (!run)
        {
            _timer.Stop();
            return;
        }

        if (restart || !_timer.IsEnabled)
        {
            _timer.Stop();
            _timer.Start();
        }
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => _viewModel?.PreviousGuideStep();

    private void Next_Click(object sender, RoutedEventArgs e) => _viewModel?.NextGuideStep();

    private void Root_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _hover = true;
        UpdateTimer();
    }

    private void Root_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _hover = false;
        UpdateTimer(restart: true);
    }

    private void Root_GettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        _focus = true;
        UpdateTimer();
    }

    private void Root_LosingFocus(UIElement sender, LosingFocusEventArgs args)
    {
        if (args.NewFocusedElement is DependencyObject next && IsInside(next))
        {
            return;
        }

        _focus = false;
        UpdateTimer(restart: true);
    }

    private bool IsInside(DependencyObject element)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, this))
            {
                return true;
            }
        }

        return false;
    }
}
