using ImmichFrame.Core.Models;

namespace ImmichFrame.Core.Logic.Pool;

public interface IAssetPool
{
    Task<long> GetAssetCount(CancellationToken ct = default);
    Task<IEnumerable<AssetResponseDto>> GetAssets(int requested, CancellationToken ct = default);

    /// <summary>The next still image, or null if the pool has none.</summary>
    async Task<AssetResponseDto?> GetNextImage(CancellationToken ct = default)
    {
        const int maxAttempts = 10;
        for (var i = 0; i < maxAttempts; i++)
        {
            var asset = (await GetAssets(1, ct)).FirstOrDefault();
            if (asset == null || asset.Type == AssetTypeEnum.Image)
            {
                return asset;
            }
        }

        return null;
    }

    /// <summary>Tells the pool that a client requested the asset's file, so it does not come up again soon.</summary>
    Task MarkShown(Guid assetId) => Task.CompletedTask;

    protected static async Task<IEnumerable<AssetResponseDto>> WaitAssets(
        int requested,
        Func<CancellationToken, Task<AssetResponseDto?>> supplier,
        CancellationToken? cancellationToken = null)
    {
        //allow up to one minute
        var ct = cancellationToken ?? new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token;

        var itemsRead = new List<AssetResponseDto>(requested > 0 ? requested : 0);

        for (var i = 0; i < requested; i++)
        {
            var asset = await supplier(ct);

            if (asset != null)
            {
                itemsRead.Add(asset);
            }
            else
            {
                break;
            }
        }

        return itemsRead;
    }
}