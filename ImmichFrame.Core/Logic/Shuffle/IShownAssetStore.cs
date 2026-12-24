namespace ImmichFrame.Core.Logic.Shuffle;

/// <summary>
/// Remembers which assets were already shown in the current round, so a round survives a restart.
/// </summary>
/// <remarks>
/// Implementations must not throw when the storage is unavailable: losing the memory of a round
/// only causes repeats, it must never stop the slideshow.
/// </remarks>
public interface IShownAssetStore
{
    Task<IReadOnlyCollection<Guid>> LoadAsync(string scope);
    Task AddAsync(string scope, Guid assetId);
    Task RemoveAsync(string scope, IReadOnlyCollection<Guid> assetIds);
}

/// <summary>Keeps nothing: the round lives in <see cref="AssetRound"/> only and ends with the process.</summary>
public sealed class NullShownAssetStore : IShownAssetStore
{
    public Task<IReadOnlyCollection<Guid>> LoadAsync(string scope) => Task.FromResult<IReadOnlyCollection<Guid>>([]);
    public Task AddAsync(string scope, Guid assetId) => Task.CompletedTask;
    public Task RemoveAsync(string scope, IReadOnlyCollection<Guid> assetIds) => Task.CompletedTask;
}
