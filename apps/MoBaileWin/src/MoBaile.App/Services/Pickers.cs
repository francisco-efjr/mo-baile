using Windows.Storage.Pickers;

namespace MoBaile.App.Services;

/// <summary>Seletores de arquivo do Windows numa janela sem pacote (precisam do HWND).</summary>
public static class Pickers
{
    public static nint WindowHandle { get; set; }

    public static async Task<string?> OpenFileAsync(params string[] extensions)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var ext in extensions)
        {
            picker.FileTypeFilter.Add(ext);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }
}
