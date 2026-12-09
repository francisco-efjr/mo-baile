using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MoBaile.App.Controls;
using MoBaile.App.Services;
using MoBaile.Core.Engine;
using MoBaile.Core.ViewModels;

namespace MoBaile.App;

/// <summary>Ajustes, paleta de comandos (Ctrl+K, Ctrl+Shift+P), relato de problema e boas-vindas.</summary>
public sealed partial class MainWindow
{
    private bool _paletteOpen;
    private BugReportWindow? _bugReport;

    /// <summary>Chamado do <see cref="Attach"/>: tema, desempenho guardado e boas-vindas da primeira vez.</summary>
    private void AttachExtras(EngineSession session)
    {
        AppExtras.ApplyTheme();
        session.PropertyChanged += SendPerfPreference;

        // Ctrl+, abre os Ajustes (a vírgula não tem nome no enum do XAML).
        var ajustes = new KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control, Key = (Windows.System.VirtualKey)188 };
        ajustes.Invoked += Settings_Invoked;
        RootGrid.KeyboardAccelerators.Add(ajustes);
        if (Content is FrameworkElement raiz)
        {
            raiz.Loaded += async (_, _) => await ShowWelcomeIfFirstRunAsync();
        }
    }

    private void SendPerfPreference(object? sender, PropertyChangedEventArgs e)
    {
        // A escolha manual de desempenho vale de novo quando o motor (re)sobe.
        if (e.PropertyName == nameof(EngineSession.Status) && sender is EngineSession { IsReady: true } s && AppExtras.Settings.PerfPreference != "auto")
        {
            _ = SendAsync(s);
        }

        static async Task SendAsync(EngineSession s)
        {
            try
            {
                await s.CallAsync("perf.set_preference", new Dictionary<string, object?> { ["preference"] = AppExtras.Settings.PerfPreference });
            }
            catch (EngineException exc)
            {
                AppLog.Write($"Preferência de desempenho: {exc.Message}");
            }
        }
    }

    private void Palette_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OpenCommandPalette();
    }

    private void Settings_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("settings");
    }

    /// <summary>Paleta de comandos: telas e ações, busca aproximada, teclado primeiro.</summary>
    public async void OpenCommandPalette()
    {
        if (_paletteOpen || Content?.XamlRoot is null)
        {
            return;
        }

        _paletteOpen = true;
        try
        {
            var paginas = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>()
                .Where(i => i.Visibility == Visibility.Visible && i.Tag is string)
                .Select(i => ((string)i.Tag, i.Content?.ToString() ?? (string)i.Tag));
            var comandos = AppExtras.BuildCommands(paginas,
                () => { NavigateTo("settings"); return Task.CompletedTask; },
                () => { OpenBugReport(); return Task.CompletedTask; });
            var vm = new CommandPaletteViewModel(comandos, AppExtras.Settings);
            var view = new CommandPaletteView(vm);
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Content = view,
                CloseButtonText = "Fechar",
                DefaultButton = ContentDialogButton.None,
            };
            AutomationPropertiesHelper.Name(dialog, "Paleta de comandos");
            view.ChoiceMade += (_, _) => dialog.Hide();
            await dialog.ShowAsync();
            if (view.Chosen is { } escolhido)
            {
                await vm.ExecuteAsync(escolhido);
            }
        }
        finally
        {
            _paletteOpen = false;
        }
    }

    /// <summary>Relatar problema: captura a janela antes (se der) e abre a janela do relato.</summary>
    public async void OpenBugReport()
    {
        if (_bugReport is not null)
        {
            _bugReport.Activate();
            return;
        }

        var captura = await AppExtras.CaptureMainWindowAsync();
        var vm = new BugReportViewModel(App.Session, AppExtras.Environment) { Screenshot = captura, IncludeScreenshot = false };
        _bugReport = new BugReportWindow(vm);
        _bugReport.Closed += (_, _) => _bugReport = null;
        _bugReport.Activate();
    }

    /// <summary>Boas-vindas na primeira vez (a splash e o primeiro uso do Mac, em um diálogo).</summary>
    private async Task ShowWelcomeIfFirstRunAsync()
    {
        // MOBAILE_SKIP_WELCOME=1: automação e capturas de tela sem o diálogo.
        if (AppExtras.Settings.WelcomeShown || Content?.XamlRoot is null || System.Environment.GetEnvironmentVariable("MOBAILE_SKIP_WELCOME") == "1")
        {
            return;
        }

        AppExtras.Settings.WelcomeShown = true;
        var texto = new StackPanel { Spacing = 10, MaxWidth = 460 };
        foreach (var linha in new[]
        {
            "O Mo baile ajuda a testar apps no Android e no iPhone: espelho com a hierarquia, Page Objects, rede, analytics, logs e a execução do seu projeto behave.",
            "1. Em Ambiente, confira o que falta instalar (adb, Appium, o serviço da Apple para o iPhone).",
            "2. Conecte o aparelho pelo cabo e escolha-o no Início.",
            "3. Ctrl+K abre a paleta de comandos: digite o nome de uma tela ou de uma ação.",
            "Versão beta: em Ajustes › Relatar problema você monta um .zip com o que aconteceu. Nada é enviado pela rede.",
        })
        {
            texto.Children.Add(new TextBlock { Text = linha, TextWrapping = TextWrapping.Wrap });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Boas-vindas ao Mo baile",
            Content = texto,
            PrimaryButtonText = "Abrir o Ambiente",
            CloseButtonText = "Começar",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            NavigateTo("environment");
        }
    }
}

/// <summary>Nome acessível de um elemento criado em código.</summary>
internal static class AutomationPropertiesHelper
{
    public static void Name(DependencyObject element, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);
}
