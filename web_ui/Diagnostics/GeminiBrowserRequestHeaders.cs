namespace web_ui.Diagnostics;

internal static class GeminiBrowserRequestHeaders
{
    public static void Add(HttpRequestMessage request, string cookie, int accountIndex = 0)
    {
        if (!string.IsNullOrWhiteSpace(cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("sec-ch-ua", "\"Google Chrome\";v=\"131\", \"Chromium\";v=\"131\", \"Not_A Brand\";v=\"24\"");
        request.Headers.TryAddWithoutValidation("sec-ch-ua-mobile", "?0");
        request.Headers.TryAddWithoutValidation("sec-ch-ua-platform", "\"Windows\"");
        request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        request.Headers.TryAddWithoutValidation("X-Same-Domain", "1");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", request.Method == HttpMethod.Get ? "navigate" : "cors");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", request.Method == HttpMethod.Get ? "document" : "empty");
        request.Headers.TryAddWithoutValidation("Origin", "https://gemini.google.com");
        var accountPath = accountIndex == 0 ? "" : $"u/{accountIndex}/";
        request.Headers.TryAddWithoutValidation("Referer", $"https://gemini.google.com/{accountPath}");
    }
}
