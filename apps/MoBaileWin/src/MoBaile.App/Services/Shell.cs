using System.Diagnostics;

namespace MoBaile.App.Services;

/// <summary>Abre arquivo, pasta ou link com o programa padrão do Windows.</summary>
public static class Shell
{
    public static void Open(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception exc)
        {
            AppLog.Write($"Não abriu {target}: {exc.Message}");
        }
    }
}
