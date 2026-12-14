using System.Net;
using System.Text.RegularExpressions;
using web_ui;
using web_ui.Accounts;

namespace web_ui.Diagnostics;

public sealed record GeminiWebSessionProbeAccountResult(
    int AccountIndex,
    string Outcome,
    int? HttpStatus,
    string? PageHost,
    bool SessionTokenFound,
    string? PageTitle);

public sealed record GeminiWebSessionProbeGroupResult(
    string AccountName,
    int ValidAccountCount,
    int AccountIndexProbeCount,
    bool ScanCompleted,
    IReadOnlyList<GeminiWebSessionProbeAccountResult> Accounts);

public sealed record GeminiWebSessionProbeResult(
    string Outcome,
    int AccountGroupCount,
    int ValidAccountCount,
    int AccountIndexProbeCount,
    IReadOnlyList<GeminiWebSessionProbeGroupResult> Groups);

public sealed class GeminiWebSessionProbe(
    IHttpClientFactory httpClientFactory,
    CookieAccountStore accountStore,
    ILogger<GeminiWebSessionProbe> logger)
{
    private static readonly Regex PageTitlePattern = new("<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    public async Task<GeminiWebSessionProbeResult> ProbeAsync(CancellationToken cancellationToken)
    {
        var accounts = await accountStore.GetAccountsForRefreshAsync(cancellationToken);
        if (accounts.Count == 0)
        {
            return new GeminiWebSessionProbeResult("no_account", 0, 0, 0, []);
        }

        using var client = httpClientFactory.CreateClient("gemini");
        var groups = new List<GeminiWebSessionProbeGroupResult>(accounts.Count);
        foreach (var account in accounts)
        {
            var accountResults = new List<GeminiWebSessionProbeAccountResult>();
            var scanCompleted = true;
            for (var accountIndex = 0; accountIndex < GlobalConfig.MaxGoogleAccountsPerGroup; accountIndex++)
            {
                GeminiWebSessionProbeAccountResult result;
                try
                {
                    result = await ProbeAccountAsync(client, account.Name, account.CookieHeaderFor(
                        new Uri($"https://gemini.google.com/{(accountIndex == 0 ? "" : $"u/{accountIndex}/")}app")), accountIndex, cancellationToken);
                }
                catch (HttpRequestException exception)
                {
                    logger.LogWarning(
                        exception,
                        "Gemini session request failed for account group {AccountName}, Google account {AccountIndex}.",
                        account.Name,
                        accountIndex);
                    accountResults.Add(new GeminiWebSessionProbeAccountResult(
                        accountIndex, "request_error", null, null, false, null));
                    scanCompleted = false;
                    break;
                }
                catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(
                        exception,
                        "Gemini session request timed out for account group {AccountName}, Google account {AccountIndex}.",
                        account.Name,
                        accountIndex);
                    accountResults.Add(new GeminiWebSessionProbeAccountResult(
                        accountIndex, "request_error", null, null, false, null));
                    scanCompleted = false;
                    break;
                }

                accountResults.Add(result);
                if (result.Outcome == "account_not_found")
                {
                    break;
                }

                if (result.Outcome is "http_error" or "http_redirect")
                {
                    scanCompleted = false;
                    break;
                }
            }

            groups.Add(new GeminiWebSessionProbeGroupResult(
                account.Name,
                accountResults.Count(result => result.Outcome == "session_ready"),
                accountResults.Count,
                scanCompleted,
                accountResults));
        }

        return new GeminiWebSessionProbeResult(
            "completed",
            groups.Count,
            groups.Sum(group => group.ValidAccountCount),
            groups.Sum(group => group.AccountIndexProbeCount),
            groups);
    }

    private async Task<GeminiWebSessionProbeAccountResult> ProbeAccountAsync(
        HttpClient client,
        string accountName,
        string cookie,
        int accountIndex,
        CancellationToken cancellationToken)
    {
        var accountPath = accountIndex == 0 ? "" : $"u/{accountIndex}/";
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://gemini.google.com/{accountPath}app");
        GeminiBrowserRequestHeaders.Add(request, cookie, accountIndex);

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var requestUri = response.RequestMessage?.RequestUri;
        Uri? redirectUri = null;
        if (response.Headers.Location is { } location && requestUri is not null)
        {
            Uri.TryCreate(requestUri, location, out redirectUri);
        }

        var pageHost = redirectUri?.Host ?? requestUri?.Host;
        var tokenFound = GeminiSessionToken.TryExtract(body, out _);
        var title = PageTitlePattern.Match(body) is { Success: true } titleMatch
            ? WebUtility.HtmlDecode(titleMatch.Groups[1].Value.Trim())
            : null;
        var isRedirect = (int)response.StatusCode is >= 300 and < 400;
        var outcome = response.StatusCode == HttpStatusCode.Found
            ? "account_not_found"
            : response.StatusCode switch
            {
                HttpStatusCode.OK when string.Equals(pageHost, "gemini.google.com", StringComparison.OrdinalIgnoreCase) && tokenFound => "session_ready",
                HttpStatusCode.OK when string.Equals(pageHost, "gemini.google.com", StringComparison.OrdinalIgnoreCase) => "page_loaded_no_session_token",
                HttpStatusCode.OK => "redirected_away",
                _ when isRedirect && redirectUri is not null && !string.Equals(redirectUri.Host, "gemini.google.com", StringComparison.OrdinalIgnoreCase) => "redirected_away",
                _ when isRedirect => "http_redirect",
                _ => "http_error"
            };

        logger.LogInformation(
            "Gemini web session probe: account {AccountName}, Google account {AccountIndex}, outcome {Outcome}, HTTP {HttpStatus}, host {PageHost}, session token found {SessionTokenFound}",
            accountName,
            accountIndex,
            outcome,
            (int)response.StatusCode,
            pageHost,
            tokenFound);

        return new GeminiWebSessionProbeAccountResult(accountIndex, outcome, (int)response.StatusCode, pageHost, tokenFound, title);
    }
}
