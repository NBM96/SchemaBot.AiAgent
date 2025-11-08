
using Microsoft.AspNetCore.Mvc;
using SchemaBot.AiAgent.Controllers;
using SchemaBot.SettingService.Core;

namespace SchemaBot.AiAgent.Services;

    public interface IAgentAiService
    {
        Task<object> ProcessUserTextAsync(string userText, CancellationToken ct = default);
        Task<ApiCommand> ProcessUserQueryAsync(UserQueryEvent query);
        Task ProcessSchemaAsync(ApiConfiguration config);
    }
