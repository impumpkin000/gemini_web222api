namespace gemini_web222api.Chat;

public sealed record GeminiChatMessage(
    string Role,
    string Content,
    IReadOnlyList<GeminiChatAttachment>? Attachments = null);
