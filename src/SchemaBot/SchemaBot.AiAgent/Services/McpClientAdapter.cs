using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SchemaBot.AiAgent.Services
{
    public class McpClientAdapter
    {
        private readonly McpClient _client;
        private readonly ILogger<McpClientAdapter> _logger;
        
        public McpClientAdapter(McpClient client, ILogger<McpClientAdapter> logger, IConfiguration configuration)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<List<string>> ListToolsAsync(CancellationToken ct = default)
        {
            IList<McpClientTool> tools = await _client.ListToolsAsync();
            return tools
                .Where(t => !string.IsNullOrEmpty(t.Name))
                .Select(t => t.Name!)
                .ToList();
        }

        public async Task<CallToolResult> CallToolRawAsync(
            string toolName,
            IDictionary<string, object?> args,
            CancellationToken ct = default)
        {
            // Pass dictionary as IReadOnlyDictionary for the SDK method
            IReadOnlyDictionary<string, object?>? roArgs = args as IReadOnlyDictionary<string, object?>;
            CallToolResult result = await _client.CallToolAsync(
                toolName,
                roArgs,
                progress: null,
                serializerOptions: null,
                cancellationToken: ct);
            return result;
        }

        public async Task<string> CallToolAsync(
            string toolName,
            IDictionary<string, object?> args,
            CancellationToken ct = default)
        {
            CallToolResult raw = await CallToolRawAsync(toolName, args, ct);
            // Serialize result to JSON string
            string json = JsonSerializer.Serialize(raw, new JsonSerializerOptions { WriteIndented = false });
            return json;
        }
    }
}
