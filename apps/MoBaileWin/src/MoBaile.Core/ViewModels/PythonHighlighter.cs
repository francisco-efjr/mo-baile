using System.Text.RegularExpressions;

namespace MoBaile.Core.ViewModels;

/// <summary>Tipos de trecho coloridos no editor (os mesmos do Mac).</summary>
public enum PyToken
{
    Keyword,
    Self,
    Builtin,
    Number,
    Function,
    Decorator,
    Argument,
    String,
    Docstring,
    Comment,
}

/// <summary>Um trecho colorido: posição em caracteres do texto (com <c>\n</c> ou <c>\r</c>, 1 cada).</summary>
public readonly record struct PySpan(int Start, int Length, PyToken Kind);

/// <summary>
/// Realce de Python leve, igual ao <c>PythonHighlighter.swift</c>: palavras-chave,
/// self, builtins, números, nome de função, decorador, argumento nomeado,
/// strings, docstrings e comentários. Sem análise sintática: expressões regulares
/// numa passada, rápidas o bastante para recolorir o arquivo todo a cada pausa.
/// </summary>
public static partial class PythonHighlighter
{
    private static readonly HashSet<string> Keywords =
    [
        "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del",
        "elif", "else", "except", "False", "finally", "for", "from", "global", "if", "import",
        "in", "is", "lambda", "None", "nonlocal", "not", "or", "pass", "raise", "return",
        "True", "try", "while", "with", "yield",
    ];

    private static readonly HashSet<string> Builtins =
    [
        "abs", "all", "any", "bool", "dict", "enumerate", "Exception", "filter", "float", "format",
        "getattr", "hasattr", "int", "isinstance", "iter", "len", "list", "map", "max", "min", "next",
        "object", "open", "print", "range", "repr", "round", "set", "setattr", "sorted", "str", "sum",
        "super", "tuple", "type", "zip",
    ];

    // Literais primeiro: o que está dentro de string ou comentário não é código.
    [GeneratedRegex("""#[^\r\n]*|\"\"\"[\s\S]*?(?:\"\"\"|\z)|'''[\s\S]*?(?:'''|\z)|"(?:[^"\\\r\n]|\\.)*"?|'(?:[^'\\\r\n]|\\.)*'?""")]
    private static partial Regex LiteralRegex();

    [GeneratedRegex(@"\b[A-Za-z_][A-Za-z0-9_]*\b")]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex(@"\b\d+(\.\d+)?\b")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"\bdef[ \t]+([A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex FunctionRegex();

    [GeneratedRegex(@"^[ \t]*(@[A-Za-z_][\w.]*)", RegexOptions.Multiline)]
    private static partial Regex DecoratorRegex();

    [GeneratedRegex(@"[(,][ \t]*([A-Za-z_]\w*)[ \t]*=(?!=)")]
    private static partial Regex ArgumentRegex();

    /// <summary>Trechos em ordem, sem sobreposição.</summary>
    public static IReadOnlyList<PySpan> Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var spans = new List<PySpan>();
        var taken = new bool[text.Length];

        void Mark(int start, int length, PyToken kind)
        {
            for (var i = start; i < start + length; i++)
            {
                if (taken[i])
                {
                    return;
                }
            }

            Array.Fill(taken, true, start, length);
            spans.Add(new PySpan(start, length, kind));
        }

        foreach (Match m in LiteralRegex().Matches(text))
        {
            if (m.Length == 0)
            {
                continue;
            }

            var kind = m.Value[0] == '#' ? PyToken.Comment
                : m.Value.StartsWith("\"\"\"", StringComparison.Ordinal) || m.Value.StartsWith("'''", StringComparison.Ordinal) ? PyToken.Docstring
                : PyToken.String;
            Mark(m.Index, m.Length, kind);
        }

        foreach (Match m in DecoratorRegex().Matches(text))
        {
            Mark(m.Groups[1].Index, m.Groups[1].Length, PyToken.Decorator);
        }

        foreach (Match m in FunctionRegex().Matches(text))
        {
            Mark(m.Groups[1].Index, m.Groups[1].Length, PyToken.Function);
        }

        foreach (Match m in ArgumentRegex().Matches(text))
        {
            Mark(m.Groups[1].Index, m.Groups[1].Length, PyToken.Argument);
        }

        foreach (Match m in IdentifierRegex().Matches(text))
        {
            if (Keywords.Contains(m.Value))
            {
                Mark(m.Index, m.Length, PyToken.Keyword);
            }
            else if (m.Value == "self")
            {
                Mark(m.Index, m.Length, PyToken.Self);
            }
            else if (Builtins.Contains(m.Value))
            {
                Mark(m.Index, m.Length, PyToken.Builtin);
            }
        }

        foreach (Match m in NumberRegex().Matches(text))
        {
            Mark(m.Index, m.Length, PyToken.Number);
        }

        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        return spans;
    }

    /// <summary>Linha e coluna (a partir de 1) de uma posição, para o rodapé.</summary>
    public static (int Line, int Column) LineColumn(string text, int position)
    {
        ArgumentNullException.ThrowIfNull(text);
        position = Math.Clamp(position, 0, text.Length);
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < position; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
            {
                // \r\n conta uma vez só, no \n.
                line++;
                lineStart = i + 1;
            }
        }

        return (line, position - lineStart + 1);
    }
}
