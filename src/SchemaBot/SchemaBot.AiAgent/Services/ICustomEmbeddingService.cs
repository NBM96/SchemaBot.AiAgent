using Microsoft.SemanticKernel;

namespace SchemaBot.AiAgent.Services;

public interface ICustomEmbeddingService
{
    Task<IList<ReadOnlyMemory<float>>> GenerateEmbeddings(IList<string> data, Kernel? kernel = null,
        CancellationToken cancellationToken = new CancellationToken());
}
