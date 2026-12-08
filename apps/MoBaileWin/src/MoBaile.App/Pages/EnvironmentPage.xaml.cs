using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace MoBaile.App.Pages;

public sealed partial class EnvironmentPage : Page
{
    public EnvironmentPage()
    {
        InitializeComponent();
    }

    public EnvironmentViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Environment;
        if (ViewModel.Check is null && ViewModel.Session.IsReady)
        {
            _ = ViewModel.RefreshAsync();
        }

        base.OnNavigatedTo(e);
    }

    public static Visibility HasText(string? text) => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    public static string StateGlyph(string state) => state switch
    {
        "ok" => "",
        "warn" => "",
        "off" => "",
        _ => "",
    };

    public static string StateName(string state) => state switch
    {
        "ok" => "Pronto",
        "warn" => "Atenção",
        "off" => "Desligado",
        _ => "Falta",
    };

    public static Brush? StateBrush(string state)
    {
        var key = state switch
        {
            "ok" => "MbSuccessBrush",
            "warn" or "off" => "MbWarningBrush",
            _ => "MbDangerBrush",
        };
        return Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : null;
    }

    public static Visibility InstallVisibility(string state, string? install) =>
        state != "ok" && !string.IsNullOrEmpty(install) ? Visibility.Visible : Visibility.Collapsed;

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyText(ViewModel.InstallCommand);

    private void CopyComponent_Click(object sender, RoutedEventArgs e) =>
        CopyText(ViewModel.InstallCommandFor((sender as FrameworkElement)?.Tag as string));

    private static void CopyText(string? command)
    {
        if (command is not null)
        {
            var package = new DataPackage();
            package.SetText(command);
            Clipboard.SetContent(package);
        }
    }
}
