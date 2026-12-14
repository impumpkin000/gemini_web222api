using System.Globalization;
using System.Text.RegularExpressions;
using web_ui;
using web_ui.Diagnostics;

namespace web_ui.Accounts;

public sealed class CookieAccountRefreshService(
    IHttpClientFactory httpClientFactory,
    CookieAccountStore accountStore,
    ILogger<CookieAccountRefreshService> logger) : BackgroundService
{

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RefreshAccountsAsync(stoppingToken);
        using var timer = new PeriodicTimer(GlobalConfig.CookieAccountRefreshInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RefreshAccountsAsync(stoppingToken);
        }
    }

    private async Task RefreshAccountsAsync(CancellationToken cancellationToken)
    {
        var accounts = await accountStore.GetAccountsForRefreshAsync(cancellationToken);
        foreach (var account in accounts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var refreshed = await RefreshCookieAsync(account, cancellationToken);
                var status = string.Equals(refreshed.Cookie, account.Cookie, StringComparison.Ordinal)
                    ? "checked"
                    : "updated";
                await accountStore.RecordCookieRefreshAsync(
                    account.Id,
                    refreshed.Cookie,
                    status,
                    DateTimeOffset.UtcNow,
                    cancellationToken,
                    refreshed.Cookies);
                logger.LogInformation(
                    "Automatic Gemini cookie refresh completed for account {AccountName} with status {RefreshStatus}.",
                    account.Name,
                    status);
            }
            catch (InvalidCookieException exception)
            {
                if (await accountStore.RemoveAsync(account.Id, cancellationToken))
                {
                    logger.LogWarning(exception, "Gemini account {AccountName} failed authentication refresh and was removed.", account.Name);
                }
                else
                {
                    logger.LogInformation(exception, "Gemini account {AccountName} was already removed after authentication refresh failed.", account.Name);
                }
            }
            catch (HttpRequestException exception)
            {
                await RecordFailureAsync(account, cancellationToken);
                logger.LogWarning(exception, "Automatic Gemini cookie refresh failed for account {AccountName}.", account.Name);
            }
            catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                await RecordFailureAsync(account, cancellationToken);
                logger.LogWarning(exception, "Automatic Gemini cookie refresh timed out for account {AccountName}.", account.Name);
            }
            catch (IOException exception)
            {
                await RecordFailureAsync(account, cancellationToken);
                logger.LogWarning(exception, "Automatic Gemini cookie refresh could not persist the account for {AccountName}.", account.Name);
            }
        }
    }

    private async Task<CookieRefreshResult> RefreshCookieAsync(CookieAccountRefreshEntry account, CancellationToken cancellationToken)
    {
        var receivedGeminiSessionPage = false;
        var receivedFoundRedirect = false;
        var receivedUnexpectedResponse = false;
        for (var accountIndex = 0; accountIndex < GlobalConfig.MaxGoogleAccountsPerGroup; accountIndex++)
        {
            var accountPath = accountIndex == 0 ? "" : $"u/{accountIndex}/";
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://gemini.google.com/{accountPath}app");
            GeminiBrowserRequestHeaders.Add(request, account.CookieHeaderFor(request.RequestUri!), accountIndex);

            using var response = await httpClientFactory.CreateClient("gemini-cookie-refresh")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            logger.LogDebug(
                "Gemini cookie refresh received HTTP {HttpStatus} for account {AccountName}, Google account index {AccountIndex}, response host {ResponseHost}.",
                (int)response.StatusCode,
                account.Name,
                accountIndex,
                response.RequestMessage?.RequestUri?.Host);
            if (response.StatusCode == System.Net.HttpStatusCode.Found)
            {
                receivedFoundRedirect = true;
                if (IsAuthenticationRedirect(response))
                {
                    throw new InvalidCookieException("Gemini rejected the saved session or redirected to sign-in.");
                }

                if (accountIndex == 0)
                {
                    continue;
                }

                break;
            }

            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                || IsAuthenticationRedirect(response))
            {
                throw new InvalidCookieException("Gemini rejected the saved session or redirected to sign-in.");
            }

            var responseUri = response.RequestMessage?.RequestUri;
            if (!response.IsSuccessStatusCode
                || responseUri is null
                || responseUri.Scheme != Uri.UriSchemeHttps
                || !responseUri.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase))
            {
                receivedUnexpectedResponse = true;
                continue;
            }

            receivedGeminiSessionPage = true;
            var page = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!GeminiSessionToken.TryExtract(page, out _))
            {
                continue;
            }

            var setCookieHeaders = response.Headers.TryGetValues("Set-Cookie", out var values)
                ? values
                : Array.Empty<string>();
            var refreshedCookies = MergeCookieEntries(
                account.Cookies ?? GeminiCookieEntry.FromHeader(account.Cookie),
                setCookieHeaders,
                response.RequestMessage?.RequestUri ?? request.RequestUri!);
            var refreshedCookie = string.Join("; ", refreshedCookies.Select(cookie => $"{cookie.Name}={cookie.Value}"));
            return new CookieRefreshResult(refreshedCookie, refreshedCookies);
        }

        if ((receivedFoundRedirect || receivedGeminiSessionPage) && !receivedUnexpectedResponse)
        {
            throw new InvalidCookieException("Gemini did not return an authenticated session token for any available account.");
        }

        throw new HttpRequestException("Gemini session refresh failed for every account index in the group.");
    }

    private static bool IsAuthenticationRedirect(HttpResponseMessage response)
    {
        if (response.Headers.Location is not { } location
            || response.RequestMessage?.RequestUri is not { } requestUri)
        {
            return false;
        }

        var target = location.IsAbsoluteUri ? location : new Uri(requestUri, location);
        return target.Scheme == Uri.UriSchemeHttps
            && (target.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase)
                || target.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase)
                    && (target.AbsolutePath.Contains("signin", StringComparison.OrdinalIgnoreCase)
                        || target.AbsolutePath.Contains("servicelogin", StringComparison.OrdinalIgnoreCase)));
    }

    private async Task RecordFailureAsync(CookieAccountRefreshEntry account, CancellationToken cancellationToken)
    {
        await accountStore.RecordCookieRefreshAsync(
            account.Id,
            account.Cookie,
            "failed",
            DateTimeOffset.UtcNow,
            cancellationToken,
            account.Cookies);
    }

    internal static List<GeminiCookieEntry> MergeCookieEntries(
        IReadOnlyList<GeminiCookieEntry> current,
        IEnumerable<string> setCookieHeaders,
        Uri responseUri)
    {
        var cookies = current.ToList();
        foreach (var header in setCookieHeaders)
        {
            var parts = header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            var separator = parts[0].IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var name = parts[0][..separator].Trim();
            var value = parts[0][(separator + 1)..].Trim().Trim('"');
            if (name.Length == 0 || name.Any(char.IsControl) || value.Any(character => char.IsControl(character) || character == ';'))
            {
                continue;
            }

            var domain = responseUri.Host.ToLowerInvariant();
            var domainWasSpecified = false;
            var path = "/";
            DateTimeOffset? expiresAt = null;
            var secure = name.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase);
            var delete = false;
            foreach (var attribute in parts.Skip(1))
            {
                var attributeSeparator = attribute.IndexOf('=');
                var attributeName = (attributeSeparator < 0 ? attribute : attribute[..attributeSeparator]).Trim();
                var attributeValue = attributeSeparator < 0 ? "" : attribute[(attributeSeparator + 1)..].Trim();
                if (attributeName.Equals("domain", StringComparison.OrdinalIgnoreCase) && attributeValue.Length > 0)
                {
                    domain = attributeValue.TrimStart('.').ToLowerInvariant();
                    domainWasSpecified = true;
                }
                else if (attributeName.Equals("path", StringComparison.OrdinalIgnoreCase) && attributeValue.StartsWith('/'))
                {
                    path = attributeValue;
                }
                else if (attributeName.Equals("secure", StringComparison.OrdinalIgnoreCase))
                {
                    secure = true;
                }
                else if (attributeName.Equals("max-age", StringComparison.OrdinalIgnoreCase)
                    && long.TryParse(attributeValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
                {
                    if (seconds <= 0)
                    {
                        delete = true;
                    }
                    else
                    {
                        expiresAt = DateTimeOffset.UtcNow.AddSeconds(seconds);
                    }
                }
                else if (attributeName.Equals("expires", StringComparison.OrdinalIgnoreCase)
                    && DateTimeOffset.TryParse(attributeValue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expiration))
                {
                    expiresAt = expiration;
                    delete |= expiration <= DateTimeOffset.UtcNow;
                }
            }

            var baseDomain = domain.TrimStart('.');
            if (baseDomain != "google.com" && !baseDomain.EndsWith(".google.com", StringComparison.Ordinal))
            {
                continue;
            }

            domain = domainWasSpecified ? $".{baseDomain}" : baseDomain;
            if (name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase)
                && (domainWasSpecified || path != "/" || !secure))
            {
                continue;
            }

            cookies.RemoveAll(existing => existing.Name.Equals(name, StringComparison.Ordinal)
                && existing.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase)
                && existing.Path.Equals(path, StringComparison.Ordinal));
            if (!delete && value.Length > 0)
            {
                cookies.Add(new GeminiCookieEntry(name, value, domain, path, expiresAt, secure));
            }
        }

        return cookies;
    }

    private sealed record CookieRefreshResult(string Cookie, IReadOnlyList<GeminiCookieEntry> Cookies);

    private sealed class InvalidCookieException(string message) : Exception(message);
}
