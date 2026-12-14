namespace gemini_web222api.Chat;

public sealed class UnconfiguredGeminiChatClient : IGeminiChatClient
{
    public bool IsConfigured => false;

    public Task<GeminiChatResponse> CompleteAsync(
        GeminiChatRequest request,
        CancellationToken cancellationToken) =>
        Task.FromException<GeminiChatResponse>(new GeminiProviderNotConfiguredException());

    public Task<GeminiChatResponse> CompleteStreamAsync(
        GeminiChatRequest request,
        Func<string, CancellationToken, ValueTask> onDelta,
        CancellationToken cancellationToken) =>
        Task.FromException<GeminiChatResponse>(new GeminiProviderNotConfiguredException());
}
