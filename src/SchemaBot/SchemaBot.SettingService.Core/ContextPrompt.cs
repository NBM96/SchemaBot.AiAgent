// Program.cs
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.VectorData;

namespace SchemaBot.SettingService.Core;
public class ContextPrompt
{
    [VectorStoreRecordKey]
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required, StringLength(500)]
    [VectorStoreRecordData(StoragePropertyName = "prompt_text")]
    public string Prompt { get; set; } = null!;
    [VectorStoreRecordVector(1536)] // Match your embedding model output
    public ReadOnlyMemory<float> Embedding { get;  set; }

    public Guid ApiConfigurationId { get; set; }
    public ApiConfiguration? ApiConfiguration { get; set; }
}
