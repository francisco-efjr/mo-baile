using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MoBaile.Core.Engine;

/// <summary>
/// Opções de JSON do contrato: snake_case dos dois lados, como o motor escreve.
/// Campo novo do motor é ignorado (compatível para frente); campo ausente fica
/// com o padrão do DTO.
/// </summary>
public static class EngineJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            // Acento sai como está: o motor lê UTF-8, e o log fica legível.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    public static T Deserialize<T>(JsonElement element)
    {
        var value = element.Deserialize<T>(Options);
        return value ?? throw new EngineException(EngineFailure.Protocol, $"Resposta vazia onde se esperava {typeof(T).Name}.");
    }

    /// <summary>Texto de um valor qualquer de <c>params</c>, como o motor o mostraria.</summary>
    public static string Display(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText(),
    };
}
