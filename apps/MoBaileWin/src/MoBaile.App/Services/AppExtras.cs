using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using MoBaile.App.Controls;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MoBaile.App.Services;

/// <summary>
/// Ajustes, paleta de comandos e relato de problema: as preferências do app
/// (settings.json), o que o app sabe de si e os comandos que a paleta oferece.
/// </summary>
internal static class AppExtras
{
    private static AppSettings? _settings;
    private static AppEnvironmentInfo? _environment;
    private static SettingsViewModel? _settingsViewModel;

    public static AppSettings Settings => _settings ??= CreateSettings();

    public static AppEnvironmentInfo Environment => _environment ??= new AppEnvironmentInfo
    {
        AppVersion = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
        PythonPath = LocatePython(),
        AppLogFolder = AppLog.Directory,
    };

    public static SettingsViewModel SettingsViewModel => _settingsViewModel ??= new SettingsViewModel(App.Session, Settings, Environment);

    private static AppSettings CreateSettings()
    {
        var s = new AppSettings(new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath));
        Motion.ForceReduced = s.ReduceMotion;
        s.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(AppSettings.ReduceMotion):
                    Motion.ForceReduced = s.ReduceMotion;
                    break;
                case nameof(AppSettings.Theme):
                    ApplyTheme();
                    break;
                default:
                    break;
            }
        };
        return s;
    }

    private static string? LocatePython()
    {
        try
        {
            return new EngineLocator().Locate(AppContext.BaseDirectory).Python;
        }
        catch (EngineException)
        {
            return null;
        }
    }

    /// <summary>Aplica a aparência escolhida à janela (Sistema segue o Windows).</summary>
    public static void ApplyTheme()
    {
        if (App.MainWindowInstance?.Content is FrameworkElement raiz)
        {
            raiz.RequestedTheme = Settings.Theme switch
            {
                ThemePreference.Light => ElementTheme.Light,
                ThemePreference.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
        }
    }

    /// <summary>Captura da janela principal em PNG (para o relato), ou nulo se não deu.</summary>
    public static async Task<byte[]?> CaptureMainWindowAsync()
    {
        if (App.MainWindowInstance?.Content is not UIElement raiz)
        {
            return null;
        }

        try
        {
            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(raiz);
            var pixels = await rtb.GetPixelsAsync();
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            var dpi = (double)(raiz.XamlRoot?.RasterizationScale ?? 1.0) * 96;
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)rtb.PixelWidth, (uint)rtb.PixelHeight, dpi, dpi, pixels.ToArray());
            await encoder.FlushAsync();
            var bytes = new byte[stream.Size];
            stream.Seek(0);
            await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
            return bytes;
        }
        catch (Exception exc) when (exc is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Write($"Captura para o relato: {exc.Message}");
            return null;
        }
    }

    // ---------------------------------------------------------------- paleta

    private static Func<bool> Can(CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command) => () => App.Session.IsReady && command.CanExecute(null);

    private static Func<Task> Run(string tag, CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command) => async () =>
    {
        App.MainWindowInstance?.NavigateTo(tag);
        if (command.CanExecute(null))
        {
            await command.ExecuteAsync(null);
        }
    };

    /// <summary>As telas (da navegação) e as ações principais de cada uma.</summary>
    public static List<PaletteCommand> BuildCommands(IEnumerable<(string Tag, string Title)> pages, Func<Task> openSettings, Func<Task> openBugReport)
    {
        var lista = new List<PaletteCommand>();
        var atalhos = new Dictionary<string, string> { ["home"] = "Ctrl+0", ["mirror"] = "Ctrl+1", ["analytics"] = "Ctrl+2", ["report"] = "Ctrl+3", ["environment"] = "Ctrl+4", ["help"] = "F1", ["settings"] = "Ctrl+," };
        foreach (var (tag, titulo) in pages)
        {
            lista.Add(new PaletteCommand
            {
                Id = $"go:{tag}",
                Title = titulo,
                Group = "Ir para",
                Keywords = $"tela aba abrir {tag}",
                Shortcut = atalhos.GetValueOrDefault(tag, string.Empty),
                Glyph = "",
                Execute = () =>
                {
                    App.MainWindowInstance?.NavigateTo(tag);
                    return Task.CompletedTask;
                },
            });
        }

        var vms = App.ViewModels;
        lista.Add(new PaletteCommand { Id = "home:refresh", Title = "Atualizar aparelhos", Group = "Início", Keywords = "recarregar alvos dispositivos", Glyph = "", IsAvailable = Can(vms.Home.RefreshCommand), Execute = Run("home", vms.Home.RefreshCommand) });
        lista.Add(new PaletteCommand { Id = "mirror:start", Title = "Iniciar o espelho", Group = "Espelho e hierarquia", Keywords = "stream tela começar", Glyph = "", IsAvailable = Can(vms.Mirror.StartCommand), Execute = Run("mirror", vms.Mirror.StartCommand) });
        lista.Add(new PaletteCommand { Id = "mirror:stop", Title = "Parar o espelho", Group = "Espelho e hierarquia", Keywords = "stream tela", Glyph = "", IsAvailable = Can(vms.Mirror.StopCommand), Execute = Run("mirror", vms.Mirror.StopCommand) });
        lista.Add(new PaletteCommand { Id = "mirror:hierarchy", Title = "Atualizar a hierarquia", Group = "Espelho e hierarquia", Keywords = "elementos xml árvore", Glyph = "", IsAvailable = Can(vms.Mirror.RefreshHierarchyCommand), Execute = Run("mirror", vms.Mirror.RefreshHierarchyCommand) });
        lista.Add(new PaletteCommand { Id = "log:start", Title = "Iniciar a captura de logs", Group = "Logs do aparelho", Keywords = "logcat syslog capturar", Glyph = "", IsAvailable = Can(vms.DeviceLog.StartCommand), Execute = Run("device-log", vms.DeviceLog.StartCommand) });
        lista.Add(new PaletteCommand { Id = "log:stop", Title = "Parar a captura de logs", Group = "Logs do aparelho", Keywords = "logcat syslog", Glyph = "", IsAvailable = Can(vms.DeviceLog.StopCommand), Execute = Run("device-log", vms.DeviceLog.StopCommand) });
        lista.Add(new PaletteCommand { Id = "log:collect", Title = "Coletar logs para análise", Group = "Logs do aparelho", Keywords = "bugreport sysdiagnose crash", Glyph = "", IsAvailable = Can(vms.DeviceLog.CollectCommand), Execute = Run("device-log", vms.DeviceLog.CollectCommand) });
        lista.Add(new PaletteCommand { Id = "analytics:start", Title = "Iniciar a captura de analytics", Group = "Analytics", Keywords = "eventos firebase ga4 começar", Glyph = "", IsAvailable = Can(vms.Analytics.StartCommand), Execute = Run("analytics", vms.Analytics.StartCommand) });
        lista.Add(new PaletteCommand { Id = "analytics:stop", Title = "Parar a captura de analytics", Group = "Analytics", Keywords = "eventos", Glyph = "", IsAvailable = Can(vms.Analytics.StopCommand), Execute = Run("analytics", vms.Analytics.StopCommand) });
        lista.Add(new PaletteCommand { Id = "report:audit", Title = "Auditar a sessão", Group = "Relatório", Keywords = "conferir eventos plano", Glyph = "", IsAvailable = Can(vms.Report.AuditCommand), Execute = Run("report", vms.Report.AuditCommand) });
        lista.Add(new PaletteCommand { Id = "report:export", Title = "Exportar o relatório", Group = "Relatório", Keywords = "salvar html pdf", Glyph = "", IsAvailable = Can(vms.Report.ExportCommand), Execute = Run("report", vms.Report.ExportCommand) });

        var rede = ExtraViewModels.Network;
        lista.Add(new PaletteCommand { Id = "net:proxy", Title = "Ligar ou desligar o proxy", Group = "Rede HTTP", Keywords = "configurar proxy captura tráfego android", Glyph = "", IsAvailable = Can(rede.ToggleProxyCommand), Execute = Run("http-network", rede.ToggleProxyCommand) });
        lista.Add(new PaletteCommand { Id = "net:debug", Title = "Ligar ou desligar o app em debug", Group = "Rede HTTP", Keywords = "netlog okhttp cfnetwork sem proxy", Glyph = "", IsAvailable = Can(rede.ToggleNetlogCommand), Execute = Run("http-network", rede.ToggleNetlogCommand) });
        lista.Add(new PaletteCommand
        {
            Id = "net:har",
            Title = "Exportar HAR…",
            Group = "Rede HTTP",
            Keywords = "salvar requisições tráfego",
            Shortcut = "Ctrl+S",
            Glyph = "",
            IsAvailable = () => rede.HasCaptured,
            Execute = async () =>
            {
                App.MainWindowInstance?.NavigateTo("http-network");
                if (await DesktopIo.SaveFileAsync("trafego-mobaile", "Arquivo HAR", ".har") is { } path)
                {
                    await rede.ExportHarAsync(path);
                }
            },
        });
        lista.Add(new PaletteCommand { Id = "net:diagnose", Title = "Por que não vejo tráfego?", Group = "Rede HTTP", Keywords = "diagnóstico proxy vazio", Glyph = "", IsAvailable = Can(rede.DiagnoseCommand), Execute = Run("http-network", rede.DiagnoseCommand) });

        var fluxos = ExtraViewModels.Flows;
        lista.Add(new PaletteCommand { Id = "flow:run", Title = "Rodar os passos gravados", Group = "Execução de fluxos", Keywords = "fluxo executar replay", Shortcut = "F5", Glyph = "", IsAvailable = Can(fluxos.RunCommand), Execute = Run("flows", fluxos.RunCommand) });
        lista.Add(new PaletteCommand { Id = "flow:stop", Title = "Interromper o fluxo", Group = "Execução de fluxos", Keywords = "parar", Shortcut = "Shift+F5", Glyph = "", IsAvailable = Can(fluxos.StopCommand), Execute = Run("flows", fluxos.StopCommand) });
        lista.Add(new PaletteCommand { Id = "flow:maestro", Title = "Exportar flow do Maestro", Group = "Execução de fluxos", Keywords = "yaml salvar", Glyph = "", IsAvailable = Can(fluxos.ExportMaestroCommand), Execute = Run("flows", fluxos.ExportMaestroCommand) });

        var exec = ExtraViewModels.Execution;
        lista.Add(new PaletteCommand
        {
            Id = "exec:open",
            Title = "Abrir projeto…",
            Group = "Execução",
            Keywords = "pasta main behave pycharm",
            Shortcut = "Ctrl+O",
            Glyph = "",
            IsAvailable = () => exec.ProjectFree,
            Execute = async () =>
            {
                App.MainWindowInstance?.NavigateTo("execution");
                if (await DesktopIo.PickFolderAsync() is { } pasta)
                {
                    await exec.OpenProjectAsync(pasta);
                }
            },
        });
        lista.Add(new PaletteCommand { Id = "exec:run", Title = "Rodar o projeto", Group = "Execução", Keywords = "main behave executar", Shortcut = "F5", Glyph = "", IsAvailable = () => exec.CanRun, Execute = () => { App.MainWindowInstance?.NavigateTo("execution"); return exec.StartRunAsync(); } });
        lista.Add(new PaletteCommand { Id = "exec:stop", Title = "Parar a execução", Group = "Execução", Keywords = "cancelar main", Shortcut = "Shift+F5", Glyph = "", IsAvailable = () => exec.CanStop, Execute = exec.StopRunAsync });
        lista.Add(new PaletteCommand { Id = "exec:doctor", Title = "Verificar o projeto de novo", Group = "Execução", Keywords = "doctor pré-requisitos", Glyph = "", IsAvailable = () => exec.CanDoctor, Execute = () => { App.MainWindowInstance?.NavigateTo("execution"); return exec.RunDoctorAsync(); } });

        lista.Add(new PaletteCommand { Id = "app:settings", Title = "Ajustes", Group = "Mo baile", Keywords = "preferências configurações tema aparência", Shortcut = "Ctrl+,", Glyph = "", Execute = openSettings });
        lista.Add(new PaletteCommand { Id = "app:bug", Title = "Relatar problema…", Group = "Mo baile", Keywords = "bug erro relato suporte", Glyph = "", Execute = openBugReport });
        lista.Add(new PaletteCommand
        {
            Id = "app:theme",
            Title = "Alternar entre claro e escuro",
            Group = "Mo baile",
            Keywords = "tema aparência dark light modo escuro",
            Glyph = "",
            Execute = () =>
            {
                var escuro = App.MainWindowInstance?.Content is FrameworkElement f && f.ActualTheme == ElementTheme.Dark;
                Settings.Theme = escuro ? ThemePreference.Light : ThemePreference.Dark;
                return Task.CompletedTask;
            },
        });
        return lista;
    }
}
