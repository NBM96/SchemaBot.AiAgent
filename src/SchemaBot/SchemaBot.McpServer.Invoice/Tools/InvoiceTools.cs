#pragma warning disable SKEXP0001
#pragma warning disable SKEXP0020
// src/SchemaBot/SchemaBot.McpServer.Invoice/Tools/InvoiceTools.cs
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using Microsoft.SemanticKernel.Connectors.Sqlite;
using Microsoft.SemanticKernel.Memory;
using ModelContextProtocol.Server;

namespace SchemaBot.McpServer.Invoice.Tools
{
    // Optionally mark the class as a tool type (attribute name depends on SDK; this is common)
    [McpServerToolType]
    public static class InvoiceTools
    {
        // Path to sqlite db next to the server binary
        private static readonly string DbPath = Path.Combine(AppContext.BaseDirectory, "invoice_fragments.db");
        private static readonly IMemoryStore MemoryStore;

        // Static ctor to create/connect the sqlite memory store once
        static InvoiceTools()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DbPath) ?? ".");
            // ConnectAsync is blocking here for simple bootstrap in sample; in production consider async init
            MemoryStore = SqliteMemoryStore.ConnectAsync(DbPath).GetAwaiter().GetResult();
        }

        // Expose UpsertFragment tool
        [McpServerTool(Name = "upsert_fragment", Title = "Upsert invoice fragment")]
        [Description("Adds or updates an invoice fragment embedding in the sqlite memory store")]
        public static async Task<object> UpsertFragmentAsync(string id, string text, float[] embedding)
        {
            // Construct metadata (the exact constructor may change between SK versions; adapt if necessary)
            var metadata = new MemoryRecordMetadata(
                isReference: false,
                id: id,
                text: text,
                description: "invoice fragment",
                externalSourceName: null,
                additionalMetadata: null
            );

            // MemoryRecord constructor used in examples: MemoryRecord(MemoryRecordMetadata metadata, float[] embedding, string key)
            var record = new MemoryRecord(metadata, embedding, key: id);

            await MemoryStore.UpsertAsync("invoice-fragments", record);

            return new { ok = true, id };
        }

        // Expose SearchFragments tool
        [McpServerTool(Name = "search_fragments", Title = "Search invoice fragments")]
        [Description("Search similar invoice fragments by embedding and return top matches")]
        public static async Task<object> SearchFragmentsAsync(float[] embedding, int top = 5)
        {
            var results = new List<object>();

            // GetNearestMatchesAsync (shape may vary by SK version). We attempt a robust reflection-safe approach.
            await foreach (var item in MemoryStore.GetNearestMatchesAsync("invoice-fragments", embedding, top, minRelevanceScore: 0.0))
            {
                try
                {
                    // Try common strongly-typed pattern: the item often has Record & Relevance properties
                    dynamic d = item;
                    string foundId = d.Record.Metadata.Id;
                    string text = d.Record.Metadata.Text;
                    double score = Convert.ToDouble(d.Relevance);
                    results.Add(new { id = foundId, text, score });
                }
                catch
                {
                    // Fallback: reflection-based extraction for other shapes
                    try
                    {
                        var t = item.GetType();

                        // Attempt to fetch nested values
                        var recordProp = t.GetProperty("Record");
                        if (recordProp != null)
                        {
                            var rec = recordProp.GetValue(item);
                            var metaProp = rec?.GetType().GetProperty("Metadata");
                            var meta = metaProp?.GetValue(rec);
                            var idProp = meta?.GetType().GetProperty("Id");
                            var textProp = meta?.GetType().GetProperty("Text");
                            var idVal = idProp?.GetValue(meta)?.ToString() ?? Guid.NewGuid().ToString();
                            var textVal = textProp?.GetValue(meta)?.ToString() ?? string.Empty;

                            var relevanceProp = t.GetProperty("Relevance") ?? t.GetProperty("Score") ?? t.GetProperty("Similarity");
                            var scoreVal = relevanceProp != null ? Convert.ToDouble(relevanceProp.GetValue(item) ?? 0.0) : 0.0;

                            results.Add(new { id = idVal, text = textVal, score = scoreVal });
                            continue;
                        }

                        // As last resort, try direct properties on the item
                        var idP = t.GetProperty("Id") ?? t.GetProperty("RecordId") ?? t.GetProperty("Key");
                        var textP = t.GetProperty("Text") ?? t.GetProperty("Content") ?? t.GetProperty("RecordText");
                        var scoreP = t.GetProperty("Relevance") ?? t.GetProperty("Score") ?? t.GetProperty("Similarity");

                        var idV = idP?.GetValue(item)?.ToString() ?? Guid.NewGuid().ToString();
                        var textV = textP?.GetValue(item)?.ToString() ?? string.Empty;
                        var scoreV = scoreP != null ? Convert.ToDouble(scoreP.GetValue(item) ?? 0.0) : 0.0;

                        results.Add(new { id = idV, text = textV, score = scoreV });
                    }
                    catch
                    {
                        // final fallback — raw ToString()
                        results.Add(new { id = Guid.NewGuid().ToString(), text = item.ToString() ?? "", score = 0.0 });
                    }
                }
            }

            return new { items = results };
        }
    }
}
