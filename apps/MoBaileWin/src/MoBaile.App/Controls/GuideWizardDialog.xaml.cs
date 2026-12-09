using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Controls;

/// <summary>Assistente do guia: mostra a captura do passo e marca o ponto clicado (em pixels da captura).</summary>
public sealed partial class GuideWizardDialog : ContentDialog
{
    private GuideCapture? _shown;

    public GuideWizardDialog(GuideWizardViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(GuideWizardViewModel.Current))
            {
                _ = ShowCaptureAsync();
            }
        };
        ViewModel.Completed += _ => Hide();
        _ = ShowCaptureAsync();
    }

    public GuideWizardViewModel ViewModel { get; }

    private async Task ShowCaptureAsync()
    {
        var capture = ViewModel.Current;
        if (capture is null)
        {
            _shown = null;
            ShotImage.Source = null;
            ShotBox.Visibility = Visibility.Collapsed;
            NoShot.Visibility = Visibility.Visible;
            return;
        }

        if (!ReferenceEquals(capture.Png, _shown?.Png))
        {
            var bitmap = new BitmapImage();
            using var stream = new MemoryStream(capture.Png, writable: false);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            ShotImage.Source = bitmap;
            Shot.Width = capture.Width;
            Shot.Height = capture.Height;
            var ring = capture.Width * 0.19;
            Marker.Width = Marker.Height = ring;
            MarkerRing.StrokeThickness = Math.Max(4, ring * 0.065);
            MarkerDot.Width = MarkerDot.Height = ring * 0.45;
        }

        _shown = capture;
        ShotBox.Visibility = Visibility.Visible;
        NoShot.Visibility = Visibility.Collapsed;
        if (capture.Point is { } point)
        {
            Marker.Visibility = Visibility.Visible;
            MarkerMove.X = (point.X * capture.Width) - (Marker.Width / 2);
            MarkerMove.Y = (point.Y * capture.Height) - (Marker.Height / 2);
        }
        else
        {
            Marker.Visibility = Visibility.Collapsed;
        }
    }

    private void Shot_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // O Grid tem o tamanho da captura dentro do Viewbox: a posição já vem em pixels da imagem.
        var position = e.GetCurrentPoint(Shot).Position;
        ViewModel.SetPoint(position.X, position.Y);
        e.Handled = true;
    }
}
