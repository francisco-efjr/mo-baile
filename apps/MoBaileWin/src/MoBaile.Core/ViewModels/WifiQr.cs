using System.Text;
using QRCoder;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// QR de rede Wi-Fi que a câmera do iPhone entende:
/// <c>WIFI:T:WPA;S:&lt;rede&gt;;P:&lt;senha&gt;;;</c>, com <c>\ ; , : "</c>
/// escapados por barra invertida (formato do ZXing).
/// </summary>
public static class WifiQr
{
    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            if (c is '\\' or ';' or ',' or ':' or '"')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>Texto do QR. Sem senha, a rede vai como aberta (<c>T:nopass</c>).</summary>
    public static string Payload(string ssid, string? passphrase)
    {
        ArgumentNullException.ThrowIfNull(ssid);
        return string.IsNullOrEmpty(passphrase)
            ? $"WIFI:T:nopass;S:{Escape(ssid)};;"
            : $"WIFI:T:WPA;S:{Escape(ssid)};P:{Escape(passphrase)};;";
    }

    /// <summary>Módulos do QR (verdadeiro = escuro), já com a margem branca de 4 módulos.</summary>
    public static bool[,] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var rows = data.ModuleMatrix;
        var size = rows.Count;
        var matrix = new bool[size, size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                matrix[x, y] = rows[y][x];
            }
        }

        return matrix;
    }
}
