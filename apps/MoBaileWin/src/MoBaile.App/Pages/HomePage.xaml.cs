using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.Core.Dto;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

public sealed partial class HomePage : Page
{
    private AppViewModels _apps = null!;

    public HomePage()
    {
        InitializeComponent();
    }

    public HomeViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _apps = (AppViewModels)e.Parameter;
        ViewModel = _apps.Home;
        App.Session.PropertyChanged += Session_PropertyChanged;
        ViewModel.Targets.CollectionChanged += Targets_CollectionChanged;
        UpdateDeviceCard();
        base.OnNavigatedTo(e);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Session.PropertyChanged -= Session_PropertyChanged;
        ViewModel.Targets.CollectionChanged -= Targets_CollectionChanged;
        base.OnNavigatedFrom(e);
    }

    public static Visibility NoTargets(bool hasTargets) => hasTargets ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility EmptyWhen(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public static bool Not(bool value) => !value;

    public static string Detail(string platform, string kind, bool running, bool connected, TargetCapabilities capabilities, IReadOnlyList<string> blockedBy) =>
        HomeText.TargetDetail(new HomeTarget
        {
            Platform = platform, Kind = kind, Running = running, Connected = connected, Capabilities = capabilities, BlockedBy = blockedBy,
        });

    public static string Action(bool running) => running ? "Usar este aparelho" : "Iniciar emulador";

    public static string ActionName(string name, bool running) => running ? $"Usar {name}" : $"Iniciar o emulador {name}";

    public static string KindName(string kind) => HomeText.RecentKind(kind);

    public static string When(double at) => HomeText.RelativeDate(at, DateTimeOffset.Now);

    private void Session_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Core.Engine.EngineSession.DeviceId) or nameof(Core.Engine.EngineSession.Platform))
        {
            UpdateDeviceCard();
        }
    }

    private void Targets_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateDeviceCard();

    private void UpdateDeviceCard()
    {
        var line = HomeText.CurrentDevice(App.Session.DeviceId, App.Session.Platform, ViewModel.Targets);
        DeviceCard.Visibility = line is null ? Visibility.Collapsed : Visibility.Visible;
        DeviceTitle.Text = line is null ? string.Empty : $"Em uso: {line}";
    }

    private async void UseTarget_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HomeTarget target })
        {
            await ViewModel.UseTargetCommand.ExecuteAsync(target);
            // Emulador desligado só começa a subir: fica no Início até ele aparecer.
            if (target.Running && !ViewModel.HasError && App.MainWindowInstance is { } window)
            {
                window.NavigateTo("mirror");
            }
        }
    }

    private async void BootEmulator_Click(object sender, RoutedEventArgs e) => await ViewModel.BootEmulatorAsync();

    private void Environment_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.NavigateTo("environment");

    private void Go_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag })
        {
            App.MainWindowInstance?.NavigateTo(tag);
        }
    }

    private async void Recent_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RecentItem item || !await ViewModel.CheckRecentAsync(item))
        {
            return;
        }

        // A spec reabre no Relatório; o resto abre no programa do Windows.
        if (item.Kind == "report")
        {
            App.MainWindowInstance?.NavigateTo("report");
            await _apps.Report.OpenSpecAsync(item.Path);
            return;
        }

        Services.Shell.Open(item.Path);
    }
}
