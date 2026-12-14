using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using gemini_web222api.Chat;
using gemini_web222api.Protocol;
using web_ui;
using web_ui.Accounts;

namespace web_ui.Diagnostics;

public sealed record GeminiWebModelInfo(
    string Name,
    string Id,
    int ModelNumber,
    int Capacity);

public sealed record GeminiWebModelCatalog(
    DateTimeOffset? RefreshedAt,
    IReadOnlyList<GeminiWebAccountModelCatalog> Accounts);

public sealed record GeminiWebAccountModelCatalog(
    Guid AccountId,
    string AccountName,
    IReadOnlyList<GeminiWebAccountIndexModelCatalog> GoogleAccounts);

public sealed record GeminiWebAccountIndexModelCatalog(
    int AccountIndex,
    DateTimeOffset? RefreshedAt,
    IReadOnlyList<GeminiWebModelInfo> Models);

public sealed record GeminiWebProtocolProbeResult(
    string AccountName,
    string Outcome,
    int SessionHttpStatus,
    bool SessionTokenFound,
    int? RpcHttpStatus,
    int RpcFrameCount,
    string? ResponsePreview,
    string? ResponseShape = null,
    [property: JsonIgnore] string? ResponseText = null,
    [property: JsonIgnore] string? Model = null,
    [property: JsonIgnore] IReadOnlyList<string>? ImageUrls = null,
    [property: JsonIgnore] string? Cookie = null,
    [property: JsonIgnore] int AccountIndex = 0,
    [property: JsonIgnore] IReadOnlyList<GeminiCookieEntry>? CookieEntries = null);

public sealed record GeminiWebProtocolProbeEvent(string Type, string? Text = null, int? StatusCode = null);

public sealed class GeminiQuotaExceededException(string message) : HttpRequestException(message);

public sealed class GeminiUpstreamUnavailableException(string message) : HttpRequestException(message);

public sealed class GeminiModelDiscoveryException(string message) : HttpRequestException(message);

public sealed class GeminiModelNotFoundException(string model)
    : Exception($"The model '{model}' does not exist.");

public sealed class GeminiWebProtocolProbe(
    IHttpClientFactory httpClientFactory,
    CookieAccountStore accountStore,
    ILogger<GeminiWebProtocolProbe> logger) : IGeminiChatClient, IGeminiImageClient
{
    private readonly object modelLock = new();
    private readonly HashSet<string> knownModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(Guid AccountId, int AccountIndex), Dictionary<string, GeminiWebModelInfo>> discoveredModels = new();
    private readonly Dictionary<(Guid AccountId, int AccountIndex), DateTimeOffset> accountModelsRefreshedAt = new();
    private readonly SemaphoreSlim modelRefreshGate = new(1, 1);
    private DateTimeOffset modelsRefreshedAt = DateTimeOffset.MinValue;

    public bool IsConfigured => true;

    public IReadOnlyList<string> KnownModels
    {
        get
        {
            lock (modelLock)
            {
                return knownModels.Order(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }
    }

    public async Task RefreshKnownModelsAsync(CancellationToken cancellationToken)
    {
        await modelRefreshGate.WaitAsync(cancellationToken);
        try
        {
            await RefreshModelsAsync(cancellationToken);
        }
        finally
        {
            modelRefreshGate.Release();
        }
    }

    public async Task RefreshAccountModelsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await modelRefreshGate.WaitAsync(cancellationToken);
        try
        {
            await RefreshModelsAsync(cancellationToken, accountId);
        }
        finally
        {
            modelRefreshGate.Release();
        }
    }

    public async Task<GeminiWebModelCatalog> GetAccountModelCatalogAsync(CancellationToken cancellationToken)
    {
        var accounts = await accountStore.ListAsync(cancellationToken);
        lock (modelLock)
        {
            var accountCatalogs = accounts.Select(account => new GeminiWebAccountModelCatalog(
                account.Id,
                account.Name,
                discoveredModels
                    .Where(pair => pair.Key.AccountId == account.Id)
                    .OrderBy(pair => pair.Key.AccountIndex)
                    .Select(pair => new GeminiWebAccountIndexModelCatalog(
                        pair.Key.AccountIndex,
                        accountModelsRefreshedAt.GetValueOrDefault(pair.Key),
                        pair.Value
                            .OrderBy(model => model.Key, StringComparer.OrdinalIgnoreCase)
                            .Select(model => new GeminiWebModelInfo(
                                model.Key,
                                model.Value.Id,
                                model.Value.ModelNumber,
                                model.Value.Capacity))
                            .ToArray()))
                    .ToArray()))
                .ToArray();

            var latestRefresh = accountModelsRefreshedAt.Values
                .Append(modelsRefreshedAt)
                .Max();
            return new GeminiWebModelCatalog(
                latestRefresh == DateTimeOffset.MinValue ? null : latestRefresh,
                accountCatalogs);
        }
    }

    private const int ThinkingLevelLow = 1;
    private const int ThinkingLevelMedium = 4;
    private const int ThinkingLevelHigh = 2;
    private static readonly TimeSpan ModelDiscoveryTimeout = TimeSpan.FromMinutes(2);
    private static readonly Regex ClientVersionPattern = new("boq_assistant-[^\\\"\\\\]+", RegexOptions.Compiled);
    private static readonly Regex ModelSlugPattern = new("^[a-z0-9][a-z0-9.-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex UploadPushIdPattern = new("\\\"qKIAYe\\\"\\s*:\\s*\\\"(?<token>[^\\\"]{4,400})\\\"", RegexOptions.Compiled);
    private static readonly Regex UploadPctxPattern = new("\\\"Ylro7b\\\"\\s*:\\s*\\\"(?<token>[^\\\"]{4,400})\\\"", RegexOptions.Compiled);
    private static readonly Regex QuotaErrorPattern = new(
        "RESOURCE_EXHAUSTED|quota.{0,40}(?:exceed|limit|reach|exhaust)|(?:exceed|reach).{0,40}quota|rate.?limit.{0,30}(?:exceed|reach)|daily limit.{0,30}(?:exceed|reach)|\\\"code\\\"\\s*:\\s*8",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task ValidateCookieAsync(
        string cookie,
        IReadOnlyList<GeminiCookieEntry>? cookieEntries,
        CancellationToken cancellationToken)
    {
        var cookies = cookieEntries ?? GeminiCookieEntry.FromHeader(cookie);
        using var client = httpClientFactory.CreateClient("gemini");
        for (var accountIndex = 0; accountIndex < GlobalConfig.MaxGoogleAccountsPerGroup; accountIndex++)
        {
            var uri = GetGeminiAccountUri(accountIndex, "app");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            AddBrowserHeaders(request, GeminiCookieEntry.BuildHeader(cookies, uri), accountIndex);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                || IsAuthenticationRedirect(response))
            {
                throw new GeminiInvalidCookieException("Gemini rejected the saved session or redirected to sign-in.");
            }

            if (response.StatusCode == HttpStatusCode.Found)
            {
                if (accountIndex == 0)
                {
                    continue;
                }

                break;
            }

            if (!response.IsSuccessStatusCode
                || response.RequestMessage?.RequestUri?.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase) != true)
            {
                throw new HttpRequestException($"Gemini session validation failed with HTTP {(int)response.StatusCode}.");
            }

            var page = await response.Content.ReadAsStringAsync(cancellationToken);
            if (GeminiSessionToken.TryExtract(page, out _))
            {
                return;
            }
        }

        throw new GeminiInvalidCookieException("Gemini did not return an authenticated session token for any available account.");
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

    public Task<GeminiWebProtocolProbeResult> ProbeAsync(CancellationToken cancellationToken) =>
        SendPromptAsync("Reply only with GEMINI_PROTOCOL_OK.", cancellationToken);

    public Task<GeminiWebProtocolProbeResult> ProbeStreamAsync(
        Func<GeminiWebProtocolProbeEvent, CancellationToken, ValueTask> onEvent,
        CancellationToken cancellationToken) =>
        SendPromptAsync("Reply only with GEMINI_PROTOCOL_OK.", cancellationToken, onEvent: onEvent);

    public Task<IReadOnlyList<string>> GetKnownModelsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(KnownModels);
    }

    private async Task RefreshModelsAsync(CancellationToken cancellationToken, Guid? accountId = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ModelDiscoveryTimeout);
        cancellationToken = timeout.Token;

        var accounts = await accountStore.GetAccountsForRefreshAsync(cancellationToken);
        if (accountId is { } requestedAccountId)
        {
            accounts = accounts.Where(account => account.Id == requestedAccountId).ToArray();
        }

        if (accounts.Count == 0)
        {
            if (accountId.HasValue)
            {
                throw new KeyNotFoundException($"Account {accountId.Value} was not found.");
            }

            throw new GeminiProviderNotConfiguredException();
        }

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Exception? lastAccountError = null;
        using var client = httpClientFactory.CreateClient("gemini");
        foreach (var account in accounts)
        {
            for (var accountIndex = 0; accountIndex < GlobalConfig.MaxGoogleAccountsPerGroup; accountIndex++)
            {
                if (accountId.HasValue && !await accountStore.ContainsAsync(account.Id, cancellationToken))
                {
                    throw new KeyNotFoundException($"Account {account.Id} was deleted during model discovery.");
                }

                using var pageRequest = new HttpRequestMessage(HttpMethod.Get, GetGeminiAccountUri(accountIndex, "app"));
                AddBrowserHeaders(pageRequest, account.CookieHeaderFor(pageRequest.RequestUri!), accountIndex);
                HttpResponseMessage pageResponse;
                try
                {
                    pageResponse = await client.SendAsync(pageRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                }
                catch (HttpRequestException exception)
                {
                    lastAccountError = exception;
                    logger.LogWarning(exception, "Gemini session request failed for account {AccountName}; trying the next configured account.", account.Name);
                    continue;
                }
                catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    lastAccountError = exception;
                    logger.LogWarning(exception, "Gemini session request timed out for account {AccountName}; trying the next configured account.", account.Name);
                    continue;
                }

                using var pageResponseLifetime = pageResponse;
                var finalUri = pageResponse.RequestMessage?.RequestUri;
                var finalHost = finalUri?.Host ?? "<none>";
                if (pageResponse.StatusCode == HttpStatusCode.Found)
                {
                    RemoveCachedAccountIndexesFrom(account.Id, accountIndex);
                    break;
                }

                if (!pageResponse.IsSuccessStatusCode
                    || finalUri is null
                    || !finalUri.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase))
                {
                    if (!pageResponse.IsSuccessStatusCode)
                    {
                        lastAccountError = new HttpRequestException(
                            $"Gemini session page returned HTTP {(int)pageResponse.StatusCode}.",
                            inner: null,
                            pageResponse.StatusCode);
                    }

                    logger.LogWarning(
                        "Skipping model discovery for account {AccountName}: session page returned HTTP {StatusCode} or redirected outside gemini.google.com (host {FinalHost}).",
                        account.Name,
                        (int)pageResponse.StatusCode,
                        finalHost);
                    continue;
                }

                string page;
                try
                {
                    page = await pageResponse.Content.ReadAsStringAsync(cancellationToken);
                }
                catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    lastAccountError = exception;
                    logger.LogWarning(exception, "Gemini session page read timed out for account {AccountName}; trying the next configured account.", account.Name);
                    continue;
                }

                if (!GeminiSessionToken.TryExtract(page, out var token))
                {
                    logger.LogWarning(
                        "Stopping model discovery for account {AccountName} at Google account {AccountIndex}: authenticated session token was not found in the {PageLength}-character page.",
                        account.Name,
                        accountIndex,
                        page.Length);
                    RemoveCachedAccountIndexesFrom(account.Id, accountIndex);
                    break;
                }

                try
                {
                    var accountModels = await RefreshAccountModelsAsync(
                        account.Id,
                        account.Name,
                        account.CookieHeaderFor(GetGeminiAccountUri(accountIndex, "app")),
                        accountIndex,
                        token,
                        client,
                        cancellationToken);
                    foreach (var name in accountModels)
                    {
                        found.Add(name);
                    }
                }
                catch (GoogleAccountIndexMissingException)
                {
                    RemoveCachedAccountIndexesFrom(account.Id, accountIndex);
                    break;
                }
                catch (Exception exception) when (exception is HttpRequestException or FormatException or JsonException)
                {
                    lastAccountError = exception;
                    logger.LogWarning(exception, "Gemini model discovery failed for account {AccountName}; trying the next configured account.", account.Name);
                }
                catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    lastAccountError = exception;
                    logger.LogWarning(exception, "Gemini model heartbeat timed out for account {AccountName}; trying the next configured account.", account.Name);
                }
            }
        }

        lock (modelLock)
        {
            if (!accountId.HasValue)
            {
                knownModels.Clear();
                modelsRefreshedAt = DateTimeOffset.UtcNow;
            }

            knownModels.UnionWith(found);
        }

        if (found.Count == 0)
        {
            if (lastAccountError is not null)
            {
                throw new HttpRequestException("Gemini model discovery failed for all configured accounts.", lastAccountError);
            }

            throw new GeminiModelDiscoveryException("Gemini returned no recognizable models. Check that the saved cookie is a complete, authenticated Gemini web session.");
        }

        logger.LogInformation(
            "Discovered {ModelCount} Gemini models from account heartbeats: {ModelNames}.",
            found.Count,
            string.Join(", ", found.Order(StringComparer.OrdinalIgnoreCase)));
    }

    public void RemoveAccountModels(Guid accountId)
    {
        lock (modelLock)
        {
            var staleKeys = discoveredModels.Keys.Where(key => key.AccountId == accountId).ToArray();
            foreach (var key in staleKeys)
            {
                discoveredModels.Remove(key);
                accountModelsRefreshedAt.Remove(key);
            }

            knownModels.Clear();
            knownModels.UnionWith(discoveredModels.Values.SelectMany(models => models.Keys));
        }
    }

    private void RemoveCachedAccountIndexesFrom(Guid accountId, int firstMissingIndex)
    {
        lock (modelLock)
        {
            var staleKeys = discoveredModels.Keys
                .Where(key => key.AccountId == accountId && key.AccountIndex >= firstMissingIndex)
                .ToArray();
            foreach (var key in staleKeys)
            {
                discoveredModels.Remove(key);
                accountModelsRefreshedAt.Remove(key);
            }

            knownModels.Clear();
            knownModels.UnionWith(discoveredModels.Values.SelectMany(models => models.Keys));
        }
    }

    private async Task<IReadOnlyList<string>> RefreshAccountModelsAsync(
        Guid accountId,
        string accountName,
        string cookie,
        int accountIndex,
        string token,
        HttpClient client,
        CancellationToken cancellationToken)
    {
        var rpcUri = GetGeminiAccountUri(accountIndex,
            "_/BardChatUi/data/batchexecute?rpcids=otAQ7b&hl=en&_reqid="
            + Random.Shared.Next(100000, 999999).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + $"&rt=c&source-path={GetEncodedSourcePath(accountIndex)}");
        using var rpcRequest = new HttpRequestMessage(HttpMethod.Post, rpcUri);
        AddBrowserHeaders(rpcRequest, cookie, accountIndex);
            rpcRequest.Headers.TryAddWithoutValidation("x-goog-ext-525001261-jspb", "[1,null,null,null,null,null,null,null,[4]]");
            rpcRequest.Headers.TryAddWithoutValidation("x-goog-ext-73010989-jspb", "[0]");
            var heartbeatRequest = new object?[] { new object?[] { new object?[] { "otAQ7b", "[1]", null, "generic" } } };
            rpcRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["f.req"] = JsonSerializer.Serialize(heartbeatRequest),
                ["at"] = token
            });

            using var rpcResponse = await client.SendAsync(rpcRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (rpcResponse.StatusCode == HttpStatusCode.Found)
            {
                throw new GoogleAccountIndexMissingException();
            }

            if (!rpcResponse.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Gemini model heartbeat failed for account {AccountName} with HTTP {StatusCode}.",
                    accountName,
                    (int)rpcResponse.StatusCode);
                throw new HttpRequestException(
                    $"Gemini model heartbeat failed with HTTP {(int)rpcResponse.StatusCode}.",
                    inner: null,
                    rpcResponse.StatusCode);
            }

            var responseBody = await rpcResponse.Content.ReadAsStringAsync(cancellationToken);
            var frames = GeminiWebResponseParser.ParseRpcFrames(responseBody);
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var discovered = new Dictionary<string, GeminiWebModelInfo>(StringComparer.OrdinalIgnoreCase);
            var matchingFrameCount = 0;
            var totalModelEntryCount = 0;
            var entryDiagnostics = new List<string>();
            foreach (var frame in frames)
            {
            if (!string.Equals(frame.RpcId, "otAQ7b", StringComparison.Ordinal))
            {
                continue;
            }

            matchingFrameCount++;
            using var resultDocument = frame.Result.ValueKind == JsonValueKind.String
                ? JsonDocument.Parse(frame.Result.GetString()!)
                : JsonDocument.Parse(frame.Result.GetRawText());
            var result = resultDocument.RootElement;
            if (result.ValueKind != JsonValueKind.Array || result.GetArrayLength() <= 15
                || result[15].ValueKind != JsonValueKind.Array)
            {
                logger.LogWarning(
                    "{Diagnostic}",
                    $"Gemini heartbeat frame for account {accountName} has an unexpected model-list shape (result kind {result.ValueKind}, array length {(result.ValueKind == JsonValueKind.Array ? result.GetArrayLength() : 0)}, field 15 kind {(result.ValueKind == JsonValueKind.Array && result.GetArrayLength() > 15 ? result[15].ValueKind : JsonValueKind.Undefined)}).");
                continue;
            }

            var capacity = GetHeartbeatCapacity(result);
            var entries = result[15].EnumerateArray().ToArray();
            totalModelEntryCount += entries.Length;
            for (var entryIndex = 0; entryIndex < entries.Length; entryIndex++)
            {
                var entry = entries[entryIndex];
                var displayName = GetHeartbeatModelName(entry);
                var id = GetHeartbeatModelId(entry);
                var entrySummary = $"entry {entryIndex}: array length {(entry.ValueKind == JsonValueKind.Array ? entry.GetArrayLength() : 0)}, name candidates [{GetHeartbeatNameFieldSummary(entry)}], selected name {GetSafeHeartbeatPreview(displayName)}, valid model ID {id is not null}";
                entryDiagnostics.Add(entrySummary);
                if (displayName is null)
                {
                    continue;
                }

                var slug = Regex.Replace(displayName.Trim().ToLowerInvariant(), "[^a-z0-9.-]+", "-").Trim('-');
                if (slug.StartsWith("gemini-", StringComparison.Ordinal))
                {
                    slug = slug[7..];
                }

                if (!ModelSlugPattern.IsMatch(slug))
                {
                    logger.LogWarning(
                        "Ignoring Gemini heartbeat name for account {AccountName}: normalized name {NormalizedName} does not match the allowed model-name format.",
                        accountName,
                        slug.Length <= 80 ? slug : slug[..80]);
                    continue;
                }

                var name = $"gemini-{slug}";
                var modelNumber = GetHeartbeatModelNumber(entry);

                if (id is not null)
                {
                    found.Add(name);
                    var modelInfo = new GeminiWebModelInfo(name, id, modelNumber, capacity);
                    discovered[name] = modelInfo;

                    var category = GetHeartbeatCategory(entry);
                    if (!string.IsNullOrWhiteSpace(category))
                    {
                        var categoryNormalized = Regex.Replace(category.Trim().ToLowerInvariant(), "[^a-z0-9]+", " ").Trim();
                        if (categoryNormalized.Contains("flash lite", StringComparison.Ordinal))
                        {
                            discovered["gemini-flash-lite"] = modelInfo;
                        }
                        else if (categoryNormalized.Contains("flash", StringComparison.Ordinal)
                            || categoryNormalized.Contains("hydrogen", StringComparison.Ordinal))
                        {
                            discovered["gemini-flash"] = modelInfo;
                        }
                        else if (categoryNormalized.Contains("pro", StringComparison.Ordinal)
                            || categoryNormalized.Contains("neon", StringComparison.Ordinal))
                        {
                            discovered["gemini-pro"] = modelInfo;
                        }
                    }

                    if (Regex.IsMatch(name, "^gemini-(?:[0-9]+-)?neon$", RegexOptions.IgnoreCase))
                    {
                        discovered["gemini-pro"] = modelInfo;
                    }
                    if (Regex.IsMatch(name, "^gemini-(?:[0-9]+-)?hydrogen$", RegexOptions.IgnoreCase))
                    {
                        discovered["gemini-flash"] = modelInfo;
                    }
                }
            }
        }

        lock (modelLock)
        {
            discoveredModels[(accountId, accountIndex)] = discovered;
            accountModelsRefreshedAt[(accountId, accountIndex)] = DateTimeOffset.UtcNow;
        }

        if (matchingFrameCount == 0)
        {
            logger.LogWarning(
                "Gemini heartbeat response for account {AccountName} contained no otAQ7b frame.",
                accountName);
        }

        if (found.Count == 0)
        {
            logger.LogWarning(
                "Gemini heartbeat returned no recognizable models for account {AccountName}; matching frames {MatchingFrameCount}, model-list entries {EntryCount}. Entry diagnostics: {EntryDiagnostics}",
                accountName,
                matchingFrameCount,
                totalModelEntryCount,
                string.Join(" | ", entryDiagnostics));
        }
        else
        {
            logger.LogInformation(
                "Discovered {ModelCount} Gemini models from account {AccountName} heartbeat (model=id): {Models}.",
                discovered.Count,
                accountName,
                string.Join(", ", discovered
                    .OrderBy(model => model.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(model => $"{model.Key}={model.Value.Id}")));
        }

        return found.ToArray();
    }

    private static string GetHeartbeatNameFieldSummary(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Array)
        {
            return "<not-array>";
        }

        return string.Join("; ", new[] { 0, 1, 10, 11, 12, 19 }
            .Where(index => index < entry.GetArrayLength() && entry[index].ValueKind == JsonValueKind.String)
            .Select(index => $"{index}=[{GetSafeHeartbeatPreview(entry[index].GetString())}]"));
    }

    private static string GetSafeHeartbeatPreview(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "<empty>";
        }

        var trimmed = value.Trim();
        var preview = new string(trimmed.Take(80).Select(character => char.IsControl(character) ? ' ' : character).ToArray());
        return preview + (trimmed.Length > 80 ? "..." : "");
    }

    private static string? GetHeartbeatModelName(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var index in new[] { 19, 12, 11, 1 })
        {
            if (index >= entry.GetArrayLength() || entry[index].ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var value = entry[index].GetString()?.Trim();
            if (string.IsNullOrEmpty(value)
                || (index is 12 or 11 && LooksLikeModelDescription(value)))
            {
                continue;
            }

            return value;
        }

        return null;
    }

    private static string? GetHeartbeatModelId(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() == 0
            || entry[0].ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var id = entry[0].GetString()?.Trim();
        return id is not null && id.Length == 16 && id.All(character =>
            (character >= '0' && character <= '9') || (character >= 'a' && character <= 'f'))
            ? id
            : null;
    }

    private static string? GetHeartbeatCategory(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var index in new[] { 1, 10 })
        {
            if (index < entry.GetArrayLength() && entry[index].ValueKind == JsonValueKind.String)
            {
                var category = entry[index].GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(category))
                {
                    return category;
                }
            }
        }

        return null;
    }

    private static int GetHeartbeatModelNumber(JsonElement entry)
    {
        foreach (var index in new[] { 17, 9 })
        {
            if (entry.ValueKind == JsonValueKind.Array && index < entry.GetArrayLength()
                && entry[index].ValueKind == JsonValueKind.Number
                && entry[index].TryGetInt32(out var number)
                && number > 0)
            {
                return number;
            }
        }

        return 1;
    }

    private static int GetHeartbeatCapacity(JsonElement result)
    {
        foreach (var index in new[] { 17, 16 })
        {
            if (index < result.GetArrayLength()
                && result[index].ValueKind == JsonValueKind.Number
                && result[index].TryGetInt32(out var capacity)
                && capacity > 0)
            {
                return capacity;
            }
        }

        return 2;
    }

    private static bool LooksLikeModelDescription(string value) =>
        value.Split(' ').Length > 3
        || value.IndexOfAny(['&', ',', ':', ';', '!', '?', '/', '(', ')']) >= 0
        || value.Split(' ').Skip(1).Any(word => word.Length > 0 && char.IsLower(word[0]));

    public async Task<GeminiChatResponse> CompleteAsync(
        GeminiChatRequest request,
        CancellationToken cancellationToken)
    {
        var prompt = string.Join("\n\n", request.Messages.Select(message => $"{message.Role}: {message.Content}"));
        var attachments = request.Messages.SelectMany(message => message.Attachments ?? Array.Empty<GeminiChatAttachment>()).ToArray();
        var result = await SendPromptAsync(prompt, cancellationToken, attachments, request.Model, request.ReasoningEffort);
        if (result.Outcome == "no_account")
        {
            throw new GeminiProviderNotConfiguredException();
        }

        if (result.Outcome == "quota_exceeded")
        {
            throw new GeminiQuotaExceededException("All configured Gemini accounts reported quota exhaustion.");
        }

        if (result.Outcome == "upstream_unavailable")
        {
            throw new GeminiUpstreamUnavailableException("Gemini returned a temporary upstream error.");
        }

        if (result.Outcome != "rpc_response_parsed" || result.ResponseText is null)
        {
            throw new HttpRequestException($"Gemini web request did not complete successfully ({result.Outcome}).");
        }

        return new GeminiChatResponse(result.ResponseText, result.Model ?? request.Model);
    }

    public async Task<GeminiChatResponse> CompleteStreamAsync(
        GeminiChatRequest request,
        Func<string, CancellationToken, ValueTask> onDelta,
        CancellationToken cancellationToken)
    {
        var prompt = string.Join("\n\n", request.Messages.Select(message => $"{message.Role}: {message.Content}"));
        var attachments = request.Messages.SelectMany(message => message.Attachments ?? Array.Empty<GeminiChatAttachment>()).ToArray();
        var emittedText = new StringBuilder();
        GeminiWebProtocolProbeResult result;
        try
        {
            result = await SendPromptAsync(
                prompt,
                cancellationToken,
                attachments,
                request.Model,
                request.ReasoningEffort,
                async (probeEvent, token) =>
                {
                    if (probeEvent.Type == "delta" && !string.IsNullOrEmpty(probeEvent.Text))
                    {
                        await onDelta(probeEvent.Text, token);
                        emittedText.Append(probeEvent.Text);
                    }
                });
        }
        catch (Exception exception) when (exception is FormatException or JsonException or InvalidOperationException)
        {
            throw new HttpRequestException("Gemini returned an invalid streaming response.", exception);
        }

        if (result.Outcome == "no_account")
        {
            throw new GeminiProviderNotConfiguredException();
        }

        if (result.Outcome == "quota_exceeded")
        {
            throw new GeminiQuotaExceededException("All configured Gemini accounts reported quota exhaustion.");
        }

        if (result.Outcome == "upstream_unavailable")
        {
            throw new GeminiUpstreamUnavailableException("Gemini returned a temporary upstream error.");
        }

        if (result.Outcome != "rpc_response_parsed" || result.ResponseText is null)
        {
            throw new HttpRequestException($"Gemini web request did not complete successfully ({result.Outcome}).");
        }

        var emittedTextValue = emittedText.ToString();
        if (result.ResponseText.StartsWith(emittedTextValue, StringComparison.Ordinal))
        {
            var remainingText = result.ResponseText[emittedTextValue.Length..];
            if (remainingText.Length > 0)
            {
                await onDelta(remainingText, cancellationToken);
            }
        }
        else if (!string.Equals(result.ResponseText, emittedTextValue, StringComparison.Ordinal))
        {
            await onDelta(result.ResponseText, cancellationToken);
        }

        return new GeminiChatResponse(result.ResponseText, result.Model ?? request.Model);
    }

    public async Task<GeminiImageGenerationResponse> GenerateImageAsync(
        string prompt,
        string requestedModel,
        CancellationToken cancellationToken)
    {
        var result = await SendPromptAsync(prompt, cancellationToken, requestedModel: requestedModel);
        if (result.Outcome == "no_account")
        {
            throw new GeminiProviderNotConfiguredException();
        }

        if (result.Outcome == "quota_exceeded")
        {
            throw new GeminiQuotaExceededException("All configured Gemini accounts reported quota exhaustion.");
        }

        if (result.Outcome == "upstream_unavailable")
        {
            throw new GeminiUpstreamUnavailableException("Gemini returned a temporary upstream error.");
        }

        if (result.Outcome != "rpc_response_parsed")
        {
            throw new HttpRequestException($"Gemini web image request did not complete successfully ({result.Outcome}).");
        }

        if (result.ImageUrls is not { Count: > 0 })
        {
            throw new HttpRequestException("Gemini completed the request without returning a generated image.");
        }

        using var client = httpClientFactory.CreateClient("gemini-images");
        var images = new List<GeminiGeneratedImage>();
        if (string.IsNullOrWhiteSpace(result.Cookie))
        {
            throw new InvalidDataException("The selected Gemini account cookie was not available for image download.");
        }

        foreach (var imageUrl in result.ImageUrls)
        {
            var (data, contentType) = await DownloadGeneratedImageAsync(
                client,
                imageUrl,
                result.CookieEntries ?? GeminiCookieEntry.FromHeader(result.Cookie),
                result.AccountIndex,
                cancellationToken);
            images.Add(new GeminiGeneratedImage(data, contentType, $"image-{images.Count + 1}.{GetImageExtension(contentType)}"));
        }

        return new GeminiImageGenerationResponse(result.Model ?? requestedModel, images);
    }

    private async Task<GeminiWebProtocolProbeResult> SendPromptAsync(
        string prompt,
        CancellationToken cancellationToken,
        IReadOnlyList<GeminiChatAttachment>? attachments = null,
        string? requestedModel = null,
        string? reasoningEffort = null,
        Func<GeminiWebProtocolProbeEvent, CancellationToken, ValueTask>? onEvent = null)
    {
        using var logScope = logger.BeginScope(new Dictionary<string, object>
        {
            ["GeminiOperationId"] = Guid.NewGuid().ToString("N")
        });
        var requestTimer = System.Diagnostics.Stopwatch.StartNew();
        var attachmentCount = attachments?.Count ?? 0;
        logger.LogInformation(
            "Starting Gemini request for model {Model} with {AttachmentCount} attachments.",
            requestedModel,
            attachmentCount);

        var accounts = await accountStore.GetAccountsForRefreshAsync(cancellationToken);
        logger.LogInformation("Gemini request found {AccountCount} configured account groups.", accounts.Count);
        if (accounts.Count == 0)
        {
            return new GeminiWebProtocolProbeResult("", "no_account", 0, false, null, 0, null);
        }

        var lastCompletedAccountIndex = accounts.ToList().FindIndex(account => account.IsActive);
        if (lastCompletedAccountIndex >= 0)
        {
            accounts = Enumerable.Range(1, accounts.Count)
                .Select(offset => accounts[(lastCompletedAccountIndex + offset) % accounts.Count])
                .ToArray();
        }

        var hasAccountWithRequestedModel = requestedModel is not null
            && accounts.Any(account => GetCachedAccountIndexes(account.Id)
                .Any(accountIndex => SupportsModel(account.Id, accountIndex, requestedModel)));
        GeminiWebProtocolProbeResult? lastQuotaResult = null;
        GeminiWebProtocolProbeResult? lastAccountNotFoundResult = null;
        foreach (var account in accounts)
        {
            var accountIndexes = GetCachedAccountIndexes(account.Id);
            if (accountIndexes.Length == 0)
            {
                logger.LogInformation(
                    "Skipping Gemini account group {AccountName} because no child accounts are present in the model catalog cache.",
                    account.Name);
                continue;
            }

            if (account.IsActive && account.ActiveAccountIndex < GlobalConfig.MaxGoogleAccountsPerGroup)
            {
                accountIndexes = accountIndexes
                    .OrderBy(index => index > account.ActiveAccountIndex
                        ? index - account.ActiveAccountIndex
                        : GlobalConfig.MaxGoogleAccountsPerGroup + index - account.ActiveAccountIndex)
                    .ToArray();
            }

            foreach (var accountIndex in accountIndexes)
            {
                if (hasAccountWithRequestedModel
                    && requestedModel is not null
                    && !SupportsModel(account.Id, accountIndex, requestedModel))
                {
                    logger.LogInformation(
                        "Skipping Gemini account group {AccountName}, Google account {AccountIndex} because it does not support requested model {Model}.",
                        account.Name,
                        accountIndex,
                        requestedModel);
                    continue;
                }

                GeminiWebProtocolProbeResult result;
                try
                {
                    result = await SendPromptForAccountAsync(
                        prompt,
                        account.Id,
                        account.Name,
                        account.Cookie,
                        accountIndex,
                        cancellationToken,
                        attachments,
                        requestedModel,
                        reasoningEffort,
                        onEvent,
                        account.Cookies ?? GeminiCookieEntry.FromHeader(account.Cookie));
                }
                catch (GoogleAccountIndexMissingException)
                {
                    result = new GeminiWebProtocolProbeResult(
                        account.Name, "account_not_found", 302, false, null, 0, null, AccountIndex: accountIndex);
                }
                catch (HttpRequestException exception)
                {
                    logger.LogWarning(exception,
                        "Gemini request failed for account group {AccountName}, Google account {AccountIndex}; not switching accounts.",
                        account.Name,
                        accountIndex);
                    return new GeminiWebProtocolProbeResult(
                        account.Name, "rpc_http_error", 0, false, null, 0, null, AccountIndex: accountIndex);
                }

                if (result.Outcome == "rpc_response_parsed")
                {
                    await accountStore.SetActiveAsync(account.Id, accountIndex, cancellationToken);
                    logger.LogInformation(
                        "Gemini request completed successfully for account group {AccountName}, Google account {AccountIndex}, after {ElapsedMilliseconds} ms.",
                        account.Name,
                        accountIndex,
                        requestTimer.ElapsedMilliseconds);
                    return result;
                }

                if (result.Outcome == "account_not_found")
                {
                    lastAccountNotFoundResult = result;
                    logger.LogWarning(
                        "Gemini request could not find Google account {AccountIndex} in account group {AccountName}; trying the next configured account group.",
                        accountIndex,
                        account.Name);
                    break;
                }

                if (result.Outcome != "quota_exceeded")
                {
                    logger.LogWarning(
                        "Gemini request for account group {AccountName}, Google account {AccountIndex} returned {Outcome}; not switching accounts.",
                        account.Name,
                        accountIndex,
                        result.Outcome);
                    return result;
                }

                lastQuotaResult = result;
                logger.LogWarning(
                    "Gemini request for account group {AccountName}, Google account {AccountIndex} reported quota exhaustion; trying the next account.",
                    account.Name,
                    accountIndex);
            }
        }

        var finalResult = lastQuotaResult
            ?? lastAccountNotFoundResult
            ?? new GeminiWebProtocolProbeResult("", "no_account", 0, false, null, 0, null);
        logger.LogWarning(
            "Gemini request ended with outcome {Outcome} after trying configured accounts; elapsed {ElapsedMilliseconds} ms.",
            finalResult.Outcome,
            requestTimer.ElapsedMilliseconds);
        return finalResult;
    }

    private async Task<GeminiWebProtocolProbeResult> SendPromptForAccountAsync(
        string prompt,
        Guid accountId,
        string accountName,
        string cookie,
        int accountIndex,
        CancellationToken cancellationToken,
        IReadOnlyList<GeminiChatAttachment>? attachments = null,
        string? requestedModel = null,
        string? reasoningEffort = null,
        Func<GeminiWebProtocolProbeEvent, CancellationToken, ValueTask>? onEvent = null,
        IReadOnlyList<GeminiCookieEntry>? cookieEntries = null)
    {
        cookieEntries ??= GeminiCookieEntry.FromHeader(cookie);
        (string Name, string Cookie)? account = (accountName, cookie);
        using var client = httpClientFactory.CreateClient("gemini");
        using var pageRequest = new HttpRequestMessage(HttpMethod.Get, GetGeminiAccountUri(accountIndex, "app"));
        AddBrowserHeaders(pageRequest, GeminiCookieEntry.BuildHeader(cookieEntries, pageRequest.RequestUri!), accountIndex);
        var sessionTimer = System.Diagnostics.Stopwatch.StartNew();
        logger.LogInformation(
            "Requesting Gemini session page for account group {AccountName}, Google account {AccountIndex}.",
            accountName,
            accountIndex);
        using var pageResponse = await client.SendAsync(pageRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        logger.LogInformation(
            "Gemini session page headers received with HTTP {StatusCode} after {ElapsedMilliseconds} ms for account group {AccountName}, Google account {AccountIndex}.",
            (int)pageResponse.StatusCode,
            sessionTimer.ElapsedMilliseconds,
            accountName,
            accountIndex);
        if (pageResponse.StatusCode == HttpStatusCode.Found)
        {
            var redirectTarget = "(missing or invalid Location header)";
            if (pageResponse.Headers.Location is { } location
                && pageRequest.RequestUri is { } requestUri
                && Uri.TryCreate(requestUri, location, out var redirectUri))
            {
                var safeRedirectUri = new UriBuilder(redirectUri)
                {
                    UserName = "",
                    Password = "",
                    Query = "",
                    Fragment = ""
                }.Uri;
                redirectTarget = safeRedirectUri.GetLeftPart(UriPartial.Path);
            }

            logger.LogWarning(
                "Gemini session page returned HTTP 302 with redirect target {RedirectTarget} for account group {AccountName}, Google account {AccountIndex}.",
                redirectTarget,
                accountName,
                accountIndex);
            return LogAndReturn(new GeminiWebProtocolProbeResult(
                account.Value.Name, "account_not_found", (int)pageResponse.StatusCode, false, null, 0, null, AccountIndex: accountIndex));
        }

        if (!pageResponse.IsSuccessStatusCode
            || pageResponse.RequestMessage?.RequestUri?.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase) != true)
        {
            var outcome = "session_http_error";
            if (!pageResponse.IsSuccessStatusCode)
            {
                var sessionErrorBody = await pageResponse.Content.ReadAsStringAsync(cancellationToken);
                if (QuotaErrorPattern.IsMatch(sessionErrorBody))
                {
                    outcome = "quota_exceeded";
                }
            }

            return LogAndReturn(new GeminiWebProtocolProbeResult(
                account.Value.Name, outcome, (int)pageResponse.StatusCode, false, null, 0, null, AccountIndex: accountIndex));
        }

        var page = await pageResponse.Content.ReadAsStringAsync(cancellationToken);
        logger.LogInformation(
            "Gemini session page body read completed with {PageLength} characters after {ElapsedMilliseconds} ms for account group {AccountName}, Google account {AccountIndex}.",
            page.Length,
            sessionTimer.ElapsedMilliseconds,
            accountName,
            accountIndex);
        if (!GeminiSessionToken.TryExtract(page, out var token))
        {
            return LogAndReturn(new GeminiWebProtocolProbeResult(
                account.Value.Name, "session_token_missing", (int)pageResponse.StatusCode, false, null, 0, null, AccountIndex: accountIndex));
        }

        cookieEntries = await PersistResponseCookiesAsync(accountId, cookieEntries, pageResponse, cancellationToken);
        if (requestedModel is null)
        {
            requestedModel = GetDefaultModelForProbe(accountId, accountName, accountIndex);
        }

        var uploadedAttachments = new List<(GeminiChatAttachment Attachment, string Reference)>();
        if (attachments is { Count: > 0 })
        {
            var pushIdMatch = UploadPushIdPattern.Match(page);
            if (!pushIdMatch.Success)
            {
                throw new HttpRequestException("Gemini upload parameters were not present in the session page.");
            }

            var pctxMatch = UploadPctxPattern.Match(page);
            for (var attachmentIndex = 0; attachmentIndex < attachments.Count; attachmentIndex++)
            {
                var attachment = attachments[attachmentIndex];
                var uploadTimer = System.Diagnostics.Stopwatch.StartNew();
                logger.LogInformation(
                    "Starting Gemini attachment upload {AttachmentIndex}/{AttachmentCount} ({AttachmentBytes} bytes) for account group {AccountName}, Google account {AccountIndex}.",
                    attachmentIndex + 1,
                    attachments.Count,
                    attachment.Data.Length,
                    accountName,
                    accountIndex);
                var reference = await UploadAttachmentAsync(
                    client,
                    accountIndex,
                    pushIdMatch.Groups["token"].Value,
                    attachment,
                    cancellationToken,
                    cookieEntries);
                uploadedAttachments.Add((attachment, reference));
                logger.LogInformation(
                    "Gemini attachment upload {AttachmentIndex}/{AttachmentCount} succeeded with {AttachmentBytes} bytes after {ElapsedMilliseconds} ms for account group {AccountName}, Google account {AccountIndex}.",
                    attachmentIndex + 1,
                    attachments.Count,
                    attachment.Data.Length,
                    uploadTimer.ElapsedMilliseconds,
                    accountName,
                    accountIndex);
            }
        }

        var clientVersion = ClientVersionPattern.Match(page);
        var requestId = Random.Shared.Next(100000, 999999);
        var requestUuid = Guid.NewGuid().ToString("D").ToUpperInvariant();
        var query = $"hl=en&source-path={GetEncodedSourcePath(accountIndex)}&_reqid={requestId}&rt=c";
        if (clientVersion.Success)
        {
            query = $"bl={Uri.EscapeDataString(clientVersion.Value)}&{query}";
        }
        var rpcUri = GetGeminiAccountUri(accountIndex, $"_/BardChatUi/data/assistant.lamda.BardFrontendService/StreamGenerate?{query}");
        using var rpcRequest = new HttpRequestMessage(HttpMethod.Post, rpcUri);
        AddBrowserHeaders(rpcRequest, GeminiCookieEntry.BuildHeader(cookieEntries, rpcUri), accountIndex);
        rpcRequest.Headers.TryAddWithoutValidation("x-goog-ext-525005358-jspb", $"[\"{requestUuid}\",1]");

        var (modelName, suffixEffort) = SplitModelThinkingSuffix(requestedModel);
        var resolvedModelName = ResolveModelName(modelName);
        var thinkingLevel = ResolveThinkingLevel(suffixEffort ?? reasoningEffort);
        var modelInfo = GetModelInfoById(accountId, accountIndex, modelName)
            ?? GetModelInfo(accountId, accountIndex, resolvedModelName)
            ?? throw new GeminiModelNotFoundException(modelName);
        var upstreamModelId = modelInfo.Id;

        if (thinkingLevel is null)
        {
            var modelHeader = new object?[]
            {
                1, null, null, null, upstreamModelId, null, null, 0,
                new[] { 4 }, null, null, modelInfo.Capacity
            };
            rpcRequest.Headers.TryAddWithoutValidation(
                "x-goog-ext-525001261-jspb",
                JsonSerializer.Serialize(modelHeader));
        }
        else
        {
            var modelHeader = new object?[]
            {
                1, null, null, null, upstreamModelId, null, null, 0,
                new[] { 4, 5, 6, 8 }, null, null, modelInfo.Capacity,
                null, null, modelInfo.ModelNumber, thinkingLevel, requestUuid
            };
            rpcRequest.Headers.TryAddWithoutValidation(
                "x-goog-ext-525001261-jspb",
                JsonSerializer.Serialize(modelHeader));
            rpcRequest.Headers.TryAddWithoutValidation("x-goog-ext-73010989-jspb", "[0]");
            rpcRequest.Headers.TryAddWithoutValidation("x-goog-ext-73010990-jspb", "[0,0,0]");
        }

        var rpcRequestData = BuildRequest(requestUuid, prompt, uploadedAttachments, modelInfo.ModelNumber, thinkingLevel);
        rpcRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["f.req"] = JsonSerializer.Serialize(new object?[] { null, JsonSerializer.Serialize(rpcRequestData) }),
            ["at"] = token
        });

        var rpcTimer = System.Diagnostics.Stopwatch.StartNew();
        logger.LogInformation(
            "Sending Gemini StreamGenerate request for account group {AccountName}, Google account {AccountIndex}, with {AttachmentCount} uploaded attachments.",
            accountName,
            accountIndex,
            uploadedAttachments.Count);
        using var rpcResponse = await client.SendAsync(rpcRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (rpcResponse.IsSuccessStatusCode)
        {
            cookieEntries = await PersistResponseCookiesAsync(accountId, cookieEntries, rpcResponse, cancellationToken);
        }

        logger.LogInformation(
            "Gemini StreamGenerate response headers received with HTTP {StatusCode} after {ElapsedMilliseconds} ms for account group {AccountName}, Google account {AccountIndex}; content length {ContentLength}.",
            (int)rpcResponse.StatusCode,
            rpcTimer.ElapsedMilliseconds,
            accountName,
            accountIndex,
            rpcResponse.Content.Headers.ContentLength);
        if (onEvent is not null)
        {
            await onEvent(new GeminiWebProtocolProbeEvent("upstream", StatusCode: (int)rpcResponse.StatusCode), cancellationToken);
        }

        if (!rpcResponse.IsSuccessStatusCode)
        {
            var rpcErrorBody = await ReadRpcResponseBodyAsync(
                rpcResponse.Content,
                accountName,
                accountIndex,
                (int)rpcResponse.StatusCode,
                cancellationToken);
            var outcome = QuotaErrorPattern.IsMatch(rpcErrorBody)
                ? "quota_exceeded"
                : rpcResponse.StatusCode == HttpStatusCode.Found
                    ? "account_not_found"
                    : "rpc_http_error";
            return LogAndReturn(new GeminiWebProtocolProbeResult(
                account.Value.Name, outcome, (int)pageResponse.StatusCode, true, (int)rpcResponse.StatusCode, 0, null, AccountIndex: accountIndex));
        }

        var streamParser = onEvent is null ? null : new GeminiWebResponseStreamParser();
        var streamParseFailed = false;
        var streamedText = "";
        var firstTextDeltaLogged = false;
        var responseBody = await ReadRpcResponseBodyAsync(
            rpcResponse.Content,
            accountName,
            accountIndex,
            (int)rpcResponse.StatusCode,
            cancellationToken,
            streamParser is null
                ? null
                : async (chunk, token) =>
                {
                    if (streamParseFailed)
                    {
                        return;
                    }

                    IReadOnlyList<GeminiWebRpcFrame> parsedFrames;
                    try
                    {
                        parsedFrames = streamParser.Append(chunk.Span);
                    }
                    catch (FormatException)
                    {
                        streamParseFailed = true;
                        return;
                    }

                    foreach (var frame in parsedFrames)
                    {
                        using var resultDocument = frame.Result.ValueKind == JsonValueKind.String
                            ? JsonDocument.Parse(frame.Result.GetString()!)
                            : JsonDocument.Parse(frame.Result.GetRawText());
                        if (!GeminiWebResponseParser.TryGetResponseText(resultDocument.RootElement, out var content))
                        {
                            continue;
                        }

                        var delta = content;
                        if (content.StartsWith(streamedText, StringComparison.Ordinal))
                        {
                            delta = content[streamedText.Length..];
                        }

                        streamedText = content;
                        if (delta.Length > 0 && onEvent is not null)
                        {
                            if (!firstTextDeltaLogged)
                            {
                                firstTextDeltaLogged = true;
                                logger.LogInformation(
                                    "First Gemini StreamGenerate text delta received after {ElapsedMilliseconds} ms for account group {AccountName}, Google account {AccountIndex}.",
                                    rpcTimer.ElapsedMilliseconds,
                                    accountName,
                                    accountIndex);
                            }

                            await onEvent(new GeminiWebProtocolProbeEvent("delta", delta), token);
                        }
                    }
                });
        try
        {
            logger.LogInformation(
                "Parsing completed Gemini StreamGenerate response body with {ResponseLength} characters for account group {AccountName}, Google account {AccountIndex}.",
                responseBody.Length,
                accountName,
                accountIndex);
            if (IsKnownGeminiUnavailableResponse(responseBody))
            {
                return LogAndReturn(new GeminiWebProtocolProbeResult(
                    account.Value.Name,
                    "upstream_unavailable",
                    (int)pageResponse.StatusCode,
                    true,
                    (int)rpcResponse.StatusCode,
                    0,
                    null,
                    "plain_text_upstream_error",
                    AccountIndex: accountIndex));
            }

            var parseTimer = System.Diagnostics.Stopwatch.StartNew();
            var frames = GeminiWebResponseParser.ParseRpcFrames(responseBody);
            logger.LogInformation(
                "Gemini StreamGenerate response parsed into {FrameCount} RPC frames after {ElapsedMilliseconds} ms for account group {AccountName}, Google account {AccountIndex}.",
                frames.Count,
                parseTimer.ElapsedMilliseconds,
                accountName,
                accountIndex);
            string? lastContent = null;
            string? lastModel = modelInfo?.Name;
            var imageUrls = new HashSet<string>(StringComparer.Ordinal);
            foreach (var frame in frames)
            {
                using var resultDocument = frame.Result.ValueKind == JsonValueKind.String
                    ? JsonDocument.Parse(frame.Result.GetString()!)
                    : JsonDocument.Parse(frame.Result.GetRawText());
                if (GeminiWebResponseParser.TryGetResponseText(resultDocument.RootElement, out var content))
                {
                    lastContent = content;
                }

                foreach (var imageUrl in GeminiWebResponseParser.GetGeneratedImageUrls(resultDocument.RootElement))
                {
                    imageUrls.Add(imageUrl);
                }

                if (GeminiWebResponseParser.TryGetModel(resultDocument.RootElement, out var model))
                {
                    lastModel = model;
                    lock (modelLock)
                    {
                        knownModels.Add(model);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(lastContent) || imageUrls.Count > 0)
            {
                return LogAndReturn(new GeminiWebProtocolProbeResult(
                    account.Value.Name,
                    "rpc_response_parsed",
                    (int)pageResponse.StatusCode,
                    true,
                    (int)rpcResponse.StatusCode,
                    frames.Count,
                    lastContent is null ? null : lastContent.Length <= 120 ? lastContent : lastContent[..120],
                    ResponseText: lastContent,
                    Model: lastModel,
                    ImageUrls: imageUrls.ToArray(),
                    Cookie: account.Value.Cookie,
                    AccountIndex: accountIndex,
                    CookieEntries: cookieEntries));
            }

            if (QuotaErrorPattern.IsMatch(responseBody))
            {
                return LogAndReturn(new GeminiWebProtocolProbeResult(
                    account.Value.Name, "quota_exceeded", (int)pageResponse.StatusCode, true,
                    (int)rpcResponse.StatusCode, frames.Count, null));
            }

            return LogAndReturn(new GeminiWebProtocolProbeResult(
                account.Value.Name, "rpc_response_shape_unrecognized", (int)pageResponse.StatusCode, true,
                (int)rpcResponse.StatusCode, frames.Count, null,
                string.Join(";", frames.Take(4).Select(frame =>
                {
                    using var document = frame.Result.ValueKind == JsonValueKind.String
                        ? JsonDocument.Parse(frame.Result.GetString()!)
                        : JsonDocument.Parse(frame.Result.GetRawText());
                    return DescribeElementShape(document.RootElement);
                }))));
        }
        catch (FormatException exception)
        {
            if (QuotaErrorPattern.IsMatch(responseBody))
            {
                return LogAndReturn(new GeminiWebProtocolProbeResult(
                    account.Value.Name, "quota_exceeded", (int)pageResponse.StatusCode, true,
                    (int)rpcResponse.StatusCode, 0, null));
            }

            logger.LogWarning(
                exception,
                "Gemini web RPC frame parse failed; response length {ResponseLength}, line shapes {LineShapes}.",
                responseBody.Length,
                DescribeLineShapes(responseBody));
            return LogAndReturn(new GeminiWebProtocolProbeResult(
                account.Value.Name, "rpc_frame_parse_error", (int)pageResponse.StatusCode, true,
                (int)rpcResponse.StatusCode, 0, null));
        }
        catch (JsonException exception)
        {
            if (QuotaErrorPattern.IsMatch(responseBody))
            {
                return LogAndReturn(new GeminiWebProtocolProbeResult(
                    account.Value.Name, "quota_exceeded", (int)pageResponse.StatusCode, true,
                    (int)rpcResponse.StatusCode, 0, null));
            }

            logger.LogWarning(exception, "Gemini web RPC response frame did not contain the expected JSON shape.");
            return LogAndReturn(new GeminiWebProtocolProbeResult(
                account.Value.Name, "rpc_json_parse_error", (int)pageResponse.StatusCode, true,
                (int)rpcResponse.StatusCode, 0, null));
        }
    }

    private async Task<string> ReadRpcResponseBodyAsync(
        HttpContent content,
        string accountName,
        int accountIndex,
        int statusCode,
        CancellationToken cancellationToken,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask>? onChunk = null)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        await using var responseStream = await content.ReadAsStreamAsync(cancellationToken);
        using var responseBody = new MemoryStream();
        using var progressCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        long totalBytesRead = 0;
        var firstChunkLogged = false;
        var progressTask = LogRpcResponseBodyProgressAsync(
            accountName,
            accountIndex,
            statusCode,
            () => Interlocked.Read(ref totalBytesRead),
            timer,
            progressCancellation.Token);

        try
        {
            var buffer = new byte[32 * 1024];
            while (true)
            {
                var bytesRead = await responseStream.ReadAsync(buffer.AsMemory(), cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                if (!firstChunkLogged)
                {
                    firstChunkLogged = true;
                    logger.LogInformation(
                        "First Gemini StreamGenerate response body bytes received after {ElapsedMilliseconds} ms for account group {AccountName}, Google account {AccountIndex}, HTTP {StatusCode}.",
                        timer.ElapsedMilliseconds,
                        accountName,
                        accountIndex,
                        statusCode);
                }

                await responseBody.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                Interlocked.Add(ref totalBytesRead, bytesRead);
                if (onChunk is not null)
                {
                    await onChunk(buffer.AsMemory(0, bytesRead), cancellationToken);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException or OperationCanceledException)
        {
            var responseBytesRead = Interlocked.Read(ref totalBytesRead);
            logger.LogWarning(
                exception,
                "Gemini StreamGenerate response body read failed after {ElapsedMilliseconds} ms with {ResponseBytesRead} bytes for account group {AccountName}, Google account {AccountIndex}, HTTP {StatusCode}.",
                timer.ElapsedMilliseconds,
                responseBytesRead,
                accountName,
                accountIndex,
                statusCode);
            throw;
        }
        finally
        {
            progressCancellation.Cancel();
            await progressTask;
        }

        timer.Stop();
        logger.LogInformation(
            "Gemini StreamGenerate response body completed after {ElapsedMilliseconds} ms with {ResponseBytesRead} bytes for account group {AccountName}, Google account {AccountIndex}, HTTP {StatusCode}.",
            timer.ElapsedMilliseconds,
            responseBody.Length,
            accountName,
            accountIndex,
            statusCode);
        return System.Text.Encoding.UTF8.GetString(responseBody.GetBuffer(), 0, checked((int)responseBody.Length));
    }

    private async Task LogRpcResponseBodyProgressAsync(
        string accountName,
        int accountIndex,
        int statusCode,
        Func<long> getBytesRead,
        System.Diagnostics.Stopwatch timer,
        CancellationToken cancellationToken)
    {
        using var progressTimer = new PeriodicTimer(GlobalConfig.GeminiResponseBodyProgressInterval);
        try
        {
            while (await progressTimer.WaitForNextTickAsync(cancellationToken))
            {
                logger.LogDebug(
                    "Still waiting for Gemini StreamGenerate response body: {ResponseBytesRead} bytes received in {ElapsedMilliseconds} ms for account group {AccountName}, Google account {AccountIndex}, HTTP {StatusCode}.",
                    getBytesRead(),
                    timer.ElapsedMilliseconds,
                    accountName,
                    accountIndex,
                    statusCode);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static bool IsKnownGeminiUnavailableResponse(string responseBody)
    {
        var normalized = string.Join(' ', responseBody.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Equals(
            "I'm having a hard time fulfilling your request. Can I help you with something else instead?",
            StringComparison.OrdinalIgnoreCase);
    }

    private static string DescribeLineShapes(string responseBody) =>
        string.Join(",", responseBody.Split('\n').Take(8).Select(line =>
        {
            var kind = line.Length == 0 ? 'e' : char.IsDigit(line[0]) ? 'd' : line[0] is '[' or '{' ? 'j' : 'x';
            var validJson = false;
            try
            {
                using var document = JsonDocument.Parse(line);
                validJson = true;
            }
            catch (JsonException)
            {
            }

            return $"{line.Length}:{kind}:{validJson}";
        }));

    private static string DescribeElementShape(JsonElement element, int depth = 0)
    {
        if (depth >= 2)
        {
            return element.ValueKind.ToString();
        }

        return element.ValueKind switch
        {
            JsonValueKind.Array => $"array[{element.GetArrayLength()}]({string.Join(",", element.EnumerateArray().Take(4).Select(child => DescribeElementShape(child, depth + 1)))})",
            JsonValueKind.Object => $"object[{element.EnumerateObject().Count()}]",
            _ => element.ValueKind.ToString()
        };
    }

    private static async Task<string> UploadAttachmentAsync(
        HttpClient client,
        int accountIndex,
        string pushId,
        GeminiChatAttachment attachment,
        CancellationToken cancellationToken,
        IReadOnlyList<GeminiCookieEntry> cookieEntries)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://content-push.googleapis.com/upload");
        var cookieSource = new Uri("https://push.clients6.google.com/upload/");
        AddUploadHeaders(request, GeminiCookieEntry.BuildHeader(cookieEntries, cookieSource), accountIndex, pushId);
        var fileContent = new ByteArrayContent(attachment.Data);
        fileContent.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(
            attachment.MimeType,
            out var contentType)
                ? contentType
                : new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        fileContent.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("form-data")
        {
            Name = "\"file\"",
            FileName = $"\"{attachment.FileName}\""
        };
        var boundary = $"------------------------{Guid.NewGuid():N}"[..48];
        var multipart = new MultipartFormDataContent(boundary);
        multipart.Add(fileContent);
        request.Content = multipart;

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Gemini file upload failed with HTTP {(int)response.StatusCode}.");
        }

        var reference = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
        if (!reference.StartsWith("/", StringComparison.Ordinal))
        {
            throw new HttpRequestException("Gemini file upload returned an invalid attachment reference.");
        }

        return reference;
    }

    private static void AddUploadHeaders(HttpRequestMessage request, string cookie, int accountIndex, string pushId)
    {
        if (!string.IsNullOrWhiteSpace(cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        var accountPath = accountIndex == 0 ? "" : $"u/{accountIndex}/";
        request.Headers.TryAddWithoutValidation("Origin", "https://gemini.google.com");
        request.Headers.TryAddWithoutValidation("Referer", $"https://gemini.google.com/{accountPath}");
        request.Headers.TryAddWithoutValidation("X-Tenant-Id", "bard-storage");
        request.Headers.TryAddWithoutValidation("Push-ID", pushId);
    }

    private static (string Model, string? Effort) SplitModelThinkingSuffix(string? requestedModel)
    {
        var model = string.IsNullOrWhiteSpace(requestedModel) ? "gemini-pro" : requestedModel.Trim();
        const string suffix = "@think=";
        if (!model.Contains(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return (model, null);
        }

        var suffixIndex = model.LastIndexOf(suffix, StringComparison.OrdinalIgnoreCase);
        var baseModel = model[..suffixIndex].Trim();
        var effort = model[(suffixIndex + suffix.Length)..].Trim();
        return (string.IsNullOrWhiteSpace(baseModel) ? "gemini-pro" : baseModel, effort);
    }

    private string ResolveModelName(string model)
    {
        var normalized = model.Trim();
        if (!normalized.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase))
        {
            normalized = $"gemini-{normalized.Trim().TrimStart('-')}";
        }

        return normalized.ToLowerInvariant() switch
        {
            "gemini-2.5-pro" or "gemini-2.5-pro-preview-05-06"
                or "gemini-1.5-pro" => "gemini-pro",
            "gemini-2.5-flash" or "gemini-2.5-flash-preview-04-17"
                or "gemini-2.5-flash-preview-05-20" or "gemini-1.5-flash"
                or "gemini-2.0-flash" => "gemini-flash",
            "gemini-2.0-flash-lite" => "gemini-flash-lite",
            "gemini-flash-thinking" or "gemini-2.5-flash-thinking"
                or "gemini-2.0-flash-thinking" or "gemini-3-flash-thinking" => "gemini-flash",
            _ => normalized.ToLowerInvariant()
        };
    }

    private int[] GetCachedAccountIndexes(Guid accountId)
    {
        lock (modelLock)
        {
            return discoveredModels.Keys
                .Where(key => key.AccountId == accountId)
                .Select(key => key.AccountIndex)
                .Order()
                .ToArray();
        }
    }

    private GeminiWebModelInfo? GetModelInfo(Guid accountId, int accountIndex, string modelName)
    {
        lock (modelLock)
        {
            if (discoveredModels.TryGetValue((accountId, accountIndex), out var accountModels)
                && accountModels.TryGetValue(modelName, out var modelInfo))
            {
                return modelInfo;
            }
        }

        return null;
    }

    private GeminiWebModelInfo? GetModelInfoById(Guid accountId, int accountIndex, string modelId)
    {
        lock (modelLock)
        {
            return discoveredModels.TryGetValue((accountId, accountIndex), out var accountModels)
                ? accountModels.Values.FirstOrDefault(model => model.Id.Equals(modelId, StringComparison.OrdinalIgnoreCase))
                : null;
        }
    }

    private bool SupportsModel(Guid accountId, int accountIndex, string requestedModel)
    {
        var (modelName, _) = SplitModelThinkingSuffix(requestedModel);
        var resolvedModelName = ResolveModelName(modelName);
        return GetModelInfoById(accountId, accountIndex, modelName) is not null
            || GetModelInfo(accountId, accountIndex, modelName) is not null
            || GetModelInfo(accountId, accountIndex, resolvedModelName) is not null;
    }

    private string GetDefaultModelForProbe(Guid accountId, string accountName, int accountIndex)
    {
        lock (modelLock)
        {
            var modelInfo = FindDefaultModelForProbe(accountId, accountIndex);
            return modelInfo?.Name
                ?? throw new HttpRequestException(
                    $"Gemini returned no cached models for account '{accountName}' at index {accountIndex}. Refresh the model catalog and retry.");
        }
    }

    private GeminiWebModelInfo? FindDefaultModelForProbe(Guid accountId, int accountIndex)
    {
        if (!discoveredModels.TryGetValue((accountId, accountIndex), out var accountModels))
        {
            return null;
        }

        if (accountModels.TryGetValue("gemini-pro", out var preferredModel))
        {
            return preferredModel;
        }

        return accountModels.Values
            .DistinctBy(model => model.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(model => model.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static int? ResolveThinkingLevel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "none" or "off" or "disabled" => null,
            "low" or "minimal" => ThinkingLevelLow,
            "medium" => ThinkingLevelMedium,
            "high" or "xhigh" or "max" => ThinkingLevelHigh,
            _ => null
        };
    }

    private static object?[] BuildRequest(
        string requestUuid,
        string prompt,
        IReadOnlyList<(GeminiChatAttachment Attachment, string Reference)> attachments,
        int modelNumber,
        int? thinkingLevel)
    {
        var request = new object?[97];
        var attachmentPayload = attachments
            .Select(item => new object?[]
            {
                new object?[] { item.Reference, item.Attachment.Kind },
                item.Attachment.FileName
            })
            .ToArray();
        request[0] = new object?[] { prompt, 0, null, attachmentPayload, null, null, 0 };
        request[1] = new[] { "en" };
        request[2] = new object?[] { "", "", "", null, null, null, null, null, null, "" };
        request[6] = new[] { 1 };
        request[7] = 1;
        request[10] = 1;
        request[11] = 0;
        request[17] = new object?[] { new[] { 0 } };
        request[18] = 0;
        request[27] = 1;
        request[30] = new[] { 4 };
        request[41] = new[] { 1 };
        request[53] = 0;
        request[59] = requestUuid;
        request[61] = Array.Empty<object>();
        request[68] = 2;
        request[79] = modelNumber;
        request[80] = thinkingLevel ?? 1;
        request[91] = 0;
        request[96] = 1;
        return request;
    }

    private sealed class GoogleAccountIndexMissingException : HttpRequestException
    {
    }

    private async Task<IReadOnlyList<GeminiCookieEntry>> PersistResponseCookiesAsync(
        Guid accountId,
        IReadOnlyList<GeminiCookieEntry> currentCookies,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var setCookieHeaders)
            || response.RequestMessage?.RequestUri is not { } responseUri)
        {
            return currentCookies;
        }

        var updatedCookies = CookieAccountRefreshService.MergeCookieEntries(currentCookies, setCookieHeaders, responseUri);
        if (!currentCookies.SequenceEqual(updatedCookies))
        {
            await accountStore.UpdateCookieEntriesAsync(accountId, updatedCookies, "rotated", cancellationToken);
        }

        return updatedCookies;
    }

    private GeminiWebProtocolProbeResult LogAndReturn(GeminiWebProtocolProbeResult result)
    {
        logger.LogInformation(
            "Gemini web protocol probe: account group {AccountName}, Google account {AccountIndex}, outcome {Outcome}, session HTTP {SessionHttpStatus}, RPC HTTP {RpcHttpStatus}, token found {SessionTokenFound}, frame count {RpcFrameCount}",
            result.AccountName,
            result.AccountIndex,
            result.Outcome,
            result.SessionHttpStatus,
            result.RpcHttpStatus,
            result.SessionTokenFound,
            result.RpcFrameCount);
        return result;
    }

    private static async Task<(byte[] Data, string ContentType)> DownloadGeneratedImageAsync(
        HttpClient client,
        string imageUrl,
        IReadOnlyList<GeminiCookieEntry> cookies,
        int accountIndex,
        CancellationToken cancellationToken)
    {
        var currentUri = new Uri(imageUrl, UriKind.Absolute);
        for (var redirectCount = 0; redirectCount <= GlobalConfig.MaximumGeminiImageRedirects; redirectCount++)
        {
            if (!IsAllowedImageUri(currentUri))
            {
                throw new HttpRequestException(
                    $"Gemini image redirect target is not allowed (scheme {currentUri.Scheme}, host {currentUri.IdnHost}).");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
            request.Headers.Referrer = GetGeminiAccountUri(accountIndex, "");
            if (RequiresGoogleDomainCookies(currentUri))
            {
                var domainCookies = GeminiCookieEntry.BuildHeader(cookies, currentUri);
                if (domainCookies.Length > 0)
                {
                    request.Headers.TryAddWithoutValidation("Cookie", domainCookies);
                }
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                if (redirectCount == GlobalConfig.MaximumGeminiImageRedirects || response.Headers.Location is null)
                {
                    throw new HttpRequestException("Gemini image download exceeded the allowed redirects.");
                }

                currentUri = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(currentUri, response.Headers.Location);
                continue;
            }

            response.EnsureSuccessStatusCode();
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is null || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException("Gemini image download did not return an image content type.");
            }

            if (response.Content.Headers.ContentLength is > GlobalConfig.MaximumGeneratedImageDownloadSizeBytes)
            {
                throw new HttpRequestException($"The generated image exceeds the {GlobalConfig.MaximumGeneratedImageDownloadSizeMiB} MiB download limit.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[32 * 1024];
            while (true)
            {
                var count = await stream.ReadAsync(chunk, cancellationToken);
                if (count == 0)
                {
                    break;
                }

                if (buffer.Length + count > GlobalConfig.MaximumGeneratedImageDownloadSizeBytes)
                {
                    throw new HttpRequestException($"The generated image exceeds the {GlobalConfig.MaximumGeneratedImageDownloadSizeMiB} MiB download limit.");
                }

                await buffer.WriteAsync(chunk.AsMemory(0, count), cancellationToken);
            }

            return (buffer.ToArray(), mediaType);
        }

        throw new HttpRequestException("Gemini image download failed after redirects.");
    }

    private static bool IsAllowedImageUri(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host.Equals("googleusercontent.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("lh3.google.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("usercontent.google.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".usercontent.google.com", StringComparison.OrdinalIgnoreCase));

    private static bool RequiresGoogleDomainCookies(Uri uri) =>
        uri.Host.Equals("lh3.google.com", StringComparison.OrdinalIgnoreCase)
        || uri.Host.Equals("usercontent.google.com", StringComparison.OrdinalIgnoreCase)
        || uri.Host.EndsWith(".usercontent.google.com", StringComparison.OrdinalIgnoreCase);

    private static string GetImageExtension(string contentType) => contentType.ToLowerInvariant() switch
    {
        "image/jpeg" => "jpg",
        "image/webp" => "webp",
        "image/gif" => "gif",
        "image/png" => "png",
        _ => "img"
    };

    private static Uri GetGeminiAccountUri(int accountIndex, string path)
    {
        var accountPath = accountIndex == 0 ? "" : $"u/{accountIndex}/";
        return new($"https://gemini.google.com/{accountPath}{path.TrimStart('/')}");
    }

    private static string GetEncodedSourcePath(int accountIndex) =>
        accountIndex == 0 ? "%2Fapp" : $"%2Fu%2F{accountIndex}%2Fapp";

    private static void AddBrowserHeaders(HttpRequestMessage request, string cookie, int accountIndex = 0) =>
        GeminiBrowserRequestHeaders.Add(request, cookie, accountIndex);
}
