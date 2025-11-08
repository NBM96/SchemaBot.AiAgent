using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using Google.Apis.Sheets.v4;
using Google.Apis.Sheets.v4.Data;
using ModelContextProtocol.Server;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel.Memory;
using System.Text.Json.Nodes;
using SchemaBot.McpServer.Document.Helpers;
using ModelContextProtocol.Protocol; // optional if upserting to memory store

namespace SchemaBot.McpServer.Document.Tools
{
    [McpServerToolType]
    public static class GoogleSheetsTools
    {
        private static readonly ILogger Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        // --- FetchSheet (existing, enhanced to resolve id by URL or name) ----------------
        [McpServerTool(Name = "fetch_sheet", Title = "Fetch Google Sheet values")]
        [Description("Fetches values from a Google Sheet given a spreadsheetId (or sheet name/URL) and range. If spreadsheetId is null/empty the server will use configured default.")]
        public static async Task<object> FetchSheetAsync(
     string range,
     string majorDimension = "ROWS",
     int maxRows = 500,
     CancellationToken ct = default)
        {
            string spreadsheetId = ToolHelpers.GetDefaultSpreadsheetIdFromEnv() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(range)) throw new ArgumentException("range is required", nameof(range));
            try
            {
                ct.ThrowIfCancellationRequested();

                // Load credential that includes Drive scope for name resolution
                GoogleCredential credential;
                try
                {
                    credential = ToolHelpers.LoadCredential(DriveService.Scope.DriveReadonly, SheetsService.Scope.SpreadsheetsReadonly);
                }
                catch (FileNotFoundException fnf)
                {
                    Logger.LogError(fnf, "FetchSheetAsync failed: credentials not found");
                    return new { ok = false, error = fnf.Message };
                }

                // Resolve spreadsheet id using helper
                var maybeId = await ToolHelpers.ResolveSpreadsheetIdAsync(spreadsheetId, credential, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(maybeId))
                {
                    return new { ok = false, error = "Spreadsheet id not configured and could not be resolved. Set SHEETS_DEFAULT_SPREADSHEET_ID or provide spreadsheet id/name." };
                }

                var normalizedRange = ToolHelpers.NormalizeRangeForApi(range);

                var service = new SheetsService(new BaseClientService.Initializer
                {
                    HttpClientInitializer = credential.CreateScoped(SheetsService.Scope.SpreadsheetsReadonly),
                    ApplicationName = "SchemaBot"
                });

                // Preflight metadata (optional)
                try
                {
                    var metaReq = service.Spreadsheets.Get(maybeId);
                    metaReq.Fields = "spreadsheetId,properties/title,sheets(properties(title))";
                    await metaReq.ExecuteAsync(ct).ConfigureAwait(false);
                }
                catch (Google.GoogleApiException metaEx)
                {
                    var err = metaEx.Error;
                    return new { ok = false, stage = "metadata", message = err?.Message ?? metaEx.Message, code = err?.Code, errors = err?.Errors };
                }

                var request = service.Spreadsheets.Values.Get(maybeId, normalizedRange);
                if (!Enum.TryParse<SpreadsheetsResource.ValuesResource.GetRequest.MajorDimensionEnum>(
                    majorDimension ?? "ROWS", true, out var md))
                    md = SpreadsheetsResource.ValuesResource.GetRequest.MajorDimensionEnum.ROWS;
                request.MajorDimension = md;

                ValueRange response;
                try { response = await request.ExecuteAsync(ct).ConfigureAwait(false); }
                catch (Google.GoogleApiException gex)
                {
                    var err = gex.Error;
                    return new { ok = false, stage = "values", message = err?.Message ?? gex.Message, code = err?.Code, errors = err?.Errors };
                }

                var values = response.Values ?? new List<IList<object>>();
                int rowCount = values.Count;
                int colCount = values.Any() ? values.Max(r => r.Count) : 0;
                if (maxRows > 0 && values.Count > maxRows) values = values.Take(maxRows).ToList();

                // return raw ValueRange-like 'values' as arrays (caller will parse)
                return new { ok = true, spreadsheetId = maybeId, range = normalizedRange, rowCount, colCount, values };
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Unexpected error in FetchSheetAsync");
                return new { ok = false, error = ex.Message };
            }
        }



        // --- UpdateSheet: write values to a range (e.g., single-cell update)
        [McpServerTool(Name = "update_sheet", Title = "Update Google Sheet values")]
        [Description("Updates values in a Google Sheet range. 'values' should be a 2D array (list of rows).")]
        public static async Task<object> UpdateSheetAsync(
            string range,
            IList<IList<object>> values,
            string valueInputOption = "USER_ENTERED",
            CancellationToken ct = default)
        {
            string spreadsheetId = ToolHelpers.GetDefaultSpreadsheetIdFromEnv() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(range)) throw new ArgumentException("range is required", nameof(range));
            if (values == null) throw new ArgumentNullException(nameof(values));

            try
            {
                ct.ThrowIfCancellationRequested();

                GoogleCredential credential;
                try
                {
                    credential = ToolHelpers.LoadCredential(DriveService.Scope.DriveReadonly, SheetsService.Scope.Spreadsheets);
                }
                catch (FileNotFoundException fnf)
                {
                    Logger.LogError(fnf, "UpdateSheetAsync failed: credentials not found");
                    return new { ok = false, error = fnf.Message };
                }

                var maybeId = await ToolHelpers.ResolveSpreadsheetIdAsync(spreadsheetId, credential, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(maybeId))
                    return new { ok = false, error = "Spreadsheet id not configured and could not be resolved. Set SHEETS_DEFAULT_SPREADSHEET_ID or provide spreadsheet id/name." };

                var normalizedRange = ToolHelpers.NormalizeRangeForApi(range);

                var service = new SheetsService(new BaseClientService.Initializer
                {
                    HttpClientInitializer = credential.CreateScoped(SheetsService.Scope.Spreadsheets),
                    ApplicationName = "SchemaBot"
                });

                var sanitized = ToolHelpers.SanitizeValues(values); // your existing sanitizer
                var body = new ValueRange { Values = sanitized };

                var updateRequest = service.Spreadsheets.Values.Update(body, maybeId, normalizedRange);
                updateRequest.ValueInputOption =
                    valueInputOption.Equals("USER_ENTERED", StringComparison.OrdinalIgnoreCase)
                        ? SpreadsheetsResource.ValuesResource.UpdateRequest.ValueInputOptionEnum.USERENTERED
                        : SpreadsheetsResource.ValuesResource.UpdateRequest.ValueInputOptionEnum.RAW;

                try
                {
                    var resp = await updateRequest.ExecuteAsync(ct).ConfigureAwait(false);
                    return new { ok = true, spreadsheetId = maybeId, range = normalizedRange, updatedRange = resp.UpdatedRange, updatedCells = resp.UpdatedCells };
                }
                catch (Google.GoogleApiException gex)
                {
                    var err = gex.Error;
                    return new { ok = false, stage = "update", message = err?.Message ?? gex.Message, code = err?.Code, errors = err?.Errors };
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Unexpected error in UpdateSheetAsync");
                return new { ok = false, error = ex.Message };
            }
        }

        [McpServerTool(Name = "set_expense_by_name_month", Title = "Set expense by name and month (Expenses sheet)")]
        [Description("Locate an expense row by name in column C (from C3 down) and month in header row D2:O2, then set the value for that cell.")]
        public static async Task<object> SetExpenseByNameMonthAsync(
     string name,
     string month,
     object value,
     string valueInputOption = "USER_ENTERED",
     CancellationToken ct = default)
        {
            const string sheetName = "Expenses";
            string spreadsheetId = ToolHelpers.GetDefaultSpreadsheetIdFromEnv() ?? string.Empty;

            static string NormalizeNameLocal(string? s)
            {
                if (string.IsNullOrWhiteSpace(s)) return string.Empty;
                s = s.Trim().ToLowerInvariant();
                // remove leading words like "expenses", "expense", "sheet" and underscores/hyphens
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^(expenses|expense|sheet)[\s_\-:]*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                s = s.Replace('_', ' ').Replace('-', ' ');
                s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
                s = System.Text.RegularExpressions.Regex.Replace(s, @"[^\w\s]", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                return s;
            }

            if (string.IsNullOrWhiteSpace(name))
                return new { ok = false, error = "name is required" };
            if (string.IsNullOrWhiteSpace(month))
                return new { ok = false, error = "month is required" };

            try
            {
                ct.ThrowIfCancellationRequested();

                // 1) Load credentials
                GoogleCredential credential;
                try
                {
                    credential = ToolHelpers.LoadCredential(DriveService.Scope.DriveReadonly, SheetsService.Scope.Spreadsheets);
                }
                catch (FileNotFoundException fnf)
                {
                    Logger.LogError(fnf, "SetExpenseByNameMonthAsync failed: credentials not found");
                    return new { ok = false, error = fnf.Message };
                }

                // 2) Resolve spreadsheet id (env / mapping / drive search)
                var maybeId = await ToolHelpers.ResolveSpreadsheetIdAsync(spreadsheetId, credential, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(maybeId))
                    return new { ok = false, error = "Spreadsheet id not configured and could not be resolved. Set SHEETS_DEFAULT_SPREADSHEET_ID or provide spreadsheet id/name." };

                // 3) Build Sheets service (read+write)
                var sheetsCred = credential.CreateScoped(SheetsService.Scope.Spreadsheets);
                var service = new SheetsService(new BaseClientService.Initializer
                {
                    HttpClientInitializer = sheetsCred,
                    ApplicationName = "SchemaBot"
                });

                // 4) Read months header (D2:O2)
                var monthsRange = $"{sheetName}!D2:O2";
                ValueRange monthsResponse;
                try
                {
                    monthsResponse = await service.Spreadsheets.Values.Get(maybeId, monthsRange).ExecuteAsync(ct).ConfigureAwait(false);
                }
                catch (Google.GoogleApiException gex)
                {
                    Logger.LogError(gex, "Failed reading months header {Range}", monthsRange);
                    return new { ok = false, stage = "read_months", message = gex.Message, code = gex.Error?.Code };
                }

                var monthRow = monthsResponse.Values?.FirstOrDefault()
                    ?.Select(v => (v?.ToString() ?? string.Empty).Trim())
                    .ToList() ?? new List<string>();

                // 5) Find month index (support "jul", "july", case-insensitive)
                string desiredMonth = month.Trim().ToLowerInvariant();
                int monthIndex = -1;
                for (int i = 0; i < monthRow.Count; i++)
                {
                    var cell = (monthRow[i] ?? string.Empty).ToLowerInvariant();
                    if (cell == desiredMonth ||
                        cell.StartsWith(desiredMonth) ||
                        ToolHelpers.MonthAliasEquals(cell, desiredMonth) ||
                        (desiredMonth.Length >= 3 && cell.StartsWith(desiredMonth.Substring(0, 3))))
                    {
                        monthIndex = i;
                        break;
                    }
                }

                if (monthIndex < 0)
                {
                    return new { ok = false, error = "month_not_found", monthProvided = month, available = monthRow };
                }

                // D => column 4. Column index in A1 (1-based) = 4 + monthIndex
                int columnIndex = 4 + monthIndex; // D=4, E=5, ...
                string columnLetter = ToolHelpers.ColumnLetterFromIndex(columnIndex);

                // 6) Read names column (C3:C139) to find the row for the item
                var namesRange = $"{sheetName}!C3:C139";
                ValueRange namesResponse;
                try
                {
                    namesResponse = await service.Spreadsheets.Values.Get(maybeId, namesRange).ExecuteAsync(ct).ConfigureAwait(false);
                }
                catch (Google.GoogleApiException gex)
                {
                    Logger.LogError(gex, "Failed reading names column {Range}", namesRange);
                    return new { ok = false, stage = "read_names", message = gex.Message, code = gex.Error?.Code };
                }

                var rawNames = namesResponse.Values?
                    .Select(r => (r.Count > 0 ? (r[0]?.ToString() ?? string.Empty) : string.Empty).Trim())
                    .ToList() ?? new List<string>();

                // Normalize user-supplied and sheet names
                var normalizedRequested = NormalizeNameLocal(name);
                var normalizedNames = rawNames.Select(n => NormalizeNameLocal(n)).ToList();

                // 7) Find matching row (first match: exact or partial)
                int rowOffset = -1;
                for (int i = 0; i < normalizedNames.Count; i++)
                {
                    var candidate = normalizedNames[i];
                    if (string.IsNullOrEmpty(candidate)) continue;
                    if (candidate == normalizedRequested ||
                        candidate.Contains(normalizedRequested) ||
                        normalizedRequested.Contains(candidate))
                    {
                        rowOffset = i;
                        break;
                    }
                }

                // fallback: token intersection
                if (rowOffset < 0)
                {
                    var requestedTokens = new HashSet<string>(normalizedRequested.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                    for (int i = 0; i < normalizedNames.Count; i++)
                    {
                        var tokens = normalizedNames[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        var inter = tokens.Count(t => requestedTokens.Contains(t));
                        if (inter > 0)
                        {
                            rowOffset = i;
                            break;
                        }
                    }
                }

                if (rowOffset < 0)
                {
                    return new { ok = false, error = "name_not_found", nameProvided = name, normalized = normalizedRequested, sampleNames = rawNames.Take(12).ToArray() };
                }

                // Convert rowOffset to absolute sheet row number: C3 is row 3 -> absoluteRow = 3 + rowOffset
                int absoluteRow = 3 + rowOffset;

                // 8) Compute final A1 cell
                var a1Cell = $"{sheetName}!{columnLetter}{absoluteRow}";

                // 9) Prepare sanitized value as 2D array
                var sanitized = ToolHelpers.SanitizeValues(new List<IList<object?>> { new List<object?> { value } });
                var body = new ValueRange { Values = sanitized };

                // 10) Update
                var updateReq = service.Spreadsheets.Values.Update(body, maybeId, a1Cell);
                updateReq.ValueInputOption = valueInputOption.Equals("RAW", StringComparison.OrdinalIgnoreCase)
                    ? SpreadsheetsResource.ValuesResource.UpdateRequest.ValueInputOptionEnum.RAW
                    : SpreadsheetsResource.ValuesResource.UpdateRequest.ValueInputOptionEnum.USERENTERED;

                try
                {
                    var updateResp = await updateReq.ExecuteAsync(ct).ConfigureAwait(false);
                    return new
                    {
                        ok = true,
                        spreadsheetId = maybeId,
                        sheet = sheetName,
                        nameFound = rawNames.ElementAtOrDefault(rowOffset) ?? string.Empty,
                        monthFound = monthRow.ElementAtOrDefault(monthIndex) ?? month,
                        cell = a1Cell,
                        updatedCells = updateResp.UpdatedCells,
                        updatedRange = updateResp.UpdatedRange
                    };
                }
                catch (Google.GoogleApiException gex)
                {
                    Logger.LogError(gex, "Google API error setting cell {Cell}", a1Cell);
                    var err = gex.Error;
                    return new
                    {
                        ok = false,
                        stage = "update",
                        httpStatus = gex.HttpStatusCode,
                        message = err?.Message ?? gex.Message,
                        code = err?.Code,
                        errors = err?.Errors?.Select(e => new { e.Domain, e.Reason, e.Message })
                    };
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Unexpected error in SetExpenseByNameMonthAsync");
                return new { ok = false, error = ex.Message };
            }
        }

    }
}
