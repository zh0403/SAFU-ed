using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SafuEd.Api.Common;

/// <summary>Writes times like 2027-01-02T05:30:00Z, the same format as the serverless stack.</summary>
public class UtcJson : JsonConverter<DateTime>
{
    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

    public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var value = reader.GetDateTime();
        // Without a timezone we cannot know which moment the sender meant.
        if (value.Kind == DateTimeKind.Unspecified)
            throw new JsonException("The time must include a timezone");
        return value.ToUniversalTime();
    }
}
