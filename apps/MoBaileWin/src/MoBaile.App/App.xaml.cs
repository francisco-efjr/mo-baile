using Microsoft.UI.Xaml;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;
using MoBaile.App.Services;

namespace MoBaile.App;

/// <summary>
/// Ponto de entrada. Uma sessão com o motor para o app inteiro; cada tela
/// recebe o seu view model já ligado a ela.
/// </summary>
public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppLog.Write($"Erro não tratado: {e.Exception}");
            // A tela fica de pé; o erro vai para o log e para a barra de status.
            e.Handled = true;
            _window?.ShowError(e.Exception.Message);
        };
    }

    public static EngineSession Session { get; private set; } = null!;

    public static AppViewModels ViewModels { get; private set; } = null!;

    public static MainWindow? MainWindowInstance { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        MainWindowInstance = _window;
        Session = new EngineSession(new ProcessEngineConnector(AppContext.BaseDirectory), new UiDispatcher(_window.DispatcherQueue));
        ViewModels = new AppViewModels(Session);
        _window.Attach(Session, ViewModels);
        _window.Activate();
    }
}

/// <summary>Os view models de cada tela, vivos enquanto o app estiver aberto.</summary>
public sealed class AppViewModels(EngineSession session)
{
    public HomeViewModel Home { get; } = new(session);

    public MirrorViewModel Mirror { get; } = new(session);

    public ScreenViewModel Screen => _screen ??= new(session, Home);

    private ScreenViewModel? _screen;

    public AnalyticsViewModel Analytics { get; } = new(session);

    public IosNetworkViewModel IosNetwork { get; } = new(session);

    public ReportViewModel Report { get; } = new(session);

    public EnvironmentViewModel Environment { get; } = new(session)
    {
        InstallerScriptPath = System.IO.Path.Combine(AppContext.BaseDirectory, "tools", "setup", "instalar-windows.ps1"),
    };
}
