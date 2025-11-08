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

        public AgentAiController(IAgentAiService agentService)
        {
            _agentService = agentService;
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
