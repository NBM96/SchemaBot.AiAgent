using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Embeddings;

namespace SchemaBot.AiAgent.Services;

public class CustomEmbeddingService : ICustomEmbeddingService
{
    private readonly ITextEmbeddingGenerationService _embeddingService;

    // Add constructor to inject the implementation
    public CustomEmbeddingService(ITextEmbeddingGenerationService embeddingService)
    {
        _embeddingService = embeddingService ?? throw new ArgumentNullException(nameof(embeddingService));
    }

    public Task<IList<ReadOnlyMemory<float>>> GenerateEmbeddings(
        IList<string> data, 
        Kernel? kernel = null,
        CancellationToken cancellationToken = new())
    {
        return _embeddingService.GenerateEmbeddingsAsync(data, kernel, cancellationToken);
    }

    public IReadOnlyDictionary<string, object?> Attributes => _embeddingService.Attributes;
}