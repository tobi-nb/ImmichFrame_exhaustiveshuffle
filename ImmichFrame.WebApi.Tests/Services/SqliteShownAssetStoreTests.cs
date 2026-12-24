using ImmichFrame.Core.Logic.Shuffle;
using ImmichFrame.WebApi.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace ImmichFrame.WebApi.Tests.Services;

[TestFixture]
public class SqliteShownAssetStoreTests
{
    private string _directory;

    [SetUp]
    public void Setup() => _directory = Directory.CreateTempSubdirectory("shuffle").FullName;

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, true);
    }

    private SqliteShownAssetStore CreateStore(string file = "shuffle.db") =>
        new(Path.Combine(_directory, file), NullLogger<SqliteShownAssetStore>.Instance);

    [Test]
    public async Task Round_ContinuesAfterRestart()
    {
        var assets = Enumerable.Range(0, 4).Select(_ => new AssetRef(Guid.NewGuid(), true)).ToList();
        var before = new AssetRound(CreateStore(), "server");
        await before.MarkShownAsync(assets[0].Id);
        await before.MarkShownAsync(assets[1].Id);

        var after = new AssetRound(CreateStore(), "server");
        Assert.That(await after.PickAsync(assets, 10), Is.EquivalentTo(new[] { assets[2].Id, assets[3].Id }));

        await after.MarkShownAsync(assets[2].Id);
        await after.MarkShownAsync(assets[3].Id);
        await after.PickAsync(assets, 1); // starts the next round

        Assert.That(await CreateStore().LoadAsync("server"), Is.Empty);
    }

    [Test]
    public async Task Load_ReturnsOnlyTheScope()
    {
        var store = CreateStore();
        var id = Guid.NewGuid();
        await store.AddAsync("a", id);
        await store.AddAsync("b", Guid.NewGuid());

        Assert.That(await store.LoadAsync("a"), Is.EqualTo(new[] { id }));
    }

    [Test]
    public async Task UnusableFile_KeepsTheRoundInMemory()
    {
        var assets = new[] { new AssetRef(Guid.NewGuid(), true), new AssetRef(Guid.NewGuid(), true) };
        var round = new AssetRound(CreateStore("missing-directory/shuffle.db"), "server");

        await round.MarkShownAsync(assets[0].Id);

        Assert.That(await round.PickAsync(assets, 10), Is.EqualTo(new[] { assets[1].Id }));
    }
}
