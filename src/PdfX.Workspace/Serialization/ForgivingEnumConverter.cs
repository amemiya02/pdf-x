using System.Text.Json;
using System.Text.Json.Serialization;

namespace PdfX.Workspace.Serialization;

/// <summary>
/// Writes an enum by name, and reads a name it does not know (from a newer version, or a slip in an editor) as the first value.
/// One such value would otherwise make the whole file unreadable, and with it every other preference or every open tab.
/// </summary>
internal sealed class ForgivingEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
        string? name = reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number when reader.TryGetInt32(out int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => null,
        };
        return Enum.TryParse(name, ignoreCase: true, out T value) && Enum.IsDefined(value) ? value : default;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
