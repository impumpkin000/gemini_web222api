using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace web_ui.Accounts;

public sealed record ProxySettingsSummary(
    bool Enabled,
    string Address);

public sealed class ProxySettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _filePath;
    private readonly IDataProtector _protector;

    public ProxySettingsStore(string dataDirectory, IDataProtectionProvider protectionProvider)
    {
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "proxy.dat");
        _protector = protectionProvider.CreateProtector("GeminiWebApi.ProxySettings.v1");
    }

    public async Task<ProxySettingsSummary> GetAsync(CancellationToken cancellationToken)
    {
        var settings = await ReadAsync(cancellationToken);
        return ToSummary(settings);
    }

    public async Task<ProxySettingsSummary> SaveAsync(
        bool enabled,
        string address,
        CancellationToken cancellationToken)
    {
        var settings = new StoredProxySettings(enabled, address);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        var protectedData = _protector.Protect(json);
        var temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temporaryPath, protectedData, cancellationToken);
        File.Move(temporaryPath, _filePath, overwrite: true);
        return ToSummary(settings);
    }

    private async Task<StoredProxySettings> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return new StoredProxySettings(false, "");
        }

        var protectedData = await File.ReadAllTextAsync(_filePath, cancellationToken);
        var json = _protector.Unprotect(protectedData);
        return JsonSerializer.Deserialize<StoredProxySettings>(json, JsonOptions)
            ?? throw new InvalidDataException("The encrypted proxy settings contain invalid data.");
    }

    private static ProxySettingsSummary ToSummary(StoredProxySettings settings) =>
        new(settings.Enabled, settings.Address);

    private sealed record StoredProxySettings(bool Enabled, string Address);
}
