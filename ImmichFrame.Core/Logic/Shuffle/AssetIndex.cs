using Microsoft.Extensions.Logging;

namespace ImmichFrame.Core.Logic.Shuffle;

/// <summary>
/// The ids of all assets an account may show. Loaded and refreshed in the background, because listing a
/// large library takes many requests and clients would run into their timeouts.
/// </summary>
public sealed class AssetIndex(
    Func<CancellationToken, Task<IReadOnlyList<AssetRef>>> load,
    TimeSpan refreshInterval,
    TimeSpan maxWait,
    ILogger logger) : IDisposable
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private readonly CancellationTokenSource _disposed = new();
    private readonly object _lock = new();
    private IReadOnlyList<AssetRef>? _assets;
    private Task _loading = Task.CompletedTask;
    private DateTime _nextLoadUtc = DateTime.MinValue;

    /// <summary>The assets, or null while the first load is still running (or failed).</summary>
    public async Task<IReadOnlyList<AssetRef>?> GetAsync()
    {
        Task loading;
        lock (_lock)
        {
            if (_loading.IsCompleted && DateTime.UtcNow >= _nextLoadUtc && !_disposed.IsCancellationRequested)
            {
                _loading = Task.Run(LoadAsync);
            }

            if (_assets != null)
            {
                return _assets;
            }

            loading = _loading;
        }

        // Small libraries are listed quickly enough to wait for.
        await Task.WhenAny(loading, Task.Delay(maxWait));
        lock (_lock)
        {
            return _assets;
        }
    }

    /// <summary>Drops assets that turned out to be gone, until the next refresh confirms it.</summary>
    public void Remove(IReadOnlySet<Guid> assetIds)
    {
        lock (_lock)
        {
            _assets = _assets?.Where(a => !assetIds.Contains(a.Id)).ToList();
        }
    }

    private async Task LoadAsync()
    {
        try
        {
            var assets = await load(_disposed.Token);
            lock (_lock)
            {
                _assets = assets;
                _nextLoadUtc = DateTime.UtcNow + refreshInterval;
            }

            logger.LogDebug("Listed {count} asset(s) for the shuffle", assets.Count);
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                _nextLoadUtc = DateTime.UtcNow + RetryDelay;
            }

            if (!_disposed.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Failed to list the assets for the shuffle, retrying in {delay}", RetryDelay);
            }
        }
    }

    public void Dispose() => _disposed.Cancel();
}
