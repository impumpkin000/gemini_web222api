namespace gemini_web222api.Chat;

public interface IGeminiChatClient
{
    bool IsConfigured { get; }

    Task<GeminiChatResponse> CompleteAsync(
        GeminiChatRequest request,
        CancellationToken cancellationToken);

    Task<GeminiChatResponse> CompleteStreamAsync(
        GeminiChatRequest request,
        Func<string, CancellationToken, ValueTask> onDelta,
        CancellationToken cancellationToken);
}
