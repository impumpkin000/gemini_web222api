using System.Text.Json;
using System.Text.RegularExpressions;

namespace web_ui.Diagnostics;

internal static class GeminiSessionToken
{
    private static readonly Regex TokenPattern = new(
        "\\\"SNlM0e\\\"\\s*:\\s*\\\"(?<token>(?:\\\\.|[^\\\"\\\\])*)\\\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool TryExtract(string page, out string token)
    {
        var match = TokenPattern.Match(page);
        if (!match.Success)
        {
            token = "";
            return false;
        }

        try
        {
            token = JsonSerializer.Deserialize<string>($"\"{match.Groups["token"].Value}\"") ?? "";
            return !string.IsNullOrWhiteSpace(token);
        }
        catch (JsonException)
        {
            token = "";
            return false;
        }
    }
}
