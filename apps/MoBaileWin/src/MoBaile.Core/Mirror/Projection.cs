namespace MoBaile.Core.Mirror;

/// <summary>Retângulo em pontos da tela do app.</summary>
public readonly record struct ViewRect(double X, double Y, double Width, double Height)
{
    public bool Contains(double x, double y) => x >= X && y >= Y && x <= X + Width && y <= Y + Height;
}

/// <summary>
/// Conta entre o quadro mostrado e o aparelho, como a <c>ProjectionTests</c>
/// do Mac exige: a imagem do espelho é desenhada inteira e centralizada
/// (Uniform), então sobra faixa vazia em cima e embaixo ou dos lados. Um
/// toque na faixa não vira toque no aparelho.
/// </summary>
public static class Projection
{
    /// <summary>Onde a imagem <paramref name="imageWidth"/>×<paramref name="imageHeight"/> fica dentro da caixa.</summary>
    public static ViewRect Fit(double boxWidth, double boxHeight, double imageWidth, double imageHeight)
    {
        if (boxWidth <= 0 || boxHeight <= 0 || imageWidth <= 0 || imageHeight <= 0)
        {
            return default;
        }

        var scale = Math.Min(boxWidth / imageWidth, boxHeight / imageHeight);
        var width = imageWidth * scale;
        var height = imageHeight * scale;
        return new ViewRect((boxWidth - width) / 2, (boxHeight - height) / 2, width, height);
    }

    /// <summary>
    /// Ponto da caixa em pixels do aparelho, ou nulo fora da imagem. O
    /// aparelho é a referência (<c>screen.size</c>/<c>source_width</c>), não o
    /// quadro, que vem reduzido.
    /// </summary>
    public static (int X, int Y)? ToDevice(double x, double y, ViewRect fitted, int deviceWidth, int deviceHeight)
    {
        if (fitted.Width <= 0 || fitted.Height <= 0 || deviceWidth <= 0 || deviceHeight <= 0 || !fitted.Contains(x, y))
        {
            return null;
        }

        var dx = (x - fitted.X) / fitted.Width * deviceWidth;
        var dy = (y - fitted.Y) / fitted.Height * deviceHeight;
        return ((int)Math.Clamp(Math.Floor(dx), 0, deviceWidth - 1), (int)Math.Clamp(Math.Floor(dy), 0, deviceHeight - 1));
    }

    /// <summary><c>bounds</c> do elemento (<c>[esq, topo, dir, base]</c> no aparelho) na caixa.</summary>
    public static ViewRect? ToView(IReadOnlyList<int> bounds, ViewRect fitted, int deviceWidth, int deviceHeight)
    {
        if (bounds is null || bounds.Count != 4 || deviceWidth <= 0 || deviceHeight <= 0 || fitted.Width <= 0)
        {
            return null;
        }

        var sx = fitted.Width / deviceWidth;
        var sy = fitted.Height / deviceHeight;
        var left = Math.Clamp(bounds[0], 0, deviceWidth);
        var top = Math.Clamp(bounds[1], 0, deviceHeight);
        var right = Math.Clamp(bounds[2], 0, deviceWidth);
        var bottom = Math.Clamp(bounds[3], 0, deviceHeight);
        if (right <= left || bottom <= top)
        {
            return null;
        }

        return new ViewRect(fitted.X + (left * sx), fitted.Y + (top * sy), (right - left) * sx, (bottom - top) * sy);
    }
}
