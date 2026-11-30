using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.Core.Dto;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

public sealed partial class HomePage : Page
{
    public HomePage()
    {
        InitializeComponent();
    }

    public HomeViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Home;
        base.OnNavigatedTo(e);
    }

    public static Visibility NoTargets(bool hasTargets) => hasTargets ? Visibility.Collapsed : Visibility.Visible;

    private async void UseTarget_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HomeTarget target })
        {
            await ViewModel.UseTargetCommand.ExecuteAsync(target);
            if (!ViewModel.HasError && App.MainWindowInstance is { } window)
            {
                window.NavigateTo("mirror");
            }
        }
    }

    private void Environment_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.NavigateTo("environment");

    private void Recent_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RecentItem item)
        {
            Services.Shell.Open(item.Path);
        }
    }
}
