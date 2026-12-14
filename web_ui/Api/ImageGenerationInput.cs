namespace web_ui.Api;

public sealed class ImageGenerationInput
{
    public string? Model { get; init; }
    public string? Prompt { get; init; }
    public int N { get; init; } = 1;
    public string? ResponseFormat { get; init; }
    public string? Size { get; init; }
    public string? User { get; init; }
}
