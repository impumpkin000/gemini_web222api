using web_ui;

namespace web_ui.Diagnostics;

public sealed class UsageMetrics
{
    private readonly object _gate = new();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly Queue<UsageEntry> _entries = new();
    private long _requests;
    private long _errors;
    private long _totalPromptTokens;
    private long _totalCompletionTokens;
    private double _totalLatencyMilliseconds;
    private double _maximumLatencyMilliseconds;
    private readonly Dictionary<string, long> _requestsByModel = new(StringComparer.OrdinalIgnoreCase);

    public void Record(
        string model,
        bool succeeded,
        TimeSpan elapsed,
        int promptTokens = 0,
        int completionTokens = 0)
    {
        var now = DateTimeOffset.UtcNow;
        var latency = Math.Max(0, elapsed.TotalMilliseconds);
        var entry = new UsageEntry(now, model, succeeded, latency, promptTokens, completionTokens);
        lock (_gate)
        {
            _requests++;
            if (!succeeded)
            {
                _errors++;
            }

            _totalPromptTokens += promptTokens;
            _totalCompletionTokens += completionTokens;
            _totalLatencyMilliseconds += latency;
            _maximumLatencyMilliseconds = Math.Max(_maximumLatencyMilliseconds, latency);
            _requestsByModel[model] = _requestsByModel.GetValueOrDefault(model) + 1;
            _entries.Enqueue(entry);
            while (_entries.Count > GlobalConfig.MaximumUsageHistoryEntries)
            {
                _entries.Dequeue();
            }
        }
    }

    public object GetSummary()
    {
        lock (_gate)
        {
            return new
            {
                requests = _requests,
                errors = _errors,
                total_prompt_tokens = _totalPromptTokens,
                total_completion_tokens = _totalCompletionTokens,
                models = _requestsByModel.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(pair => new { model = pair.Key, requests = pair.Value }).ToArray(),
                average_latency_ms = _requests == 0 ? 0 : _totalLatencyMilliseconds / _requests,
                max_latency_ms = _maximumLatencyMilliseconds,
                uptime_seconds = (long)(DateTimeOffset.UtcNow - _startedAt).TotalSeconds
            };
        }
    }

    public IReadOnlyList<object> GetHistory(string granularity, int? hours)
    {
        UsageEntry[] entries;
        lock (_gate)
        {
            entries = _entries.ToArray();
        }

        var cutoff = hours is null ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow.AddHours(-hours.Value);
        var filtered = entries.Where(entry => entry.Timestamp >= cutoff);
        if (granularity == "raw")
        {
            return filtered.Select(entry => (object)new
            {
                timestamp = entry.Timestamp,
                model = entry.Model,
                success = entry.Succeeded,
                latency_ms = entry.LatencyMilliseconds,
                prompt_tokens = entry.PromptTokens,
                completion_tokens = entry.CompletionTokens
            }).ToArray();
        }

        var interval = granularity switch
        {
            "five_min" => TimeSpan.FromMinutes(5),
            "hourly" => TimeSpan.FromHours(1),
            "daily" => TimeSpan.FromDays(1),
            _ => throw new ArgumentOutOfRangeException(nameof(granularity))
        };
        return filtered
            .GroupBy(entry => new DateTimeOffset(entry.Timestamp.UtcTicks - entry.Timestamp.UtcTicks % interval.Ticks, TimeSpan.Zero))
            .OrderBy(group => group.Key)
            .Select(group => (object)new
            {
                timestamp = group.Key,
                requests = group.LongCount(),
                errors = group.LongCount(entry => !entry.Succeeded),
                prompt_tokens = group.Sum(entry => (long)entry.PromptTokens),
                completion_tokens = group.Sum(entry => (long)entry.CompletionTokens),
                average_latency_ms = group.Average(entry => entry.LatencyMilliseconds),
                max_latency_ms = group.Max(entry => entry.LatencyMilliseconds)
            }).ToArray();
    }

    private sealed record UsageEntry(
        DateTimeOffset Timestamp,
        string Model,
        bool Succeeded,
        double LatencyMilliseconds,
        int PromptTokens,
        int CompletionTokens);
}
