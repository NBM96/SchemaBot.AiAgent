using System.Text.Json.Serialization;
using System.Text.Json;

namespace SchemaBot.AiAgent.Controllers
{
    public record ApiCommand(
        string Endpoint,
        string Method,
        Dictionary<string, JsonElement>? Parameters = null,
        JsonElement? Body = null)
    {
        [JsonIgnore]
        public bool IsValid =>
            !string.IsNullOrEmpty(Endpoint) &&
            !string.IsNullOrEmpty(Method) &&
            HttpMethods.All.Contains(Method.ToUpper());

        // Petite aide utilitaire pour récupérer une parameter comme string (si possible)
        public string? GetParameterAsString(string key)
        {
            if (Parameters == null || !Parameters.TryGetValue(key, out var el)) return null;

            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString(),
                JsonValueKind.Number => el.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null => null,
                JsonValueKind.Array => string.Join(",", el.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : i.GetRawText())),
                JsonValueKind.Object => el.GetRawText(),
                _ => el.GetRawText()
            };
        }
    }
}