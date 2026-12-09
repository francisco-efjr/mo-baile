using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using MoBaile.App.Services;
using MoBaile.Core.ViewModels;

namespace MoBaile.App;

/// <summary>Janela Relatar problema (a BugReportWindow do Mac, sem enviar nada pela rede).</summary>
public sealed partial class BugReportWindow : Window
{
    public BugReportWindow(BugReportViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(720, 820));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "MoBaile.ico"));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsMinimizable = false;
            p.PreferredMinimumWidth = 560;
            p.PreferredMinimumHeight = 560;
        }

        // Mesma aparência da janela principal.
        if (App.MainWindowInstance?.Content is FrameworkElement principal)
        {
            Root.RequestedTheme = principal.RequestedTheme;
        }

        Activated += (_, _) => TitleBox.Focus(FocusState.Programmatic);
    }

    public BugReportViewModel ViewModel { get; }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.SaveAsync() is { } caminho)
        {
            Shell.Open(Path.GetDirectoryName(caminho));
        }
    }

    private void ShowFolder_Click(object sender, RoutedEventArgs e) => Shell.Open(Path.GetDirectoryName(ViewModel.SavedPath));

    private void Copy_Click(object sender, RoutedEventArgs e) => DesktopIo.Copy(ViewModel.Markdown());

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
