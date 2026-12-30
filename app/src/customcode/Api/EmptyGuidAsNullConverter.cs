namespace FlowERP;

using System;
using System.Text.Json;
using System.Text.Json.Serialization;

public sealed class EmptyGuidAsNullConverter : JsonConverter<Guid?>
{
    public override Guid? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        var raw = reader.GetString();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (!Guid.TryParse(raw, out var guid))
            throw new JsonException($"'{raw}' is not a valid GUID.");

        return guid == Guid.Empty ? null : guid;
    }

    public override void Write(Utf8JsonWriter writer, Guid? value, JsonSerializerOptions options)
    {
        if (value.HasValue) writer.WriteStringValue(value.Value);
        else writer.WriteNullValue();
    }
}
