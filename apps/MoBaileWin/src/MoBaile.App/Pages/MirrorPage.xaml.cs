using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

/// <summary>
/// Desenha o quadro que o view model já decodificou de base64. A troca de
/// imagem espera a anterior terminar de decodificar: chegou outra no meio,
/// só a mais nova é desenhada (sem fila de quadros velhos).
/// </summary>
public sealed partial class MirrorPage : Page
{
    private bool _decoding;
    private MirrorFrame? _next;

    public MirrorPage()
    {
        InitializeComponent();
    }

    public MirrorViewModel ViewModel { get; private set; } = null!;

    public static bool HasText(string? text) => !string.IsNullOrEmpty(text);

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Mirror;
        ViewModel.FrameReady += OnFrameReady;
        ViewModel.PropertyChanged += OnViewModelChanged;
        if (ViewModel.Frame is { } atual)
        {
            OnFrameReady(atual);
        }

        _ = ViewModel.SetVisibleAsync(true);
        base.OnNavigatedTo(e);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.FrameReady -= OnFrameReady;
        ViewModel.PropertyChanged -= OnViewModelChanged;
        // Fora da tela, o stream para: a Tela do aparelho liga o dela, sem disputa.
        _ = ViewModel.OnHiddenAsync();
        base.OnNavigatedFrom(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MirrorViewModel.Selected))
        {
            UpdateHighlight();
        }
    }

    private async void OnFrameReady(MirrorFrame frame)
    {
        if (_decoding)
        {
            _next = frame;
            return;
        }

        _decoding = true;
        try
        {
            var current = frame;
            while (current is not null)
            {
                _next = null;
                var bitmap = new BitmapImage();
                using (var stream = new MemoryStream(current.Image, writable: false))
                {
                    await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
                }

                MirrorImage.Source = bitmap;
                EmptyMirror.Visibility = Visibility.Collapsed;
                UpdateHighlight();
                current = _next;
            }
        }
        catch (Exception exc) when (exc is ArgumentException or IOException or System.Runtime.InteropServices.COMException)
        {
            Services.AppLog.Write($"Quadro do espelho não decodificou: {exc.Message}");
        }
        finally
        {
            _decoding = false;
        }
    }

    private async void MirrorBox_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(MirrorBox);
        var (w, h) = (MirrorBox.ActualWidth, MirrorBox.ActualHeight);
        var inspect = InspectToggle.IsChecked == true || point.Properties.IsRightButtonPressed;
        e.Handled = true;
        if (inspect)
        {
            await ViewModel.InspectAsync(point.Position.X, point.Position.Y, w, h);
        }
        else
        {
            await ViewModel.TapAsync(point.Position.X, point.Position.Y, w, h);
        }
    }

    private void MirrorBox_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateHighlight();

    private void UpdateHighlight()
    {
        var rect = ViewModel?.HighlightIn(MirrorBox.ActualWidth, MirrorBox.ActualHeight);
        if (rect is not { } r)
        {
            Highlight.Visibility = Visibility.Collapsed;
            return;
        }

        Canvas.SetLeft(Highlight, r.X);
        Canvas.SetTop(Highlight, r.Y);
        Highlight.Width = r.Width;
        Highlight.Height = r.Height;
        Highlight.Visibility = Visibility.Visible;
    }
}
