using ImmichFrame.Core.Logic.Shuffle;
using NUnit.Framework;

namespace ImmichFrame.Core.Tests.Logic.Shuffle;

[TestFixture]
public class AssetRoundTests
{
    private static List<AssetRef> Images(int count) =>
        Enumerable.Range(0, count).Select(_ => new AssetRef(Guid.NewGuid(), true)).ToList();

    private static AssetRound NewRound() => new(new NullShownAssetStore(), "test");

    [Test]
    public async Task PickAsync_EndOfRound_ReturnsOnlyTheRest()
    {
        var images = Images(5);
        var round = NewRound();
        foreach (var image in images.Take(3))
        {
            await round.MarkShownAsync(image.Id);
        }

        Assert.That(await round.PickAsync(images, 25), Is.EquivalentTo(images.Skip(3).Select(i => i.Id)));
    }

    [Test]
    public async Task PickAsync_NewRound_DoesNotStartWithTheLastAssets()
    {
        var images = Images(30);
        var round = NewRound();
        foreach (var image in images)
        {
            await round.MarkShownAsync(image.Id);
        }

        var picked = await round.PickAsync(images, 20);

        Assert.That(picked, Is.EquivalentTo(images.Take(20).Select(i => i.Id)));
    }

    [Test]
    public async Task PickAsync_NewAssetsDuringRound_JoinIt()
    {
        var images = Images(3);
        var round = NewRound();
        foreach (var image in images)
        {
            await round.MarkShownAsync(image.Id);
        }

        var added = new AssetRef(Guid.NewGuid(), true);
        Assert.That(await round.PickAsync([.. images, added], 10), Is.EqualTo(new[] { added.Id }));
    }

    [Test]
    public async Task PickAsync_NothingEligible_ReturnsEmpty() =>
        Assert.That(await NewRound().PickAsync([new AssetRef(Guid.NewGuid(), false)], 5, imagesOnly: true), Is.Empty);

    [Test]
    public void Registry_SameServer_SharesTheRound()
    {
        var registry = new AssetRoundRegistry(new NullShownAssetStore());

        Assert.Multiple(() =>
        {
            Assert.That(registry.ForServer("http://immich/"), Is.SameAs(registry.ForServer("http://Immich")));
            Assert.That(registry.ForServer("http://immich"), Is.Not.SameAs(registry.ForServer("http://other")));
        });
    }
}
