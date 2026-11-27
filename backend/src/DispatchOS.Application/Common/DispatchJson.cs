using System.Text.Json;
using System.Text.Json.Serialization;

namespace DispatchOS.Application.Common;

public static class DispatchJson
{
    /// <summary>Web defaults (camelCase) with enums as strings; used for API, stream payloads and outbox.</summary>
    public static readonly JsonSerializerOptions Options = Create();

    public static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        o.Converters.Add(new JsonStringEnumConverter());
        o.NumberHandling = JsonNumberHandling.Strict;
        return o;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
