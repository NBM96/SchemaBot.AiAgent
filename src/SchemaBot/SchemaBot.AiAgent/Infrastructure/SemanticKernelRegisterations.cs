using Microsoft.Data.Sqlite;
using Microsoft.SemanticKernel.TextGeneration;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel.Connectors.Ollama;
using Microsoft.SemanticKernel.Connectors.Sqlite;
using Microsoft.SemanticKernel.Embeddings;
using Microsoft.SemanticKernel.Memory;
using OllamaSharp;

namespace SchemaBot.AiAgent.Infrastructure
{
    public static class SemanticKernelRegisterations
    {
        private const string ServiceId = "OllamaChatCompletionService";
        private const int MaxInflightAutoInvokes = 68;
        public static void RegisterSemanticKernel(this WebApplicationBuilder builder)
        {
            
            builder.Services
                .AddLogging(services => services.AddConsole()
                .SetMinimumLevel(LogLevel.Trace));

            builder.Services.AddKeyedSingleton<IChatCompletionService>(ServiceId, (serviceProvider, _) =>
            {
                var loggerFactory = serviceProvider.GetService<ILoggerFactory>();

                HttpClient client = new HttpClient();
                client.BaseAddress = new Uri(@"http://localhost:11434/");
                client.Timeout = TimeSpan.FromMinutes(5);
                var builder = ((IChatClient)new OllamaApiClient(client, "qwen2.5:3b")).AsBuilder()
                    .UseFunctionInvocation(loggerFactory, config => config.MaximumIterationsPerRequest = MaxInflightAutoInvokes);

                if (loggerFactory is not null)
                { 
                    builder.UseLogging(loggerFactory);
                }

#pragma warning disable SKEXP0001 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
                return builder.Build(serviceProvider).AsChatCompletionService();
#pragma warning restore SKEXP0001 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
            });
            
            // Register Ollama Text Embedding Service
          builder.Services.AddSingleton<IEmbeddingGenerationService<string,float>>(serviceProvider =>
            {
                var client = new HttpClient { BaseAddress = new Uri("http://localhost:11434/") };
                var ollamaClient = new OllamaApiClient(client, "nomic-embed-text");
                return ollamaClient.AsEmbeddingGenerationService<string, float>();
            });

            // Register Kernel with services
            builder.Services.AddTransient(provider =>
            {
                return new Kernel(provider);
            });
            
            
        }
    }
}
