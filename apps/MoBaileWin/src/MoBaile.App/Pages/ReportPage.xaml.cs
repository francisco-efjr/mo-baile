using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Services;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

public sealed partial class ReportPage : Page
{
    private static readonly string[] Filters = ["todos", "ok", "error", "missing"];

    public ReportPage()
    {
        InitializeComponent();
    }

    public ReportViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Report;
        UseSessionBox.IsChecked = ViewModel.UseSession;
        base.OnNavigatedTo(e);
    }

    public static string StatusLabel(string status) => status switch
    {
        "ok" => "Conforme",
        "error" => "Divergente",
        "missing" => "Não disparado",
        _ => status,
    };

    public static Brush? StatusBrush(string status)
    {
        var key = status switch
        {
            "ok" => "MbSuccessBrush",
            "error" => "MbDangerBrush",
            _ => "MbWarningBrush",
        };
        return Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : null;
    }

    private async void OpenSpec_Click(object sender, RoutedEventArgs e)
    {
        var path = await Pickers.OpenFileAsync(".json");
        if (path is not null)
        {
            await ViewModel.OpenSpecAsync(path);
        }
    }

    private async void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var path = await Pickers.OpenFileAsync(".txt", ".log", ".json", ".tsv");
        if (path is not null)
        {
            ViewModel.UseLog(path);
        }
    }

    private void UseSession_Changed(object sender, RoutedEventArgs e) => ViewModel.UseSession = UseSessionBox.IsChecked == true;

    private void OpenHtml_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.HtmlPath);

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.Export?.Directory);

    private void StatusFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null && StatusFilter.SelectedIndex >= 0)
        {
            ViewModel.StatusFilter = Filters[StatusFilter.SelectedIndex];
        }
    }
}
