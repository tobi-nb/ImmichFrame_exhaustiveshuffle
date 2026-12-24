using ImmichFrame.Core.Models;
using ImmichFrame.Core.Interfaces;
using ImmichFrame.Core.Logic.Shuffle;

namespace ImmichFrame.Core.Logic.Pool;

public abstract class CachingApiAssetsPool(IApiCache apiCache) : IAssetPool
{
    private readonly object _roundLock = new();
    private IEnumerable<AssetResponseDto>? _roundAssets;
    private AssetRound _round = NewRound();

    public async Task<long> GetAssetCount(CancellationToken ct = default)
    {
        return (await AllAssets(ct)).Count();
    }

    public Task<IEnumerable<AssetResponseDto>> GetAssets(int requested, CancellationToken ct = default)
        => Draw(requested, imagesOnly: false, ct);

    public async Task<AssetResponseDto?> GetNextImage(CancellationToken ct = default)
        => (await Draw(1, imagesOnly: true, ct)).FirstOrDefault();

    public Task MarkShown(Guid assetId)
    {
        lock (_roundLock)
        {
            return _round.MarkShownAsync(assetId);
        }
    }

    private async Task<IEnumerable<AssetResponseDto>> Draw(int requested, bool imagesOnly, CancellationToken ct)
    {
        var allAssets = await AllAssets(ct);
        AssetRound round;
        lock (_roundLock)
        {
            // Reloaded assets (memories: the next day) are a new set, which starts its own round.
            if (!ReferenceEquals(_roundAssets, allAssets))
            {
                _roundAssets = allAssets;
                _round = NewRound();
            }

            round = _round;
        }

        var byId = allAssets.DistinctBy(a => a.Id).ToDictionary(a => a.Id);
        var eligible = byId.Values.Select(a => new AssetRef(a.Id, a.Type == AssetTypeEnum.Image)).ToList();
        return (await round.PickAsync(eligible, requested, imagesOnly)).Select(id => byId[id]).ToList();
    }

    private static AssetRound NewRound() => new(new NullShownAssetStore(), string.Empty);

    private async Task<IEnumerable<AssetResponseDto>> AllAssets(CancellationToken ct = default)
    {
        return await apiCache.GetOrAddAsync(GetType().FullName!, () => LoadAssets(ct));
    }

    protected abstract Task<IEnumerable<AssetResponseDto>> LoadAssets(CancellationToken ct = default);
}
