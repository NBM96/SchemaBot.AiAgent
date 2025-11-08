using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;

namespace SchemaBot.AiAgent.Helpers
{
    public static class AgentHelpers
    {
        // Parse numeric strings like "$1,234.56", "1 234,56", "(1,234.56)" etc.
        public static bool TryParseNumber(string? s, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(s)) return false;

            // Normalize whitespace and NBSP
            var cleaned = s.Trim()
                           .Replace("\u00A0", "")
                           .Replace(" ", "")
                           .Replace("€", "")
                           .Replace("$", "")
                           .Replace("DT", "", StringComparison.OrdinalIgnoreCase)
                           .Replace("TND", "", StringComparison.OrdinalIgnoreCase);

            // remove thousands separators like ',' (but keep decimal point '.')
            // If your locale uses comma as decimal separator, you can handle that separately.
            // Try invariant first (dot as decimal), then current culture.
            cleaned = cleaned.Replace(",", "");

            bool negative = false;
            if (cleaned.StartsWith("(") && cleaned.EndsWith(")"))
            {
                negative = true;
                cleaned = cleaned.Trim('(', ')');
            }

            if (double.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out var v))
            {
                value = negative ? -v : v;
                return true;
            }

            if (double.TryParse(cleaned, NumberStyles.Any, CultureInfo.CurrentCulture, out v))
            {
                value = negative ? -v : v;
                return true;
            }

            return false;
        }

        // Quick check whether a string contains any digit
        public static bool ContainsDigit(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            return s.Any(char.IsDigit);
        }

        // Decide a simple intent — moved from service
        public static string SimpleIntent(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "search";
            var t = text!.ToLowerInvariant();

            var upsertKeywords = new[] { "save", "store", "upsert", "index", "remember", "add", "ingest", "ajouter", "enregistrer" };
            if (upsertKeywords.Any(k => t.Contains(k))) return "upsert";

            var sheetKeywords = new[] { "sheet", "spreadsheet", "expense", "total", "sum", "balance", "row", "column", "invoice", "invoice total" };
            if (sheetKeywords.Any(k => t.Contains(k))) return "sheet_query";

            return "search";
        }

        public static IList<IList<object?>> CoerceTo2D(object? raw)
        {
            if (raw == null) return new List<IList<object?>> { new List<object?> { null } };
            if (raw is IList<IList<object?>> already) return already;
            if (raw is string s) return new List<IList<object?>> { new List<object?> { s } };

            if (raw is IEnumerable<object> seq)
            {
                var list = seq.ToList();
                // elements are rows?
                if (list.All(x => x is IEnumerable<object> && !(x is string)))
                    return list.Select(x => ((IEnumerable<object>)x).ToList() as IList<object?>).ToList();

                // else treat as single row of primitives
                return new List<IList<object?>> { list };
            }

            // fallback: scalar -> single cell
            return new List<IList<object?>> { new List<object?> { raw } };
        }

        // Heuristic: find best numeric key in a JsonObject row (header-based)
        public static string? FindNumericKey(IEnumerable<string> keys)
        {
            var numericKeywords = new[] { "amount", "total", "expense", "montant", "cost", "price", "prix", "value" };
            // prioritized by exact match then contains
            var keyLower = keys.Select(k => k?.Trim() ?? string.Empty).Where(k => !string.IsNullOrEmpty(k)).ToList();
            foreach (var kw in numericKeywords)
            {
                var exact = keyLower.FirstOrDefault(k => string.Equals(k, kw, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            foreach (var kw in numericKeywords)
            {
                var contains = keyLower.FirstOrDefault(k => k.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
                if (contains != null) return contains;
            }
            return null;
        }

        // Flatten a JsonObject row to dictionary<string,string?> (safe)
        public static Dictionary<string, string?> RowToDict(JsonObject obj)
        {
            var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in obj)
            {
                dict[p.Key] = p.Value?.ToString();
            }
            return dict;
        }

        // If the row is a JsonArray, convert to keys like col_1, col_2...
        public static Dictionary<string, string?> ArrayRowToDict(JsonArray arr)
        {
            var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < arr.Count; i++)
            {
                dict[$"col_{i + 1}"] = arr[i]?.ToString();
            }
            return dict;
        }

        // Sum numeric values from a collection of row dictionaries using heuristics
        public static (double total, int count) SumNumericColumn(IEnumerable<Dictionary<string, string?>> rows)
        {
            double total = 0;
            int count = 0;

            // Determine candidate key (most common numeric key across rows)
            var allKeys = rows.SelectMany(r => r.Keys).Distinct().ToList();
            var candidate = FindNumericKey(allKeys) ?? allKeys.FirstOrDefault();

            foreach (var row in rows)
            {
                // prefer candidate key
                if (candidate != null && row.TryGetValue(candidate, out var val) && TryParseNumber(val, out var v))
                {
                    total += v; count++;
                    continue;
                }

                // else try any cell in row
                foreach (var kv in row)
                {
                    if (TryParseNumber(kv.Value, out v))
                    {
                        total += v; count++;
                        break;
                    }
                }
            }

            return (total, count);
        }
        // Normalize the SDK CallToolResult into a JsonNode for easy inspection.
        // We use JSON serialization as a robust fallback (handles DTOs from the SDK).
        public static JsonNode? NormalizeCallToolResult(CallToolResult result)
        {
            if (result == null) return null;

            try
            {
                // Try to use the Result or Content if present (SDK versions vary)
                // Many SDKs provide a Result object or Content; check common properties via reflection:
                // but simplest and robust approach: serialize the object and parse
                var json = JsonSerializer.Serialize(result, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    WriteIndented = false,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                });
                return JsonNode.Parse(json);
            }
            catch
            {
                // Last resort: return a string node
                try
                {
                    return JsonValue.Create(result.ToString());
                }
                catch
                {
                    return null;
                }
            }
        }
    }
}
