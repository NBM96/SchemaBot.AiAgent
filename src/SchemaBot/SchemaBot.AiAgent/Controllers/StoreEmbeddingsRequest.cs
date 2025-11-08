using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using SchemaBot.SettingService.Core;

namespace SchemaBot.AiAgent.Controllers;

public class StoreEmbeddingsRequest
{
    [Required(ErrorMessage = "schemaJson is required")]
    [JsonPropertyName("schemaJson")]
    public string SchemaJson { get; set; }

    [Required(ErrorMessage = "schemaType is required")]
    [JsonPropertyName("schemaType")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SchemaType SchemaType { get; set; }
}