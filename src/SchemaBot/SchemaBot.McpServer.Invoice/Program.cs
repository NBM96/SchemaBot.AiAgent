
using SchemaBot.McpServer.Invoice.Tools;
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
    .WithToolsFromAssembly(typeof(InvoiceTools).Assembly);
// get profile httm applicationUrl from launchSettings.json
builder.Services.AddSingleton(_ =>
{
    var client = new HttpClient() { BaseAddress = new Uri("http://localhost:7002") };
    client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("invoice-tool", "1.0"));
    return client;
});

var app = builder.Build();

Console.WriteLine($"✅ Invoice MCP server Started");
// ** Ajout de l’endpoint MCP **
// Ceci va exposer les routes `/mcp`, `/sse`, `/messages` (transport HTTP / SSE)
app.MapMcp();

app.Run();