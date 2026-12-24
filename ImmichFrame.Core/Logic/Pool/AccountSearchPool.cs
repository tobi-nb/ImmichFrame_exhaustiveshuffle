using ImmichFrame.Core.Helpers;
using ImmichFrame.Core.Immich;
using ImmichFrame.Core.Immich.Client.Models;
using ImmichFrame.Core.Interfaces;
using ImmichFrame.Core.Logic.Shuffle;
using Microsoft.Extensions.Logging;
using AssetResponseDto = ImmichFrame.Core.Models.AssetResponseDto;

namespace ImmichFrame.Core.Logic.Pool;

/// <summary>
/// The assets matching the account's filters, shuffled exhaustively: none repeats before all were shown.
/// </summary>
public sealed class AccountSearchPool : IAssetPool, IDisposable
{
    private const int IndexPageSize = 1000;
    private const int ParallelLookups = 5;
    private const int MaxPickAttempts = 3;
    private static readonly TimeSpan DefaultIndexWait = TimeSpan.FromSeconds(2);

    private readonly IApiCache _apiCache;
    private readonly IImmichApi _immichApi;
    private readonly IAccountSettings _accountSettings;
    private readonly AssetRound _round;
    private readonly AssetIndex _index;

    public AccountSearchPool(IApiCache apiCache, IImmichApi immichApi, IAccountSettings accountSettings,
        AssetRound round, TimeSpan indexRefreshInterval, ILogger logger, TimeSpan? indexWait = null)
    {
        _apiCache = apiCache;
        _immichApi = immichApi;
        _accountSettings = accountSettings;
        _round = round;
        _index = new AssetIndex(ListAssets, indexRefreshInterval, indexWait ?? DefaultIndexWait, logger);
    }

    public async Task<long> GetAssetCount(CancellationToken ct = default)
    {
        if (await BuildFilter(ct) is not { } filter)
        {
            return 0;
        }

        return await _apiCache.GetOrAddAsync("stats", () =>
            _immichApi.CountAssetsAsync(new StatisticsSearchDto { Filter = filter }, ct));
    }

    public Task<IEnumerable<AssetResponseDto>> GetAssets(int requested, CancellationToken ct = default)
        => Draw(requested, imagesOnly: false, ct);

    public async Task<AssetResponseDto?> GetNextImage(CancellationToken ct = default)
        => (await Draw(1, imagesOnly: true, ct)).FirstOrDefault();

    public Task MarkShown(Guid assetId) => _round.MarkShownAsync(assetId);

    private async Task<IEnumerable<AssetResponseDto>> Draw(int requested, bool imagesOnly, CancellationToken ct)
    {
        if (requested <= 0 || await BuildFilter(ct) is null)
        {
            return [];
        }

        for (var attempt = 0; attempt < MaxPickAttempts; attempt++)
        {
            if (await _index.GetAsync() is not { } index)
            {
                break;
            }

            var picked = await _round.PickAsync(index, requested, imagesOnly);
            if (picked.Count == 0)
            {
                return [];
            }

            var assets = await LookUp(picked, ct);
            if (assets.Count < picked.Count)
            {
                // Deleted, archived or removed from the album since the index was loaded.
                _index.Remove(picked.Except(assets.Select(a => a.Id)).ToHashSet());
            }

            if (assets.Count > 0)
            {
                return assets;
            }
        }

        return await DrawWithoutIndex(requested, imagesOnly, ct);
    }

    /// <summary>
    /// Immich's own random pick, without the assets already shown where possible. Bridges the time until
    /// the index is loaded.
    /// </summary>
    private async Task<IEnumerable<AssetResponseDto>> DrawWithoutIndex(int requested, bool imagesOnly, CancellationToken ct)
    {
        var filter = (await BuildFilter(ct))!;
        if (imagesOnly)
        {
            filter.Type = new EnumFilterAssetType { In = [AssetTypeEnum.IMAGE] };
        }

        var assets = await SearchRandom(filter, Math.Min(requested * 10, IndexPageSize), ct);
        var notShown = await _round.NotShownAsync(assets.Select(a => a.Id));
        return assets.OrderBy(a => !notShown.Contains(a.Id)).Take(requested).ToList();
    }

    /// <summary>
    /// Loads the picked assets. Uses the account's filter instead of a plain lookup by id, so an asset
    /// that no longer matches is not shown.
    /// </summary>
    private async Task<IReadOnlyList<AssetResponseDto>> LookUp(IReadOnlyList<Guid> assetIds, CancellationToken ct)
    {
        var found = new AssetResponseDto?[assetIds.Count];
        await Parallel.ForAsync(0, assetIds.Count,
            new ParallelOptions { MaxDegreeOfParallelism = ParallelLookups, CancellationToken = ct },
            async (i, token) =>
            {
                if (await BuildFilter(token) is { } filter)
                {
                    filter.Id = new IdFilter { Eq = assetIds[i] };
                    found[i] = (await SearchRandom(filter, 1, token)).FirstOrDefault();
                }
            });
        return found.OfType<AssetResponseDto>().ToList();
    }

    private Task<IReadOnlyList<AssetResponseDto>> SearchRandom(SearchFilter filter, int size, CancellationToken ct) =>
        _immichApi.SearchRandomAsync(new RandomSearchDto
        {
            Size = size,
            WithExif = true,
            WithPeople = true,
            Filter = filter
        }, ct);

    private async Task<IReadOnlyList<AssetRef>> ListAssets(CancellationToken ct)
    {
        if (await BuildFilter(ct) is not { } filter)
        {
            return [];
        }

        var assets = new Dictionary<Guid, AssetRef>();
        string? cursor = null;
        do
        {
            var page = await _immichApi.SearchAssetsAsync(
                new MetadataSearchDto { Size = IndexPageSize, Cursor = cursor, Filter = filter }, ct);
            foreach (var asset in page.Assets)
            {
                assets[asset.Id] = new AssetRef(asset.Id, asset.Type == Models.AssetTypeEnum.Image);
            }

            cursor = page.NextCursor;
        } while (!string.IsNullOrEmpty(cursor));

        return assets.Values.ToList();
    }

    /// <summary>The account's search filter, or null when its configured sources cannot match anything.</summary>
    private async Task<SearchFilter?> BuildFilter(CancellationToken ct)
    {
        var tagIds = await ResolveTagIds(ct);
        return SearchFilters.HasConfiguredSource(_accountSettings) && !SearchFilters.HasMatchingBranch(_accountSettings, tagIds)
            ? null
            : SearchFilters.ForAccount(_accountSettings, tagIds);
    }

    private async Task<IReadOnlyList<Guid>> ResolveTagIds(CancellationToken ct)
    {
        if (_accountSettings.Tags is not { Count: > 0 } values)
        {
            return [];
        }

        var allTags = await _apiCache.GetOrAddAsync($"allTags_{_accountSettings.ImmichServerUrl}",
            () => _immichApi.GetAllTagsAsync(ct));
        var tagValueToTag = allTags.ToDictionary(t => t.Value);
        return values
            .Where(tagValueToTag.ContainsKey)
            .Select(value => tagValueToTag[value].Id)
            .ToList();
    }

    public void Dispose() => _index.Dispose();
}
