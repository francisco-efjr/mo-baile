using System.ComponentModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MoBaile.App.Pages;
using MoBaile.App.Services;
using MoBaile.Core.Engine;
using Windows.System;

namespace MoBaile.App;

/// <summary>
/// Janela única: navegação à esquerda, conteúdo no meio e o estado do motor
/// embaixo. Mica no fundo (no Windows 10 o sistema cai para cor sólida).
/// Fechar a janela desce o motor em ordem antes de sair.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["home"] = typeof(HomePage),
        ["screen"] = typeof(ScreenPage),
        ["mirror"] = typeof(MirrorPage),
        ["analytics"] = typeof(AnalyticsPage),
        ["ios-network"] = typeof(IosNetworkPage),
        ["report"] = typeof(ReportPage),
        ["environment"] = typeof(EnvironmentPage),
        ["help"] = typeof(HelpPage),
    };

    private EngineSession? _session;
    private AppViewModels? _viewModels;
    private bool _closing;
    private bool _closed;

    public MainWindow()
    {
        InitializeComponent();
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "MoBaile.ico"));
        AppWindow.Title = "Mo baile";
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 960;
            presenter.PreferredMinimumHeight = 640;
        }

        AppWindow.Resize(new Windows.Graphics.SizeInt32(1360, 880));
        AppWindow.Closing += AppWindow_Closing;
        AppWindow.Changed += AppWindow_Changed;
        Pickers.WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
    }

    public void Attach(EngineSession session, AppViewModels viewModels)
    {
        _session = session;
        _viewModels = viewModels;
        session.PropertyChanged += Session_PropertyChanged;
        Nav.SelectedItem = Nav.MenuItems[0];
        _ = StartEngineAsync();
    }

    private async Task StartEngineAsync()
    {
        if (_session is null || _viewModels is null)
        {
            return;
        }

        RetryButton.Visibility = Visibility.Collapsed;
        try
        {
            await _session.StartAsync();
            // Vigia de aparelhos: a chegada e a saída viram device.changed e home.changed.
            await _session.CallAsync("devices.watch_start", new Dictionary<string, object?> { ["poll_interval"] = 2.0 });
            await _viewModels.Home.RefreshAsync();
        }
        catch (EngineException exc)
        {
            AppLog.Write($"Motor não subiu: {exc.Message}");
        }
    }

    private void Session_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_session is not null && e.PropertyName == nameof(EngineSession.Platform) && _viewModels is not null)
        {
            // Rede do iPhone só faz sentido com um iPhone escolhido.
            IosNetworkItem.Visibility = _viewModels.IosNetwork.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
            if (!_viewModels.IosNetwork.IsAvailable && ReferenceEquals(Nav.SelectedItem, IosNetworkItem))
            {
                NavigateTo("home");
            }
        }

        if (_session is null || e.PropertyName is not (nameof(EngineSession.Status) or nameof(EngineSession.StatusMessage) or nameof(EngineSession.DeviceId)))
        {
            return;
        }

        EngineBar.Severity = _session.Status switch
        {
            EngineStatus.Ready => InfoBarSeverity.Success,
            EngineStatus.Failed => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational,
        };
        var aparelho = _session.DeviceId is { } id ? $" · aparelho {id}" : " · nenhum aparelho escolhido";
        EngineBar.Message = _session.Status == EngineStatus.Ready
            ? $"{_session.StatusMessage?.TrimEnd('.')}{aparelho} · app {typeof(App).Assembly.GetName().Version?.ToString(3)}"
            : _session.StatusMessage;
        RetryButton.Visibility = _session.Status == EngineStatus.Failed ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowError(string message)
    {
        EngineBar.Severity = InfoBarSeverity.Error;
        EngineBar.Message = message;
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => _ = StartEngineAsync();

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag } && Pages.TryGetValue(tag, out var page)
            && ContentFrame.CurrentSourcePageType != page)
        {
            ContentFrame.Navigate(page, _viewModels);
        }
    }

    public void NavigateTo(string tag)
    {
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (item is not null)
        {
            Nav.SelectedItem = item;
        }
    }

    private void Accel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        var tag = sender.Key switch
        {
            VirtualKey.Number0 => "home",
            VirtualKey.Number1 => "mirror",
            VirtualKey.Number2 => "analytics",
            VirtualKey.Number3 => "report",
            VirtualKey.Number4 => "environment",
            _ => "help",
        };
        NavigateTo(tag);
        args.Handled = true;
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        // Minimizada, a janela não mostra o espelho: o motor para de capturar.
        if (args.DidPresenterChange && sender.Presenter is OverlappedPresenter p && _viewModels is not null)
        {
            _ = _viewModels.Mirror.SetVisibleAsync(p.State != OverlappedPresenterState.Minimized);
            _ = _viewModels.Screen.SetVisibleAsync(p.State != OverlappedPresenterState.Minimized);
        }
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closed || _session is null)
        {
            return;
        }

        args.Cancel = true;
        if (_closing)
        {
            return;
        }

        _closing = true;
        EngineBar.Severity = InfoBarSeverity.Informational;
        EngineBar.Message = "Desligando o motor…";
        try
        {
            // O scrcpy preso na Tela do aparelho fecha antes do motor (o motor também o derruba).
            if (_viewModels is not null && _session.IsReady)
            {
                await Task.WhenAny(_viewModels.Screen.OnHiddenAsync(), Task.Delay(3000));
            }

            await _session.DisposeAsync();
        }
        catch (Exception exc) when (exc is EngineException or IOException or InvalidOperationException)
        {
            AppLog.Write($"Desmonte do motor: {exc.Message}");
        }

        _closed = true;
        Close();
    }
}
