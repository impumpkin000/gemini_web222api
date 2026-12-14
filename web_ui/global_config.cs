namespace web_ui;

public static class GlobalConfig
{
    public const int MaxRequestBodySizeBytes = 12 * 1024 * 1024;
    public const int MaxAttachmentSizeMiB = 8;
    public const int MaxAttachmentSizeBytes = MaxAttachmentSizeMiB * 1024 * 1024;
    public const int MaximumGeneratedImageDownloadSizeMiB = 10;
    public const int MaximumGeneratedImageDownloadSizeBytes = MaximumGeneratedImageDownloadSizeMiB * 1024 * 1024;
    public const int MaxGoogleAccountsPerGroup = 100;
    public const int MaximumGeminiImageRedirects = 5;
    public const int MaximumUsageHistoryEntries = 100_000;

    public static readonly TimeSpan GeminiRequestHandlerLifetime = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CookieAccountRefreshInterval = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan GeminiResponseBodyProgressInterval = TimeSpan.FromSeconds(15);
}
