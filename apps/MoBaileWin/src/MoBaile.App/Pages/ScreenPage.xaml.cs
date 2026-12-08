using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

/// <summary>
/// Tela do aparelho: só desenha o quadro. Liga ao abrir (com aparelho
/// escolhido) e para ao sair. Clique na imagem não faz nada.
/// </summary>
public sealed partial class ScreenPage : Page
{
    private bool _decoding;
    private MirrorFrame? _next;

    public ScreenPage()
    {
        InitializeComponent();
    }

    public ScreenViewModel ViewModel { get; private set; } = null!;

    public static Visibility ShowIf(string? text) => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Screen;
        ViewModel.FrameReady += OnFrameReady;
        FullScreenToggle.IsChecked = App.MainWindowInstance?.AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        _ = ViewModel.OnShownAsync();
        base.OnNavigatedTo(e);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.FrameReady -= OnFrameReady;
        _ = ViewModel.OnHiddenAsync();
        SetFullScreen(false);
        base.OnNavigatedFrom(e);
    }

    private void FullScreen_Click(object sender, RoutedEventArgs e) => SetFullScreen(FullScreenToggle.IsChecked == true);

    private void SetFullScreen(bool on)
    {
        if (App.MainWindowInstance?.AppWindow is not { } window)
        {
            return;
        }

        var kind = on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default;
        if (window.Presenter.Kind != kind)
        {
            window.SetPresenter(kind);
        }

        FullScreenToggle.IsChecked = on;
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

                ScreenImage.Source = bitmap;
                EmptyScreen.Visibility = Visibility.Collapsed;
                current = _next;
            }
        }
        catch (Exception exc) when (exc is ArgumentException or IOException or System.Runtime.InteropServices.COMException)
        {
            Services.AppLog.Write($"Quadro da tela do aparelho não decodificou: {exc.Message}");
        }
        finally
        {
            _decoding = false;
        }
    }
}
