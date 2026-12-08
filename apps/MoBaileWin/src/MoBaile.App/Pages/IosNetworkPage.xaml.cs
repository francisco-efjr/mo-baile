using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

/// <summary>Rede do iPhone por cabo (ADR 0010): captura pelo pcapd do aparelho.</summary>
public sealed partial class IosNetworkPage : Page
{
    public IosNetworkPage()
    {
        InitializeComponent();
    }

    public static string Note => IosNetworkViewModel.PrivacyNote;

    public IosNetworkViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).IosNetwork;
        base.OnNavigatedTo(e);
    }
}
