using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using web_ui.Accounts;

namespace web_ui.Diagnostics;

public sealed class GeminiAccountModelRefreshService(
    CookieAccountStore accountStore,
    GeminiWebProtocolProbe probe,
    ILogger<GeminiAccountModelRefreshService> logger) : BackgroundService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions
    {
        SingleReader = true,
        AllowSynchronousContinuations = false
    });
    private readonly ConcurrentDictionary<Guid, byte> _queuedAccounts = new();

    public void Enqueue(Guid accountId)
    {
        if (_queuedAccounts.TryAdd(accountId, 0) && !_queue.Writer.TryWrite(accountId))
        {
            _queuedAccounts.TryRemove(accountId, out _);
            throw new InvalidOperationException("The Gemini account model refresh queue is unavailable.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var refreshTasks = new HashSet<Task>();
        try
        {
            await foreach (var accountId in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                refreshTasks.RemoveWhere(task => task.IsCompleted);
                refreshTasks.Add(ProcessQueuedAccountAsync(accountId, stoppingToken));
            }
        }
        finally
        {
            await Task.WhenAll(refreshTasks);
        }
    }

    private async Task ProcessQueuedAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        try
        {
            await RefreshUntilSuccessfulOrRemovedAsync(accountId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Gemini model discovery stopped unexpectedly for account {AccountId}.", accountId);
        }
        finally
        {
            _queuedAccounts.TryRemove(accountId, out _);
        }
    }

    private async Task RefreshUntilSuccessfulOrRemovedAsync(Guid accountId, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!await accountStore.ContainsAsync(accountId, cancellationToken))
            {
                probe.RemoveAccountModels(accountId);
                logger.LogInformation("Gemini model discovery stopped because account {AccountId} was deleted.", accountId);
                return;
            }

            try
            {
                await probe.RefreshAccountModelsAsync(accountId, cancellationToken);
                if (!await accountStore.ContainsAsync(accountId, cancellationToken))
                {
                    probe.RemoveAccountModels(accountId);
                    logger.LogInformation("Gemini model discovery stopped because account {AccountId} was deleted.", accountId);
                    return;
                }

                logger.LogInformation("Gemini model discovery completed for account {AccountId}.", accountId);
                return;
            }
            catch (GeminiModelDiscoveryException exception)
            {
                logger.LogError(exception, "Gemini returned no recognizable models for account {AccountId}; automatic retry stopped.", accountId);
                return;
            }
            catch (HttpRequestException exception) when (IsRetryableNetworkError(exception))
            {
                logger.LogWarning(exception, "Gemini model discovery failed for account {AccountId}; retrying in {RetryIntervalSeconds} seconds.", accountId, RetryInterval.TotalSeconds);
            }
            catch (HttpRequestException exception)
            {
                logger.LogError(exception, "Gemini model discovery failed with a non-retryable response for account {AccountId}.", accountId);
                return;
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Gemini model discovery timed out for account {AccountId}; retrying in {RetryIntervalSeconds} seconds.", accountId, RetryInterval.TotalSeconds);
            }
            catch (KeyNotFoundException exception)
            {
                probe.RemoveAccountModels(accountId);
                logger.LogInformation(exception, "Gemini model discovery stopped because account {AccountId} was deleted.", accountId);
                return;
            }
            catch (Exception exception) when (exception is FormatException or JsonException)
            {
                logger.LogError(exception, "Gemini model discovery could not be completed for account {AccountId}; automatic retry stopped.", accountId);
                return;
            }
            catch (IOException exception)
            {
                logger.LogWarning(exception, "Gemini model discovery encountered a network I/O error for account {AccountId}; retrying in {RetryIntervalSeconds} seconds.", accountId, RetryInterval.TotalSeconds);
            }

            if (!await accountStore.ContainsAsync(accountId, cancellationToken))
            {
                probe.RemoveAccountModels(accountId);
                logger.LogInformation("Gemini model discovery stopped because account {AccountId} was deleted.", accountId);
                return;
            }

            await Task.Delay(RetryInterval, cancellationToken);
        }
    }

    private static bool IsRetryableNetworkError(HttpRequestException exception)
    {
        Exception rootCause = exception;
        while (rootCause.InnerException is not null)
        {
            rootCause = rootCause.InnerException;
        }

        return rootCause switch
        {
            SocketException => true,
            IOException => true,
            TaskCanceledException => true,
            HttpRequestException { StatusCode: null } => true,
            HttpRequestException requestException => requestException.StatusCode is HttpStatusCode.RequestTimeout
                or HttpStatusCode.TooManyRequests || (int)requestException.StatusCode >= 500,
            _ => false
        };
    }
}
