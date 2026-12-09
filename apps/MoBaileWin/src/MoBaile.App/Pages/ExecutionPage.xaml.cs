using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Controls;
using MoBaile.App.Services;
using MoBaile.Core.Dto;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

/// <summary>
/// Execução (a aba Execução do Mac): projeto, interpretador, doctor,
/// confiança, Rodar/Parar com vídeo, console ao vivo e o resumo do fim.
/// </summary>
public sealed partial class ExecutionPage : Page
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _syncingProject;
    private bool _dialogOpen;
    private bool _resultShown;

    public ExecutionPage()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => ViewModel?.Tick();
    }

    public ExecutionViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ExtraViewModels.Execution;
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Console.CollectionChanged += OnConsoleChanged;
        SyncProjectBox();
        _resultShown = ViewModel.HasResult;
        ResultCard.Visibility = _resultShown ? Visibility.Visible : Visibility.Collapsed;
        _clock.Start();
        _ = ViewModel.EnsureLoadedAsync();
        base.OnNavigatedTo(e);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _clock.Stop();
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.Console.CollectionChanged -= OnConsoleChanged;
        base.OnNavigatedFrom(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ExecutionViewModel.CurrentProject):
                SyncProjectBox();
                break;
            case nameof(ExecutionViewModel.HasResult):
                // O resumo entra deslizando quando a execução termina, e sai quando outra começa.
                if (ViewModel.HasResult != _resultShown)
                {
                    _resultShown = ViewModel.HasResult;
                    Motion.Reveal(ResultCard, _resultShown);
                }

                break;
            case nameof(ExecutionViewModel.Confirmation):
                if (ViewModel.Confirmation is { } pedido)
                {
                    _ = ShowConfirmationAsync(pedido);
                }

                break;
            default:
                break;
        }
    }

    private void OnConsoleChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && FollowBox.IsChecked == true && ViewModel.Console.Count > 0)
        {
            ConsoleList.ScrollIntoView(ViewModel.Console[^1]);
        }
    }

    private void SyncProjectBox()
    {
        _syncingProject = true;
        try
        {
            var atual = ViewModel.CurrentProject;
            ProjectBox.SelectedItem = atual is null ? null : ViewModel.Projects.FirstOrDefault(p => p.Id == atual.Id);
        }
        finally
        {
            _syncingProject = false;
        }
    }

    // ---------------------------------------------------------------- diálogos

    /// <summary>"Confiar neste projeto?" mostra o que vai rodar; "Rodar mesmo assim?" mostra o motivo do motor.</summary>
    private async Task ShowConfirmationAsync(ExecConfirmation pedido)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            var corpo = new StackPanel { Spacing = 12, MaxWidth = 480 };
            corpo.Children.Add(new TextBlock { Text = pedido.Body, TextWrapping = TextWrapping.Wrap });
            if (pedido.IsTrust)
            {
                var grade = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
                grade.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grade.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                AddRow(grade, 0, "Interpretador", pedido.Interpreter ?? "não encontrado");
                AddRow(grade, 1, "Arquivo de entrada", pedido.Entry ?? "não encontrado");
                AddRow(grade, 2, "Pasta de trabalho", pedido.WorkingDir ?? string.Empty);
                corpo.Children.Add(new Border
                {
                    Child = grade,
                    Padding = new Thickness(12),
                    CornerRadius = new CornerRadius(6),
                    Background = Resource("SubtleFillColorSecondaryBrush"),
                });
                if (!string.IsNullOrWhiteSpace(pedido.Message))
                {
                    corpo.Children.Add(new TextBlock { Text = pedido.Message, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Resource("TextFillColorSecondaryBrush") });
                }
            }
            else if (!string.IsNullOrWhiteSpace(pedido.Message))
            {
                corpo.Children.Add(new TextBlock { Text = pedido.Message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Resource("TextFillColorSecondaryBrush") });
            }

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = pedido.Title,
                Content = corpo,
                PrimaryButtonText = pedido.ConfirmLabel,
                CloseButtonText = "Cancelar",
                // Nada roda com um Enter distraído: o padrão é Cancelar.
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await ViewModel.ConfirmAsync(pedido);
            }
            else
            {
                ViewModel.CancelConfirmation();
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private static void AddRow(Grid grade, int row, string label, string value)
    {
        grade.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var rotulo = new TextBlock { Text = label, FontWeight = FontWeights.SemiBold };
        var valor = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = new FontFamily("Consolas") };
        valor.Inlines.Add(new Run { Text = value });
        Grid.SetRow(rotulo, row);
        Grid.SetRow(valor, row);
        Grid.SetColumn(valor, 1);
        grade.Children.Add(rotulo);
        grade.Children.Add(valor);
    }

    // ---------------------------------------------------------------- funções do x:Bind

    private static Brush? Resource(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : null;

    public static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility HideWhen(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowText(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility Any(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static bool Not(bool value) => !value;

    public static bool Both(bool a, bool b) => a && b;

    public static string UseLabel(string path) => $"Usar {path}";

    public static Brush? BehaveBrush(bool hasBehave) => hasBehave ? Resource("MbSuccessBrush") : Resource("MbWarningBrush");

    public static Brush? HubBrush(string hub) => hub switch
    {
        "local" => Resource("MbSuccessBrush"),
        "cloud" => Resource("MbDangerBrush"),
        _ => Resource("MbWarningBrush"),
    };

    public static string CheckGlyph(string state) => state switch
    {
        "ok" => "",
        "warn" => "",
        "fail" => "",
        _ => "",
    };

    public static Brush? CheckBrush(string state) => state switch
    {
        "ok" => Resource("MbSuccessBrush"),
        "warn" => Resource("MbWarningBrush"),
        "fail" => Resource("MbDangerBrush"),
        _ => Resource("TextFillColorTertiaryBrush"),
    };

    public static Brush? ToneBrush(ConsoleTone tone) => tone switch
    {
        ConsoleTone.Fail => Resource("MbDangerBrush"),
        ConsoleTone.Pass => Resource("MbSuccessBrush"),
        ConsoleTone.Dim => Resource("TextFillColorTertiaryBrush"),
        _ => Resource("TextFillColorPrimaryBrush"),
    };

    public static string ResultGlyph(ExecResultSummary? s) => s?.Kind switch
    {
        "passed" => "",
        "failed" => "",
        "cancelled" => "",
        _ => "",
    };

    public static Brush? ResultBrush(ExecResultSummary? s) => s?.Kind switch
    {
        "passed" => Resource("MbSuccessBrush"),
        "failed" => Resource("MbDangerBrush"),
        "cancelled" => Resource("MbWarningBrush"),
        _ => Resource("MbInfoBrush"),
    };

    public static string ResultName(ExecResultSummary? s) => s is null ? "Resultado" : $"Resultado: {s.Title}";

    public static string Headline(ExecResultSummary? s) => s?.Headline ?? string.Empty;

    public static string Message(ExecResultSummary? s) => s?.Message ?? string.Empty;

    public static string Counts(ExecResultSummary? s) => s?.CountsText ?? string.Empty;

    public static string VideoWarning(ExecResultSummary? s) => s?.VideoWarning ?? string.Empty;

    public static bool HasFolder(ExecResultSummary? s) => s?.HasFolder == true;

    public static bool HasVideo(ExecResultSummary? s) => s?.HasVideo == true;

    // ---------------------------------------------------------------- ações

    private async void ProjectBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingProject || ProjectBox.SelectedItem is not ExecProject escolhido || escolhido.Id == ViewModel.CurrentProject?.Id)
        {
            return;
        }

        await ViewModel.OpenProjectAsync(escolhido.Root);
        SyncProjectBox();
    }

    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var pasta = await DesktopIo.PickFolderAsync();
        if (pasta is not null)
        {
            await ViewModel.OpenProjectAsync(pasta);
        }
    }

    private async void Forget_Click(object sender, RoutedEventArgs e) => await ViewModel.ForgetCurrentAsync();

    private async void Run_Click(object sender, RoutedEventArgs e) => await ViewModel.StartRunAsync();

    private async void Stop_Click(object sender, RoutedEventArgs e) => await ViewModel.StopRunAsync();

    private async void Doctor_Click(object sender, RoutedEventArgs e) => await ViewModel.RunDoctorAsync();

    private async void TrustForDoctor_Click(object sender, RoutedEventArgs e) => await ViewModel.RequestTrustForDoctorAsync();

    private async void UseCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string caminho })
        {
            await ViewModel.ConfigureInterpreterAsync(caminho);
        }
    }

    private async void PickInterpreter_Click(object sender, RoutedEventArgs e)
    {
        var caminho = await Pickers.OpenFileAsync(".exe");
        if (caminho is not null)
        {
            await ViewModel.ConfigureInterpreterAsync(caminho);
        }
    }

    private async void ResetInterpreter_Click(object sender, RoutedEventArgs e) => await ViewModel.ConfigureInterpreterAsync(null);

    private void DismissError_Click(object sender, RoutedEventArgs e) => ViewModel.DismissError();

    private void DismissResult_Click(object sender, RoutedEventArgs e) => ViewModel.DismissResult();

    private void CopyConsole_Click(object sender, RoutedEventArgs e) => DesktopIo.Copy(ViewModel.ConsoleText);

    private void OpenRunFolder_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.Summary?.Result.Folder);

    private void OpenVideo_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.Summary?.Result.Video);
}
