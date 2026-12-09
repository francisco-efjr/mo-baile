using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Services;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

/// <summary>Ajustes (o Ajustes do Mac, no que vale no Windows).</summary>
public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = AppExtras.SettingsViewModel;
        _ = ViewModel.RefreshAsync();
        base.OnNavigatedTo(e);
    }

    private static Brush? Resource(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : null;

    public static string ToolGlyph(bool available) => available ? "" : "";

    public static Brush? ToolBrush(bool available) => available ? Resource("MbSuccessBrush") : Resource("MbWarningBrush");

    public static string OpenLabel(string label) => $"Abrir {label}";

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = ViewModel.RefreshAsync();

    private void Environment_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.NavigateTo("environment");

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string pasta })
        {
            Directory.CreateDirectory(pasta);
            Shell.Open(pasta);
        }
    }

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        DesktopIo.Copy(ViewModel.DiagnosticsText());
        CopiedText.Text = "Diagnóstico copiado.";
    }

    private void BugReport_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.OpenBugReport();

    private void Palette_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.OpenCommandPalette();

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Restaurar os padrões?",
            Content = new TextBlock { Text = "Os Ajustes voltam ao padrão. Projetos, relatórios e logs não são tocados.", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Restaurar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.ResetDefaults();
            CopiedText.Text = "Ajustes de volta ao padrão.";
        }
    }
}
