using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Http;
using gemini_web222api.Chat;
using web_ui.Accounts;
using web_ui;
using web_ui.Api;
using web_ui.Diagnostics;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = GlobalConfig.MaxRequestBodySizeBytes);
var webRootFileProvider = new EmbeddedFileProvider(
    System.Reflection.Assembly.GetExecutingAssembly(),
    "web_ui.wwwroot");
var dataDirectory = builder.Configuration["GeminiWebApi:DataDirectory"];
if (string.IsNullOrWhiteSpace(dataDirectory))
{
    dataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrWhiteSpace(dataDirectory))
    {
        dataDirectory = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
    }
    else
    {
        dataDirectory = Path.Combine(dataDirectory, "GeminiWebApi");
    }
}

Directory.CreateDirectory(dataDirectory);
builder.Services.AddDataProtection()
    .SetApplicationName("GeminiWebApi")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")));
builder.Services.AddSingleton(serviceProvider => new CookieAccountStore(
    dataDirectory,
    serviceProvider.GetRequiredService<IDataProtectionProvider>()));
builder.Services.AddSingleton(serviceProvider => new ProxySettingsStore(
    dataDirectory,
    serviceProvider.GetRequiredService<IDataProtectionProvider>()));
builder.Services.AddSingleton(serviceProvider => new ExtensionKeyStore(
    dataDirectory,
    serviceProvider.GetRequiredService<IDataProtectionProvider>()));
builder.Services.AddHttpClient("gemini").ConfigurePrimaryHttpMessageHandler(serviceProvider =>
{
    var proxyStore = serviceProvider.GetRequiredService<ProxySettingsStore>();
    var settings = proxyStore.GetAsync(CancellationToken.None).GetAwaiter().GetResult();
    var handler = new HttpClientHandler { AllowAutoRedirect = false };
    if (settings.Enabled && !string.IsNullOrWhiteSpace(settings.Address))
    {
        handler.UseProxy = true;
        handler.Proxy = new WebProxy(settings.Address);
    }
    else
    {
        handler.UseProxy = false;
    }

    return handler;
});
builder.Services.Configure<HttpClientFactoryOptions>("gemini", options =>
    options.HandlerLifetime = GlobalConfig.GeminiRequestHandlerLifetime);
builder.Services.AddHttpClient("gemini-images").ConfigurePrimaryHttpMessageHandler(serviceProvider =>
{
    var proxyStore = serviceProvider.GetRequiredService<ProxySettingsStore>();
    var settings = proxyStore.GetAsync(CancellationToken.None).GetAwaiter().GetResult();
    var handler = new HttpClientHandler { AllowAutoRedirect = false };
    if (settings.Enabled && !string.IsNullOrWhiteSpace(settings.Address))
    {
        handler.UseProxy = true;
        handler.Proxy = new WebProxy(settings.Address);
    }
    else
    {
        handler.UseProxy = false;
    }

    return handler;
});
builder.Services.AddHttpClient("gemini-cookie-refresh").ConfigurePrimaryHttpMessageHandler(serviceProvider =>
{
    var proxyStore = serviceProvider.GetRequiredService<ProxySettingsStore>();
    var settings = proxyStore.GetAsync(CancellationToken.None).GetAwaiter().GetResult();
    var handler = new HttpClientHandler { AllowAutoRedirect = false };
    if (settings.Enabled && !string.IsNullOrWhiteSpace(settings.Address))
    {
        handler.UseProxy = true;
        handler.Proxy = new WebProxy(settings.Address);
    }
    else
    {
        handler.UseProxy = false;
    }

    return handler;
});
builder.Services.AddHostedService<CookieAccountRefreshService>();
builder.Services.AddSingleton<GeminiWebProtocolProbe>();
builder.Services.AddSingleton<GeminiAccountModelRefreshService>();
builder.Services.AddHostedService(serviceProvider =>
    serviceProvider.GetRequiredService<GeminiAccountModelRefreshService>());
builder.Services.AddSingleton<IGeminiChatClient>(serviceProvider =>
    serviceProvider.GetRequiredService<GeminiWebProtocolProbe>());
builder.Services.AddSingleton<IGeminiImageClient>(serviceProvider =>
    serviceProvider.GetRequiredService<GeminiWebProtocolProbe>());
builder.Services.AddSingleton<UsageMetrics>();
builder.Services.AddSingleton<GeminiWebSessionProbe>();

var app = builder.Build();
_ = app.Services.GetRequiredService<ExtensionKeyStore>();

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/openai/v1"))
    {
        context.Request.Path = "/v1" + context.Request.Path.Value!["/openai/v1".Length..];
    }

    await next();
});

app.UseRouting();

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
    if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/v1"))
    {
        context.Response.Headers["Cache-Control"] = "no-store";
    }

    await next();
});
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = webRootFileProvider });
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = webRootFileProvider,
    OnPrepareResponse = context => context.Context.Response.Headers["Cache-Control"] = "no-store"
});

app.MapGet("/health", (IGeminiChatClient client) =>
    Results.Ok(new { status = "ok", providerConfigured = client.IsConfigured }));

app.MapGet("/chrome-ext.zip", (ExtensionKeyStore extensionKeyStore) =>
{
    const string resourcePrefix = "web_ui.chrome-ext.";
    var assembly = System.Reflection.Assembly.GetExecutingAssembly();
    var resourceNames = assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(resourcePrefix, StringComparison.Ordinal))
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();
    if (resourceNames.Length == 0)
    {
        return Results.Problem("Chrome extension files are not embedded.", statusCode: 500);
    }

    using var archiveStream = new MemoryStream();
    using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (var resourceName in resourceNames)
        {
            using var resourceStream = assembly.GetManifestResourceStream(resourceName);
            if (resourceStream is null)
            {
                return Results.Problem($"Chrome extension resource '{resourceName}' could not be read.", statusCode: 500);
            }

            var entryName = resourceName[resourcePrefix.Length..].Replace('\\', '/');
            if (entryName.Equals("key", StringComparison.Ordinal))
            {
                continue;
            }

            using var entryStream = archive.CreateEntry(entryName, CompressionLevel.Optimal).Open();
            resourceStream.CopyTo(entryStream);
        }

        using var publicKeyStream = archive.CreateEntry("key", CompressionLevel.Optimal).Open();
        using var publicKeyWriter = new StreamWriter(publicKeyStream, new UTF8Encoding(false));
        publicKeyWriter.Write(extensionKeyStore.PublicKeyPem);
    }

    return Results.File(archiveStream.ToArray(), "application/zip", "chrome-ext.zip");
});

app.MapGet("/api/admin/accounts", async (
    CookieAccountStore accountStore,
    CancellationToken cancellationToken) =>
{
    return Results.Ok(await accountStore.ListAsync(cancellationToken));
});

app.MapGet("/api/admin/models", async (
    GeminiWebProtocolProbe probe,
    CancellationToken cancellationToken) =>
{
    return Results.Ok(await probe.GetAccountModelCatalogAsync(cancellationToken));
});

app.MapPost("/api/admin/models/refresh", async (
    GeminiWebProtocolProbe probe,
    CancellationToken cancellationToken) =>
{
    try
    {
        await probe.RefreshKnownModelsAsync(cancellationToken);
        return Results.Ok(await probe.GetAccountModelCatalogAsync(cancellationToken));
    }
    catch (GeminiProviderNotConfiguredException)
    {
        return Results.Json(new { error = "No Gemini account has been configured." }, statusCode: 503);
    }
    catch (HttpRequestException exception)
    {
        app.Logger.LogWarning(exception, "Gemini model catalog refresh failed.");
        return Results.Problem("Gemini model catalog refresh failed.", statusCode: 502);
    }
    catch (Exception exception) when (exception is FormatException or System.Text.Json.JsonException)
    {
        app.Logger.LogWarning(exception, "Gemini model catalog response could not be parsed.");
        return Results.Problem("Gemini returned an unrecognized model catalog response.", statusCode: 502);
    }
});

app.MapPost("/api/admin/accounts", async (
    CookieAccountInput request,
    CookieAccountStore accountStore,
    GeminiWebProtocolProbe probe,
    GeminiAccountModelRefreshService modelRefreshService,
    CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Cookie) || request.Cookie.Length > 32_768 || request.Cookie.Any(char.IsControl))
    {
        return Results.Json(new { error = "Cookie must contain 1 to 32768 printable characters." }, statusCode: 400);
    }

    var cookie = request.Cookie.Trim();
    try
    {
        await probe.ValidateCookieAsync(cookie, null, cancellationToken);
    }
    catch (GeminiInvalidCookieException exception)
    {
        return Results.Json(new { error = exception.Message }, statusCode: 401);
    }
    catch (HttpRequestException exception)
    {
        app.Logger.LogWarning(exception, "Gemini account authentication check failed before saving.");
        return Results.Json(new { error = "Gemini authentication could not be verified because the upstream request failed." }, statusCode: 502);
    }

    var result = await accountStore.AddAsync(cookie, cancellationToken);
    if (result.IsDuplicate)
    {
        return Results.Json(new { error = "The same Cookie has already been added." }, statusCode: 409);
    }

    var account = result.Account!;
    modelRefreshService.Enqueue(account.Id);
    return Results.Created($"/api/admin/accounts/{account.Id}", account);
});

app.MapPost("/cookies", async (
    CookiesInput request,
    ExtensionKeyStore extensionKeyStore,
    CookieAccountStore accountStore,
    GeminiWebProtocolProbe probe,
    GeminiAccountModelRefreshService modelRefreshService,
    CancellationToken cancellationToken) =>
{
    DecryptedCookiesPayload payload;
    try
    {
        payload = extensionKeyStore.Decrypt(request);
    }
    catch (Exception exception) when (exception is CryptographicException or FormatException or JsonException)
    {
        return Results.Json(new { error = "Encrypted payload is invalid." }, statusCode: 400);
    }

    if (!string.Equals(payload.Magic, "gemini_web222api", StringComparison.Ordinal))
    {
        return Results.Json(new { error = "Payload magic must be gemini_web222api." }, statusCode: 400);
    }

    if (payload.Url is not null
        && (!Uri.TryCreate(payload.Url, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps
            || !url.Host.Equals("gemini.google.com", StringComparison.OrdinalIgnoreCase)))
    {
        return Results.Json(new { error = "Url must be an HTTPS Gemini page URL." }, statusCode: 400);
    }

    string? accountGroupName = null;
    if (payload.Accounts is { } accountList && accountList.ValueKind != JsonValueKind.Null)
    {
        if (accountList.ValueKind != JsonValueKind.Array)
        {
            return Results.Json(new { error = "Accounts must be an array." }, statusCode: 400);
        }

        if (accountList.GetArrayLength() > 0)
        {
            var firstAccount = accountList[0];
            accountGroupName = firstAccount.ValueKind == JsonValueKind.String
                ? firstAccount.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(accountGroupName)
                || accountGroupName.Length > 256
                || accountGroupName.Any(char.IsControl))
            {
                return Results.Json(new { error = "accounts[0] must be a non-empty string of at most 256 characters without control characters." }, statusCode: 400);
            }

            var atIndex = accountGroupName.IndexOf('@');
            if (atIndex <= 0)
            {
                return Results.Json(new { error = "accounts[0] must be an email address." }, statusCode: 400);
            }

            var maskedLength = Math.Min(5, atIndex);
            accountGroupName = new string('*', maskedLength) + accountGroupName[maskedLength..];
        }
    }

    if (!TryReadCookies(payload.Cookies, out var cookies)
        || cookies.Any(cookie =>
            string.IsNullOrWhiteSpace(cookie.Name)
            || cookie.Name.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || character is '=' or ';')
            || cookie.Value.Any(character => char.IsControl(character) || character == ';')))
    {
        return Results.Json(new { error = "Cookies must contain at least one valid name/value pair." }, statusCode: 400);
    }

    var cookieHeader = string.Join("; ", cookies.Select(cookie => $"{cookie.Name}={cookie.Value}"));
    if (cookieHeader.Length > 32_768)
    {
        return Results.Json(new { error = "Cookie must contain at most 32768 characters." }, statusCode: 400);
    }

    try
    {
        await probe.ValidateCookieAsync(cookieHeader, cookies, cancellationToken);
    }
    catch (GeminiInvalidCookieException exception)
    {
        return Results.Json(new { error = exception.Message }, statusCode: 401);
    }
    catch (HttpRequestException exception)
    {
        app.Logger.LogWarning(exception, "Gemini extension account authentication check failed before saving.");
        return Results.Json(new { error = "Gemini authentication could not be verified because the upstream request failed." }, statusCode: 502);
    }

    var result = await accountStore.UpsertAsync(cookieHeader, cancellationToken, accountGroupName, cookies);
    if (result.IsDuplicate)
    {
        return Results.Json(new { error = "The same Cookie has already been added to another account." }, statusCode: 409);
    }

    var account = result.Account!;
    if (!result.WasUpdated)
    {
        modelRefreshService.Enqueue(account.Id);
    }

    return result.WasUpdated
        ? Results.Ok(account)
        : Results.Created($"/api/admin/accounts/{account.Id}", account);
});

app.MapDelete("/api/admin/accounts/{id:guid}", async (
    Guid id,
    CookieAccountStore accountStore,
    GeminiWebProtocolProbe probe,
    CancellationToken cancellationToken) =>
{
    if (!await accountStore.RemoveAsync(id, cancellationToken))
    {
        return Results.NotFound(new { error = "Account not found." });
    }

    probe.RemoveAccountModels(id);
    return Results.NoContent();
});

app.MapGet("/api/admin/proxy", async (
    ProxySettingsStore proxyStore,
    CancellationToken cancellationToken) =>
{
    return Results.Ok(await proxyStore.GetAsync(cancellationToken));
});

app.MapPost("/api/admin/gemini/probe", async (
    GeminiWebSessionProbe probe,
    CancellationToken cancellationToken) =>
{
    try
    {
        var result = await probe.ProbeAsync(cancellationToken);
        return result.Outcome == "no_account"
            ? Results.Conflict(new { error = "No Gemini account has been saved." })
            : Results.Ok(result);
    }
    catch (HttpRequestException exception)
    {
        app.Logger.LogWarning(exception, "Gemini web session probe failed before receiving an HTTP response.");
        return Results.Problem("Gemini could not be reached through the configured network route.", statusCode: 502);
    }
});

app.MapPost("/api/admin/gemini/probe-protocol", async (
    GeminiWebProtocolProbe probe,
    CancellationToken cancellationToken) =>
{
    try
    {
        var result = await probe.ProbeAsync(cancellationToken);
        return result.Outcome == "no_account"
            ? Results.Conflict(new { error = "No Gemini account has been saved." })
            : Results.Ok(result);
    }
    catch (HttpRequestException exception)
    {
        app.Logger.LogWarning(exception, "Gemini web protocol probe failed before receiving an HTTP response.");
        return Results.Problem("Gemini could not be reached through the configured network route.", statusCode: 502);
    }
    catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
    {
        app.Logger.LogWarning(exception, "Gemini web protocol probe timed out.");
        return Results.Problem("The Gemini protocol probe timed out.", statusCode: 504);
    }
});

app.MapPost("/api/admin/gemini/probe-protocol/stream", async (
    HttpContext context,
    GeminiWebProtocolProbe probe,
    CancellationToken cancellationToken) =>
{
    context.Response.ContentType = "text/event-stream; charset=utf-8";
    context.Response.Headers.CacheControl = "no-cache, no-transform";
    context.Response.Headers["X-Accel-Buffering"] = "no";

    async Task WriteEventAsync(string eventName, object data, CancellationToken token)
    {
        var json = JsonSerializer.Serialize(data, JsonSerializerOptions.Web);
        await context.Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", token);
        await context.Response.Body.FlushAsync(token);
    }

    try
    {
        await WriteEventAsync("start", new { message = "Gemini RPC probe started." }, cancellationToken);
        var result = await probe.ProbeStreamAsync(
            async (probeEvent, token) => await WriteEventAsync(probeEvent.Type, probeEvent, token),
            cancellationToken);
        await WriteEventAsync("complete", result, cancellationToken);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
    }
    catch (IOException exception) when (cancellationToken.IsCancellationRequested)
    {
        app.Logger.LogDebug(exception, "The client disconnected during the Gemini streaming protocol probe.");
    }
    catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or FormatException or InvalidOperationException or TaskCanceledException)
    {
        app.Logger.LogWarning(exception, "Gemini streaming protocol probe failed.");
        await WriteEventAsync("error", new { message = "Gemini streaming protocol probe failed." }, CancellationToken.None);
    }
});

app.MapPut("/api/admin/proxy", async (
    ProxySettingsInput request,
    ProxySettingsStore proxyStore,
    CancellationToken cancellationToken) =>
{
    var address = request.Address?.Trim() ?? "";
    if (request.Enabled)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            return Results.Json(new { error = "代理地址必须是有效的 HTTP 或 HTTPS URL。" }, statusCode: 400);
        }

        }

        var settings = await proxyStore.SaveAsync(
            request.Enabled,
            address,
            cancellationToken);
    return Results.Ok(settings);
});

app.MapGet("/openai/v1/models", async (
    GeminiWebProtocolProbe probe,
    CancellationToken cancellationToken) =>
{
    try
    {
        var models = await probe.GetKnownModelsAsync(cancellationToken);
        return Results.Ok(new
        {
            @object = "list",
            data = models.Select(model => new
            {
                id = model,
                @object = "model",
                created = 0,
                owned_by = "google"
            })
        });
    }
    catch (GeminiProviderNotConfiguredException)
    {
        return OpenAiError(503, "server_error", "No Gemini account has been configured.", code: "provider_not_configured");
    }
    catch (HttpRequestException exception)
    {
        app.Logger.LogWarning(exception, "Gemini model discovery failed.");
        return OpenAiError(502, "server_error", "Gemini model discovery failed. The saved cookie may be incomplete or expired; save a fresh full Gemini cookie and retry.", code: "model_discovery_failed");
    }
    catch (FormatException exception)
    {
        app.Logger.LogWarning(exception, "Gemini model heartbeat framing could not be parsed.");
        return OpenAiError(502, "server_error", "Gemini returned an unrecognized model catalog response.", code: "model_catalog_unrecognized");
    }
    catch (System.Text.Json.JsonException exception)
    {
        app.Logger.LogWarning(exception, "Gemini model heartbeat response could not be parsed.");
        return OpenAiError(502, "server_error", "Gemini returned an unrecognized model catalog response.", code: "model_catalog_unrecognized");
    }
});

app.MapGet("/openai/v1/models/{model}", async (
    string model,
    GeminiWebProtocolProbe probe,
    CancellationToken cancellationToken) =>
{
    try
    {
        var models = await probe.GetKnownModelsAsync(cancellationToken);
        var resolved = models.FirstOrDefault(id => id.Equals(model, StringComparison.OrdinalIgnoreCase));
        if (resolved is null)
        {
            return OpenAiError(404, "invalid_request_error", $"The model '{model}' does not exist.", parameter: "model", code: "model_not_found");
        }

        return Results.Ok(new { id = resolved, @object = "model", created = 0, owned_by = "google" });
    }
    catch (Exception exception) when (exception is GeminiProviderNotConfiguredException or HttpRequestException or FormatException or System.Text.Json.JsonException)
    {
        app.Logger.LogWarning(exception, "Gemini model detail lookup failed.");
        return OpenAiError(502, "server_error", "Gemini model discovery failed.", code: "model_discovery_failed");
    }
});

app.MapGet("/v1/models", async (
    GeminiWebProtocolProbe probe,
    CancellationToken cancellationToken) =>
{
    try
    {
        var models = await probe.GetKnownModelsAsync(cancellationToken);
        return Results.Ok(new
        {
            @object = "list",
            data = models.Select(model => new
            {
                id = model,
                @object = "model",
                created = 0,
                owned_by = "google"
            })
        });
    }
    catch (GeminiProviderNotConfiguredException)
    {
        return OpenAiError(503, "server_error", "No Gemini account has been configured.", code: "provider_not_configured");
    }
    catch (HttpRequestException)
    {
        return OpenAiError(502, "server_error", "Gemini model discovery failed.", code: "model_discovery_failed");
    }
});

app.MapGet("/v1/models/{model}", async (
    string model,
    GeminiWebProtocolProbe probe,
    CancellationToken cancellationToken) =>
{
    try
    {
        var models = await probe.GetKnownModelsAsync(cancellationToken);
        var resolved = models.FirstOrDefault(id => id.Equals(model, StringComparison.OrdinalIgnoreCase));
        return resolved is null
            ? OpenAiError(404, "invalid_request_error", $"The model '{model}' does not exist.", parameter: "model", code: "model_not_found")
            : Results.Ok(new { id = resolved, @object = "model", created = 0, owned_by = "google" });
    }
    catch (Exception exception) when (exception is GeminiProviderNotConfiguredException or HttpRequestException)
    {
        app.Logger.LogWarning(exception, "Gemini model detail lookup failed.");
        return OpenAiError(502, "server_error", "Gemini model discovery failed.", code: "model_discovery_failed");
    }
});

app.MapGet("/admin/usage-stats/summary",  (UsageMetrics usageMetrics) => Results.Ok(usageMetrics.GetSummary()));

app.MapGet("/admin/usage-stats/history", (HttpRequest request, UsageMetrics usageMetrics) =>
{
    var granularity = request.Query["granularity"].FirstOrDefault() ?? "hourly";
    if (granularity is not ("raw" or "five_min" or "hourly" or "daily"))
    {
        return OpenAiError(400, "invalid_request_error", "granularity must be raw, five_min, hourly, or daily.", parameter: "granularity");
    }

    var hoursValue = request.Query["hours"].FirstOrDefault() ?? "24";
    int? hours = null;
    if (!string.Equals(hoursValue, "all", StringComparison.OrdinalIgnoreCase))
    {
        if (!int.TryParse(hoursValue, out var parsedHours) || parsedHours <= 0)
        {
            return OpenAiError(400, "invalid_request_error", "hours must be a positive integer or 'all'.", parameter: "hours");
        }

        hours = parsedHours;
    }

    return Results.Ok(new { granularity, hours = hoursValue, data = usageMetrics.GetHistory(granularity, hours) });
});

app.MapPost("/openai/v1/images/generations", async (
    ImageGenerationInput request,
    IGeminiImageClient imageClient,
    UsageMetrics usageMetrics,
    CancellationToken cancellationToken) =>
    await GenerateImages(request, imageClient, usageMetrics, cancellationToken));

app.MapPost("/v1/images/generations", async (
    ImageGenerationInput request,
    IGeminiImageClient imageClient,
    UsageMetrics usageMetrics,
    CancellationToken cancellationToken) =>
    await GenerateImages(request, imageClient, usageMetrics, cancellationToken));

async Task<IResult> GenerateImages(
    ImageGenerationInput request,
    IGeminiImageClient imageClient,
    UsageMetrics usageMetrics,
    CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(request.Prompt) || request.Prompt.Length > 10_000)
    {
        return OpenAiError(400, "invalid_request_error", "prompt must contain between 1 and 10000 characters.", parameter: "prompt");
    }

    if (request.N is < 1 or > 10)
    {
        return OpenAiError(400, "invalid_request_error", "n must be between 1 and 10.", parameter: "n");
    }

    var model = string.IsNullOrWhiteSpace(request.Model) ? "gemini-pro" : request.Model.Trim();
    var responseFormat = string.IsNullOrWhiteSpace(request.ResponseFormat) ? "b64_json" : request.ResponseFormat;
    if (responseFormat is not ("b64_json" or "url"))
    {
        return OpenAiError(400, "invalid_request_error", "response_format must be 'b64_json' or 'url'.", parameter: "response_format");
    }

    var prompt = request.Prompt.Trim();
    if (!System.Text.RegularExpressions.Regex.IsMatch(prompt, "(image|picture|photo|draw|illustrat|图片|图像|绘制|画)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
    {
        prompt = $"Generate an image of: {prompt}";
    }

    var timer = Stopwatch.StartNew();
    try
    {
        var result = await imageClient.GenerateImageAsync(prompt, model, cancellationToken);
        timer.Stop();
        var images = result.Images.Take(request.N).Select(image => responseFormat == "url"
            ? (object)new { url = $"data:{image.ContentType};base64,{Convert.ToBase64String(image.Data)}" }
            : new { b64_json = Convert.ToBase64String(image.Data) }).ToArray();
        usageMetrics.Record(result.Model, true, timer.Elapsed, EstimateTokenCount(prompt), 0);
        return Results.Ok(new { created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), data = images });
    }
    catch (GeminiProviderNotConfiguredException)
    {
        timer.Stop();
        usageMetrics.Record(model, false, timer.Elapsed, EstimateTokenCount(prompt));
        return OpenAiError(503, "server_error", "The Gemini provider is not configured.", code: "provider_not_configured");
    }
    catch (GeminiQuotaExceededException)
    {
        timer.Stop();
        usageMetrics.Record(model, false, timer.Elapsed, EstimateTokenCount(prompt));
        return OpenAiError(429, "server_error", "All configured Gemini accounts have exhausted their quota.", code: "account_quota_exceeded");
    }
    catch (GeminiUpstreamUnavailableException)
    {
        timer.Stop();
        usageMetrics.Record(model, false, timer.Elapsed, EstimateTokenCount(prompt));
        return OpenAiError(503, "server_error", "Gemini is temporarily unavailable.", code: "gemini_upstream_unavailable");
    }
    catch (GeminiModelNotFoundException exception)
    {
        timer.Stop();
        usageMetrics.Record(model, false, timer.Elapsed, EstimateTokenCount(prompt));
        return OpenAiError(404, "invalid_request_error", exception.Message, code: "model_not_found", parameter: "model");
    }
    catch (HttpRequestException)
    {
        timer.Stop();
        usageMetrics.Record(model, false, timer.Elapsed, EstimateTokenCount(prompt));
        return OpenAiError(502, "server_error", "Gemini could not generate or download an image.", code: "image_generation_failed");
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        timer.Stop();
        usageMetrics.Record(model, false, timer.Elapsed, EstimateTokenCount(prompt));
        return Results.Empty;
    }
    catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
        timer.Stop();
        usageMetrics.Record(model, false, timer.Elapsed, EstimateTokenCount(prompt));
        return OpenAiError(504, "server_error", "The Gemini image request timed out.", code: "gemini_request_timeout");
    }
}

app.MapPost("/v1/chat/completions", async (
    HttpContext context,
    ChatCompletionInput request,
    IGeminiChatClient client,
    UsageMetrics usageMetrics,
    CancellationToken cancellationToken) =>
{
    var validationError = Validate(request, out var chatMessages);
    if (validationError is not null)
    {
        return OpenAiError(400, "invalid_request_error", validationError.Value.Message, parameter: validationError.Value.Parameter);
    }

    var requestedModel = string.IsNullOrWhiteSpace(request.Model) ? "gemini-pro" : request.Model.Trim();
    var normalizedMaxTokens = request.MaxTokens ?? request.MaxCompletionTokens;
    var normalizedReasoningEffort = ResolveThinkingEffort(
        requestedModel,
        request.ReasoningEffort,
        builder.Configuration["GeminiWebApi:DefaultThinkingLevel"] ?? "low",
        builder.Configuration.GetValue<bool?>("GeminiWebApi:ExtendedThinkingEnabled") ?? true,
        out _);
    var chatRequest = new GeminiChatRequest(
        requestedModel,
        chatMessages!,
        request.Temperature,
        normalizedMaxTokens,
        normalizedReasoningEffort);

    var timer = System.Diagnostics.Stopwatch.StartNew();
    var promptTokens = EstimateTokenCount(string.Join("\n\n", chatMessages!.Select(message => $"{message.Role}: {message.Content}")));
    if (request.Stream)
    {
        if (request.ResponseFormat?.Type == "file")
        {
            return OpenAiError(400, "invalid_request_error", "File response format is not supported with streaming.", parameter: "response_format");
        }

        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache, no-transform";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        var completionId = $"chatcmpl-{Guid.NewGuid():N}";
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var sseWriteLock = new SemaphoreSlim(1, 1);

        async Task WriteRawAsync(string content, CancellationToken token)
        {
            await sseWriteLock.WaitAsync(token);
            try
            {
                await context.Response.WriteAsync(content, token);
                await context.Response.Body.FlushAsync(token);
            }
            finally
            {
                sseWriteLock.Release();
            }
        }

        async Task WriteDataAsync(object data, CancellationToken token)
        {
            var json = JsonSerializer.Serialize(data, JsonSerializerOptions.Web);
            await WriteRawAsync($"data: {json}\n\n", token);
        }

        async Task SendKeepalivesAsync(CancellationToken token)
        {
            using var keepaliveTimer = new PeriodicTimer(TimeSpan.FromSeconds(15));
            try
            {
                while (await keepaliveTimer.WaitForNextTickAsync(token))
                {
                    await WriteRawAsync(": ping\n\n", token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        async Task WriteChunkAsync(object delta, string? finishReason, CancellationToken token)
        {
            await WriteDataAsync(new
            {
                id = completionId,
                @object = "chat.completion.chunk",
                created,
                model = requestedModel,
                choices = new[] { new { index = 0, delta, finish_reason = finishReason } }
            }, token);
        }

        async Task WriteErrorAsync(string message, string code, string type = "server_error", string? parameter = null)
        {
            var error = new Dictionary<string, object?>
            {
                ["message"] = message,
                ["type"] = type,
                ["code"] = code
            };
            if (parameter is not null)
            {
                error["param"] = parameter;
            }

            await WriteDataAsync(new { error }, CancellationToken.None);
            await WriteRawAsync("data: [DONE]\n\n", CancellationToken.None);
        }

        using var keepaliveCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var keepaliveTask = SendKeepalivesAsync(keepaliveCancellation.Token);
        try
        {
            await WriteChunkAsync(new { role = "assistant" }, null, cancellationToken);
            var response = await client.CompleteStreamAsync(
                chatRequest,
                async (text, token) => await WriteChunkAsync(new { content = text }, null, token),
                cancellationToken);
            timer.Stop();
            usageMetrics.Record(response.Model, true, timer.Elapsed, promptTokens, EstimateTokenCount(response.Content));
            await WriteChunkAsync(new { }, response.FinishReason, cancellationToken);
            await WriteRawAsync("data: [DONE]\n\n", cancellationToken);
        }
        catch (GeminiProviderNotConfiguredException exception)
        {
            timer.Stop();
            usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
            app.Logger.LogWarning(exception, "The Gemini provider is not configured for streaming chat completion.");
            await WriteErrorAsync("The Gemini provider is not configured.", "provider_not_configured");
        }
        catch (GeminiQuotaExceededException exception)
        {
            timer.Stop();
            usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
            app.Logger.LogWarning(exception, "All configured Gemini accounts exhausted their quota for streaming chat completion.");
            await WriteErrorAsync("All configured Gemini accounts have exhausted their quota.", "account_quota_exceeded");
        }
        catch (GeminiUpstreamUnavailableException exception)
        {
            timer.Stop();
            usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
            app.Logger.LogWarning(exception, "Gemini returned a temporary upstream error during streaming chat completion.");
            await WriteErrorAsync("Gemini is temporarily unavailable.", "gemini_upstream_unavailable");
        }
        catch (GeminiModelNotFoundException exception)
        {
            timer.Stop();
            usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
            await WriteErrorAsync(exception.Message, "model_not_found", "invalid_request_error", "model");
        }
        catch (HttpRequestException exception)
        {
            timer.Stop();
            usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
            app.Logger.LogWarning(exception, "Gemini streaming chat completion failed.");
            await WriteErrorAsync("Gemini could not complete the request.", "gemini_request_failed");
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            timer.Stop();
            usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
            app.Logger.LogWarning(exception, "Gemini streaming chat completion timed out.");
            await WriteErrorAsync("The Gemini request timed out.", "gemini_request_timeout");
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            timer.Stop();
            usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
            app.Logger.LogWarning(exception, "Gemini streaming chat completion was canceled after {ElapsedMilliseconds} ms.", timer.ElapsedMilliseconds);
        }
        catch (IOException exception) when (cancellationToken.IsCancellationRequested)
        {
            timer.Stop();
            usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
            app.Logger.LogWarning(exception, "Gemini streaming chat completion was disconnected after {ElapsedMilliseconds} ms.", timer.ElapsedMilliseconds);
        }
        finally
        {
            keepaliveCancellation.Cancel();
            await keepaliveTask;
        }

        return Results.Empty;
    }

    try
    {
        var response = await client.CompleteAsync(chatRequest, cancellationToken);
        timer.Stop();
        var completionTokens = EstimateTokenCount(response.Content);
        usageMetrics.Record(response.Model, true, timer.Elapsed, promptTokens, completionTokens);
        var completion = new Dictionary<string, object?>
        {
            ["id"] = $"chatcmpl-{Guid.NewGuid():N}",
            ["object"] = "chat.completion",
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["model"] = response.Model,
            ["choices"] = new[]
            {
                new
                {
                    index = 0,
                    message = new { role = "assistant", content = response.Content },
                    finish_reason = response.FinishReason
                }
            },
            ["usage"] = new
            {
                prompt_tokens = promptTokens,
                completion_tokens = completionTokens,
                total_tokens = promptTokens + completionTokens
            }
        };
        if (request.ResponseFormat?.Type == "file")
        {
            completion["files"] = new[]
            {
                new
                {
                    filename = GetOutputFileName(request.ResponseFormat.Filename),
                    content_type = "text/plain; charset=utf-8",
                    data = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(response.Content))
                }
            };
        }

        return Results.Ok(completion);
    }
    catch (GeminiProviderNotConfiguredException)
    {
        timer.Stop();
        usageMetrics.Record(request.Model!, false, timer.Elapsed, promptTokens);
        return OpenAiError(503, "server_error", "The Gemini provider is not configured.", code: "provider_not_configured");
    }
    catch (GeminiQuotaExceededException exception)
    {
        timer.Stop();
        usageMetrics.Record(request.Model!, false, timer.Elapsed, promptTokens);
        app.Logger.LogWarning(exception, "All configured Gemini accounts exhausted their quota for chat completion.");
        return OpenAiError(429, "server_error", "All configured Gemini accounts have exhausted their quota.", code: "account_quota_exceeded");
    }
    catch (GeminiUpstreamUnavailableException exception)
    {
        timer.Stop();
        usageMetrics.Record(request.Model!, false, timer.Elapsed, promptTokens);
        app.Logger.LogWarning(exception, "Gemini returned a temporary upstream error for chat completion.");
        return OpenAiError(503, "server_error", "Gemini is temporarily unavailable.", code: "gemini_upstream_unavailable");
    }
    catch (GeminiModelNotFoundException exception)
    {
        timer.Stop();
        usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
        return OpenAiError(404, "invalid_request_error", exception.Message, code: "model_not_found", parameter: "model");
    }
    catch (HttpRequestException exception)
    {
        timer.Stop();
        usageMetrics.Record(request.Model!, false, timer.Elapsed, promptTokens);
        app.Logger.LogWarning(exception, "Gemini chat completion failed.");
        return OpenAiError(502, "server_error", "Gemini could not complete the request.", code: "gemini_request_failed");
    }
    catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
    {
        timer.Stop();
        usageMetrics.Record(request.Model!, false, timer.Elapsed, promptTokens);
        app.Logger.LogWarning(exception, "Gemini chat completion timed out.");
        return OpenAiError(504, "server_error", "The Gemini request timed out.", code: "gemini_request_timeout");
    }
    catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
    {
        timer.Stop();
        usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
        app.Logger.LogWarning(
            exception,
            "Gemini chat completion request for model {Model} was canceled after {ElapsedMilliseconds} ms; returning an empty response.",
            requestedModel,
            timer.ElapsedMilliseconds);
        return Results.Empty;
    }
    catch (IOException exception) when (cancellationToken.IsCancellationRequested)
    {
        timer.Stop();
        usageMetrics.Record(requestedModel, false, timer.Elapsed, promptTokens);
        app.Logger.LogWarning(
            exception,
            "Gemini chat completion request for model {Model} encountered an I/O failure after cancellation at {ElapsedMilliseconds} ms; returning an empty response.",
            requestedModel,
            timer.ElapsedMilliseconds);
        return Results.Empty;
    }
});

app.MapPost("/openai/v1/responses", ResponsesHandler);
app.MapPost("/v1/responses", ResponsesHandler);

async Task<IResult> ResponsesHandler(
    HttpContext context,
    ResponsesInput request,
    IGeminiChatClient client,
    UsageMetrics usageMetrics,
    CancellationToken cancellationToken)
{
    if (!string.IsNullOrWhiteSpace(request.PreviousResponseId))
    {
        return OpenAiError(400, "invalid_request_error", "previous_response_id is not supported; send complete conversation history in input.", parameter: "previous_response_id");
    }

    if (!TryParseResponsesInput(request, out var messages, out var promptError))
    {
        return OpenAiError(400, "invalid_request_error", promptError, parameter: "input");
    }

    if (request.Tools is { ValueKind: JsonValueKind.Array } tools && tools.GetArrayLength() > 0)
    {
        return OpenAiError(400, "invalid_request_error", "Function tools are not supported by the Gemini Web protocol implementation.", parameter: "tools");
    }

    var requestedModel = string.IsNullOrWhiteSpace(request.Model) ? "gemini-pro" : request.Model.Trim();
    var defaultThinking = builder.Configuration["GeminiWebApi:DefaultThinkingLevel"] ?? "low";
    var thinkingEnabled = builder.Configuration.GetValue<bool?>("GeminiWebApi:ExtendedThinkingEnabled") ?? true;
    var effort = ResolveThinkingEffort(requestedModel, request.ReasoningEffort, defaultThinking, thinkingEnabled, out var explicitlyRequestedThinking);
    var chatRequest = new GeminiChatRequest(requestedModel, messages!, request.Temperature, request.MaxOutputTokens, effort);
    var promptTokens = EstimateTokenCount(string.Join("\n\n", messages!.Select(message => $"{message.Role}: {message.Content}")));

    if (request.Stream)
    {
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache, no-transform";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        var responseId = $"resp_{Guid.NewGuid():N}";
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var itemId = $"msg_{Guid.NewGuid():N}";
        var sequence = 0;

        async Task WriteResponseEventAsync(string eventType, object data)
        {
            var envelope = JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web);
            await context.Response.WriteAsync($"event: {eventType}\ndata: {envelope.GetRawText()}\n\n", cancellationToken);
            await context.Response.Body.FlushAsync(cancellationToken);
            sequence++;
        }

        object initialResponse(string status) => new
        {
            id = responseId,
            @object = "response",
            created_at = created,
            status,
            model = requestedModel,
            output = Array.Empty<object>(),
            usage = new { input_tokens = promptTokens, input_tokens_details = new { cached_tokens = 0 }, output_tokens = 0, output_tokens_details = new { reasoning_tokens = 0 }, total_tokens = promptTokens },
            previous_response_id = (string?)null,
            instructions = request.Instructions,
            error = (object?)null
        };

        await WriteResponseEventAsync("response.created", new { type = "response.created", sequence_number = 0, response = initialResponse("in_progress") });
        await WriteResponseEventAsync("response.in_progress", new { type = "response.in_progress", sequence_number = 1, response = initialResponse("in_progress") });
        await WriteResponseEventAsync("response.output_item.added", new { type = "response.output_item.added", sequence_number = 2, output_index = 0, item = new { id = itemId, type = "message", role = "assistant", status = "in_progress", content = Array.Empty<object>() } });
        await WriteResponseEventAsync("response.content_part.added", new { type = "response.content_part.added", sequence_number = 3, item_id = itemId, output_index = 0, content_index = 0, part = new { type = "output_text", text = "", annotations = Array.Empty<object>() } });

        try
        {
            var accumulated = new StringBuilder();
            var response = await client.CompleteStreamAsync(chatRequest, async (text, token) =>
            {
                accumulated.Append(text);
                await WriteResponseEventAsync("response.output_text.delta", new { type = "response.output_text.delta", sequence_number = sequence, item_id = itemId, output_index = 0, content_index = 0, delta = text });
            }, cancellationToken);

            var finalText = string.IsNullOrEmpty(accumulated.ToString()) ? response.Content : accumulated.ToString();
            var completionTokens = EstimateTokenCount(finalText);
            await WriteResponseEventAsync("response.output_text.done", new { type = "response.output_text.done", sequence_number = sequence, item_id = itemId, output_index = 0, content_index = 0, text = finalText });
            await WriteResponseEventAsync("response.content_part.done", new { type = "response.content_part.done", sequence_number = sequence, item_id = itemId, output_index = 0, content_index = 0, part = new { type = "output_text", text = finalText, annotations = Array.Empty<object>() } });
            await WriteResponseEventAsync("response.output_item.done", new { type = "response.output_item.done", sequence_number = sequence, output_index = 0, item = new { id = itemId, type = "message", role = "assistant", status = "completed", content = new[] { new { type = "output_text", text = finalText, annotations = Array.Empty<object>() } } } });

            var completed = new
            {
                id = responseId,
                @object = "response",
                created_at = created,
                status = "completed",
                model = response.Model,
                output = new[] { new { id = itemId, type = "message", role = "assistant", status = "completed", content = new[] { new { type = "output_text", text = finalText, annotations = Array.Empty<object>() } } } },
                usage = new { input_tokens = promptTokens, input_tokens_details = new { cached_tokens = 0 }, output_tokens = completionTokens, output_tokens_details = new { reasoning_tokens = 0 }, total_tokens = promptTokens + completionTokens },
                previous_response_id = (string?)null,
                instructions = request.Instructions,
                error = (object?)null
            };
            await WriteResponseEventAsync("response.completed", new { type = "response.completed", sequence_number = sequence, response = completed });
            usageMetrics.Record(response.Model, true, TimeSpan.Zero, promptTokens, completionTokens);
        }
        catch (Exception exception)
        {
            var isModelNotFound = exception is GeminiModelNotFoundException;
            var isUpstreamUnavailable = exception is GeminiUpstreamUnavailableException;
            var message = isModelNotFound
                ? exception.Message
                : exception is GeminiProviderNotConfiguredException
                    ? "The Gemini provider is not configured."
                    : exception is GeminiQuotaExceededException
                        ? "All configured Gemini accounts have exhausted their quota."
                        : isUpstreamUnavailable
                            ? "Gemini is temporarily unavailable."
                            : exception is TaskCanceledException
                                ? "The Gemini request timed out."
                                : "Gemini could not complete the request.";
            var errorType = isModelNotFound ? "invalid_request_error" : "api_error";
            var errorCode = isModelNotFound
                ? "model_not_found"
                : isUpstreamUnavailable ? "gemini_upstream_unavailable" : null;
            var error = new Dictionary<string, object?>
            {
                ["message"] = message,
                ["type"] = errorType,
                ["code"] = errorCode
            };
            if (isModelNotFound)
            {
                error["param"] = "model";
            }

            await WriteResponseEventAsync("response.failed", new { type = "response.failed", sequence_number = sequence, response = initialResponse("failed"), error });
        }

        return Results.Empty;
    }

    var timer = Stopwatch.StartNew();
    try
    {
        var response = await client.CompleteAsync(chatRequest, cancellationToken);
        timer.Stop();
        var completionTokens = EstimateTokenCount(response.Content);
        usageMetrics.Record(response.Model, true, timer.Elapsed, promptTokens, completionTokens);
        var completed = new
        {
            id = $"resp_{Guid.NewGuid():N}",
            @object = "response",
            created_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            status = "completed",
            model = response.Model,
            output = new[] { new { id = $"msg_{Guid.NewGuid():N}", type = "message", role = "assistant", status = "completed", content = new[] { new { type = "output_text", text = response.Content, annotations = Array.Empty<object>() } } } },
            usage = new { input_tokens = promptTokens, input_tokens_details = new { cached_tokens = 0 }, output_tokens = completionTokens, output_tokens_details = new { reasoning_tokens = 0 }, total_tokens = promptTokens + completionTokens },
            previous_response_id = (string?)null,
            instructions = request.Instructions,
            error = (object?)null
        };
        return Results.Ok(completed);
    }
    catch (GeminiProviderNotConfiguredException)
    {
        return OpenAiError(503, "service_unavailable_error", "The Gemini provider is not configured.", code: "provider_not_configured");
    }
    catch (GeminiQuotaExceededException)
    {
        return OpenAiError(429, "rate_limit_error", "All configured Gemini accounts have exhausted their quota.", code: "account_quota_exceeded");
    }
    catch (GeminiUpstreamUnavailableException exception)
    {
        app.Logger.LogWarning(exception, "Gemini returned a temporary upstream error for Responses API request.");
        return OpenAiError(503, "api_error", "Gemini is temporarily unavailable.", code: "gemini_upstream_unavailable");
    }
    catch (GeminiModelNotFoundException exception)
    {
        return OpenAiError(404, "invalid_request_error", exception.Message, code: "model_not_found", parameter: "model");
    }
    catch (HttpRequestException)
    {
        return OpenAiError(502, "api_error", "Gemini could not complete the request.", code: "gemini_request_failed");
    }
    catch (TaskCanceledException)
    {
        return OpenAiError(504, "timeout_error", "The Gemini request timed out.", code: "gemini_request_timeout");
    }
}

if (OperatingSystem.IsWindows())
{
    app.Lifetime.ApplicationStarted.Register(() => OpenControlPage(app));
}

app.Run();

static void OpenControlPage(WebApplication app)
{
    var address = app.Urls
        .Select(value => Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri : null)
        .FirstOrDefault(uri => uri is not null
            && uri.IsLoopback
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps));
    if (address is null)
    {
        app.Logger.LogWarning("The control page was not opened because no local HTTP address is available.");
        return;
    }

    var startInfo = new ProcessStartInfo(address.ToString()) { UseShellExecute = true };
    try
    {
        Process.Start(startInfo);
    }
    catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
    {
        app.Logger.LogWarning(exception, "The control page could not be opened in the system default browser.");
    }
}

static IResult OpenAiError(int statusCode, string type, string message, string? code = null, string? parameter = null) =>
    Results.Json(new
    {
        error = new
        {
            message,
            type,
            param = parameter,
            code
        }
    }, statusCode: statusCode);

static string ResolveThinkingEffort(
    string model,
    string? requestEffort,
    string defaultEffort,
    bool extendedThinkingEnabled,
    out bool explicitlyRequested)
{
    explicitlyRequested = false;
    var (_, suffixEffort) = SplitThinkingSuffix(model);
    var raw = suffixEffort ?? requestEffort;

    if (!string.IsNullOrWhiteSpace(raw))
    {
        explicitlyRequested = true;
        return (raw.Trim().ToLowerInvariant(), extendedThinkingEnabled) switch
        {
            ("none" or "off" or "disabled", _) => "none",
            ("low" or "minimal", true) => "low",
            ("medium", true) => "medium",
            ("high" or "xhigh" or "max", true) => "high",
            _ => extendedThinkingEnabled
                ? NormalizeDefaultThinkingEffort(defaultEffort)
                : "none"
        };
    }

    return extendedThinkingEnabled ? NormalizeDefaultThinkingEffort(defaultEffort) : "none";
}

static (string Model, string? Effort) SplitThinkingSuffix(string model)
{
    const string marker = "@think=";
    var index = model.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
    if (index < 0)
    {
        return (model, null);
    }

    var effort = model[(index + marker.Length)..].Trim();
    return (model[..index].Trim(), string.IsNullOrWhiteSpace(effort) ? null : effort);
}

static string NormalizeDefaultThinkingEffort(string value) => value.Trim().ToLowerInvariant() switch
{
    "low" => "low",
    "medium" => "medium",
    "high" => "high",
    _ => "none"
};

static bool TryParseResponsesInput(ResponsesInput request, out List<GeminiChatMessage>? messages, out string error)
{
    messages = null;
    error = "input must be a string or an array of supported input items.";
    if (request.Input is not JsonElement input)
    {
        return false;
    }

    var parsed = new List<GeminiChatMessage>();
    if (input.ValueKind == JsonValueKind.String)
    {
        var text = input.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "input must not be empty.";
            return false;
        }

        parsed.Add(new GeminiChatMessage("user", text));
        if (!string.IsNullOrWhiteSpace(request.Instructions))
        {
            parsed.Insert(0, new GeminiChatMessage("system", request.Instructions));
        }

        messages = parsed;
        return true;
    }

    if (input.ValueKind != JsonValueKind.Array)
    {
        return false;
    }

    if (!string.IsNullOrWhiteSpace(request.Instructions))
    {
        parsed.Add(new GeminiChatMessage("system", request.Instructions));
    }

    foreach (var item in input.EnumerateArray())
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            error = "Each input item must be an object with a supported type.";
            return false;
        }

        string? type;
        if (item.TryGetProperty("type", out var typeElement))
        {
            if (typeElement.ValueKind != JsonValueKind.String)
            {
                error = "Each input item must have a supported type.";
                return false;
            }

            type = typeElement.GetString();
        }
        else if (item.TryGetProperty("role", out _) && item.TryGetProperty("content", out _))
        {
            type = "message";
        }
        else
        {
            error = "Each input item must be an object with a supported type.";
            return false;
        }

        if (type == "message")
        {
            var role = item.TryGetProperty("role", out var roleElement) && roleElement.ValueKind == JsonValueKind.String
                ? roleElement.GetString()
                : "user";
            if (role is not ("system" or "developer" or "user" or "assistant"))
            {
                error = "Message input role must be system, developer, user, or assistant.";
                return false;
            }

            if (!item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            {
                error = "Message input content must be an array.";
                return false;
            }

            var text = new StringBuilder();
            var attachments = new List<GeminiChatAttachment>();
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object
                    || !part.TryGetProperty("type", out var partTypeElement)
                    || partTypeElement.ValueKind != JsonValueKind.String)
                {
                    error = "Each input content part must be an object with a type.";
                    return false;
                }

                var partType = partTypeElement.GetString();
                if ((partType is "input_text" or "output_text")
                    && part.TryGetProperty("text", out var textElement)
                    && textElement.ValueKind == JsonValueKind.String)
                {
                    text.Append(textElement.GetString());
                    continue;
                }

                if (partType is "input_image" or "image_url")
                {
                    var uri = "";
                    if (part.TryGetProperty("image_url", out var urlElement))
                    {
                        uri = urlElement.ValueKind == JsonValueKind.String
                            ? urlElement.GetString() ?? ""
                            : urlElement.TryGetProperty("url", out var nestedUrl) && nestedUrl.ValueKind == JsonValueKind.String
                                ? nestedUrl.GetString() ?? ""
                                : "";
                    }

                    if (!TryCreateResponseAttachment(uri, attachments, out error))
                    {
                        return false;
                    }

                    continue;
                }

                error = "Only input_text, output_text, input_image, and image_url content parts are supported.";
                return false;
            }

            parsed.Add(new GeminiChatMessage(role == "developer" ? "system" : role, text.ToString(), attachments));
            continue;
        }

        if (type is "function_call" or "function_call_output" or "tool_result")
        {
            error = "Tool calls and tool results are not supported by the Gemini Web protocol implementation.";
            return false;
        }

        error = "Unsupported Responses input item type.";
        return false;
    }

    if (parsed.Count == 0)
    {
        error = "input must contain at least one supported item.";
        return false;
    }

    messages = parsed;
    return true;
}

static bool TryCreateResponseAttachment(string uri, List<GeminiChatAttachment> attachments, out string error)
{
    error = "input_image must use a base64 image data URL.";
    if (!uri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    var comma = uri.IndexOf(',');
    if (comma < 0 || !uri[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    try
    {
        var metadata = uri[5..comma];
        var semicolon = metadata.IndexOf(';');
        var mimeType = semicolon >= 0 ? metadata[..semicolon] : metadata;
        var data = Convert.FromBase64String(uri[(comma + 1)..]);
        if (data.Length == 0)
        {
            error = "input_image must contain non-empty image data.";
            return false;
        }

        if (data.Length > GlobalConfig.MaxAttachmentSizeBytes)
        {
            error = $"Each file must not exceed {GlobalConfig.MaxAttachmentSizeMiB} MiB.";
            return false;
        }

        attachments.Add(new GeminiChatAttachment(data, mimeType, mimeType.EndsWith("png", StringComparison.OrdinalIgnoreCase) ? "image.png" : "image.jpg", 1));
        return true;
    }
    catch (FormatException)
    {
        return false;
    }
}

static int EstimateTokenCount(string text)
{
    var tokenCount = 0;
    var latinRunLength = 0;

    void FlushLatinRun()
    {
        if (latinRunLength > 0)
        {
            tokenCount += (latinRunLength + 3) / 4;
            latinRunLength = 0;
        }
    }

    foreach (var rune in text.EnumerateRunes())
    {
        if (Rune.IsWhiteSpace(rune))
        {
            FlushLatinRun();
        }
        else if (Rune.IsLetterOrDigit(rune) && rune.Value < 128)
        {
            latinRunLength++;
        }
        else
        {
            FlushLatinRun();
            tokenCount++;
        }
    }

    FlushLatinRun();
    return tokenCount;
}

static (string Message, string? Parameter)? Validate(
    ChatCompletionInput request,
    out List<GeminiChatMessage>? chatMessages)
{
    chatMessages = null;

    if (request.Messages is null || request.Messages.Count is < 1 or > 100)
    {
        return ("messages must contain between 1 and 100 items.", "messages");
    }

    if (request.ResponseFormat is not null && request.ResponseFormat.Type != "file")
    {
        return ("response_format.type must be 'file' when response_format is specified.", "response_format.type");
    }

    if (!string.IsNullOrWhiteSpace(request.ResponseFormat?.Filename)
        && (request.ResponseFormat.Filename.Length > 128
            || Path.GetFileName(request.ResponseFormat.Filename) != request.ResponseFormat.Filename
            || request.ResponseFormat.Filename.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_'))))
    {
        return ("response_format.filename must be a simple filename of up to 128 ASCII letters, digits, dots, dashes, or underscores.", "response_format.filename");
    }

    var totalContentLength = 0;
    var totalAttachmentBytes = 0;
    chatMessages = new List<GeminiChatMessage>(request.Messages.Count);
    for (var index = 0; index < request.Messages.Count; index++)
    {
        var message = request.Messages[index];
        if (message is null || message.Role is not ("system" or "developer" or "user" or "assistant"))
        {
            return ("Each message must have a supported role: system, developer, user, or assistant.", "messages");
        }

        if (!message.TryGetContent(out var content, out var attachments, out var attachmentBytes, out var contentError))
        {
            return (contentError, $"messages[{index}].content");
        }

        totalContentLength += content.Length;
        totalAttachmentBytes += attachmentBytes;
        if (totalContentLength > 100_000)
        {
            return ("Combined message content must not exceed 100000 characters.", "messages");
        }

        if (totalAttachmentBytes > 8 * 1024 * 1024)
        {
            return ("Combined file input must not exceed 8 MiB.", "messages");
        }

        chatMessages.Add(new GeminiChatMessage(
            message.Role == "developer" ? "system" : message.Role,
            content,
            attachments));
    }

    if (request.Temperature is < 0 or > 2)
    {
        return ("temperature must be between 0 and 2.", "temperature");
    }

    var effectiveMaxTokens = request.MaxTokens ?? request.MaxCompletionTokens;
    if (effectiveMaxTokens is <= 0 or > 8192)
    {
        return ("max_tokens/max_completion_tokens must be between 1 and 8192.", "max_tokens");
    }

    if (request.TopP is < 0 or > 1)
    {
        return ("top_p must be between 0 and 1.", "top_p");
    }

    if (request.PresencePenalty is < -2 or > 2)
    {
        return ("presence_penalty must be between -2 and 2.", "presence_penalty");
    }

    if (request.FrequencyPenalty is < -2 or > 2)
    {
        return ("frequency_penalty must be between -2 and 2.", "frequency_penalty");
    }

    if (request.Tools is { ValueKind: JsonValueKind.Array } tools && tools.GetArrayLength() > 0)
    {
        return ("Function tools are not supported by the Gemini Web protocol implementation.", "tools");
    }

    return null;
}

static string GetOutputFileName(string? requestedName)
{
    var name = Path.GetFileName(requestedName);
    if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_')))
    {
        return "response.txt";
    }

    return name;
}

static bool TryReadCookies(System.Text.Json.JsonElement input, out List<GeminiCookieEntry> cookies)
{
    cookies = [];
    if (input.ValueKind == System.Text.Json.JsonValueKind.Object)
    {
        foreach (var property in input.EnumerateObject())
        {
            if (property.Value.ValueKind != System.Text.Json.JsonValueKind.String
                || property.Value.GetString() is not { } value)
            {
                cookies.Clear();
                return false;
            }

            cookies.AddRange(GeminiCookieEntry.FromHeader($"{property.Name}={value}"));
        }
    }
    else if (input.ValueKind == System.Text.Json.JsonValueKind.Array)
    {
        foreach (var item in input.EnumerateArray())
        {
            if (item.ValueKind != System.Text.Json.JsonValueKind.Object
                || !TryGetStringProperty(item, "name", out var name)
                || !TryGetStringProperty(item, "value", out var value))
            {
                cookies.Clear();
                return false;
            }

            var domain = TryGetStringProperty(item, "domain", out var rawDomain) ? rawDomain.Trim().ToLowerInvariant() : ".google.com";
            var hostOnly = item.TryGetProperty("hostOnly", out var hostOnlyElement)
                && hostOnlyElement.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False
                ? hostOnlyElement.GetBoolean()
                : !domain.StartsWith(".", StringComparison.Ordinal);
            domain = hostOnly ? domain.TrimStart('.') : $".{domain.TrimStart('.')}";
            var baseDomain = domain.TrimStart('.');
            if (baseDomain != "google.com" && !baseDomain.EndsWith(".google.com", StringComparison.Ordinal))
            {
                continue;
            }

            var path = TryGetStringProperty(item, "path", out var cookiePath) && cookiePath.StartsWith('/')
                ? cookiePath
                : "/";
            DateTimeOffset? expiresAt = null;
            if (item.TryGetProperty("expirationDate", out var expiration)
                && expiration.ValueKind == System.Text.Json.JsonValueKind.Number
                && expiration.TryGetDouble(out var unixSeconds)
                && unixSeconds > 0)
            {
                try
                {
                    expiresAt = DateTimeOffset.FromUnixTimeMilliseconds((long)(unixSeconds * 1000));
                }
                catch (ArgumentOutOfRangeException)
                {
                    cookies.Clear();
                    return false;
                }

                if (expiresAt <= DateTimeOffset.UtcNow)
                {
                    continue;
                }
            }

            var secure = !item.TryGetProperty("secure", out var secureElement)
                || secureElement.ValueKind != System.Text.Json.JsonValueKind.False;
            cookies.Add(new GeminiCookieEntry(name, value, domain, path, expiresAt, secure));
        }
    }
    else
    {
        return false;
    }

    return cookies.Count > 0;
}

static bool TryGetStringProperty(System.Text.Json.JsonElement element, string propertyName, out string value)
{
    foreach (var property in element.EnumerateObject())
    {
        if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)
            && property.Value.ValueKind == System.Text.Json.JsonValueKind.String
            && property.Value.GetString() is { } propertyValue)
        {
            value = propertyValue;
            return true;
        }
    }

    value = string.Empty;
    return false;
}
