using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Controls;
using MoBaile.App.Services;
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

    public static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility HideWhen(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static string FirewallNote => AirPlayViewModel.FirewallNote;

    public static string NetworkLine(string? ssid) => string.IsNullOrEmpty(ssid) ? string.Empty : $"Rede: {ssid} (hotspot deste PC)";

    public static string PanelSubtitle(AirPlayPhase phase) => phase switch
    {
        AirPlayPhase.Starting => "Ligando o receptor AirPlay e o hotspot…",
        AirPlayPhase.Waiting => "Pronto: o iPhone já encontra o Mo baile em Espelhar Tela.",
        _ => "Receptor desligado. Clique em Ligar para tentar de novo.",
    };

    /// <summary>Pasta do guia com as capturas do iPhone.</summary>
    public static string GuideDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mo baile", "guia-airplay");

    private EmbeddedWindowHost? _host;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Screen;
        ViewModel.FrameReady += OnFrameReady;
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.AirPlay.PropertyChanged += OnAirPlayChanged;
        ViewModel.AirPlay.Hotspot ??= new HotspotService();
        ViewModel.AirPlay.NetworkReader ??= new WifiProfileReader();
        ViewModel.AirPlay.GuideStore ??= new AirPlayGuideStore(GuideDirectory);
        Carousel.ViewModel = ViewModel.AirPlay;
        Qr.Modules = ViewModel.AirPlay.QrModules;
        if (App.MainWindowInstance is { } window)
        {
            _host = new EmbeddedWindowHost(WinRT.Interop.WindowNative.GetWindowHandle(window)) { Placeholder = ScreenArea };
            ViewModel.EmbedHost = _host;
        }

        // Qualquer mudança de layout (janela, DPI, tela cheia, painel de navegação) reposiciona o scrcpy.
        LayoutUpdated += OnLayoutUpdated;
        FullScreenToggle.IsChecked = App.MainWindowInstance?.AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        ApplyMode();
        _ = ViewModel.OnShownAsync();
        base.OnNavigatedTo(e);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.FrameReady -= OnFrameReady;
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.AirPlay.PropertyChanged -= OnAirPlayChanged;
        Carousel.ViewModel = null;
        LayoutUpdated -= OnLayoutUpdated;
        _ = ViewModel.OnHiddenAsync();
        _host?.Detach();
        ViewModel.EmbedHost = null;
        _host = null;
        SetFullScreen(false);
        base.OnNavigatedFrom(e);
    }

    private void OnLayoutUpdated(object? sender, object e) => _host?.UpdateBounds();

    private void ScreenArea_SizeChanged(object sender, SizeChangedEventArgs e) => _host?.UpdateBounds(force: true);

    // A lista abre por cima da área: o scrcpy (outra janela) cobriria a lista.
    private void Devices_DropDownOpened(object sender, object e) => _host?.SetVisible(false);

    private void Devices_DropDownClosed(object sender, object e) => _host?.SetVisible(true);

    private void Android_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectedOs = ScreenViewModel.Android;
        AndroidToggle.IsChecked = ViewModel.IsAndroidOs;
        IosToggle.IsChecked = ViewModel.IsIosOs;
    }

    private void Ios_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectedOs = ScreenViewModel.Ios;
        AndroidToggle.IsChecked = ViewModel.IsAndroidOs;
        IosToggle.IsChecked = ViewModel.IsIosOs;
    }

    private void Cable_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.IsCable = true;
        CableToggle.IsChecked = ViewModel.IsCable;
        WirelessToggle.IsChecked = ViewModel.IsWireless;
    }

    private void Wireless_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.IsWireless = true;
        CableToggle.IsChecked = ViewModel.IsCable;
        WirelessToggle.IsChecked = ViewModel.IsWireless;
    }

    private void RevealQr_Click(object sender, RoutedEventArgs e) => ViewModel.AirPlay.RevealQr();

    private void HideQr_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.AirPlay.HideQr();
        RevealQrButton.Focus(FocusState.Programmatic);
    }

    private void UseHotspot_Click(object sender, RoutedEventArgs e) => _ = ViewModel.AirPlay.UseHotspotAsync();

    private void UseSameNetwork_Click(object sender, RoutedEventArgs e) => _ = ViewModel.AirPlay.UseSameNetworkAsync();

    private async void BuildGuide_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CableIphone is not { } iphone || ViewModel.AirPlay.GuideStore is not { } store || XamlRoot is null)
        {
            return;
        }

        var wizard = new GuideWizardViewModel(ViewModel.Session, store, iphone.Id);
        wizard.Completed += guide => ViewModel.AirPlay.UseGuide(guide);
        var dialog = new GuideWizardDialog(wizard) { XamlRoot = XamlRoot };
        // O diálogo fica por cima da área: uma janela presa (outro processo) o cobriria.
        _host?.SetVisible(false);
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _host?.SetVisible(true);
        }
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScreenViewModel.Mode) or nameof(ScreenViewModel.IsWireless)
            or nameof(ScreenViewModel.ShowAirPlayPanel) or nameof(ScreenViewModel.IsAirPlayConnecting))
        {
            ApplyMode();
        }
    }

    private void OnAirPlayChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AirPlayViewModel.QrModules))
        {
            Qr.Modules = ViewModel.AirPlay.QrModules;
        }
    }

    /// <summary>
    /// Quem ocupa a área: o quadro, uma janela presa (scrcpy ou AirPlay), o painel
    /// do sem fio ou o "esperando a imagem". O painel sai deslizando quando o iPhone conecta.
    /// </summary>
    private void ApplyMode()
    {
        var embedded = ViewModel.IsEmbedded;
        ScreenImage.Visibility = embedded ? Visibility.Collapsed : Visibility.Visible;
        Motion.Reveal(AirPlayPanel, ViewModel.ShowAirPlayPanel);
        Motion.Reveal(AirPlayConnecting, ViewModel.IsAirPlayConnecting, offsetY: 8);
        if (embedded)
        {
            EmptyScreen.Visibility = Visibility.Collapsed;
            _host?.UpdateBounds(force: true);
        }
        else if (ScreenImage.Source is null)
        {
            EmptyScreen.Visibility = Visibility.Visible;
        }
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
