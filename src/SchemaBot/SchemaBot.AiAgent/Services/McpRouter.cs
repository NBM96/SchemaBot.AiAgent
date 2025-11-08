using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel.Embeddings;

namespace SchemaBot.AiAgent.Services
{
    public interface IMcpRouter
    {
        Task<McpClientAdapter> SelectClientAsync(string userText, ReadOnlyMemory<float> embedding = default, CancellationToken ct = default);
    }

    public class McpRouter : IMcpRouter
    {
        private readonly IDictionary<string, McpClientAdapter> _clients;
        private readonly McpClientAdapter _default;
        private readonly IEmbeddingGenerationService<string, float>? _embeddingService;
        private readonly ILogger<McpRouter> _logger;

        // ✅ keyword groups (easy to edit)
        private static readonly Dictionary<string, string[]> KeywordMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["invoice"] = new[] { "invoice", "facture", "bill", "payment", "receipt" },
            ["schema"] = new[] { "schema", "swagger", "endpoint", "api", "contract" },
            ["document"] = new[] { "document", "file", "pdf", "sheet", "word", "excel", "google sheet" },
        };

        // ✅ similarity threshold (0.8 = strong match)
        private const double SimilarityThreshold = 0.8;

        public McpRouter(
            IDictionary<string, McpClientAdapter> clients,
            McpClientAdapter @default,
            IEmbeddingGenerationService<string, float>? embeddingService,
            ILogger<McpRouter> logger)
        {
            _clients = clients ?? throw new ArgumentNullException(nameof(clients));
            _default = @default ?? throw new ArgumentNullException(nameof(@default));
            _embeddingService = embeddingService;
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task<McpClientAdapter> SelectClientAsync(string userText, ReadOnlyMemory<float> embedding = default, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(userText))
                return Task.FromResult(_default);

            var text = userText.ToLowerInvariant();

            foreach (var (key, keywords) in KeywordMap)
            {
                if (!_clients.TryGetValue(key, out var client))
                    continue;

                foreach (var keyword in keywords)
                {
                    if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                        Similarity(text, keyword) >= SimilarityThreshold)
                    {
                        _logger.LogDebug("Router: selected '{Key}' by keyword '{Keyword}'", key, keyword);
                        return Task.FromResult(client);
                    }
                }
            }

            _logger.LogDebug("Router: fallback to default MCP client");
            return Task.FromResult(_default);
        }

        // ✅ Simple normalized Levenshtein similarity
        private static double Similarity(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return 0.0;

            int distance = Levenshtein(a, b);
            int maxLen = Math.Max(a.Length, b.Length);
            return 1.0 - (double)distance / maxLen;
        }

        private static int Levenshtein(string a, string b)
        {
            var n = a.Length;
            var m = b.Length;
            var d = new int[n + 1, m + 1];

            for (int i = 0; i <= n; i++) d[i, 0] = i;
            for (int j = 0; j <= m; j++) d[0, j] = j;

            for (int i = 1; i <= n; i++)
            {
                for (int j = 1; j <= m; j++)
                {
                    int cost = (b[j - 1] == a[i - 1]) ? 0 : 1;
                    d[i, j] = Math.Min(
                        Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                        d[i - 1, j - 1] + cost);
                }
            }

            return d[n, m];
        }
    }
}
