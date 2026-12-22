using Microsoft.Extensions.AI;
using OllamaSharp;
using OllamaSharp.Models;
using SpenceAI.Application;
using SpenceAI.Application.Settings;
using SpenceAI.Domain;
using SpenceAI.Infrastructure;

namespace SpenceAI.Tests;

public class OllamaSettingsTests
{
    [Theory]
    [InlineData(OllamaThinking.Default, null)]
    [InlineData(OllamaThinking.Off, false)]
    [InlineData(OllamaThinking.On, true)]
    public async Task Ollama_context_client_applies_thinking_option(OllamaThinking mode, bool? expectedThink)
    {
        var inner = new CapturingChatClient();
        var client = new OllamaContextClient(inner, mode);

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.NotNull(inner.LastOptions);
        Assert.Equal(OllamaContextClient.ContextTokens, inner.LastOptions.AdditionalProperties?["num_ctx"]);

        if (expectedThink is null)
        {
            Assert.False(inner.LastOptions.AdditionalProperties?.ContainsKey("think") ?? false);
        }
        else
        {
            Assert.Equal(expectedThink.Value, inner.LastOptions.AdditionalProperties?["think"]);
        }
    }

    [Fact]
    public void Describe_ai_failure_explains_multimodal_error_for_ollama()
    {
        var connection = new AiConnection(AiProvider.Ollama, "qwen3.5:9b", "http://localhost:11434", null);
        var message = SettingsService.DescribeAiFailure(
            connection,
            new InvalidOperationException("multimodal data provided, but model did not support multimodal requests"));

        Assert.Contains("doesn't support images", message);
        Assert.Contains("gemma3:4b", message);
    }

    private sealed class CapturingChatClient : IChatClient
    {
        public ChatOptions? LastOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
