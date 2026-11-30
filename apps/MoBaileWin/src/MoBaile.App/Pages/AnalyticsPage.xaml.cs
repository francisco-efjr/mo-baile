using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

public sealed partial class AnalyticsPage : Page
{
    public AnalyticsPage()
    {
        InitializeComponent();
    }

    public AnalyticsViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Analytics;
        base.OnNavigatedTo(e);
    }

    public static IReadOnlyList<ParamItem> SelectedParameters(AnalyticsRow? row) => row?.Parameters ?? [];
}
