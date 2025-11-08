using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.VectorData;

namespace SchemaBot.SettingService.Core;

public class SchemaFragment
{
    [VectorStoreRecordKey]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    [VectorStoreRecordData(StoragePropertyName = "fragment_text")]
    public string FragmentText { get; set; } = null!;

    [Required]
    [VectorStoreRecordData(StoragePropertyName = "json_path")]
    public string? JsonPath { get; set; } = null!;

    [VectorStoreRecordVector(1536)]
    public ReadOnlyMemory<float> Embedding { get; set; }

    public Guid? ApiConfigurationId { get; set; }
    public ApiConfiguration? ApiConfiguration { get; set; }
}