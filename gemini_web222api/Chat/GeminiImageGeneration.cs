namespace gemini_web222api.Chat;

public sealed record GeminiGeneratedImage(byte[] Data, string ContentType, string FileName);

public sealed record GeminiImageGenerationResponse(string Model, IReadOnlyList<GeminiGeneratedImage> Images);

public interface IGeminiImageClient
{
    Task<GeminiImageGenerationResponse> GenerateImageAsync(
        string prompt,
        string requestedModel,
        CancellationToken cancellationToken);
}
