using System.Text.Json;
using System.Text.Json.Serialization;

namespace PosturePomodoro.Core;

/// <summary>Shared serializer settings for settings files, IPC payloads and local state.</summary>
public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}
