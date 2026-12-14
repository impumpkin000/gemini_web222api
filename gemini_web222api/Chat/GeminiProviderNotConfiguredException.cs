namespace gemini_web222api.Chat;

public sealed class GeminiProviderNotConfiguredException : Exception
{
    public GeminiProviderNotConfiguredException()
        : base("The Gemini provider is not configured.")
    {
    }
}
