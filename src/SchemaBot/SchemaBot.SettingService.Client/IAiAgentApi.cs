namespace SchemaBot.SettingService.Client;
using Refit;
using SchemaBot.SettingService.Core;
using System.Text.Json;

public interface IAiAgentApi
{
    [Get("/api/agent/tools")]
    Task<ApiResponse<List<ToolServerStatus>>> GetToolsStatusAsync();

    [Post("/api/agent/process-user-text")]
    Task<ApiResponse<JsonElement>> ProcessUserTextAsync(
        [Body(BodySerializationMethod.Serialized)] string userText);

    [Post("/api/agent/process-schema")]
    Task<ApiResponse<ProcessSchemaResponse>> ProcessSchemaAsync([Body] ApiConfiguration config);
}
