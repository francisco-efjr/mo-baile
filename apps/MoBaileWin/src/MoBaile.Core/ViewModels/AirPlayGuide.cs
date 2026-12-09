using System.Text.Json;
using System.Text.Json.Serialization;

namespace MoBaile.Core.ViewModels;

/// <summary>Ponto de toque na captura, normalizado (0 a 1 nos dois eixos), para valer em qualquer tamanho.</summary>
public sealed record GuidePoint(double X, double Y)
{
    /// <summary>Converte um clique em pixels da imagem (<paramref name="width"/> × <paramref name="height"/>) e prende dentro dela.</summary>
    public static GuidePoint FromPixels(double x, double y, double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "A imagem precisa ter tamanho.");
        }

        return new GuidePoint(Math.Clamp(x / width, 0, 1), Math.Clamp(y / height, 0, 1));
    }
}

/// <summary>Um passo do guia do AirPlay: o que abrir no iPhone e onde tocar.</summary>
/// <param name="Title">Título curto, no carrossel do painel sem fio.</param>
/// <param name="Prepare">O que deixar aberto no iPhone antes de capturar (assistente).</param>
/// <param name="Tap">Onde tocar, sob a imagem e no assistente.</param>
public sealed record AirPlayGuideStepInfo(int Number, string Title, string Prepare, string Tap)
{
    public string Label => $"{Number}. {Title}";

    /// <summary>Nome lido pelo Narrador nos pontos de navegação.</summary>
    public string AccessibleName => $"Passo {Number} de {AirPlayGuide.Steps.Count}: {Title}";
}

/// <summary>Uma captura salva do guia.</summary>
public sealed record AirPlayGuideShot(int Number, string ImagePath, int Width, int Height, GuidePoint Point)
{
    public AirPlayGuideStepInfo Step => AirPlayGuide.Steps[Number - 1];
}

/// <summary>Guia montado com as capturas do iPhone do dono.</summary>
public sealed record AirPlayGuide(DateTimeOffset CapturedAt, IReadOnlyList<AirPlayGuideShot> Shots)
{
    /// <summary>
    /// Os passos para espelhar a tela, na ordem. Desde a 3.33.1 o receptor sobe
    /// sem código (o iOS 27 recusa a prova do PIN do UxPlay): são dois passos, e
    /// um guia antigo com três usa só os dois primeiros.
    /// </summary>
    public static IReadOnlyList<AirPlayGuideStepInfo> Steps { get; } =
    [
        new(1, "Abra a Central de Controle",
            "No iPhone, abra a Central de Controle (deslize para baixo a partir do canto superior direito).",
            "Toque em Espelhar Tela"),
        new(2, "Escolha Mo baile",
            "Toque em Espelhar Tela para abrir a lista de aparelhos.",
            "Toque em Mo baile"),
    ];
}

/// <summary>
/// Guarda o guia em uma pasta (no app, <c>%LOCALAPPDATA%\Mo baile\guia-airplay</c>):
/// <c>step1.png</c>…<c>step3.png</c> e <c>guia.json</c> com os pontos e a data.
/// </summary>
public sealed class AirPlayGuideStore(string directory)
{
    public const string IndexFile = "guia.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    public string Directory { get; } = directory ?? throw new ArgumentNullException(nameof(directory));

    public static string ImageName(int number) => $"step{number}.png";

    /// <summary>Lê o guia; nulo se não existe, está incompleto ou estragado.</summary>
    public AirPlayGuide? Load()
    {
        var index = Path.Combine(Directory, IndexFile);
        if (!File.Exists(index))
        {
            return null;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<StoredGuide>(File.ReadAllText(index), Json);
            var count = AirPlayGuide.Steps.Count;
            if (stored?.Steps is not { } all)
            {
                return null;
            }

            // Passos além dos de hoje (o 3, do código, até a 3.33.0) ficam de fora.
            var steps = all.Where(s => s.Number >= 1 && s.Number <= count).OrderBy(s => s.Number).ToList();
            if (steps.Count != count || steps.Select(s => s.Number).Distinct().Count() != count)
            {
                return null;
            }

            var shots = new List<AirPlayGuideShot>();
            foreach (var step in steps)
            {
                var path = Path.Combine(Directory, ImageName(step.Number));
                if (step.Number < 1 || step.Number > AirPlayGuide.Steps.Count || !File.Exists(path))
                {
                    return null;
                }

                shots.Add(new AirPlayGuideShot(step.Number, path, step.Width, step.Height,
                    new GuidePoint(Math.Clamp(step.X, 0, 1), Math.Clamp(step.Y, 0, 1))));
            }

            return new AirPlayGuide(stored.CapturedAt, shots);
        }
        catch (Exception exc) when (exc is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Grava as capturas (PNG) e o índice. Substitui o guia anterior.</summary>
    public AirPlayGuide Save(IReadOnlyList<GuideCapture> captures, DateTimeOffset capturedAt)
    {
        ArgumentNullException.ThrowIfNull(captures);
        if (captures.Count != AirPlayGuide.Steps.Count || captures.Any(c => c.Point is null || c.Png.Length == 0))
        {
            throw new ArgumentException("O guia precisa de uma captura com ponto para cada passo.", nameof(captures));
        }

        System.IO.Directory.CreateDirectory(Directory);
        var steps = new List<StoredStep>();
        var shots = new List<AirPlayGuideShot>();
        for (var i = 0; i < captures.Count; i++)
        {
            var number = i + 1;
            var capture = captures[i];
            var path = Path.Combine(Directory, ImageName(number));
            File.WriteAllBytes(path, capture.Png);
            steps.Add(new StoredStep(number, capture.Width, capture.Height, capture.Point!.X, capture.Point.Y));
            shots.Add(new AirPlayGuideShot(number, path, capture.Width, capture.Height, capture.Point));
        }

        // Captura de passo que não existe mais (o 3, de guias antigos) sai junto.
        for (var extra = captures.Count + 1; File.Exists(Path.Combine(Directory, ImageName(extra))); extra++)
        {
            File.Delete(Path.Combine(Directory, ImageName(extra)));
        }

        File.WriteAllText(Path.Combine(Directory, IndexFile), JsonSerializer.Serialize(new StoredGuide(capturedAt, steps), Json));
        return new AirPlayGuide(capturedAt, shots);
    }

    private sealed record StoredGuide(
        [property: JsonPropertyName("captured_at")] DateTimeOffset CapturedAt,
        [property: JsonPropertyName("steps")] List<StoredStep> Steps);

    private sealed record StoredStep(int Number, int Width, int Height, double X, double Y);
}

/// <summary>Uma captura no assistente, ainda não salva.</summary>
public sealed record GuideCapture(byte[] Png, int Width, int Height, GuidePoint? Point = null);
