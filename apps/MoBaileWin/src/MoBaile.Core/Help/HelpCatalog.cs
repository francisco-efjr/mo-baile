using System.Text.RegularExpressions;

namespace MoBaile.Core.Help;

/// <summary>Uma seção <c>## Título</c> de um guia.</summary>
public sealed record HelpSection(string Heading, string Body);

/// <summary>Um guia de <c>docs/ajuda</c>: cabeçalho YAML simples e seções.</summary>
public sealed record HelpDocument(string Area, string Title, string Summary, string Needs, IReadOnlyList<HelpSection> Sections);

/// <summary>
/// Os mesmos guias que a janela Ajuda do Mac lê (<c>docs/ajuda/*.md</c>), com
/// os atalhos traduzidos para o Windows (⌘ vira Ctrl, ⇧ vira Shift).
/// </summary>
public static partial class HelpCatalog
{
    /// <summary>Áreas que existem no app do Windows, na ordem do menu.</summary>
    public static readonly IReadOnlyList<string> WindowsAreas = ["comecando", "home", "analytics", "report", "environment", "pageObjects", "relatar-problema"];

    public static IReadOnlyList<HelpDocument> Load(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var documents = new List<HelpDocument>();
        foreach (var area in WindowsAreas)
        {
            var path = Path.Combine(directory, area + ".md");
            if (File.Exists(path))
            {
                documents.Add(Parse(area, File.ReadAllText(path)));
            }
        }

        return documents;
    }

    public static HelpDocument Parse(string area, string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var text = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        var meta = new Dictionary<string, string>(StringComparer.Ordinal);
        if (text.StartsWith("---\n", StringComparison.Ordinal))
        {
            var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (end > 0)
            {
                foreach (var line in text[4..end].Split('\n'))
                {
                    var colon = line.IndexOf(':', StringComparison.Ordinal);
                    if (colon > 0)
                    {
                        meta[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                    }
                }

                text = text[(end + 5)..];
            }
        }

        var sections = new List<HelpSection>();
        string? heading = null;
        var body = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (heading is not null)
                {
                    sections.Add(new HelpSection(heading, ForWindows(string.Join('\n', body).Trim())));
                }

                heading = line[3..].Trim();
                body.Clear();
            }
            else if (heading is not null)
            {
                body.Add(line);
            }
        }

        if (heading is not null)
        {
            sections.Add(new HelpSection(heading, ForWindows(string.Join('\n', body).Trim())));
        }

        return new HelpDocument(
            meta.GetValueOrDefault("area", area),
            meta.GetValueOrDefault("titulo", area),
            ForWindows(meta.GetValueOrDefault("resumo", string.Empty)),
            meta.GetValueOrDefault("precisa", string.Empty),
            sections);
    }

    /// <summary>Atalhos do Mac em notação do Windows, e o Markdown leve em texto.</summary>
    public static string ForWindows(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = text
            .Replace("⇧⌘", "Ctrl+Shift+", StringComparison.Ordinal)
            .Replace("⌥⌘", "Ctrl+Alt+", StringComparison.Ordinal)
            .Replace("⌘", "Ctrl+", StringComparison.Ordinal)
            .Replace("⇧", "Shift+", StringComparison.Ordinal)
            .Replace("⌥", "Alt+", StringComparison.Ordinal)
            .Replace("Finder", "Explorador de Arquivos", StringComparison.Ordinal);
        result = Bold().Replace(result, "$1");
        return Code().Replace(result, "$1");
    }

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Bold();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex Code();
}
