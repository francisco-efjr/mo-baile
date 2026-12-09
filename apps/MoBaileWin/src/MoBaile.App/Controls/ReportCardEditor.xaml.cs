using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Controls;

/// <summary>
/// Formulário de um card da spec (o mesmo no inspector da auditoria e no editor da
/// spec): seção, título, evento, parâmetros, variações e observação. Cada valor tem o
/// menu Inserir regra; o problema aparece no campo, enquanto se digita.
/// </summary>
public sealed partial class ReportCardEditor : UserControl
{
    public static readonly DependencyProperty CardProperty = DependencyProperty.Register(
        nameof(Card), typeof(CardDraft), typeof(ReportCardEditor), new PropertyMetadata(null, (d, e) => ((ReportCardEditor)d).Bind(e.OldValue as CardDraft, e.NewValue as CardDraft)));

    private bool _loading;

    public ReportCardEditor()
    {
        InitializeComponent();
        BuildRulesHelp();
    }

    public CardDraft? Card
    {
        get => (CardDraft?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    // ---- Ajudantes do x:Bind ----

    public static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static string ValueName(string key) => $"Valor esperado de {key}";

    public static string RuleName(string key) => $"Inserir regra no valor de {key}";

    public static string RemoveName(string key) => $"Tirar {key}";

    /// <summary>JSON quebrado é erro (impede salvar); regra desconhecida é aviso.</summary>
    public static Brush IssueBrush(bool blocking) =>
        Application.Current.Resources.TryGetValue(blocking ? "MbDangerBrush" : "MbWarningBrush", out var v) && v is Brush b
            ? b : new SolidColorBrush(Microsoft.UI.Colors.OrangeRed);

    // ---- Card ----

    private void Bind(CardDraft? old, CardDraft? card)
    {
        if (old is not null)
        {
            old.PropertyChanged -= Card_PropertyChanged;
        }

        Root.Visibility = ShowWhen(card is not null);
        if (card is null)
        {
            ParamsList.ItemsSource = null;
            VariationsList.ItemsSource = null;
            return;
        }

        _loading = true;
        SecaoBox.Text = card.Secao;
        TituloBox.Text = card.Titulo;
        EventoBox.Text = card.Evento;
        ObsBox.Text = card.Obs;
        _loading = false;
        ObsBox.IsEnabled = !card.ObsPerFlow;
        ObsNote.Visibility = ShowWhen(card.ObsPerFlow);
        PerFlowNote.Visibility = ShowWhen(card.ParamsPerFlow.Count > 0);
        PerFlowNote.Text = $"Parâmetros próprios de {string.Join(", ", card.ParamsPerFlow)} continuam no JSON.";
        ParamsList.ItemsSource = card.Params;
        VariationsList.ItemsSource = card.Variacoes;
        card.PropertyChanged += Card_PropertyChanged;
        UpdateHeader(card);
        UpdateProblems(card);
    }

    private void Card_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not CardDraft card)
        {
            return;
        }

        if (e.PropertyName is nameof(CardDraft.Problems) or nameof(CardDraft.EventoIssue))
        {
            UpdateProblems(card);
        }
        else if (e.PropertyName == nameof(CardDraft.DisplayTitle))
        {
            UpdateHeader(card);
        }
    }

    private void UpdateHeader(CardDraft card) =>
        CardHeader.Text = $"Card {card.Number} de {card.TotalCards} · {card.DisplayTitle}";

    private void UpdateProblems(CardDraft card)
    {
        ProblemsBar.IsOpen = card.HasProblems;
        ProblemsBar.Message = card.ProblemsText;
        EventoIssue.Text = card.EventoIssue ?? string.Empty;
        EventoIssue.Visibility = ShowWhen(card.EventoIssue is not null);
    }

    private void SecaoBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading && Card is { } c)
        {
            c.Secao = SecaoBox.Text;
        }
    }

    private void TituloBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading && Card is { } c)
        {
            c.Titulo = TituloBox.Text;
        }
    }

    private void EventoBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading && Card is { } c)
        {
            c.Evento = EventoBox.Text;
        }
    }

    private void ObsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading && Card is { } c)
        {
            c.Obs = ObsBox.Text;
        }
    }

    // ---- Linhas ----

    private void AddParam_Click(object sender, RoutedEventArgs e) => Card?.AddParam();

    private void AddVariation_Click(object sender, RoutedEventArgs e) => Card?.AddVariationRow();

    private void AddVariationField_Click(object sender, RoutedEventArgs e)
    {
        if (Card is { } card && (sender as FrameworkElement)?.Tag is VariationDraft variation)
        {
            CardDraft.AddFieldTo(card, variation);
        }
    }

    private void RemoveVariation_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is VariationDraft variation)
        {
            Card?.RemoveVariation(variation);
        }
    }

    private void RemoveField_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not { } card || (sender as FrameworkElement)?.Tag is not FieldDraft field)
        {
            return;
        }

        if (card.Params.Contains(field))
        {
            card.RemoveParam(field);
            return;
        }

        foreach (var v in card.Variacoes)
        {
            if (v.Fields.Remove(field))
            {
                return;
            }
        }
    }

    // ---- Regras ----

    /// <summary>O menu é montado ao abrir: cada regra aplicada ao valor que está no campo.</summary>
    private void RulesFlyout_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout flyout || (flyout.Target as FrameworkElement)?.Tag is not FieldDraft field)
        {
            return;
        }

        flyout.Items.Clear();
        for (var i = 0; i < ReportValueRules.Rules.Count; i++)
        {
            var rule = ReportValueRules.Rules[i];
            if (i == ReportValueRules.Rules.Count - 1)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
            }

            var item = new MenuFlyoutItem { Text = $"{rule.Title}   {rule.Token}" };
            item.Click += (_, _) =>
            {
                field.IsJson = false;
                field.Value = rule.Apply(field.Value);
            };
            flyout.Items.Add(item);
        }
    }

    /// <summary>A tabela de regras dos valores, na linguagem de quem edita (igual ao Mac).</summary>
    private void BuildRulesHelp()
    {
        RulesHelp.Children.Add(new TextBlock { Text = "Regras dos valores", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rows = ReportValueRules.Rules.Select(r => (r.Example, r.Checks))
            .Append(("item_id|item_name", "na chave: basta uma das chaves atender (a regra do GA4 para itens)"))
            .ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var example = new TextBlock { Text = rows[i].Item1, FontFamily = new FontFamily("Consolas"), FontSize = 12, IsTextSelectionEnabled = true };
            if (Application.Current.Resources.TryGetValue("MbAccentTextBrush", out var accent) && accent is Brush brush)
            {
                example.Foreground = brush;
            }

            var checks = new TextBlock { Text = rows[i].Item2, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
            Grid.SetRow(example, i);
            Grid.SetRow(checks, i);
            Grid.SetColumn(checks, 1);
            grid.Children.Add(example);
            grid.Children.Add(checks);
        }

        RulesHelp.Children.Add(grid);
        RulesHelp.Children.Add(new TextBlock { Text = ReportValueRules.FooterHelp, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75 });
    }
}
