
using SchemaBot.McpServer.Document.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol;
using System.Net.Http.Headers;


var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services
    .AddMcpServer()
    .WithHttpTransport()
    .WithToolsFromAssembly(typeof(GoogleSheetsTools).Assembly);
// get profile httm applicationUrl from launchSettings.json
builder.Services.AddSingleton(_ =>
{
    var client = new HttpClient() { BaseAddress = new Uri("http://localhost:7003") };
    client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("document-tool", "1.0"));
    return client;
});

var app = builder.Build();

Console.WriteLine($"✅ Document MCP server Started");
// ** Ajout de l’endpoint MCP **
// Ceci va exposer les routes `/mcp`, `/sse`, `/messages` (transport HTTP / SSE)
app.MapMcp();

app.Run();