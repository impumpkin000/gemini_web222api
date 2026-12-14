namespace web_ui.Accounts;

public sealed record GeminiCookieEntry(
    string Name,
    string Value,
    string Domain = ".google.com",
    string Path = "/",
    DateTimeOffset? ExpiresAt = null,
    bool Secure = true)
{
    public static IReadOnlyList<GeminiCookieEntry> FromHeader(string cookieHeader)
    {
        if (cookieHeader.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
        {
            cookieHeader = cookieHeader["Cookie:".Length..];
        }

        var entries = new List<GeminiCookieEntry>();
        foreach (var item in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = item.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var name = item[..separator].Trim();
            var value = item[(separator + 1)..].Trim().Trim('"');
            if (name.Length == 0 || value.Length == 0)
            {
                continue;
            }

            var hostOnly = name.Equals("OSID", StringComparison.OrdinalIgnoreCase)
                || name.Equals("__Secure-OSID", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase);
            entries.Add(new GeminiCookieEntry(name, value, hostOnly ? "gemini.google.com" : ".google.com"));
        }

        return entries;
    }

    public static string BuildHeader(IEnumerable<GeminiCookieEntry> entries, Uri target)
    {
        var now = DateTimeOffset.UtcNow;
        var matching = entries
            .Where(cookie => !string.IsNullOrEmpty(cookie.Value)
                && (!cookie.ExpiresAt.HasValue || cookie.ExpiresAt > now)
                && (!cookie.Secure || target.Scheme == Uri.UriSchemeHttps)
                && PathMatches(target.AbsolutePath, cookie.Path)
                && DomainMatches(target.Host, cookie.Domain)
                && (!cookie.Name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase)
                    || !cookie.Domain.StartsWith(".", StringComparison.Ordinal) && cookie.Path == "/"))
            .OrderByDescending(cookie => cookie.Path.Length)
            .ThenBy(cookie => cookie.Domain.StartsWith(".", StringComparison.Ordinal))
            .GroupBy(cookie => cookie.Name, StringComparer.Ordinal)
            .Select(group => group.First());

        return string.Join("; ", matching.Select(cookie => $"{cookie.Name}={cookie.Value}"));
    }

    private static bool DomainMatches(string host, string domain)
    {
        var normalizedHost = host.TrimEnd('.').ToLowerInvariant();
        var normalizedDomain = domain.Trim().ToLowerInvariant();
        if (normalizedDomain.StartsWith(".", StringComparison.Ordinal))
        {
            var baseDomain = normalizedDomain[1..];
            return normalizedHost == baseDomain || normalizedHost.EndsWith($".{baseDomain}", StringComparison.Ordinal);
        }

        return normalizedHost == normalizedDomain;
    }

    private static bool PathMatches(string requestPath, string cookiePath)
    {
        cookiePath = string.IsNullOrEmpty(cookiePath) ? "/" : cookiePath;
        return requestPath == cookiePath
            || requestPath.StartsWith(cookiePath, StringComparison.Ordinal)
                && (cookiePath.EndsWith('/') || requestPath[cookiePath.Length] == '/');
    }
}
