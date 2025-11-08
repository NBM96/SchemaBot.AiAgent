
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using SchemaBot.McpServer.Schema.Tools;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

//builder.WebHost.UseUrls("http://localhost:7001");

builder.Services
    .AddMcpServer()
    .WithHttpTransport()
    .WithToolsFromAssembly(typeof(SchemaTools).Assembly);

var app = builder.Build();
Console.WriteLine($"✅ Schema MCP server Started ");

// ** Ajout de l’endpoint MCP **
// Ceci va exposer les routes `/mcp`, `/sse`, `/messages` (transport HTTP / SSE)
app.MapMcp();

app.Run();