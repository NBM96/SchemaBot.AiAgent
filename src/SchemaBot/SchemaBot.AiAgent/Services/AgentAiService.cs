using System.Collections.ObjectModel;
using System.Text;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Embeddings;
using SchemaBot.AiAgent.Controllers;
using SchemaBot.SettingService.Client;
using SchemaBot.SettingService.Core;
using Microsoft.SemanticKernel.Memory;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SchemaBot.AiAgent.Helpers;

namespace SchemaBot.AiAgent.Services
{
    public class AgentAiService : IAgentAiService
    {
        private readonly ISchemaBotApi _settingsClient;
        private readonly IChatCompletionService _chatCompletionService;
        private readonly Kernel _kernel;
        private readonly ILogger<AgentAiService> _logger;
        private readonly IEmbeddingGenerationService<string, float> _embeddingService;
        private readonly IMemoryStore _memory;
        private readonly SchemaBotDbContext _dbContext;
        private readonly McpClientAdapter _defaultMcpClient;      // default/fallback MCP adapter
        private readonly IMcpRouter _router;
        private readonly ToolSelectorService _toolSelector;

        public AgentAiService(
            ISchemaBotApi settingsClient,
            ILogger<AgentAiService> logger,
            IServiceProvider serviceProvider,
            Kernel kernel,
            SchemaBotDbContext dbContext,
            McpClientAdapter defaultMcpClient,
            IMcpRouter router,
            ToolSelectorService toolSelector
            )
        {
            _settingsClient = settingsClient;
            _logger = logger;
            _chatCompletionService = kernel.GetRequiredService<IChatCompletionService>("OllamaChatCompletionService");
            _kernel = kernel;
            _embeddingService = serviceProvider.GetRequiredService<IEmbeddingGenerationService<string, float>>();
            _dbContext = dbContext;
            _memory = serviceProvider.GetRequiredService<IMemoryStore>();
            _defaultMcpClient = defaultMcpClient;
            _router = router;
            _toolSelector = toolSelector;
        }

        public async Task<object> ProcessUserTextAsync(string userText, CancellationToken ct = default)
        {
            //"update the total in the sheet tab 'Expenses' cell D16 to 5400"
            if (string.IsNullOrWhiteSpace(userText))
                return new { action = "noop", reason = "empty" };

            ct.ThrowIfCancellationRequested();
            _logger.LogInformation("Processing user text (len={Len})", userText.Length);


            // 1) Embedding generation (best-effort but cancellable)
            ReadOnlyMemory<float> embMem = ReadOnlyMemory<float>.Empty;
            try
            {
                embMem = await _embeddingService.GenerateEmbeddingAsync(userText).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _logger.LogInformation("Embedding generation cancelled");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Embedding generation failed; continuing without embedding");
            }

            // Select MCP client via router (fallback to default client)
            McpClientAdapter client = _defaultMcpClient;
            try
            {
                var selected = await _router.SelectClientAsync(userText, embMem, ct).ConfigureAwait(false);
                client = selected ?? _defaultMcpClient;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Router selection failed; using fallback default McpClientAdapter");
                client = _defaultMcpClient;
            }

            // --- decision handling (replace existing block) ---
            var decision = await _toolSelector.DecideToolAndArgsAsync(userText, ct);
            if (decision != null)
            {
                if (decision.IsRequireConfirmation)
                {
                    return new { action = "require_confirmation", tool = decision.ToolName, args = decision.Args, reason = "Destructive operation" };
                }

                // Convert JsonObject -> dictionary for ease of manipulation
                var argsDict = ToolSelectorService.ConvertJsonObjectToDictionary(decision.Args);

                // Resolve descriptor to determine MCP tool mapping
                if (!ToolRegistry.TryGet(decision.ToolName, out var desc))
                {
                    // unknown descriptor: fallback to calling the name as-is
                    desc = null;
                    _logger.LogWarning("No descriptor found for tool '{Tool}'; calling MCP with tool name as returned by model.", decision.ToolName);
                }

                var mcpToolName = desc?.McpToolName ?? decision.ToolName;

                // Pre-process args for common conversions:
                // If update_sheet and model provided 'value', convert to 'values' 2D array
                if (string.Equals(mcpToolName, "update_sheet", StringComparison.OrdinalIgnoreCase))
                {
                    // If model sent single 'value' (e.g., "5400") but no 'values', convert it to [[value]]
                    if (argsDict.TryGetValue("value", out var v) && !argsDict.ContainsKey("values"))
                        argsDict["values"] = AgentHelpers.CoerceTo2D(v);

                    if (argsDict.TryGetValue("values", out var rawVals))
                        argsDict["values"] = AgentHelpers.CoerceTo2D(rawVals);
                }
                // Call MCP with mapped tool name
                try
                {
                    var callResult = await client.CallToolRawAsync(mcpToolName, argsDict, ct).ConfigureAwait(false);
                    var node = NormalizeSafe(callResult);

                    return new
                    {
                        action = "mcp_call",
                        requestedTool = decision.ToolName,
                        executedTool = mcpToolName,
                        args = argsDict,
                        response = node,
                        selectedServer = client?.ToString() ?? "unknown"
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Call to MCP tool '{Tool}' (mapped from '{Requested}') failed.", mcpToolName, decision.ToolName);
                    // Return structured error for caller
                    return new
                    {
                        action = "mcp_error",
                        requestedTool = decision.ToolName,
                        executedTool = mcpToolName,
                        args = argsDict,
                        error = ex.Message,
                        selectedServer = client?.ToString() ?? "unknown"
                    };
                }
            }
            // --- end decision handling ---


            // 1) Intent classification (quick, deterministic)
            var intent = AgentHelpers.SimpleIntent(userText);



            var embeddingArray = embMem.Length > 0 ? embMem.ToArray() : Array.Empty<float>();

            var selectedServer = client?.ToString() ?? "unknown";

            // Constants / config
            const string MemoryCollection = "schema-fragments-collection";
            const int UpsertTop = 5;
            var now = DateTime.UtcNow;

            // Helper: normalize MCP call safely
            static JsonNode? NormalizeSafe(CallToolResult? r)
            {
                try { return AgentHelpers.NormalizeCallToolResult(r!); } // existing helper
                catch { return null; }
            }

            // Handle upsert intent: prefer persisting to DB first (source-of-truth),
            // then local memory, then central MCP (best-effort).
            if (intent == "upsert")
            {
                ct.ThrowIfCancellationRequested();

                var idGuid = Guid.NewGuid();
                var id = idGuid.ToString();
                var ok = false;

                // 4.a Persist to local DB first (so we don't have FK issues)
                try
                {
                    var fragment = new SchemaFragment
                    {
                        Id = idGuid,
                        FragmentText = userText,
                        Embedding = new ReadOnlyMemory<float>(embeddingArray),
                        JsonPath = "$.user-input", // safe default; consider real path when indexing from schema
                                                   // Optionally set ApiConfigurationId = some known config id if applicable
                    };

                    // Add and save (respect cancellation)
                    await _dbContext.SchemaFragments.AddAsync(fragment, ct).ConfigureAwait(false);
                    await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);

                    ok = true; // mark partial success (DB persisted)
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    _logger.LogInformation("DB upsert cancelled for id {Id}", id);
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Local DB upsert failed for id {Id}", id);
                    // do not return here; continue best-effort for memory & MCP if desired
                }

                // 4.b Upsert into local semantic memory (best-effort). Use same id as DB if persisted.
                try
                {
                    var record = MemoryRecord.LocalRecord(
                        id: id,
                        text: userText,
                        embedding: embeddingArray,
                        description: "",
                        additionalMetadata: ""
                    );

                    // Upsert is cancellable via token if implementation supports it
                    await _memory.UpsertAsync(MemoryCollection, record).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Local memory upsert failed for id {Id}", id);
                }

                // 4.c Call MCP upsert_fragment (best-effort, do not throw to client)
                try
                {
                    var args = new Dictionary<string, object?>
                    {
                        ["id"] = id,
                        ["text"] = userText,
                        ["embedding"] = embeddingArray
                    };

                    // Optionally wrap with timeout/cancellation support at adapter level
                    var callResult = await client.CallToolRawAsync("upsert_fragment", args, ct).ConfigureAwait(false);
                    var node = NormalizeSafe(callResult);

                    if (node != null)
                    {
                        if (node["ok"]?.GetValue<bool>() == true) ok = true;
                        else if (node["success"]?.GetValue<bool>() == true) ok = true;
                        else if (node["status"]?.ToString().Equals("ok", StringComparison.OrdinalIgnoreCase) == true) ok = true;
                        else if (node is JsonObject jo && jo.Count > 0) ok = true;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    _logger.LogInformation("MCP upsert cancelled for id {Id}", id);
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "MCP upsert failed for id {Id}", id);
                }

                return new { action = "upsert", ok, id, selectedServer };
            }

            // Otherwise treat as search
            var results = new List<(string id, string text, float score)>();

            try
            {
                var args = new Dictionary<string, object?>
                {
                    ["embedding"] = embeddingArray,
                    ["top"] = UpsertTop
                };

                var callResult = await client.CallToolRawAsync("search_fragments", args, ct).ConfigureAwait(false);
                var node = NormalizeSafe(callResult);

                if (node != null)
                {
                    // Typical MCP shape: { items: [ { id, text, score }, ... ] }
                    if (node["items"] is JsonArray items)
                    {
                        foreach (var it in items)
                        {
                            var id = it?["id"]?.ToString() ?? Guid.NewGuid().ToString();
                            var text = it?["text"]?.ToString() ?? it?.ToJsonString() ?? "";
                            var score = 0f;
                            if (it?["score"] != null && float.TryParse(it["score"]!.ToString(), out var s)) score = s;
                            results.Add((id, text, score));
                        }
                    }
                    else if (node["results"] is JsonArray resArr)
                    {
                        foreach (var it in resArr)
                        {
                            var text = it?.ToString() ?? "";
                            results.Add((Guid.NewGuid().ToString(), text, 0f));
                        }
                    }
                    else
                    {
                        // Fallback: record the whole node as single result
                        results.Add((Guid.NewGuid().ToString(), node.ToJsonString(), 0f));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _logger.LogInformation("MCP search cancelled");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "MCP search failed; will try local memory fallback");
            }

            // Local-memory fallback if MCP returned nothing
            if (results.Count == 0)
            {
                try
                {
                    var match = await _memory.GetNearestMatchAsync(MemoryCollection, embMem, minRelevanceScore: 0.0).ConfigureAwait(false);
                    if (match.HasValue)
                    {
                        var (record, score) = match.Value;
                        return new
                        {
                            action = "search",
                            results = new[] { new { id = record.Metadata.Id, text = record.Metadata.Text, score } },
                            selectedServer = selectedServer + " (local-memory)"
                        };
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Local memory search failed");
                }

                // No results at all
                return new { action = "search", results = Array.Empty<object>(), selectedServer };
            }

            // Return found results
            return new
            {
                action = "search",
                results = results.Select(r => new { id = r.id, text = r.text, score = r.score }).ToArray(),
                selectedServer
            };
        }

        public async Task<ApiCommand> ProcessUserQueryAsync(UserQueryEvent query)
        {
            try
            {
                // Step 1: Fetch API Schema & Context
                var apiConfig = await _settingsClient.GetConfigurationAsync(query.ApiConfigId);
                if (apiConfig?.Content?.SchemaJson == null)
                {
                    throw new InvalidOperationException("API schema is missing");
                }
                // Step 2: Retrieve relevant schema chunks using RAG
                //var relevantSchemaContext = await GetRelevantSchemaContextAsync(query.Text,apiConfig.Content.SchemaJson);
                var relevantSchemaContext = await GetRelevantSchemaContextAsync_LocalMemory(query.Text);

                // Step 3: Build augmented prompt (for Swagger or GraphQL)
                var prompt = apiConfig.Content.SchemaJson.Contains("GraphQL")
                    ? BuildAugmentedPromptGraphQL(query, apiConfig.Content, relevantSchemaContext)
                    : BuildAugmentedPrompt(query, apiConfig.Content, relevantSchemaContext);
                _logger.LogInformation("Generated prompt: {Prompt}", prompt);

                // Step 4: Query LLM with RAG-augmented context
                ChatHistory history = new();
                history.AddUserMessage(prompt);

                var response = await _chatCompletionService.GetChatMessageContentAsync(history, kernel: _kernel);

                // Step 5: Parse Response
                return response.InnerContent switch
                {
                    OllamaSharp.Models.Chat.ChatDoneResponseStream stream => ValidateAndParseResponse(stream.Message.Content),
                    string text => ValidateAndParseResponse(text),
                    _ => throw new InvalidOperationException("Unexpected response format")
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing user query");
                throw;
            }
        }
        async Task<string> GetRelevantSchemaContextAsync_LocalMemory(string queryText)
        {
            var embMem = await _embeddingService.GenerateEmbeddingAsync(queryText); // ReadOnlyMemory<float>
            // GetNearestMatchAsync accepte ReadOnlyMemory<float>
            var match = await _memory.GetNearestMatchAsync("schema-fragments-collection", embMem, minRelevanceScore: 0.0);
            if (!match.HasValue) return string.Empty;
            var (record, score) = match.Value;
            // record.Metadata.Text contient ton fragmentText (si tu as upserté correctement)
            return record.Metadata.Text ?? string.Empty;
        }

        // Minimal: get the single nearest fragment and return its FragmentText (prefer DB)
        async Task<string> GetRelevantSchemaContextAsync(string queryText, string contentSchemaJson)
        {
            try
            {
                _logger.LogDebug("Searching schema fragments for query: {Q}", queryText);

                // 1) generate embedding (ReadOnlyMemory<float>)
                var embMem = await _embeddingService.GenerateEmbeddingAsync(queryText);

                // 2) ask local memory store for the nearest match
                var match = await _memory.GetNearestMatchAsync(
                    collectionName: "schema-fragments",
                    embedding: embMem,
                    minRelevanceScore: 0.0
                );

                if (!match.HasValue)
                {
                    _logger.LogDebug("No fragment match found.");
                    return string.Empty;
                }

                var (record, score) = match.Value;
                var fragmentText = record.Metadata.Text ?? string.Empty;

                // 3) if id is a GUID, prefer the DB row (source of truth)
                if (Guid.TryParse(record.Metadata.Id, out var guid))
                {
                    try
                    {
                        var localText = await _dbContext.SchemaFragments
                            .AsNoTracking()
                            .Where(s => s.Id == guid)
                            .Select(s => s.FragmentText)
                            .FirstOrDefaultAsync();

                        if (!string.IsNullOrWhiteSpace(localText))
                        {
                            // prefer DB value (it contains the enriched "Model: ..." lines)
                            fragmentText = localText;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to read fragment from DB for id {Id}; using memory store text.", guid);
                        // fallback to memory-store text
                    }
                }

                // 4) return the fragment (optionally include score/metadata lines if you want)
                return fragmentText;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetRelevantSchemaContextAsync");
                throw;
            }
        }

        public async Task ProcessSchemaAsync(ApiConfiguration config)
        {
            var generator = _embeddingService.AsEmbeddingGenerator<string, float>();
            if (generator is null)
            {
                throw new InvalidOperationException("The embedding generator is null. Check the service registration and configuration.");
            }

            var fragments = ParseSchema(config.SchemaJson, config.SchemaType);

            // Collect infos pour l'upsert après le SaveChanges
            var upsertQueue = new List<(string id, string text, float[] embedding)>();

            foreach (var fragment in fragments)
            {
                try
                {
                    // 1) Génère embedding (ReadOnlyMemory<float> -> ToArray())
                    var embeddingMem = await _embeddingService.GenerateEmbeddingAsync(fragment.FragmentText);
                    var embeddingArray = embeddingMem.ToArray();

                    // 2) Assigne proprement la propriété Embeddding (ReadOnlyMemory<float>)
                    fragment.Embedding = new ReadOnlyMemory<float>(embeddingArray);

                    fragment.ApiConfigurationId = config.Id;

                    // 3) Ajoute à la DbContext (Id est généré dans le modèle)
                    _dbContext.SchemaFragments.Add(fragment);

                    // 4) Stocke la charge utile pour upsert ultérieur (mémoire / MCP)
                    upsertQueue.Add((fragment.Id.ToString(), fragment.FragmentText, embeddingArray));
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Error preparing fragment for DB: {Fragment}", fragment?.JsonPath);
                    throw;
                }
            }

            // 5) Persiste en base (une seule fois)
            try
            {
                await _dbContext.SaveChangesAsync();
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Failed saving schema fragments to DB");
                throw;
            }

            // 6) Upsert dans le memory store et MCP (après la sauvegarde DB pour garantir consistance)
            foreach (var (id, text, embedding) in upsertQueue)
            {
                try
                {
                    var record = MemoryRecord.LocalRecord(
                        id: id,
                        text: text,
                        embedding: embedding,
                        description: "",
                        additionalMetadata: "" // tu peux y mettre fragment.JsonPath si tu le veux
                    );

                    await _memory.UpsertAsync("schema-fragments-collection", record);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to upsert fragment into local memory store (id={Id})", id);
                    // continue : on essaiera quand même MCP
                }

                // Upsert centralisé sur MCP (optionnel) — ignorer les erreurs pour ne pas bloquer tout
                /* try
                 {
                     await _mcpClient.UpsertFragmentAsync(id, text, embedding);
                 }
                 catch (Exception ex)
                 {
                     _logger.LogWarning(ex, "Failed to upsert fragment to MCP (id={Id})", id);
                 }*/
            }
        }

        // Updated ParseSchema method
        private List<SchemaFragment> ParseSchema(string schemaJson, SchemaType schemaType)
        {
            var chunks = schemaType switch
            {
                SchemaType.Swagger => ChunkSwaggerSchema(schemaJson),
                SchemaType.GraphQL => ChunkGraphQLSchema(schemaJson),
                _ => throw new NotSupportedException()
            };

            return chunks.Select(chunk => new SchemaFragment
            {
                FragmentText = chunk.text,
                JsonPath = chunk.path
            }).ToList();
        }

        // --- Minimal helper: get the simple name from a $ref like "#/definitions/Order" ---
        private static string ExtractRefName(string? refPath)
        {
            if (string.IsNullOrWhiteSpace(refPath)) return string.Empty;
            var parts = refPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts.Last() : refPath!;
        }
        // --- Minimal helper: build a short properties summary for a definition (Order, Pet, ...) ---
        private string GetDefinitionText(JsonNode root, string defName)
        {
            var defs = root?["definitions"] ?? root?["components"]?["schemas"];
            var def = defs?.AsObject()?[defName];
            if (def == null) return string.Empty;

            var props = def["properties"]?.AsObject();
            if (props == null) return def.ToJsonString();

            var sb = new StringBuilder();
            foreach (var p in props)
            {
                var pNode = p.Value;
                var pType = pNode?["type"]?.ToString()
                            ?? (pNode?["$ref"] != null ? ExtractRefName(pNode["$ref"]!.ToString()) : "object");
                sb.AppendLine($"- {p.Key}: {pType}");
            }
            return sb.ToString();
        }

        // --- Replace your existing ChunkSwaggerSchema with this minimal version ---
        // it resolves body $ref => definition properties and appends them to the fragment text.
        private List<(string text, string path)> ChunkSwaggerSchema(string schemaJson)
        {
            var chunks = new List<(string, string)>();
            try
            {
                var root = JsonNode.Parse(schemaJson);
                var swaggerPaths = root?["paths"]?.AsObject();
                if (swaggerPaths == null) return chunks;

                foreach (var path in swaggerPaths)
                {
                    foreach (var operation in path.Value?.AsObject() ?? new JsonObject())
                    {
                        var opObj = operation.Value;
                        var summary = opObj?["summary"]?.ToString() ?? "";
                        var parametersJson = opObj?["parameters"]?.ToJsonString() ?? "";

                        // If body parameter references a model ($ref), append its properties
                        if (opObj?["parameters"] is JsonArray pars)
                        {
                            foreach (var p in pars)
                            {
                                var schemaRef = p?["schema"]?["$ref"]?.ToString();
                                if (!string.IsNullOrEmpty(schemaRef))
                                {
                                    var defName = ExtractRefName(schemaRef);
                                    var defText = GetDefinitionText(root, defName);
                                    if (!string.IsNullOrEmpty(defText))
                                    {
                                        parametersJson += "\nModel: " + defName + "\n" + defText;
                                    }
                                }
                            }
                        }

                        var pathText = $"Endpoint: {path.Key}\nMethod: {operation.Key.ToUpper()}\n" +
                                       $"Summary: {summary}\n" +
                                       $"Parameters: {parametersJson}";

                        chunks.Add((pathText, $"$.paths.{path.Key}.{operation.Key.ToLower()}"));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to parse Swagger schema.");
                // keep chunks possibly partial
            }
            return chunks;
        }
        private List<(string text, string path)> ChunkGraphQLSchema(string schemaJson)
        {
            var chunks = new List<(string, string)>();

            try
            {
                var graphQLSchema = JsonNode.Parse(schemaJson);
                if (graphQLSchema == null) return chunks;

                var types = graphQLSchema["__schema"]?["types"]?.AsArray();
                if (types == null) return chunks;

                foreach (var type in types)
                {
                    var typeName = type?["name"]?.ToString();
                    var fields = type?["fields"]?.AsArray();

                    if (fields == null) continue;

                    foreach (var field in fields)
                    {
                        var fieldText = $"Type: {typeName}\nField: {field?["name"]}\n" +
                                        $"Description: {field?["description"]}\n" +
                                        $"Arguments: {field?["args"]}";

                        chunks.Add((fieldText, $"$.__schema.types.{typeName}.fields.{field?["name"]}"));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to parse GraphQL schema.");
                throw;
            }
            return chunks;
        }
        private string BuildAugmentedPrompt(UserQueryEvent query, ApiConfiguration config, string relevantSchemaContext)
        {
            return $@"
                        ## API Schema Context
                        {relevantSchemaContext}

                        ## User Query
                        {query.Text}

                        ## Instructions (STRICT)
                        You are an intelligent API assistant. 
                        Using the context above, generate an accurate API request.

                        Respond ONLY with a JSON object that matches this exact C# structure:

                        {{
                        ""endpoint"": ""/path/to/api"",
                        ""method"": ""GET|POST|PUT|DELETE"",
                        ""parameters"": {{ ""param1"": ""value1"" }},
                        ""body"": null
                        }}

                        ### Rules:
                        - The JSON must be valid and standalone (no Markdown, no ```json blocks, no comments).
                        - Use lowercase keys exactly as shown.
                        - Include 'parameters' only if needed.
                        - Use null for 'body' when no request body is required.
                        - Do NOT include explanations, text, or formatting.

                        ### Example:
                        {{
                        ""endpoint"": ""/pet/findByStatus"",
                        ""method"": ""GET"",
                        ""parameters"": {{ ""status"": ""available"" }},
                        ""body"": null
                        }}";
        }


        private string BuildAugmentedPromptGraphQL(UserQueryEvent query, ApiConfiguration config, string relevantSchemaContext)
        {
            return $@"
            ## API Schema Context
            {relevantSchemaContext}

            ## User Query
            {query.Text}

            ## Instructions
            You are an intelligent GraphQL assistant. Using the GraphQL schema context, generate an accurate GraphQL query.
            Ensure:
            - Correct query/mutation type.
            - Proper parameters and structure.

            Respond strictly as a JSON object.";
        }

        private ApiCommand ValidateAndParseResponse(string response)
        {
            if (string.IsNullOrWhiteSpace(response))
                throw new InvalidOperationException("Empty response from model");

            _logger.LogInformation("Raw LLM response: {Response}", response);

            // Extract JSON object if LLM returned extra text
            int start = response.IndexOf('{');
            int end = response.LastIndexOf('}');
            if (start == -1 || end == -1)
                throw new InvalidOperationException("No JSON object found in model response");

            var json = response.Substring(start, end - start + 1);

            try
            {
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    AllowTrailingCommas = true
                };

                var command = JsonSerializer.Deserialize<ApiCommand>(json, options);
                if (command is null)
                    throw new InvalidOperationException($"Parsed JSON is null: {json}");

                // plus léger : vérifier endpoint + method
                if (string.IsNullOrEmpty(command.Endpoint) || string.IsNullOrEmpty(command.Method))
                    throw new InvalidOperationException($"Invalid API command structure: {json}");

                _logger.LogInformation("Parsed ApiCommand: {Cmd}", JsonSerializer.Serialize(command));
                return command;
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "Failed to parse model JSON: {Json}", json);
                throw new InvalidOperationException("Invalid response format from AI model");
            }
        }

    }
}
