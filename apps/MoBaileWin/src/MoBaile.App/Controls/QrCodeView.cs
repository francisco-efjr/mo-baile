using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace MoBaile.App.Controls;

/// <summary>
/// QR desenhado como vetor (um retângulo por trecho escuro de cada linha), num
/// cartão branco em qualquer tema: fica nítido em qualquer DPI e tamanho, e a
/// câmera lê escuro sobre claro.
/// </summary>
public sealed partial class QrCodeView : UserControl
{
    private readonly Microsoft.UI.Xaml.Shapes.Path _path = new() { Fill = new SolidColorBrush(Colors.Black) };
    private readonly Viewbox _box = new() { Stretch = Stretch.Uniform };
    private bool[,]? _modules;

    public QrCodeView()
    {
        _box.Child = _path;
        Content = new Border
        {
            Background = new SolidColorBrush(Colors.White),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(4),
            Child = _box,
        };
    }

    public bool[,]? Modules
    {
        get => _modules;
        set
        {
            _modules = value;
            _path.Data = value is null ? null : Build(value);
            if (value is not null)
            {
                // O Viewbox precisa do tamanho em módulos para escalar a geometria inteira.
                _path.Width = value.GetLength(0);
                _path.Height = value.GetLength(1);
            }
        }
    }

    private static GeometryGroup Build(bool[,] modules)
    {
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        var size = modules.GetLength(0);
        for (var y = 0; y < size; y++)
        {
            var x = 0;
            while (x < size)
            {
                if (!modules[x, y])
                {
                    x++;
                    continue;
                }

                var start = x;
                while (x < size && modules[x, y])
                {
                    x++;
                }

                // 1,04 de altura: sobrepõe a linha de baixo e evita a fresta do antisserrilhado.
                group.Children.Add(new RectangleGeometry { Rect = new Rect(start, y, x - start, y == size - 1 ? 1 : 1.04) });
            }
        }

        return group;
    }
}
