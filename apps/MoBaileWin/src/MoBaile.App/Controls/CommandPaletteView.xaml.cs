using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MoBaile.Core.ViewModels;
using Windows.System;

namespace MoBaile.App.Controls;

/// <summary>
/// Conteúdo da paleta de comandos: a busca fica com o foco o tempo todo e as
/// setas movem a escolha na lista (como o Mac). Enter roda; o diálogo fecha.
/// </summary>
public sealed partial class CommandPaletteView : UserControl
{
    public CommandPaletteView(CommandPaletteViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CommandPaletteViewModel.Selected) && ViewModel.Selected is { } r)
            {
                ResultList.ScrollIntoView(r);
            }
        };
        Loaded += (_, _) => QueryBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
    }

    public CommandPaletteViewModel ViewModel { get; }

    /// <summary>O comando escolhido (o diálogo roda depois de fechar).</summary>
    public PaletteResult? Chosen { get; private set; }

    public event EventHandler? ChoiceMade;

    private void QueryBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Down:
                ViewModel.Move(1);
                e.Handled = true;
                break;
            case VirtualKey.Up:
                ViewModel.Move(-1);
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                Choose(ViewModel.Selected);
                e.Handled = true;
                break;
            default:
                break;
        }
    }

    private void ResultList_ItemClick(object sender, ItemClickEventArgs e) => Choose(e.ClickedItem as PaletteResult);

    private void ResultList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is PaletteResult r)
        {
            AutomationProperties.SetName(args.ItemContainer, r.AccessibleName);
        }
    }

    private void Choose(PaletteResult? result)
    {
        if (result is null || !result.Available)
        {
            return;
        }

        Chosen = result;
        ChoiceMade?.Invoke(this, EventArgs.Empty);
    }
}
