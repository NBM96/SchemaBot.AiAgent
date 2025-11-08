using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using Google.Apis.Services;

namespace SchemaBot.McpServer.Document.Helpers
{
    public static class ToolHelpers
    {
        public static string GetCredentialsPath()
        {
            string credPath = Environment.GetEnvironmentVariable("SHEETS_CREDENTIAL_PATH");
            string basePath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "../../../"));
            var path = Path.Combine(basePath, "secrets", "schemaAgent-service-account.json");
            if (!File.Exists(credPath))
                throw new FileNotFoundException($"Missing Google service account file: {credPath}");
            return credPath;
        }


        public static string? GetDefaultSpreadsheetIdFromEnv()
        {
            // Primary: explicit env var (set in your launch.json or service env)
            var env = Environment.GetEnvironmentVariable("SHEETS_DEFAULT_SPREADSHEET_ID");
            if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
            return null;
        }

        public static string NormalizeRangeForApi(string range)
        {
            return range.Contains('!') ? range : $"Sheet1!{range}";
        }

        public static string? GetDefaultSpreadsheetIdFromMapping(string logicalName)
        {
            // Optional: small json mapping file (path can be adjusted)
            try
            {
                var mapPath = Environment.GetEnvironmentVariable("SHEETS_MAP_PATH") ?? "/etc/schembot/sheets_map.json";
                if (!File.Exists(mapPath)) return null;
                var text = File.ReadAllText(mapPath);
                if (string.IsNullOrWhiteSpace(text)) return null;
                var doc = JsonNode.Parse(text)?.AsObject();
                if (doc == null) return null;
                // mapping example: { "finance": "1a95FOly...", "payroll": "..." }
                if (doc.TryGetPropertyValue(logicalName, out var val) && val != null)
                    return val.ToString();
            }
            catch
            {
                // ignore reading mapping errors
            }
            return null;
        }


        public static GoogleCredential LoadCredential(params string[] scopes)
        {
            var credPath = GetCredentialsPath();
            if (!File.Exists(credPath)) throw new FileNotFoundException($"Service account JSON not found: {credPath}", credPath);
            var cred = GoogleCredential.FromFile(credPath);
            if (scopes != null && scopes.Length > 0) cred = cred.CreateScoped(scopes);
            return cred;
        }
        public static async Task<string?> ResolveSpreadsheetIdAsync(string? spreadsheetIdOrName, GoogleCredential credential, CancellationToken ct = default)
        {
            // 0) If caller provided an explicit id/url/name, try to extract id first
            if (!string.IsNullOrWhiteSpace(spreadsheetIdOrName))
            {
                var maybeId = ExtractSpreadsheetId(spreadsheetIdOrName);
                if (!string.IsNullOrWhiteSpace(maybeId)) return maybeId;

                // If not an id, try mapping file lookup by logical name
                var map = GetDefaultSpreadsheetIdFromMapping(spreadsheetIdOrName.Trim());
                if (!string.IsNullOrWhiteSpace(map)) return map;
            }

            // 1) Try env var default
            var envDefault = GetDefaultSpreadsheetIdFromEnv();
            if (!string.IsNullOrWhiteSpace(envDefault)) return envDefault;

            // 2) If we have a friendly name (spreadsheetIdOrName not null) try Drive search
            if (!string.IsNullOrWhiteSpace(spreadsheetIdOrName))
            {
                try
                {
                    var driveSvc = new DriveService(new BaseClientService.Initializer
                    {
                        HttpClientInitializer = credential.CreateScoped(DriveService.Scope.DriveReadonly),
                        ApplicationName = "SchemaBot"
                    });

                    var q = $"mimeType='application/vnd.google-apps.spreadsheet' and name = '{spreadsheetIdOrName.Replace("'", "\\'")}' and trashed = false";
                    var req = driveSvc.Files.List();
                    req.Q = q;
                    req.Fields = "files(id,name)";
                    req.PageSize = 5;

                    var resp = await req.ExecuteAsync(ct).ConfigureAwait(false);
                    var file = resp.Files?.FirstOrDefault();
                    if (file != null) return file.Id;
                }
                catch
                {
                    // ignore drive lookup errors (scopes/permissions may not allow)
                }

                // last mapping fallback (again) - allow logical name lookup if mapping exists
                var map = GetDefaultSpreadsheetIdFromMapping(spreadsheetIdOrName.Trim());
                if (!string.IsNullOrWhiteSpace(map)) return map;
            }

            // 3) Nothing found
            return null;
        }

        public static string ExtractSpreadsheetId(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            if (input.Contains("/d/"))
            {
                var start = input.IndexOf("/d/") + 3;
                var end = input.IndexOf('/', start);
                return end > start ? input[start..end] : input[start..];
            }
            return input;
        }
        public static bool MonthAliasEquals(string header, string provided)
        {
            // basic mapping: allow "jan", "january", "jan." etc.
            var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["jan"] = new[] { "jan", "january" },
                ["feb"] = new[] { "feb", "february" },
                ["mar"] = new[] { "mar", "march" },
                ["apr"] = new[] { "apr", "april" },
                ["may"] = new[] { "may" },
                ["jun"] = new[] { "jun", "june" },
                ["jul"] = new[] { "jul", "july" },
                ["aug"] = new[] { "aug", "august" },
                ["sep"] = new[] { "sep", "sept", "september" },
                ["oct"] = new[] { "oct", "october" },
                ["nov"] = new[] { "nov", "november" },
                ["dec"] = new[] { "dec", "december" }
            };

            provided = provided.Trim().ToLowerInvariant();
            header = header.Trim().ToLowerInvariant();

            foreach (var arr in map.Values)
            {
                if (arr.Any(a => a == header) && arr.Any(a => a == provided)) return true;
            }
            return false;
        }

        public static string ColumnLetterFromIndex(int index)
        {
            // 1 -> A, 2 -> B, ..., 26 -> Z, 27 -> AA, ...
            var sb = new System.Text.StringBuilder();
            var dividend = index;
            while (dividend > 0)
            {
                var modulo = (dividend - 1) % 26;
                sb.Insert(0, (char)('A' + modulo));
                dividend = (dividend - modulo) / 26;
            }
            return sb.ToString();
        }

        // Simple sanitizer: convert nested objects to strings or primitives
        public static IList<IList<object?>> SanitizeValues(IList<IList<object?>> values)
        {
            var outRows = new List<IList<object?>>();
            foreach (var row in values)
            {
                var orow = new List<object?>();
                foreach (var cell in row)
                {
                    if (cell == null) orow.Add(null);
                    else if (cell is string || cell is int || cell is long || cell is double || cell is bool) orow.Add(cell);
                    else orow.Add(cell.ToString());
                }
                outRows.Add(orow);
            }
            return outRows;
        }

        public static string NormalizeExpenseName(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;

            // lower, trim
            var s = input.Trim().ToLowerInvariant();

            // remove common leading noise like "expenses", "expense", "sheet", with optional separators
            s = Regex.Replace(s, @"^(expenses|expense|sheet)[\s_\-:]*", "", RegexOptions.IgnoreCase);

            // replace underscores/hyphens with spaces, collapse multi-space
            s = s.Replace('_', ' ').Replace('-', ' ');
            s = Regex.Replace(s, @"\s+", " ").Trim();

            // remove stray non-alphanum except spaces (keeps words)
            s = Regex.Replace(s, @"[^\w\s]", "", RegexOptions.CultureInvariant);

            return s;
        }

    }
}