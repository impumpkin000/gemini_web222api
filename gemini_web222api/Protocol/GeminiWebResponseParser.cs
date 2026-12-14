using System.Globalization;
using System.Text;
using System.Text.Json;

namespace gemini_web222api.Protocol;

public sealed record GeminiWebRpcFrame(string RpcId, JsonElement Result);

public static class GeminiWebResponseParser
{
    public static IReadOnlyList<JsonElement> ParseFrames(string responseBody)
    {
        ArgumentNullException.ThrowIfNull(responseBody);

        if (responseBody.StartsWith(")]}'", StringComparison.Ordinal))
        {
            responseBody = responseBody[4..];
        }

        if (TryParseJsonLines(responseBody, out var lineFrames))
        {
            return lineFrames;
        }

        var bytes = Encoding.UTF8.GetBytes(responseBody);
        var offset = 0;
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
        {
            offset = Encoding.UTF8.Preamble.Length;
        }

        SkipWhitespace(bytes, ref offset);
        if (offset == bytes.Length)
        {
            return Array.Empty<JsonElement>();
        }

        if (!TryReadFrameLength(bytes, offset, out _, out _))
        {
            try
            {
                using var document = JsonDocument.Parse(bytes.AsMemory(offset));
                return new[] { document.RootElement.Clone() };
            }
            catch (JsonException exception)
            {
                throw new FormatException("The Gemini response contains incomplete or invalid JSON.", exception);
            }
        }

        var frames = new List<JsonElement>();
        while (true)
        {
            SkipWhitespace(bytes, ref offset);
            if (offset == bytes.Length)
            {
                break;
            }

            if (!TryReadFrameLength(bytes, offset, out var payloadOffset, out var payloadLength))
            {
                throw new FormatException($"Expected a length-prefixed Gemini response frame at byte {offset}.");
            }

            if (payloadLength > bytes.Length - payloadOffset)
            {
                throw new FormatException("The Gemini response frame is shorter than its declared byte length.");
            }

            try
            {
                using var document = JsonDocument.Parse(bytes.AsMemory(payloadOffset, payloadLength));
                frames.Add(document.RootElement.Clone());
            }
            catch (JsonException exception)
            {
                throw new FormatException("A Gemini response frame contains invalid JSON.", exception);
            }

            offset = payloadOffset + payloadLength;
        }

        return frames;
    }

    public static IReadOnlyList<GeminiWebRpcFrame> ParseRpcFrames(string responseBody)
    {
        var rpcFrames = new List<GeminiWebRpcFrame>();
        foreach (var frame in ParseFrames(responseBody))
        {
            var pending = new Stack<JsonElement>();
            pending.Push(frame);

            while (pending.TryPop(out var current))
            {
                if (current.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                if (current.GetArrayLength() >= 3
                    && current[0].ValueKind == JsonValueKind.String
                    && current[0].GetString() == "wrb.fr"
                    && current[1].ValueKind is JsonValueKind.String or JsonValueKind.Null)
                {
                    var rpcId = current[1].ValueKind == JsonValueKind.String
                        ? current[1].GetString()!
                        : "";
                    rpcFrames.Add(new GeminiWebRpcFrame(rpcId, current[2].Clone()));
                }

                foreach (var child in current.EnumerateArray())
                {
                    if (child.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    {
                        pending.Push(child);
                    }
                }
            }
        }

        return rpcFrames;
    }

    public static bool TryGetResponseText(JsonElement responsePart, out string content)
    {
        content = "";
        if (responsePart.ValueKind != JsonValueKind.Array
            || responsePart.GetArrayLength() <= 4
            || responsePart[4].ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var part in responsePart[4].EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Array || part.GetArrayLength() <= 1)
            {
                continue;
            }

            var snapshot = part[1];
            if (snapshot.ValueKind == JsonValueKind.String)
            {
                content = snapshot.GetString()!;
            }
            else if (snapshot.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in snapshot.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        content = item.GetString()!;
                    }
                }
            }
        }

        return !string.IsNullOrWhiteSpace(content);
    }

    public static IReadOnlyList<string> GetGeneratedImageUrls(JsonElement responsePart)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new Stack<JsonElement>();
        var imageParts = new Stack<JsonElement>();
        candidates.Push(responsePart);
        while (candidates.TryPop(out var candidate))
        {
            if (candidate.ValueKind == JsonValueKind.Array)
            {
                if (TryGetNestedValue(candidate, out var imagePart, 12, 7, 0))
                {
                    imageParts.Push(imagePart);
                }

                foreach (var child in candidate.EnumerateArray())
                {
                    candidates.Push(child);
                }
            }
            else if (candidate.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in candidate.EnumerateObject())
                {
                    candidates.Push(property.Value);
                }
            }
        }

        while (imageParts.TryPop(out var imagePart))
        {
            var pending = new Stack<JsonElement>();
            pending.Push(imagePart);
            while (pending.TryPop(out var current))
            {
                if (current.ValueKind == JsonValueKind.String)
                {
                    var value = current.GetString();
                    if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
                        && uri.Scheme == Uri.UriSchemeHttps
                        && (uri.Host.Equals("googleusercontent.com", StringComparison.OrdinalIgnoreCase)
                            || uri.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase)))
                    {
                        urls.Add(uri.AbsoluteUri);
                    }
                }
                else if (current.ValueKind == JsonValueKind.Array)
                {
                    foreach (var child in current.EnumerateArray())
                    {
                        pending.Push(child);
                    }
                }
                else if (current.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in current.EnumerateObject())
                    {
                        pending.Push(property.Value);
                    }
                }
            }
        }

        return urls.ToArray();
    }

    public static bool TryGetModel(JsonElement root, out string model)
    {
        var pending = new Stack<JsonElement>();
        pending.Push(root);

        while (pending.TryPop(out var current))
        {
            if (current.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in current.EnumerateObject())
                {
                    if (property.Name is "model" or "modelName" or "model_name" or "modelVersion" or "model_version"
                        && property.Value.ValueKind == JsonValueKind.String)
                    {
                        var candidate = property.Value.GetString();
                        if (candidate is not null && candidate.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase))
                        {
                            model = candidate;
                            return true;
                        }
                    }

                    if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    {
                        pending.Push(property.Value);
                    }
                }
            }
            else if (current.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in current.EnumerateArray())
                {
                    if (child.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    {
                        pending.Push(child);
                    }
                }
            }
        }

        model = "";
        return false;
    }

    public static bool TryGetNestedValue(JsonElement root, out JsonElement value, params object[] path)
    {
        ArgumentNullException.ThrowIfNull(path);
        value = root;

        foreach (var segment in path)
        {
            if (segment is int index)
            {
                if (index < 0 || value.ValueKind != JsonValueKind.Array || index >= value.GetArrayLength())
                {
                    value = default;
                    return false;
                }

                value = value[index];
                continue;
            }

            if (segment is string propertyName)
            {
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(propertyName, out value))
                {
                    value = default;
                    return false;
                }

                continue;
            }

            throw new ArgumentException("Path segments must be integer array indexes or string property names.", nameof(path));
        }

        return true;
    }

    private static bool TryReadFrameLength(byte[] bytes, int offset, out int payloadOffset, out int payloadLength)
    {
        payloadOffset = 0;
        payloadLength = 0;
        var lineEnd = offset;
        while (lineEnd < bytes.Length && bytes[lineEnd] is >= (byte)'0' and <= (byte)'9')
        {
            lineEnd++;
        }

        if (lineEnd == offset || lineEnd == bytes.Length || bytes[lineEnd] is not ((byte)'\n' or (byte)'\r'))
        {
            return false;
        }

        if (!int.TryParse(Encoding.ASCII.GetString(bytes, offset, lineEnd - offset), NumberStyles.None, CultureInfo.InvariantCulture, out payloadLength))
        {
            throw new FormatException("The Gemini response frame declares an invalid length.");
        }

        payloadOffset = lineEnd + 1;
        if (bytes[lineEnd] == (byte)'\r' && payloadOffset < bytes.Length && bytes[payloadOffset] == (byte)'\n')
        {
            payloadOffset++;
        }

        return true;
    }

    private static bool TryParseJsonLines(string responseBody, out IReadOnlyList<JsonElement> frames)
    {
        var parsedFrames = new List<JsonElement>();
        foreach (var line in responseBody.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.All(char.IsAsciiDigit))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(line);
                parsedFrames.Add(document.RootElement.Clone());
            }
            catch (JsonException)
            {
                frames = Array.Empty<JsonElement>();
                return false;
            }
        }

        frames = parsedFrames;
        return parsedFrames.Count > 0;
    }

    private static void SkipWhitespace(byte[] bytes, ref int offset)
    {
        while (offset < bytes.Length && bytes[offset] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            offset++;
        }
    }
}
