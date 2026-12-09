using MoBaile.Core.ViewModels;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace MoBaile.App.Services;

/// <summary>
/// OCR dos prints com o Windows.Media.Ocr: o idioma do perfil do usuário, ou pt-BR, ou
/// inglês. Devolve as caixas em pixels; a conversão para o <c>ocr_lines</c> é do Core.
/// </summary>
public sealed class WindowsOcrService : IOcrService
{
    private readonly OcrEngine? _engine;

    public WindowsOcrService()
    {
        _engine = OcrEngine.TryCreateFromUserProfileLanguages() ?? FromLanguage("pt-BR") ?? FromLanguage("en-US");
    }

    public string? UnavailableReason => _engine is null
        ? "O Windows não tem nenhum idioma com reconhecimento de texto (OCR). Em Configurações > Hora e idioma > Idioma e região, "
          + "adicione Português (Brasil) ou Inglês (Estados Unidos), confira em Opções do idioma que o reconhecimento óptico de "
          + "caracteres está instalado e abra o Mo baile de novo."
        : null;

    public string? LanguageName => _engine?.RecognizerLanguage.DisplayName;

    private static OcrEngine? FromLanguage(string tag)
    {
        var language = new Language(tag);
        return OcrEngine.IsLanguageSupported(language) ? OcrEngine.TryCreateFromLanguage(language) : null;
    }

    public async Task<OcrPage> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var engine = _engine ?? throw new InvalidOperationException(UnavailableReason);
        var file = await StorageFile.GetFileFromPathAsync(path).AsTask(cancellationToken);
        using var stream = await file.OpenReadAsync().AsTask(cancellationToken);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken);

        // O OCR do Windows recusa imagem maior que MaxImageDimension: print comprido é reduzido.
        var longest = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        var scale = Math.Min(1.0, (double)OcrEngine.MaxImageDimension / Math.Max(1u, longest));
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Floor(decoder.PixelWidth * scale)),
            ScaledHeight = (uint)Math.Max(1, Math.Floor(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(cancellationToken);
        var result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken);
        var lines = result.Lines
            .Select(l => new OcrTextLine(l.Text, l.Words.Select(w => new OcrBox(w.BoundingRect.X, w.BoundingRect.Y, w.BoundingRect.Width, w.BoundingRect.Height)).ToList()))
            .ToList();
        return new OcrPage(bitmap.PixelWidth, bitmap.PixelHeight, lines);
    }

    /// <summary>Escolher a pasta dos prints.</summary>
    public static async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Pickers.WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
