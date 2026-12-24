using System.Collections.Concurrent;

namespace ImmichFrame.Core.Logic.Shuffle;

/// <summary>The part of an asset the shuffle needs to know.</summary>
public readonly record struct AssetRef(Guid Id, bool IsImage);

/// <summary>
/// Exhaustive shuffle: picks at random, but only among assets that were not shown yet. Once every
/// eligible asset was shown, a new round starts.
/// </summary>
/// <remarks>
/// Picking an asset does not count as showing it. Clients ask for lists they only show in part
/// (a page reload, the Android app using the list just to schedule videos), so an asset counts
/// once its file was requested, see <see cref="MarkShownAsync"/>.
/// </remarks>
public sealed class AssetRound(IShownAssetStore store, string scope)
{
    // Shown last, so not picked first when a new round starts.
    private const int RecentAssets = 10;

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Queue<Guid> _recent = new();
    private HashSet<Guid>? _shown;

    /// <summary>
    /// Up to <paramref name="count"/> random assets that were not shown in this round. Returns fewer at
    /// the end of a round instead of mixing two rounds.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> PickAsync(IReadOnlyCollection<AssetRef> eligible, int count, bool imagesOnly = false)
    {
        if (count <= 0)
        {
            return [];
        }

        await _lock.WaitAsync();
        try
        {
            var shown = await ShownAsync();
            var wanted = imagesOnly ? eligible.Where(a => a.IsImage).ToList() : eligible;
            var candidates = wanted.Where(a => !shown.Contains(a.Id)).Select(a => a.Id).ToArray();

            if (candidates.Length == 0)
            {
                if (wanted.Count == 0)
                {
                    return [];
                }

                // A client that only asks for images must not restart the videos while some are still
                // waiting, but has to restart them once all were shown: nobody else would.
                var videosLeft = imagesOnly && eligible.Any(a => !a.IsImage && !shown.Contains(a.Id));
                await RestartAsync(shown, videosLeft ? wanted : eligible);
                candidates = wanted.Select(a => a.Id).ToArray();
            }

            Random.Shared.Shuffle(candidates);
            return candidates.OrderBy(id => _recent.Contains(id)).Take(count).ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>The ids that were not shown in this round.</summary>
    public async Task<IReadOnlySet<Guid>> NotShownAsync(IEnumerable<Guid> assetIds)
    {
        await _lock.WaitAsync();
        try
        {
            var shown = await ShownAsync();
            return assetIds.Where(id => !shown.Contains(id)).ToHashSet();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task MarkShownAsync(Guid assetId)
    {
        await _lock.WaitAsync();
        try
        {
            if (!_recent.Contains(assetId))
            {
                _recent.Enqueue(assetId);
                if (_recent.Count > RecentAssets)
                {
                    _recent.Dequeue();
                }
            }

            if ((await ShownAsync()).Add(assetId))
            {
                await store.AddAsync(scope, assetId);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task RestartAsync(HashSet<Guid> shown, IEnumerable<AssetRef> assets)
    {
        // Only the eligible assets: after a filter change, those outside it keep their state.
        var ids = assets.Select(a => a.Id).Where(shown.Remove).ToList();
        await store.RemoveAsync(scope, ids);
    }

    private async Task<HashSet<Guid>> ShownAsync() => _shown ??= [.. await store.LoadAsync(scope)];
}

/// <summary>
/// One <see cref="AssetRound"/> per Immich server. Outlives the account logic, which is rebuilt when the
/// account settings change, and is shared by accounts that can see the same assets.
/// </summary>
public sealed class AssetRoundRegistry(IShownAssetStore store)
{
    private readonly ConcurrentDictionary<string, AssetRound> _rounds = new();

    public AssetRound ForServer(string immichServerUrl) =>
        _rounds.GetOrAdd(immichServerUrl.Trim().TrimEnd('/').ToLowerInvariant(), scope => new AssetRound(store, scope));
}
