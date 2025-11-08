// File: Helpers/ToolSelectorService.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace SchemaBot.AiAgent.Services
{
    #region Models

    public record ToolArgDescriptor(string Name, Type ExpectedType, bool Required = false, Func<object?, bool>? Validator = null);

    public class ToolDescriptor
    {
        public string Name { get; init; } = string.Empty;
        public string? McpToolName { get; init; } = null;
        public IReadOnlyList<ToolArgDescriptor> ArgDescriptors { get; init; } = Array.Empty<ToolArgDescriptor>();
        public bool IsDestructive { get; init; } = false;
        public string SummaryForPrompt { get; init; } = string.Empty;
        public string ExampleJson { get; init; } = string.Empty;
    }

    #endregion

    public static class ToolRegistry
    {
        // Thread-safe registry
        private static readonly ConcurrentDictionary<string, ToolDescriptor> _map = new(StringComparer.OrdinalIgnoreCase);

        public static IEnumerable<ToolDescriptor> GetAll() => _map.Values;

        public static bool TryGet(string name, out ToolDescriptor? desc) => _map.TryGetValue(name, out desc);

        public static void Register(ToolDescriptor desc)
        {
            if (desc == null) throw new ArgumentNullException(nameof(desc));
            if (string.IsNullOrWhiteSpace(desc.Name)) throw new ArgumentException("Tool descriptor must have a name");
            _map[desc.Name] = desc;
        }

        public static void RegisterDefaults()
        {
            // fetch_sheet (Google Sheets) - accept single-cell or range
            Register(new ToolDescriptor
            {
                Name = "fetch_sheet",
                IsDestructive = false,
                SummaryForPrompt = "fetch_sheet(spreadsheetId?:string, range:string, majorDimension?:string) - returns values for the given A1 range or single cell",
                ExampleJson = @"{ ""tool"": ""fetch_sheet"", ""args"": {  ""range"": ""Sheet1!A1:C10"" } }",
                ArgDescriptors = new[] {
                    new ToolArgDescriptor("spreadsheetId", typeof(string), Required: false, Validator: v=> v == null || !string.IsNullOrWhiteSpace(v as string)),
                    // range validator accepts both single cell and range; normalization will turn single cell into a 1x1 range
                    new ToolArgDescriptor("range", typeof(string), Required: true, Validator: v => IsValidA1RangeOrCell(v as string)),
                    new ToolArgDescriptor("majorDimension", typeof(string), Required: false, Validator: v => v == null || ((v as string)?.ToUpperInvariant() == "ROWS" || (v as string)?.ToUpperInvariant() == "COLUMNS"))
                }
            });

            Register(new ToolDescriptor
            {
                Name = "update_sheet",
                McpToolName = "update_sheet", // actual MCP tool name
                IsDestructive = false, // or true if you want explicit confirmation for writes
                SummaryForPrompt = "update_sheet(spreadsheetId?:string, range:string, values:array) - update spreadsheet values; values should be a 2D array (rows)",
                ExampleJson = @"{ ""tool"": ""update_sheet"", ""args"": {  ""range"": ""Expenses!D16"", ""values"": [[5400]] } }",
                ArgDescriptors = new[]
                    {
                        new ToolArgDescriptor("spreadsheetId", typeof(string), Required: false, Validator: v => v == null || !string.IsNullOrWhiteSpace(v as string)),
                        new ToolArgDescriptor("range", typeof(string), Required: true, Validator: v => ToolRegistry.IsValidA1RangeOrCell(v as string)),
                        // Accept either 'values' (2D array) or single 'value' (coerce to values)
                        new ToolArgDescriptor("values", typeof(object), Required: false),
                        new ToolArgDescriptor("value", typeof(object), Required: false)
                    }
            });
            Register(new ToolDescriptor
            {
                Name = "set_expense_by_name_month",
                McpToolName = "set_expense_by_name_month",
                SummaryForPrompt = "set_expense_by_name_month(spreadsheetId?:string, sheetName?:string, name:string, month:string, value:number) - set expense value",
                ExampleJson = @"{ ""tool"": ""set_expense_by_name_month"", ""args"": {""name"": ""clothes"", ""month"": ""July"", ""value"": 300 } }",
                ArgDescriptors = new[] {
                new ToolArgDescriptor("spreadsheetId", typeof(string), Required:false),
                new ToolArgDescriptor("sheetName", typeof(string), Required:false),
                new ToolArgDescriptor("name", typeof(string), Required:true),
                new ToolArgDescriptor("month", typeof(string), Required:true),
                new ToolArgDescriptor("value", typeof(object), Required:true)
            }
            });


            // invoice - read-only
            Register(new ToolDescriptor
            {
                Name = "invoice",
                IsDestructive = false,
                SummaryForPrompt = "invoice(invoiceId?:string, customerId?:string) - fetch invoice or invoices for a customer",
                ExampleJson = @"{ ""tool"": ""invoice"", ""args"": { ""invoiceId"": ""INV-2025-001"" } }",
                ArgDescriptors = new[]
                {
                    new ToolArgDescriptor("invoiceId", typeof(string), Required: false, Validator: v => v == null || Regex.IsMatch(v as string ?? "", @"^[A-Za-z0-9\-\_]{3,64}$")),
                    new ToolArgDescriptor("customerId", typeof(string), Required: false, Validator: v => v == null || !string.IsNullOrWhiteSpace(v as string))
                }
            });

            // schema (API)
            Register(new ToolDescriptor
            {
                Name = "schema",
                IsDestructive = false,
                SummaryForPrompt = "schema(endpoint?:string, operationId?:string, method?:string, parameters?:object, body?:object) - call API endpoints described in the project's schema",
                ExampleJson = @"{ ""tool"": ""schema"", ""args"": { ""endpoint"": ""/pets/findByStatus"", ""method"": ""GET"", ""parameters"": { ""status"": ""available"" }, ""body"": null } }",
                ArgDescriptors = new[]
                {
                    new ToolArgDescriptor("endpoint", typeof(string), Required: false, Validator: v => v == null || Regex.IsMatch(v as string ?? "", @"^\/[^\s]{1,200}$")),
                    new ToolArgDescriptor("operationId", typeof(string), Required: false),
                    new ToolArgDescriptor("method", typeof(string), Required: false, Validator: v => v == null || Regex.IsMatch((v as string ?? "").ToUpperInvariant(), @"^(GET|POST|PUT|PATCH|DELETE)$")),
                    new ToolArgDescriptor("parameters", typeof(object), Required: false),
                    new ToolArgDescriptor("body", typeof(object), Required: false)
                }
            });
        }

        #region A1 helpers

        private static readonly Regex A1RangeRegex = new(@"^([^!\/\[\]\{\}]{1,120}!){0,1}[A-Za-z]{1,3}[0-9]{1,7}:[A-Za-z]{1,3}[0-9]{1,7}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex A1CellRegex = new(@"^([^!\/\[\]\{\}]{1,120}!){0,1}[A-Za-z]{1,3}[0-9]{1,7}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// Returns true for either a single A1 cell (Sheet1!C12 or C12) OR a start:end range (Sheet1!A1:C10).
        /// </summary>
        public static bool IsValidA1RangeOrCell(string? range)
        {
            if (string.IsNullOrWhiteSpace(range)) return false;
            range = range.Trim();
            if (range.Length > 200) return false;
            if (A1RangeRegex.IsMatch(range)) return true;
            if (A1CellRegex.IsMatch(range)) return true;
            return false;
        }

        #endregion
    }

    /// <summary>
    /// ToolSelectorService: builds a strict prompt from the registry, asks the chat completion service,
    /// parses the JSON, validates against registry and returns a decision object or a special require_confirmation result.
    /// This version normalizes single-cell ranges into start:end (C12 -> C12:C12).
    /// </summary>
    public class ToolSelectorService
    {
        private readonly IChatCompletionService _chat;
        private readonly Kernel _kernel;
        private readonly ILogger _logger;

        public ToolSelectorService(IChatCompletionService chatCompletionService, Kernel kernel, ILogger<ToolSelectorService> logger)
        {
            _chat = chatCompletionService ?? throw new ArgumentNullException(nameof(chatCompletionService));
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public record ToolDecision(string ToolName, JsonObject Args, bool IsRequireConfirmation = false, string? RawModelOutput = null);

        public async Task<ToolDecision?> DecideToolAndArgsAsync(string userText, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(userText)) return null;
            ct.ThrowIfCancellationRequested();

            // Build prompt with registry summaries + examples
            var toolSummaries = string.Join("\n", ToolRegistry.GetAll().Select(t =>
                $"- {t.Name}: {t.SummaryForPrompt}\n  Example: {t.ExampleJson}"
            ));

            var prompt = $@"
                            You are a concise tool-selector assistant. The user request is below.

                            User request:
                            {userText}

                            Available tools (name: description + example):
                            {toolSummaries}

                            INSTRUCTIONS (READ CAREFULLY):
                            - Respond with EXACTLY one JSON object and NOTHING ELSE (no text, no markdown).
                            - The JSON object MUST have two top-level keys (lowercase): 'tool' and 'args'.
                            - 'tool' must be one of the available tool names listed above.
                            - 'args' must be a JSON object containing the arguments for that tool.
                            - Do not include extra top-level keys.
                            - Keep values simple and serializable (strings, numbers, booleans, arrays, objects).
                            - If you cannot confidently choose a tool, respond with an empty object: {{}}

                            EXAMPLES:
                            {string.Join("\n", ToolRegistry.GetAll().Select(t => t.ExampleJson))}

                            Now produce the JSON object.
                            ";

            var history = new ChatHistory();
            history.AddUserMessage(prompt);

            // Call the chat completion service using the same pattern you use elsewhere
            var response = await _chat.GetChatMessageContentAsync(history, kernel: _kernel).ConfigureAwait(false);

            string? content = response.InnerContent switch
            {
                OllamaSharp.Models.Chat.ChatDoneResponseStream stream => stream.Message.Content,
                string text => text,
                _ => null
            };

            if (string.IsNullOrWhiteSpace(content))
            {
                _logger.LogWarning("ToolSelector: empty response from LLM");
                return null;
            }

            // Save raw content for telemetry/debug
            var rawContent = content;
            _logger.LogDebug("ToolSelector: raw model output: {Raw}", rawContent);

            // Extract JSON object
            var json = ExtractFirstJsonObject(content);
            if (json == null)
            {
                _logger.LogWarning("ToolSelector: no JSON found in model output (preview: {P})", Truncate(content, 300));
                return null;
            }

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(json);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "ToolSelector: failed to parse JSON from model");
                return null;
            }

            if (node is not JsonObject jo)
            {
                _logger.LogWarning("ToolSelector: parsed JSON root is not object");
                return null;
            }

            if (jo.Count == 0)
            {
                _logger.LogInformation("ToolSelector: model returned empty object -> no decision");
                return null;
            }

            var toolName = jo["tool"]?.ToString()?.Trim() ?? string.Empty;
            var argsNode = jo["args"] as JsonObject;

            if (string.IsNullOrWhiteSpace(toolName))
            {
                _logger.LogWarning("ToolSelector: model returned JSON without 'tool' key (preview: {P})", Truncate(json, 300));
                return null;
            }

            if (!ToolRegistry.TryGet(toolName, out var descriptor))
            {
                _logger.LogWarning("ToolSelector: model returned unknown tool '{Tool}'", toolName);
                return null;
            }

            if (argsNode == null)
            {
                _logger.LogWarning("ToolSelector: missing 'args' object for tool {Tool}", toolName);
                return null;
            }

            // Normalize certain args (e.g., single-cell range -> start:end) BEFORE validation,
            // so validators which expect a range shape still accept single cell.
            TryNormalizeArgsInPlace(argsNode, descriptor);

            // Validate args against descriptor (collect detailed errors)
            var validationErrors = ValidateArgsAgainstDescriptor(argsNode, descriptor);
            if (validationErrors.Count > 0)
            {
                _logger.LogWarning("ToolSelector: validation failed for tool {Tool}: {Err}", toolName, string.Join("; ", validationErrors));
                // include raw model output for debugging
                _logger.LogDebug("ToolSelector: raw model output for failed validation: {Raw}", rawContent);
                return null;
            }

            // Safety gate: require confirmation if tool is destructive
            if (descriptor.IsDestructive)
            {
                _logger.LogInformation("ToolSelector: tool {Tool} is destructive -> require confirmation", toolName);
                return new ToolDecision(toolName, argsNode, IsRequireConfirmation: true, RawModelOutput: rawContent);
            }

            return new ToolDecision(toolName, argsNode, IsRequireConfirmation: false, RawModelOutput: rawContent);
        }

        /// <summary>
        /// In-place normalizations for the args object. Example: convert single-cell "C12" into "C12:C12".
        /// </summary>
        // Replace existing TryNormalizeArgsInPlace with this version.
        private static void TryNormalizeArgsInPlace(JsonObject argsNode, ToolDescriptor descriptor)
        {
            if (!argsNode.ContainsKey("range")) return;

            var rangeNode = argsNode["range"];
            if (rangeNode == null) return;

            // raw value as string: strip whitespace and surrounding quotes/backticks
            var rawRange = rangeNode.ToString().Trim();
            rawRange = rawRange.Trim('"', '\'', '`').Trim();

            if (string.IsNullOrWhiteSpace(rawRange))
            {
                argsNode["range"] = JsonValue.Create(rawRange);
                return;
            }

            // If already a start:end range, accept it as-is (normalize whitespace)
            if (rawRange.Contains(':'))
            {
                // collapse extra spaces around colon, e.g. "A1 : B2" -> "A1:B2"
                var parts = rawRange.Split(':', 2).Select(p => p.Trim()).ToArray();
                argsNode["range"] = JsonValue.Create($"{parts[0]}:{parts[1]}");
                return;
            }

            // If single-cell notation, possibly with sheet prefix "SheetName!C12"
            var exclIndex = rawRange.IndexOf('!');
            if (exclIndex >= 0)
            {
                // sheetName = "Expenses!"  (including '!')
                var sheetPart = rawRange.Substring(0, exclIndex + 1);
                var cellPart = rawRange.Substring(exclIndex + 1);

                // produce "Sheet!Cell:Cell" so sheet appears only once
                var normalized = $"{sheetPart}{cellPart}:{cellPart}";
                argsNode["range"] = JsonValue.Create(normalized);
                return;
            }

            // Plain single cell like "C12" -> "C12:C12"
            argsNode["range"] = JsonValue.Create($"{rawRange}:{rawRange}");
        }


        // Reflection helper to reuse the private regexes from ToolRegistry if available (best-effort)
        private static Regex? GetPrivateFieldRegex(string name)
        {
            try
            {
                var t = typeof(ToolRegistry);
                var fi = t.GetField(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (fi == null) return null;
                return fi.GetValue(null) as Regex;
            }
            catch
            {
                return null;
            }
        }

        private static List<string> ValidateArgsAgainstDescriptor(JsonObject argsNode, ToolDescriptor descriptor)
        {
            var errors = new List<string>();

            foreach (var argDesc in descriptor.ArgDescriptors)
            {
                var name = argDesc.Name;
                if (argDesc.Required && !argsNode.ContainsKey(name))
                {
                    errors.Add($"missing required arg '{name}'");
                    continue;
                }

                if (argsNode.ContainsKey(name))
                {
                    var node = argsNode[name];
                    var val = ConvertJsonNodeToClr(node);

                    // Basic null check on required
                    if (argDesc.Required && val == null)
                    {
                        errors.Add($"arg '{name}' is null");
                        continue;
                    }

                    // Type check (best-effort) - gentle warnings not strict rejections here
                    if (val != null && argDesc.ExpectedType != typeof(object))
                    {
                        // allow arrays/objects where ExpectedType==object
                        if (!argDesc.ExpectedType.IsAssignableFrom(val.GetType()))
                        {
                            // common case: expect string
                            if (!(argDesc.ExpectedType == typeof(string) && val is string))
                            {
                                // allow numeric conversions loosely
                                if (!(argDesc.ExpectedType == typeof(double) && val is double) &&
                                    !(argDesc.ExpectedType == typeof(int) && val is int) &&
                                    !(argDesc.ExpectedType == typeof(long) && (val is long || val is int)))
                                {
                                    // not strictly enforcing type mismatch here, but we could add to errors if desired
                                }
                            }
                        }
                    }

                    // Custom validator
                    if (argDesc.Validator != null)
                    {
                        try
                        {
                            if (!argDesc.Validator(val))
                            {
                                // include the value in the error message for easier debugging
                                errors.Add($"validator rejected arg '{name}' (value: {node?.ToString() ?? "null"})");
                            }
                        }
                        catch (Exception ex)
                        {
                            errors.Add($"validator threw for arg '{name}': {ex.Message}");
                        }
                    }
                }
            }

            // Additional ad-hoc checks: for invoice require at least one identifier
            if (string.Equals(descriptor.Name, "invoice", StringComparison.OrdinalIgnoreCase))
            {
                if (!argsNode.ContainsKey("invoiceId") && !argsNode.ContainsKey("customerId"))
                {
                    errors.Add("invoice tool requires invoiceId OR customerId");
                }
            }

            return errors;
        }

        #region Helpers (JSON extraction, conversion, Truncate)

        private static string? ExtractFirstJsonObject(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            int start = s.IndexOf('{');
            int end = s.LastIndexOf('}');
            if (start == -1 || end == -1 || end <= start) return null;
            return s.Substring(start, end - start + 1).Trim();
        }

        private static string Truncate(string s, int max = 200)
        {
            if (string.IsNullOrWhiteSpace(s)) return s ?? string.Empty;
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }

        private static object? ConvertJsonNodeToClr(JsonNode? node)
        {
            if (node == null) return null;
            if (node is JsonValue v)
            {
                if (v.TryGetValue(out string? s)) return s;
                if (v.TryGetValue(out int i)) return i;
                if (v.TryGetValue(out long l)) return l;
                if (v.TryGetValue(out double d)) return d;
                if (v.TryGetValue(out bool b)) return b;
                return v.ToString();
            }
            if (node is JsonObject obj)
            {
                var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in obj)
                    dict[kv.Key] = ConvertJsonNodeToClr(kv.Value);
                return dict;
            }
            if (node is JsonArray arr)
            {
                var list = new List<object?>();
                foreach (var it in arr) list.Add(ConvertJsonNodeToClr(it));
                return list.ToArray();
            }
            return node.ToJsonString();
        }

        #endregion

        #region Public conversion helper (JsonObject -> Dictionary<string,object?>)

        public static Dictionary<string, object?> ConvertJsonObjectToDictionary(JsonObject jsonObject)
        {
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (jsonObject == null) return dict;
            foreach (var kv in jsonObject)
                dict[kv.Key] = ConvertJsonNodeToClr(kv.Value);
            return dict;
        }

        #endregion
    }
}
