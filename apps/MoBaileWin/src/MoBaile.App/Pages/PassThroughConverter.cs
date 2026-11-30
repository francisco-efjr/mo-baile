using Microsoft.UI.Xaml.Data;

namespace MoBaile.App.Pages;

/// <summary>
/// Liga o <c>SelectedItem</c> (object) a uma propriedade tipada com x:Bind de
/// duas vias: sem conversor, o compilador de XAML recusa a volta.
/// </summary>
public sealed partial class PassThroughConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, string language) => value;

    public object? ConvertBack(object? value, Type targetType, object? parameter, string language) => value;
}
