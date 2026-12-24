using ImmichFrame.Core.Models;
using ImmichFrame.Core.Helpers;

namespace ImmichFrame.Core.Logic.Pool;

public class MultiAssetPool(IEnumerable<IAssetPool> delegates) : IAssetPool
{
    public async Task<long> GetAssetCount(CancellationToken ct = default)
    {
        var counts = delegates.Select(pool => pool.GetAssetCount(ct));
        return (await Task.WhenAll(counts)).Sum();
    }

    public async Task<IEnumerable<AssetResponseDto>> GetAssets(int requested, CancellationToken ct = default)
    {
        // One batch per pool instead of one call per asset: a pool only avoids duplicates within a batch.
        var pools = delegates.ToList();
        var counts = await Task.WhenAll(pools.Select(p => p.GetAssetCount(ct)));
        var weights = pools.Zip(counts).ToDictionary(x => x.First, x => x.Second);
        var batches = new Dictionary<IAssetPool, Queue<AssetResponseDto>>();
        var assets = new Dictionary<Guid, AssetResponseDto>();
        while (assets.Count < requested)
        {
            var pool = await pools
                .Where(p => !batches.TryGetValue(p, out var batch) || batch.Count > 0)
                .ChooseOne(p => Task.FromResult(weights[p]));
            if (pool == null)
            {
                break;
            }

            if (!batches.TryGetValue(pool, out var queue))
            {
                batches[pool] = queue = new Queue<AssetResponseDto>(await pool.GetAssets(requested, ct));
            }

            // Pools can overlap, e.g. a memory that is also a favorite.
            if (queue.TryDequeue(out var asset))
            {
                assets.TryAdd(asset.Id, asset);
            }
        }

        return assets.Values;
    }

    public async Task<AssetResponseDto?> GetNextImage(CancellationToken ct = default)
    {
        var remaining = delegates.ToList();
        while (await remaining.ChooseOne(p => p.GetAssetCount(ct)) is { } pool)
        {
            if (await pool.GetNextImage(ct) is { } image)
            {
                return image;
            }

            // Only videos in there.
            remaining.Remove(pool);
        }

        return null;
    }

    public Task MarkShown(Guid assetId) => Task.WhenAll(delegates.Select(pool => pool.MarkShown(assetId)));
}
