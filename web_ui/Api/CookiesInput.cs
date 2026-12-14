using System.Text.Json;
using System.Text.Json.Serialization;

namespace web_ui.Api;

public sealed class CookiesInput
{
    [JsonPropertyName("encryptedKey")]
    public string? EncryptedKey { get; init; }

    [JsonPropertyName("iv")]
    public string? Iv { get; init; }

    [JsonPropertyName("ciphertext")]
    public string? Ciphertext { get; init; }
}

public sealed class DecryptedCookiesPayload
{
    [JsonPropertyName("magic")]
    public string? Magic { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("accounts")]
    public JsonElement? Accounts { get; init; }

    [JsonPropertyName("cookies")]
    public JsonElement Cookies { get; init; }
}
