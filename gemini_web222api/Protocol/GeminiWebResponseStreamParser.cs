using System.Globalization;
using System.Text;

namespace gemini_web222api.Protocol;

public sealed class GeminiWebResponseStreamParser
{
    private static readonly byte[] AntiJsonPrefix = ")]}'"u8.ToArray();
    private readonly List<byte> buffer = [];
    private StreamFormat format;
    private bool formatInitialized;
    private bool prefixChecked;
    private bool arrayStarted;

    public IReadOnlyList<GeminiWebRpcFrame> Append(ReadOnlySpan<byte> chunk)
    {
        foreach (var value in chunk)
        {
            buffer.Add(value);
        }

        var frames = new List<GeminiWebRpcFrame>();
        if (!TryInitializeFormat())
        {
            return frames;
        }

        if (format == StreamFormat.LengthPrefixed)
        {
            ParseLengthPrefixedFrames(frames);
        }
        else
        {
            ParseArrayFrames(frames);
        }

        return frames;
    }

    private bool TryInitializeFormat()
    {
        if (formatInitialized)
        {
            return true;
        }

        if (!prefixChecked)
        {
            var prefixLength = Math.Min(buffer.Count, AntiJsonPrefix.Length);
            if (buffer.Take(prefixLength).SequenceEqual(AntiJsonPrefix.Take(prefixLength)))
            {
                if (buffer.Count < AntiJsonPrefix.Length)
                {
                    return false;
                }

                buffer.RemoveRange(0, AntiJsonPrefix.Length);
            }

            prefixChecked = true;
        }

        RemoveLeadingWhitespace();
        if (buffer.Count == 0)
        {
            return false;
        }

        if (buffer[0] is >= (byte)'0' and <= (byte)'9')
        {
            format = StreamFormat.LengthPrefixed;
            formatInitialized = true;
            return true;
        }

        if (buffer[0] == (byte)'[')
        {
            format = StreamFormat.JsonArray;
            formatInitialized = true;
            return true;
        }

        throw new FormatException("The Gemini response stream did not start with a recognized frame.");
    }

    private void ParseLengthPrefixedFrames(List<GeminiWebRpcFrame> frames)
    {
        while (true)
        {
            RemoveLeadingWhitespace();
            var lineEnd = 0;
            while (lineEnd < buffer.Count && buffer[lineEnd] is >= (byte)'0' and <= (byte)'9')
            {
                lineEnd++;
            }

            if (lineEnd == buffer.Count)
            {
                return;
            }

            if (lineEnd == 0 || buffer[lineEnd] is not ((byte)'\n' or (byte)'\r'))
            {
                throw new FormatException("Expected a length-prefixed Gemini response frame.");
            }

            if (!int.TryParse(Encoding.ASCII.GetString(buffer.Take(lineEnd).ToArray()), NumberStyles.None, CultureInfo.InvariantCulture, out var payloadLength)
                || payloadLength < 0)
            {
                throw new FormatException("The Gemini response frame declares an invalid length.");
            }

            var payloadOffset = lineEnd + 1;
            if (buffer[lineEnd] == (byte)'\r')
            {
                if (payloadOffset == buffer.Count)
                {
                    return;
                }

                if (buffer[payloadOffset] == (byte)'\n')
                {
                    payloadOffset++;
                }
            }

            if (payloadLength > buffer.Count - payloadOffset)
            {
                return;
            }

            var remaining = buffer.Skip(payloadOffset).ToArray();
            var completePayloadLength = FindJsonValueLength(remaining);
            if (completePayloadLength == 0)
            {
                return;
            }

            var payload = Encoding.UTF8.GetString(remaining, 0, completePayloadLength);
            frames.AddRange(GeminiWebResponseParser.ParseRpcFrames(payload));
            buffer.RemoveRange(0, payloadOffset + completePayloadLength);
        }
    }

    private void ParseArrayFrames(List<GeminiWebRpcFrame> frames)
    {
        if (!arrayStarted)
        {
            RemoveLeadingWhitespace();
            if (buffer.Count == 0 || buffer[0] != (byte)'[')
            {
                return;
            }

            buffer.RemoveAt(0);
            arrayStarted = true;
        }

        while (true)
        {
            RemoveLeadingWhitespaceAndCommas();
            if (buffer.Count == 0 || buffer[0] == (byte)']')
            {
                return;
            }

            var valueLength = FindJsonValueLength(buffer);
            if (valueLength == 0)
            {
                return;
            }

            var value = Encoding.UTF8.GetString(buffer.GetRange(0, valueLength).ToArray());
            frames.AddRange(GeminiWebResponseParser.ParseRpcFrames(value));
            buffer.RemoveRange(0, valueLength);
        }
    }

    private static int FindJsonValueLength(IReadOnlyList<byte> bytes)
    {
        if (bytes.Count == 0)
        {
            return 0;
        }

        var first = bytes[0];
        if (first is (byte)'[' or (byte)'{')
        {
            var depth = 0;
            var inString = false;
            var escaped = false;
            for (var index = 0; index < bytes.Count; index++)
            {
                var current = bytes[index];
                if (inString)
                {
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (current == (byte)'\\')
                    {
                        escaped = true;
                    }
                    else if (current == (byte)'"')
                    {
                        inString = false;
                    }

                    continue;
                }

                if (current == (byte)'"')
                {
                    inString = true;
                }
                else if (current is (byte)'[' or (byte)'{')
                {
                    depth++;
                }
                else if ((current is (byte)']' or (byte)'}') && --depth == 0)
                {
                    return index + 1;
                }
            }

            return 0;
        }

        if (first == (byte)'"')
        {
            var escaped = false;
            for (var index = 1; index < bytes.Count; index++)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (bytes[index] == (byte)'\\')
                {
                    escaped = true;
                }
                else if (bytes[index] == (byte)'"')
                {
                    return index + 1;
                }
            }

            return 0;
        }

        for (var index = 0; index < bytes.Count; index++)
        {
            if (bytes[index] is (byte)',' or (byte)']' or (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t')
            {
                return index;
            }
        }

        return 0;
    }

    private void RemoveLeadingWhitespace()
    {
        var count = 0;
        while (count < buffer.Count && buffer[count] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            count++;
        }

        if (count > 0)
        {
            buffer.RemoveRange(0, count);
        }
    }

    private void RemoveLeadingWhitespaceAndCommas()
    {
        var count = 0;
        while (count < buffer.Count && buffer[count] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',')
        {
            count++;
        }

        if (count > 0)
        {
            buffer.RemoveRange(0, count);
        }
    }

    private enum StreamFormat
    {
        LengthPrefixed,
        JsonArray
    }
}
