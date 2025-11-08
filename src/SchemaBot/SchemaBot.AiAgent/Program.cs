using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Connectors.Sqlite;
using Microsoft.SemanticKernel.Embeddings;
using Microsoft.SemanticKernel.Memory;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using SchemaBot.AiAgent.Infrastructure;
using SchemaBot.AiAgent.Services;
using SchemaBot.SettingService.Client;
using Microsoft.Extensions.Logging;
using System.Net.Http;
using Microsoft.SemanticKernel.ChatCompletion;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration
    .AddEnvironmentVariables()
    .AddUserSecrets<Program>();
// ------------------------------------------------------------
// ✅ Controllers & CORS
// ------------------------------------------------------------
builder.Services.AddControllers();
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowBlazorUI", p =>
    {
        p.WithOrigins("http://localhost:5211")
         .AllowAnyMethod()
         .AllowAnyHeader()
         .AllowCredentials();
    });
});

// ------------------------------------------------------------
// ✅ Settings Client
// ------------------------------------------------------------
builder.Services.AddSettingServiceClient("http://localhost:5101");

// ------------------------------------------------------------
// ✅ SQLite DB + MemoryStore
// ------------------------------------------------------------
string basePath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "../../../../SchemaBot.Settings.Api"));
string dirPath = Path.Combine(basePath, "Data");
Directory.CreateDirectory(dirPath);

string dbPath = Path.Combine(dirPath, "schemas.db");
string connectionString = $"Data Source={dbPath};";

// DB Context
builder.Services.AddDbContext<SchemaBotDbContext>(opt => opt.UseSqlite(connectionString));

// SK Memory Store
builder.Services.AddSingleton<IMemoryStore>(
    _ => SqliteMemoryStore.ConnectAsync(dbPath).GetAwaiter().GetResult()
);

// ------------------------------------------------------------
// ✅ Semantic Kernel registration
// ------------------------------------------------------------
builder.RegisterSemanticKernel();

// ------------------------------------------------------------
// ✅ MCP SERVERS (Official)
//     - schema server
//     - invoice server
//     - document server
// ------------------------------------------------------------

builder.Services.AddSingleton<IDictionary<string, McpClientAdapter>>(sp =>
{
    var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
    var config = sp.GetRequiredService<IConfiguration>();
    var loggerAdapter = loggerFactory.CreateLogger<McpClientAdapter>();

    // read api key from config or environment (shared for all MCP servers here)

    McpClient CreateSdkClient(string baseUrl, string name)
    {
        var apiKey = config["Mcp:ApiKey"] ?? Environment.GetEnvironmentVariable("MCP_API_KEY");
        var log = loggerFactory.CreateLogger("Program.CreateSdkClient");

        var headers = !string.IsNullOrWhiteSpace(apiKey)
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["x-api-key"] = apiKey,
                ["Authorization"] = $"Bearer {apiKey}"
            }
            : null;

        try
        {
            // HTTP transport when baseUrl is an HTTP(s) URL
            if (!string.IsNullOrWhiteSpace(baseUrl) && baseUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                log.LogInformation("Creating MCP HTTP transport for {Url}", baseUrl);

                var httpOptions = new HttpClientTransportOptions
                {
                    // required by your SDK version
                    Endpoint = new Uri(baseUrl),
                    Name = name
                };

                if (headers != null)
                {
                    try
                    {
                        httpOptions.AdditionalHeaders = headers;
                    }
                    catch
                    {
                        var prop = httpOptions.GetType().GetProperty("AdditionalHeaders");
                        if (prop != null) prop.SetValue(httpOptions, headers);
                    }
                }

                var transport = new HttpClientTransport(httpOptions);
                var client = McpClient.CreateAsync(transport, null, loggerFactory).GetAwaiter().GetResult();

                // sanity check
                try
                {
                    var tools = client.ListToolsAsync().GetAwaiter().GetResult();
                    log.LogInformation("Connected to MCP '{Name}' at {Url} — discovered {Count} tools.", name, baseUrl, tools?.Count ?? 0);
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "Connected to MCP at {Url} but failed to list tools (may be auth/permission).", baseUrl);
                }

                return client;
            }

            // STDIO fallback...
            var stdioCmd = config["Mcp:Stdio:Command"] ?? Environment.GetEnvironmentVariable("MCP_STDIO_COMMAND");
            var stdioArgs = config["Mcp:Stdio:Arguments"] ?? Environment.GetEnvironmentVariable("MCP_STDIO_ARGS");

            if (!string.IsNullOrWhiteSpace(stdioCmd))
            {
                log.LogInformation("Creating MCP STDIO transport using configured command {Cmd}", stdioCmd);

                var stdioOptions = new StdioClientTransportOptions
                {
                    Name = name,
                    Command = stdioCmd,
                    Arguments = string.IsNullOrWhiteSpace(stdioArgs)
                        ? Array.Empty<string>()
                        : stdioArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                };

                if (headers != null)
                {
                    stdioOptions.EnvironmentVariables = headers.ToDictionary(kv => kv.Key, kv => kv.Value);
                }

                var transport = new StdioClientTransport(stdioOptions);
                var client = McpClient.CreateAsync(transport, null, loggerFactory).GetAwaiter().GetResult();

                try
                {
                    var tools = client.ListToolsAsync().GetAwaiter().GetResult();
                    log.LogInformation("Connected to MCP (stdio) '{Name}' — discovered {Count} tools.", name, tools?.Count ?? 0);
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "Connected to MCP (stdio) but failed to list tools.");
                }

                return client;
            }

            throw new InvalidOperationException("Unable to create MCP transport: no HTTP transport available and no STDIO command configured.");
        }
        catch (Exception ex)
        {
            loggerFactory.CreateLogger("Program").LogError(ex, "Failed to create MCP SDK client for {Url}", baseUrl);
            throw;
        }
    }


    McpClientAdapter CreateAdapterFromSdk(string baseUrl, string name)
    {
        // Create SDK client and wrap it
        var sdk = CreateSdkClient(baseUrl, name);
        // Build an HttpClient to pass to adapter only if your adapter needs HttpClient; here we pass SDK client directly
        return new McpClientAdapter(sdk, loggerAdapter, config);
    }

    var dict = new Dictionary<string, McpClientAdapter>(StringComparer.OrdinalIgnoreCase)
    {
        ["schema"] = CreateAdapterFromSdk("http://localhost:7001", "schema-server"),
        ["invoice"] = CreateAdapterFromSdk("http://localhost:7002", "invoice-server"),
        ["document"] = CreateAdapterFromSdk("http://localhost:7003", "document-server")
    };

    return dict;
});

// ✅ Default MCP client fallback (use StreamableHttp, not SSE; safe fallback on failure)
builder.Services.AddSingleton<McpClientAdapter>(sp =>
{
    var dict = sp.GetRequiredService<IDictionary<string, McpClientAdapter>>();
    // choose schema adapter as default fallback
    return dict["schema"];
});


// ------------------------------------------------------------
// ✅ Router (clean SOLID implementation)
// ------------------------------------------------------------
builder.Services.AddSingleton<IMcpRouter, McpRouter>();

ToolRegistry.RegisterDefaults();
builder.Services.AddSingleton<ToolSelectorService>(sp =>
{
    var kernel = sp.GetRequiredService<Kernel>();
    // if you need the named chat service from kernel:
    var chat = kernel.GetRequiredService<IChatCompletionService>("OllamaChatCompletionService");
    var logger = sp.GetRequiredService<ILogger<ToolSelectorService>>();
    return new ToolSelectorService(chat, kernel, logger);
});

// ------------------------------------------------------------
// ✅ Agent AI Service
// ------------------------------------------------------------
builder.Services.AddScoped<IAgentAiService, AgentAiService>();

// ------------------------------------------------------------
// ✅ Swagger
// ------------------------------------------------------------
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "SchemaBot API", Version = "v1" });
});

// ------------------------------------------------------------
// ✅ App pipeline
// ------------------------------------------------------------
var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "SchemaBot API v1");
});

app.UseCors("AllowBlazorUI");
app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();
