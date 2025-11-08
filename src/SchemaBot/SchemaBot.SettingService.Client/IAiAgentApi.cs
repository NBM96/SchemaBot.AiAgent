using Microsoft.AspNetCore.Mvc;

namespace SchemaBot.SettingService.Client;
using Refit;
using SchemaBot.SettingService.Core; // or wherever ApiConfiguration is defined
using System.Threading.Tasks;
public interface IAiAgentApi
{
    [Post("/api/agent/process-schema")]
    Task<ApiResponse<ProcessSchemaResponse>> ProcessSchemaAsync([Body] ApiConfiguration config);
}



// ApiResponse.cs

// You can define a simple DTO if you want a response object
