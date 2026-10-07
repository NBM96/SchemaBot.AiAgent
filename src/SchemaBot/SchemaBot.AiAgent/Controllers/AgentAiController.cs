using Microsoft.AspNetCore.Mvc;
using SchemaBot.AiAgent.Services;
using SchemaBot.SettingService.Core;

namespace SchemaBot.AiAgent.Controllers
{
    // AgentAiController.cs
    [ApiController]
    [Route("api/agent")]
    public class AgentAiController : ControllerBase
    {
        private readonly IAgentAiService _agentService;
        private readonly IDictionary<string, McpClientAdapter> _mcpClients;

        public AgentAiController(
            IAgentAiService agentService,
            IDictionary<string, McpClientAdapter> mcpClients)
        {
            _agentService = agentService;
            _mcpClients = mcpClients;
        }

        [HttpGet("tools")]
        public async Task<ActionResult<IReadOnlyList<ToolServerStatus>>> GetToolsStatus(
            CancellationToken cancellationToken)
        {
            var displayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["schema"] = "Schémas API",
                ["invoice"] = "Factures",
                ["document"] = "Google Sheets"
            };

            var expectedTools = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["schema"] = new() { "search_fragments", "upsert_fragment" },
                ["invoice"] = new() { "search_fragments", "upsert_fragment" },
                ["document"] = new() { "fetch_sheet", "update_sheet", "set_expense_by_name_month" }
            };

            var checks = _mcpClients.Select(async entry =>
            {
                try
                {
                    var tools = await entry.Value.ListToolsAsync(cancellationToken)
                        .WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);

                    return new ToolServerStatus
                    {
                        Name = entry.Key,
                        DisplayName = displayNames.GetValueOrDefault(entry.Key, entry.Key),
                        Available = true,
                        Tools = tools.OrderBy(name => name).ToList()
                    };
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    return new ToolServerStatus
                    {
                        Name = entry.Key,
                        DisplayName = displayNames.GetValueOrDefault(entry.Key, entry.Key),
                        Available = false,
                        Tools = expectedTools.GetValueOrDefault(entry.Key, new List<string>()),
                        Error = "Le serveur MCP ne répond pas."
                    };
                }
            });

            var statuses = await Task.WhenAll(checks);
            return Ok(statuses.OrderBy(status => status.DisplayName));
        }

        [HttpPost("process-user-text")]
        public async Task<ActionResult<object>> ProcessUserText([FromBody] string userText)
        {
            try
            {
                var command = await _agentService.ProcessUserTextAsync(userText);
                return Ok(command);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { Error = ex.Message });
            }
        }
        [HttpPost("process-query")]
        public async Task<ActionResult<ApiCommand>> ProcessQuery([FromBody] UserQueryEvent query)
        {
            try
            {
                var command = await _agentService.ProcessUserQueryAsync(query);
                return Ok(command);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { Error = ex.Message });
            }
        }
        [HttpPost("process-schema")]
        public async Task<IActionResult> ProcessSchemaAsync(
            [FromBody] ApiConfiguration config)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            try
            {
              

                await _agentService.ProcessSchemaAsync(config);
                return Ok(new { Message = "Embeddings stored successfully" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { Error = ex.Message });
            }
        }
    }
    

}
