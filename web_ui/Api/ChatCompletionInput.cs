using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using gemini_web222api.Chat;
using web_ui;

namespace web_ui.Api;

public sealed class ChatCompletionInput
{
    public string? Model { get; init; }

    [JsonPropertyName("reasoning_effort")]
    public string? ReasoningEffort { get; init; }

    public List<ChatMessageInput>? Messages { get; init; }

    public bool Stream { get; init; }

    public double? Temperature { get; init; }

    [JsonPropertyName("top_p")]
    public double? TopP { get; init; }

    [JsonPropertyName("max_tokens")]
    public int? MaxTokens { get; init; }

    [JsonPropertyName("max_completion_tokens")]
    public int? MaxCompletionTokens { get; init; }

    public JsonElement? Stop { get; init; }

    [JsonPropertyName("presence_penalty")]
    public double? PresencePenalty { get; init; }

    [JsonPropertyName("frequency_penalty")]
    public double? FrequencyPenalty { get; init; }

    public int? Seed { get; init; }

    [JsonPropertyName("parallel_tool_calls")]
    public bool? ParallelToolCalls { get; init; }

    [JsonPropertyName("stream_options")]
    public JsonElement? StreamOptions { get; init; }

    [JsonPropertyName("tool_choice")]
    public JsonElement? ToolChoice { get; init; }

    public JsonElement? Tools { get; init; }

    [JsonPropertyName("conversation_id")]
    public string? ConversationId { get; init; }

    [JsonPropertyName("response_format")]
    public FileResponseFormatInput? ResponseFormat { get; init; }
}

public sealed class FileResponseFormatInput
{
    public string? Type { get; init; }

    public string? Filename { get; init; }
}

public sealed class ChatMessageInput
{
    public string? Role { get; init; }

    public JsonElement? Content { get; init; }

    public bool TryGetContent(
        out string content,
        out IReadOnlyList<GeminiChatAttachment> attachments,
        out int attachmentBytes,
        out string error)
    {
        content = "";
        attachments = Array.Empty<GeminiChatAttachment>();
        attachmentBytes = 0;
        error = "Each message content must be a string or an array of supported content parts.";

        if (Content is not JsonElement contentElement)
        {
            error = "Each message must have content.";
            return false;
        }

        if (contentElement.ValueKind == JsonValueKind.String)
        {
            content = contentElement.GetString()!;
            return true;
        }

        if (contentElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var text = new StringBuilder();
        var files = new List<GeminiChatAttachment>();
        foreach (var part in contentElement.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object
                || !part.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String)
            {
                error = "Each content part must have a supported type.";
                return false;
            }

            var type = typeElement.GetString();
            if (type is "text" or "input_text")
            {
                if (!part.TryGetProperty("text", out var textElement)
                    || textElement.ValueKind != JsonValueKind.String)
                {
                    error = "Text content parts must include a string text value.";
                    return false;
                }

                text.Append(textElement.GetString());
                continue;
            }

            if (type is "image_url" or "input_image")
            {
                if (!TryReadImageUrl(part, out var uri))
                {
                    error = "Image parts must include a base64 image data URL.";
                    return false;
                }

                if (!TryCreateAttachment(uri, "image/jpeg", "image.jpg", files, ref attachmentBytes, out error))
                {
                    return false;
                }

                continue;
            }

            if (type == "input_file")
            {
                if (!TryReadFile(part, out var uri, out var fileName, out error))
                {
                    return false;
                }

                if (uri.StartsWith("data:text/plain", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryGetDataUri(uri, out _, out var textFileData))
                    {
                        error = "Text file data must contain valid base64.";
                        return false;
                    }

                    text.Append(Encoding.UTF8.GetString(textFileData));
                    continue;
                }

                if (!TryCreateAttachment(uri, "application/octet-stream", fileName, files, ref attachmentBytes, out error))
                {
                    return false;
                }

                continue;
            }

            error = "Only text, image_url, input_image, and input_file content parts are supported.";
            return false;
        }

        content = text.ToString();
        attachments = files;
        return true;
    }

    private static bool TryReadImageUrl(JsonElement part, out string uri)
    {
        uri = "";
        JsonElement urlElement;
        if (part.TryGetProperty("image_url", out var imageElement))
        {
            if (imageElement.ValueKind == JsonValueKind.Object)
            {
                if (!imageElement.TryGetProperty("url", out urlElement)) return false;
            }
            else
            {
                urlElement = imageElement;
            }
        }
        else if (!part.TryGetProperty("url", out urlElement))
        {
            return false;
        }

        if (urlElement.ValueKind != JsonValueKind.String) return false;
        uri = urlElement.GetString()!;
        return IsImageDataUrl(uri);
    }

    private static bool TryReadFile(JsonElement part, out string uri, out string fileName, out string error)
    {
        uri = "";
        fileName = "file.bin";
        error = "File parts must include file_data as a base64 data URL.";
        if (part.TryGetProperty("filename", out var filenameElement)
            && filenameElement.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(filenameElement.GetString()))
        {
            var requestedName = filenameElement.GetString()!;
            if (!IsSafeFileName(requestedName))
            {
                error = "File names must be simple names of up to 128 ASCII letters, digits, dots, dashes, or underscores.";
                return false;
            }

            fileName = requestedName;
        }

        if (part.TryGetProperty("file_data", out var dataElement)
            && dataElement.ValueKind == JsonValueKind.String)
        {
            uri = dataElement.GetString()!;
            if (!TryGetDataUri(uri, out _, out var data))
            {
                error = "file_data must be a base64 data URL.";
                return false;
            }

            if (data.Length > GlobalConfig.MaxAttachmentSizeBytes)
            {
                error = $"Each file must not exceed {GlobalConfig.MaxAttachmentSizeMiB} MiB.";
                return false;
            }

            return true;
        }

        return false;
    }

    private static bool TryCreateAttachment(
        string uri,
        string defaultMimeType,
        string fileName,
        List<GeminiChatAttachment> attachments,
        ref int attachmentBytes,
        out string error)
    {
        error = "";
        if (!TryGetDataUri(uri, out var mimeType, out var data))
        {
            error = "Attachments must use a non-empty, valid base64 data URL.";
            return false;
        }

        attachmentBytes += data.Length;
        if (attachmentBytes > GlobalConfig.MaxAttachmentSizeBytes)
        {
            error = $"Combined file input must not exceed {GlobalConfig.MaxAttachmentSizeMiB} MiB.";
            return false;
        }

        var kind = mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            ? 1
            : mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
        var safeFileName = fileName == "image.jpg" ? GetImageFileName(mimeType) : fileName;
        attachments.Add(new GeminiChatAttachment(data, mimeType, safeFileName, kind));
        return true;
    }

    private static bool TryGetDataUri(string uri, out string mimeType, out byte[] data)
    {
        mimeType = "application/octet-stream";
        data = Array.Empty<byte>();
        if (!uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return false;
        var comma = uri.IndexOf(',');
        if (comma < 0 || !uri[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return false;

        var metadata = uri[5..comma];
        var semicolon = metadata.IndexOf(';');
        mimeType = semicolon >= 0 ? metadata[..semicolon] : metadata;
        if (string.IsNullOrWhiteSpace(mimeType)) return false;
        var encoded = uri[(comma + 1)..];
        if (encoded.Length > ((GlobalConfig.MaxAttachmentSizeBytes + 2) / 3 * 4) + 4) return false;
        try
        {
            data = Convert.FromBase64String(encoded);
            return data.Length > 0 && data.Length <= GlobalConfig.MaxAttachmentSizeBytes;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsImageDataUrl(string uri) =>
        uri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
        && TryGetDataUri(uri, out _, out _);

    private static string GetImageFileName(string mimeType) => mimeType.ToLowerInvariant() switch
    {
        "image/png" => "image.png",
        "image/webp" => "image.webp",
        "image/gif" => "image.gif",
        "image/jpeg" or "image/jpg" => "image.jpg",
        _ => "image.bin"
    };

    private static bool IsSafeFileName(string value) =>
        value.Length <= 128
        && Path.GetFileName(value) == value
        && value.Any(char.IsAsciiLetterOrDigit)
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_');
}
