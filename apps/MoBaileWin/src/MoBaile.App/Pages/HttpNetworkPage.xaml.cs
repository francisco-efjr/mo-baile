using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Controls;
using MoBaile.App.Services;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

/// <summary>
/// Rede HTTP (a "Rede HTTP" do Mac): proxy do motor no Android, leitura do app
/// em debug no Android e no iPhone, tabela, detalhe, cURL e HAR.
/// </summary>
public sealed partial class HttpNetworkPage : Page
{
    public HttpNetworkPage()
    {
        InitializeComponent();
    }

    public HttpNetworkViewModel ViewModel { get; private set; } = null!;

    public static string IosNote => HttpNetworkViewModel.IosProxyNote;

    public static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility HideWhen(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ExtraViewModels.Network;
        ViewModel.PropertyChanged += OnViewModelChanged;
        DiagnosisPanel.Visibility = ViewModel.IsDiagnosisOpen ? Visibility.Visible : Visibility.Collapsed;
        _ = ViewModel.EnsureLoadedAsync();
        base.OnNavigatedTo(e);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        base.OnNavigatedFrom(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(HttpNetworkViewModel.IsDiagnosisOpen):
                // O painel entra de cima e sai para cima: diz de onde veio a resposta.
                Motion.Reveal(DiagnosisPanel, ViewModel.IsDiagnosisOpen, offsetY: 12);
                break;
            case nameof(HttpNetworkViewModel.Selected):
                // Detalhe novo esmaece para dentro: a troca de requisição fica visível.
                if (ViewModel.Selected is not null && Motion.Enabled)
                {
                    var story = new Storyboard();
                    story.Children.Add(Motion.To(DetailPanel, "Opacity", 1, 180, Motion.EaseOut, from: 0.25));
                    story.Begin();
                }

                break;
        }
    }

    // ---------------------------------------------------------------- cores

    private static Brush? Resource(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : null;

    public static Brush? MethodBrush(string method) => method.ToUpperInvariant() switch
    {
        "GET" or "HEAD" or "OPTIONS" => Resource("MbInfoBrush"),
        "POST" or "PUT" or "PATCH" => Resource("MbAccentTextBrush"),
        "DELETE" => Resource("MbDangerBrush"),
        "CONNECT" => Resource("TextFillColorSecondaryBrush"),
        _ => Resource("TextFillColorPrimaryBrush"),
    };

    public static Brush? StatusBrush(string kind) => kind switch
    {
        "ok" => Resource("MbSuccessBrush"),
        "redirect" => Resource("MbWarningBrush"),
        "error" => Resource("MbDangerBrush"),
        _ => Resource("TextFillColorTertiaryBrush"),
    };

    public static Brush? SelectedStatusBrush(HttpRequestRow? row) => StatusBrush(row?.StatusKind ?? "none");

    public static bool SelectedHasError(HttpRequestRow? row) => row?.HasError == true;

    public static Brush? StateBrush(bool proxy, bool netlog) =>
        proxy || netlog ? Resource("MbSuccessBrush") : Resource("TextFillColorTertiaryBrush");

    // ---------------------------------------------------------------- ações

    private void RequestList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        // O Narrador lê a frase da linha em vez de seis células soltas.
        if (args.Item is HttpRequestRow row)
        {
            AutomationProperties.SetName(args.ItemContainer, row.AccessibleName);
        }
    }

    private void FocusFilter_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        FilterBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private async void ExportHar_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasCaptured)
        {
            return;
        }

        var path = await DesktopIo.SaveFileAsync("trafego-mobaile", "Arquivo HAR", ".har");
        if (path is not null)
        {
            await ViewModel.ExportHarAsync(path);
        }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Limpar o tráfego capturado?",
            Content = $"Apaga as {ViewModel.Count} requisições desta tela e o histórico do motor. Exporte o HAR antes se precisar delas.",
            PrimaryButtonText = "Limpar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.ClearCommand.ExecuteAsync(null);
        }
    }

    private void OpenIosNetwork_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.NavigateTo("ios-network");

    private static HttpRequestRow? RowOf(object sender) => (sender as FrameworkElement)?.Tag as HttpRequestRow;

    private void CopyUrl_Click(object sender, RoutedEventArgs e) => DesktopIo.Copy(RowOf(sender)?.Event.Url);

    private void CopyCurl_Click(object sender, RoutedEventArgs e) => DesktopIo.Copy(RowOf(sender)?.Curl);

    private void CopySelectedUrl_Click(object sender, RoutedEventArgs e) => DesktopIo.Copy(ViewModel.Selected?.Event.Url);

    private void CopySelectedCurl_Click(object sender, RoutedEventArgs e) => DesktopIo.Copy(ViewModel.Selected?.Curl);

    private void CopyRequest_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is { } row)
        {
            DesktopIo.Copy(RequestPivot.SelectedIndex == 0 ? row.RequestHeadersText : row.RequestBodyCopy);
        }
    }

    private void CopyResponse_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is { } row)
        {
            DesktopIo.Copy(ResponsePivot.SelectedIndex == 0 ? row.ResponseHeadersText : row.ResponseBodyCopy);
        }
    }
}
