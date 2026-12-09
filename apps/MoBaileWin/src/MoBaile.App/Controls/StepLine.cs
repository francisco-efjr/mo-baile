using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoBaile.App.Controls;

/// <summary>Um passo numerado: círculo com o número (cor de destaque) e o texto. Sem desenhos de iOS.</summary>
public sealed partial class StepLine : UserControl
{
    private readonly TextBlock _number = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        FontSize = 13,
    };

    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    public StepLine()
    {
        var circle = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
            Child = _number,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _number.Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"];
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_text, 1);
        grid.Children.Add(circle);
        grid.Children.Add(_text);
        Content = grid;
    }

    public int Number
    {
        get => int.TryParse(_number.Text, out var n) ? n : 0;
        set
        {
            _number.Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            UpdateName();
        }
    }

    public string Text
    {
        get => _text.Text;
        set
        {
            _text.Text = value;
            UpdateName();
        }
    }

    private void UpdateName() => AutomationProperties.SetName(this, $"Passo {Number}: {Text}");
}
