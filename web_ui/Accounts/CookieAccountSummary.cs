namespace web_ui.Accounts;

public sealed record CookieAccountSummary(
    Guid Id,
    string Name,
    int CookieLength,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastCookieRefreshAt,
    string? LastCookieRefreshStatus,
    bool IsActive,
    int ActiveAccountIndex);
