namespace MoBaile.Core.ViewModels;

/// <summary>
/// Caminhos que chegam do motor como texto. No Windows usam <c>\</c>, mas o
/// Core também roda (e é testado) no Linux, onde <see cref="System.IO.Path"/>
/// não trata <c>\</c> como separador. Aqui os dois separadores valem sempre,
/// e a junção usa o separador que o próprio caminho já usa.
/// </summary>
public static class PathText
{
    private static readonly char[] Separators = ['\\', '/'];

    public static string FileName(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var i = path.LastIndexOfAny(Separators);
        return i < 0 ? path : path[(i + 1)..];
    }

    public static string FileNameWithoutExtension(string? path)
    {
        var name = FileName(path);
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? name : name[..dot];
    }

    public static string? DirectoryName(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var i = path.LastIndexOfAny(Separators);
        return i <= 0 ? null : path[..i];
    }

    public static string Combine(string dir, string name)
    {
        if (string.IsNullOrEmpty(dir))
        {
            return name;
        }

        var sep = dir.Contains('\\') ? '\\' : dir.Contains('/') ? '/' : System.IO.Path.DirectorySeparatorChar;
        return dir.TrimEnd(Separators) + sep + name.TrimStart(Separators);
    }
}
