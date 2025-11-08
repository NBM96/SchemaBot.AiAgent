namespace SchemaBot.McpServer.Schema.Tools;

using System;
using System.Threading.Tasks;
using ModelContextProtocol.Server;
using System.ComponentModel; // <-- add this

[McpServerToolType] // no Description here
public static class SchemaTools
{
    // Use Name / Title for programmatic / display name, and Description attribute for long description
    [McpServerTool(Name = "search_fragments", Title = "Search Fragments"),
     Description("Search schema fragments by embedding")]
    public static async Task<object> SearchFragmentsAsync(float[] embedding, int top = 5)
    {
        await Task.CompletedTask;
        return new { items = new[] { new { id = Guid.NewGuid().ToString(), text = "example fragment", score = 0.95 } } };
    }

    [McpServerTool(Name = "upsert_fragment", Title = "Upsert Fragment"),
     Description("Upsert a fragment into memory store")]
    public static async Task<object> UpsertFragmentAsync(string id, string text, float[] embedding)
    {
        await Task.CompletedTask;
        return new { ok = true, id };
    }
}
