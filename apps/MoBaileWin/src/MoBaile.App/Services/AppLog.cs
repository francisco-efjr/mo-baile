using System.Globalization;

namespace MoBaile.App.Services;

/// <summary>
/// Log do front em %LOCALAPPDATA%\Mo baile\Logs\app.log, ao lado do engine.log
/// do motor. Sem texto digitado nem conteúdo de tela: só o que quebrou.
/// </summary>
public static class AppLog
{
    private static readonly Lock Gate = new();
    private const long MaxBytes = 1024 * 1024;

    public static string Directory { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mo baile", "Logs");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                var path = System.IO.Path.Combine(Directory, "app.log");
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Move(path, path + ".1", overwrite: true);
                }

                File.AppendAllText(path, $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {message}{Environment.NewLine}");
            }
        }
        catch (IOException)
        {
            // Sem log não é motivo para derrubar a tela.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
