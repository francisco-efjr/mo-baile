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

    /// <summary>O Page Object da sessão: o Espelho grava, a tela Page Objects mostra e salva.</summary>
    public PageObjectState PageObjects { get; } = new();

    public MirrorViewModel Mirror => _mirror ??= new(session, PageObjects);

    private MirrorViewModel? _mirror;

    public WorkspaceViewModel Workspace => _workspace ??= new(session, PageObjects);

    private WorkspaceViewModel? _workspace;

    /// <summary>Algo de Page Objects não foi salvo (sem criar a tela à toa).</summary>
    public bool HasUnsavedWork => _workspace?.HasUnsavedChanges ?? (PageObjects.IsDirty && !PageObjects.IsEmpty);

    public ScreenViewModel Screen => _screen ??= new(session, Home);

    private ScreenViewModel? _screen;

    /// <summary>Gravar a tela do Android; o vídeo vai para Documentos\Mo baile\Gravações.</summary>
    public ScreenRecordingViewModel Recording => _recording ??= new(session)
    {
        RecordingsDir = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "Mo baile", "Gravações"),
    };

    private ScreenRecordingViewModel? _recording;

    /// <summary>Escuta passiva do Android: o toque no aparelho vira passo do Page Object.</summary>
    public PassiveListenViewModel Passive => _passive ??= new(session, PageObjects);

    private PassiveListenViewModel? _passive;

    public DeviceLogViewModel DeviceLog { get; } = new(session);

    public AnalyticsViewModel Analytics { get; } = new(session);

    public IosNetworkViewModel IosNetwork { get; } = new(session);

    public ReportViewModel Report { get; } = new(session);

    public EnvironmentViewModel Environment { get; } = new(session)
    {
        InstallerScriptPath = System.IO.Path.Combine(AppContext.BaseDirectory, "tools", "setup", "instalar-windows.ps1"),
    };
}
