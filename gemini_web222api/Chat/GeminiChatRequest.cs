namespace gemini_web222api.Chat;

public sealed record GeminiChatRequest(
    string Model,
    IReadOnlyList<GeminiChatMessage> Messages,
    double? Temperature,
    int? MaxTokens,
    string? ReasoningEffort);
