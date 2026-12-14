namespace gemini_web222api.Chat;

public sealed record GeminiChatResponse(string Content, string Model, string FinishReason = "stop");
