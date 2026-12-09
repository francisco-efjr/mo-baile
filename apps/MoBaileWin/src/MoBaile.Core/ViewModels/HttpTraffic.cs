using System.Globalization;
using System.Text;
using System.Text.Json;
using MoBaile.Core.Dto;

namespace MoBaile.Core.ViewModels;

/// <summary>Escopo acima da tabela de Rede: Todos · API · Mídia · Erros · Lentas (como no Mac).</summary>
public enum NetworkScope
{
    All,
    Api,
    Media,
    Errors,
    Slow,
}

/// <summary>
/// Contas da Rede HTTP sem tela, para o teste alcançar: cURL, HAR, JSON
/// legível, escopo e a busca com tokens <c>chave:valor</c> do Mac
/// (<c>SearchQuery.swift</c>, <c>Exporters.swift</c>, <c>HARExporter.swift</c>).
/// </summary>
public static class HttpTraffic
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string ScopeTitle(NetworkScope scope) => scope switch
    {
        NetworkScope.Api => "API",
        NetworkScope.Media => "Mídia",
        NetworkScope.Errors => "Erros",
        NetworkScope.Slow => "Lentas",
        _ => "Todos",
    };

    public static string ScopeHelp(NetworkScope scope) => scope switch
    {
        NetworkScope.Api => "JSON, XML e formulários",
        NetworkScope.Media => "Imagens, vídeo e fontes",
        NetworkScope.Errors => "Status 4xx e 5xx, ou erro de conexão",
        NetworkScope.Slow => "Mais de 1 segundo",
        _ => "Todas as requisições",
    };

    /// <summary><c>Content-Type</c> da resposta ou, sem ele, do pedido.</summary>
    public static string ContentType(ProxyEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return Header(e.ResponseHeaders, "Content-Type") ?? Header(e.RequestHeaders, "Content-Type") ?? string.Empty;
    }

    private static string? Header(IReadOnlyDictionary<string, string> headers, string name) =>
        headers.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    public static int? Status(ProxyEvent e) => e.StatusCode > 0 ? e.StatusCode : null;

    public static bool InScope(ProxyEvent e, NetworkScope scope)
    {
        ArgumentNullException.ThrowIfNull(e);
        var tipo = ContentType(e).ToLowerInvariant();
        return scope switch
        {
            NetworkScope.Api => tipo.Contains("json", StringComparison.Ordinal) || tipo.Contains("xml", StringComparison.Ordinal) || tipo.Contains("form", StringComparison.Ordinal),
            NetworkScope.Media => tipo.StartsWith("image/", StringComparison.Ordinal) || tipo.StartsWith("video/", StringComparison.Ordinal) || tipo.Contains("font", StringComparison.Ordinal),
            NetworkScope.Errors => (Status(e) ?? 0) >= 400 || !string.IsNullOrEmpty(e.Error),
            NetworkScope.Slow => e.DurationMs > 1000,
            _ => true,
        };
    }

    // ------------------------------------------------------------------ busca

    /// <summary>
    /// Cada palavra precisa aparecer em algum campo, sem diferenciar maiúsculas
    /// nem acentos. Tokens: <c>status:4xx</c>, <c>metodo:POST</c>, <c>host:api</c>,
    /// <c>tipo:json</c>. Chave desconhecida vira palavra comum.
    /// </summary>
    public static bool Matches(ProxyEvent e, string query)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        string[]? fields = null;
        foreach (var palavra in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var dois = palavra.IndexOf(':', StringComparison.Ordinal);
            if (dois > 0 && dois < palavra.Length - 1)
            {
                var chave = Fold(palavra[..dois]);
                var valor = palavra[(dois + 1)..];
                bool? filtro = chave switch
                {
                    "status" => StatusMatches(Status(e), valor),
                    "metodo" or "method" or "verbo" => Fold(e.Method) == Fold(valor),
                    "host" or "dominio" or "domain" => Contains(e.Host, valor),
                    "tipo" or "type" => TypeMatches(e, valor),
                    _ => null,
                };
                if (filtro is { } ok)
                {
                    if (!ok)
                    {
                        return false;
                    }

                    continue;
                }
            }

            fields ??= SearchableFields(e);
            if (!fields.Any(f => Contains(f, palavra)))
            {
                return false;
            }
        }

        return true;
    }

    private static string[] SearchableFields(ProxyEvent e)
    {
        var campos = new List<string> { e.Method, e.Url, e.Host, e.Path, e.StatusText, e.Protocol, e.Time, e.RequestBody, e.ResponseBody };
        if (Status(e) is { } s)
        {
            campos.Add(s.ToString(CultureInfo.InvariantCulture));
        }

        if (e.Error is { } erro)
        {
            campos.Add(erro);
        }

        campos.AddRange(e.RequestHeaders.Select(h => $"{h.Key}: {h.Value}"));
        campos.AddRange(e.ResponseHeaders.Select(h => $"{h.Key}: {h.Value}"));
        return [.. campos];
    }

    /// <summary><c>4xx</c> casa a centena; <c>422</c> casa o número; <c>erro</c> casa 400 em diante.</summary>
    public static bool StatusMatches(int? status, string value)
    {
        if (status is not { } s)
        {
            return false;
        }

        var v = value.ToLowerInvariant();
        if (v is "erro" or "error")
        {
            return s >= 400;
        }

        if (v.EndsWith("xx", StringComparison.Ordinal) && int.TryParse(v[..^2], NumberStyles.None, CultureInfo.InvariantCulture, out var centena))
        {
            return s / 100 == centena;
        }

        return int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && s == n;
    }

    private static bool TypeMatches(ProxyEvent e, string value)
    {
        var tipo = ContentType(e).ToLowerInvariant();
        return Fold(value) switch
        {
            "json" => tipo.Contains("json", StringComparison.Ordinal),
            "xml" => tipo.Contains("xml", StringComparison.Ordinal),
            "html" => tipo.Contains("html", StringComparison.Ordinal),
            "form" => tipo.Contains("form", StringComparison.Ordinal),
            "imagem" or "image" => tipo.StartsWith("image/", StringComparison.Ordinal),
            "video" => tipo.StartsWith("video/", StringComparison.Ordinal),
            "fonte" or "font" => tipo.Contains("font", StringComparison.Ordinal),
            "texto" or "text" => tipo.StartsWith("text/", StringComparison.Ordinal),
            var outro => tipo.Contains(outro, StringComparison.Ordinal),
        };
    }

    private static bool Contains(string field, string term) => Fold(field).Contains(Fold(term), StringComparison.Ordinal);

    /// <summary>Sem acento e em minúsculas, para comparar como o Finder.</summary>
    public static string Fold(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString().ToLowerInvariant();
    }

    // ------------------------------------------------------------------ formatos

    public static long BodyBytes(string body) => Encoding.UTF8.GetByteCount(body ?? string.Empty);

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(PtBr, $"{bytes / 1024.0:0.0} KB"),
        _ => string.Create(PtBr, $"{bytes / (1024.0 * 1024):0.0} MB"),
    };

    public static string FormatDuration(double ms)
    {
        var inteiro = (long)Math.Round(ms, MidpointRounding.AwayFromZero);
        return inteiro < 1000 ? $"{inteiro} ms" : string.Create(PtBr, $"{inteiro / 1000.0:0.0} s");
    }

    /// <summary>Túnel HTTPS: o <c>CONNECT</c> sem corpo de resposta.</summary>
    public static bool IsHttpsTunnel(ProxyEvent e) =>
        e.IsTunnel || (string.Equals(e.Method, "CONNECT", StringComparison.OrdinalIgnoreCase) && e.ResponseBody.Length == 0);

    // ------------------------------------------------------------------ cURL

    /// <summary>
    /// <c>curl</c> equivalente, com os headers já redigidos pelo motor. Método,
    /// URL e header vêm do app sob teste (não confiável) e o resultado vai para
    /// um terminal: tudo passa pelo escape de aspas simples.
    /// </summary>
    public static string Curl(ProxyEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var simples = e.Method.Length > 0 && e.Method.All(c => c is >= 'A' and <= 'Z');
        var metodo = simples ? e.Method : ShellQuote(e.Method);
        var partes = new List<string> { $"curl -X {metodo} {ShellQuote(e.Url)}" };
        foreach (var h in e.RequestHeaders.OrderBy(h => h.Key, StringComparer.Ordinal))
        {
            partes.Add($"-H {ShellQuote($"{h.Key}: {h.Value}")}");
        }

        if (e.RequestBody.Length > 0)
        {
            partes.Add($"--data-raw {ShellQuote(e.RequestBody)}");
        }

        return string.Join(" \\\n  ", partes);
    }

    /// <summary>Texto entre aspas simples para o shell: <c>'</c> vira <c>'\''</c>.</summary>
    public static string ShellQuote(string text) => "'" + (text ?? string.Empty).Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    // ------------------------------------------------------------------ JSON legível

    /// <summary>
    /// JSON indentado para leitura com os valores exatamente como vieram: o
    /// parser só confere que é JSON; a indentação é sobre o texto original.
    /// </summary>
    public static string PrettyBody(string text)
    {
        var corpo = (text ?? string.Empty).Trim();
        if (corpo.Length == 0 || (corpo[0] != '{' && corpo[0] != '['))
        {
            return text ?? string.Empty;
        }

        try
        {
            using var _ = JsonDocument.Parse(corpo);
        }
        catch (JsonException)
        {
            return text!;
        }

        return IndentJson(corpo);
    }

    /// <summary>Reindenta JSON já válido, dois espaços por nível, sem tocar em literal.</summary>
    public static string IndentJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var saida = new StringBuilder(json.Length * 2);
        var nivel = 0;
        var emString = false;
        var escapando = false;
        var i = 0;

        void Quebra() => saida.Append('\n').Append(' ', nivel * 2);

        int Proximo(int de)
        {
            while (de < json.Length && char.IsWhiteSpace(json[de]))
            {
                de++;
            }

            return de;
        }

        while (i < json.Length)
        {
            var c = json[i++];
            if (emString)
            {
                saida.Append(c);
                if (escapando)
                {
                    escapando = false;
                }
                else if (c == '\\')
                {
                    escapando = true;
                }
                else if (c == '"')
                {
                    emString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    emString = true;
                    saida.Append(c);
                    break;
                case '{' or '[':
                    saida.Append(c);
                    var fecha = c == '{' ? '}' : ']';
                    var j = Proximo(i);
                    if (j < json.Length && json[j] == fecha)
                    {
                        saida.Append(fecha);
                        i = j + 1;
                    }
                    else
                    {
                        nivel++;
                        Quebra();
                    }

                    break;
                case '}' or ']':
                    nivel = Math.Max(0, nivel - 1);
                    Quebra();
                    saida.Append(c);
                    break;
                case ',':
                    saida.Append(c);
                    Quebra();
                    break;
                case ':':
                    saida.Append(": ");
                    break;
                default:
                    if (!char.IsWhiteSpace(c))
                    {
                        saida.Append(c);
                    }

                    break;
            }
        }

        return saida.ToString();
    }

    // ------------------------------------------------------------------ HAR

    /// <summary>O tráfego no formato HAR 1.2, na ordem em que chegou.</summary>
    public static string BuildHar(IEnumerable<ProxyEvent> events, string version)
    {
        ArgumentNullException.ThrowIfNull(events);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteStartObject("log");
            w.WriteString("version", "1.2");
            w.WriteStartObject("creator");
            w.WriteString("name", "Mo baile");
            w.WriteString("version", version);
            w.WriteEndObject();
            w.WriteStartArray("entries");
            foreach (var e in events)
            {
                WriteEntry(w, e);
            }

            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteEntry(Utf8JsonWriter w, ProxyEvent e)
    {
        var duracao = (long)Math.Round(e.DurationMs, MidpointRounding.AwayFromZero);
        var versao = string.IsNullOrEmpty(e.Protocol) || e.Protocol == "pcap" ? "HTTP/1.1" : e.Protocol;
        w.WriteStartObject();
        w.WriteString("startedDateTime", DateTimeOffset.FromUnixTimeMilliseconds((long)(e.Timestamp * 1000)).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
        w.WriteNumber("time", duracao);

        w.WriteStartObject("request");
        w.WriteString("method", e.Method);
        w.WriteString("url", e.Url);
        w.WriteString("httpVersion", versao);
        WriteHeaders(w, e.RequestHeaders);
        w.WriteStartArray("queryString");
        w.WriteEndArray();
        w.WriteStartArray("cookies");
        w.WriteEndArray();
        w.WriteNumber("headersSize", -1);
        w.WriteNumber("bodySize", BodyBytes(e.RequestBody));
        if (e.RequestBody.Length > 0)
        {
            w.WriteStartObject("postData");
            w.WriteString("mimeType", Header(e.RequestHeaders, "Content-Type") ?? "application/json");
            w.WriteString("text", e.RequestBody);
            w.WriteEndObject();
        }

        w.WriteEndObject();

        w.WriteStartObject("response");
        w.WriteNumber("status", e.StatusCode);
        w.WriteString("statusText", e.StatusText.Length > 0 ? e.StatusText : e.StatusCode == 200 ? "OK" : string.Empty);
        w.WriteString("httpVersion", versao);
        WriteHeaders(w, e.ResponseHeaders);
        w.WriteStartArray("cookies");
        w.WriteEndArray();
        w.WriteStartObject("content");
        w.WriteNumber("size", BodyBytes(e.ResponseBody));
        w.WriteString("mimeType", Header(e.ResponseHeaders, "Content-Type") ?? "application/json");
        if (e.ResponseBody.Length > 0)
        {
            w.WriteString("text", e.ResponseBody);
        }

        w.WriteEndObject();
        w.WriteString("redirectURL", string.Empty);
        w.WriteNumber("headersSize", -1);
        w.WriteNumber("bodySize", BodyBytes(e.ResponseBody));
        w.WriteEndObject();

        w.WriteStartObject("cache");
        w.WriteEndObject();
        w.WriteStartObject("timings");
        w.WriteNumber("send", 0);
        w.WriteNumber("wait", duracao);
        w.WriteNumber("receive", 0);
        w.WriteEndObject();
        if (!string.IsNullOrEmpty(e.Error))
        {
            w.WriteString("comment", e.Error);
        }

        w.WriteEndObject();
    }

    private static void WriteHeaders(Utf8JsonWriter w, IReadOnlyDictionary<string, string> headers)
    {
        w.WriteStartArray("headers");
        foreach (var h in headers)
        {
            w.WriteStartObject();
            w.WriteString("name", h.Key);
            w.WriteString("value", h.Value);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }
}
