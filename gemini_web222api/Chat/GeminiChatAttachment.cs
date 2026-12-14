namespace gemini_web222api.Chat;

public sealed record GeminiChatAttachment(byte[] Data, string MimeType, string FileName, int Kind);
