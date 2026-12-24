using ImmichFrame.Core.Helpers;
using ImmichFrame.Core.Immich;
using ImmichFrame.Core.Immich.Client.Models;
using ImmichFrame.Core.Interfaces;
using ImmichFrame.Core.Logic.Pool;
using ImmichFrame.Core.Logic.Shuffle;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using AssetResponseDto = ImmichFrame.Core.Models.AssetResponseDto;
using TagResponseDto = ImmichFrame.Core.Models.TagResponseDto;

namespace ImmichFrame.Core.Tests.Logic.Pool;

[TestFixture]
public class AccountSearchPoolTests
{
    private Mock<IApiCache> _cache;
    private Mock<IImmichApi> _api;
    private Mock<IAccountSettings> _settings;
    private AccountSearchPool _pool;

    [SetUp]
    public void Setup()
    {
        _cache = new Mock<IApiCache>();
        _cache.Setup(c => c.GetOrAddAsync(It.IsAny<string>(), It.IsAny<Func<Task<IReadOnlyList<TagResponseDto>>>>()))
            .Returns<string, Func<Task<IReadOnlyList<TagResponseDto>>>>((_, factory) => factory());
        _cache.Setup(c => c.GetOrAddAsync(It.IsAny<string>(), It.IsAny<Func<Task<long>>>()))
            .Returns<string, Func<Task<long>>>((_, factory) => factory());
        _api = new Mock<IImmichApi>();
        _api.Setup(a => a.SearchRandomAsync(It.IsAny<RandomSearchDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<AssetResponseDto>());
        _api.Setup(a => a.CountAssetsAsync(It.IsAny<StatisticsSearchDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L);
        _settings = new Mock<IAccountSettings>();
        _settings.SetupGet(s => s.ImmichServerUrl).Returns("https://photos.example");
        _settings.SetupGet(s => s.Albums).Returns(new List<Guid>());
        _settings.SetupGet(s => s.People).Returns(new List<Guid>());
        _settings.SetupGet(s => s.Tags).Returns(new List<string>());
        _settings.SetupGet(s => s.ExcludedAlbums).Returns(new List<Guid>());
        // Without an index the pool falls back to Immich's random search, which shows the filter it uses.
        _api.Setup(a => a.SearchAssetsAsync(It.IsAny<MetadataSearchDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("no index"));
        _pool = CreatePool(_cache.Object);
    }

    [TearDown]
    public void TearDown() => _pool.Dispose();

    [Test]
    public async Task GetAssets_WithoutSources_SearchesTheLibrary()
    {
        await _pool.GetAssets(5);

        VerifyRandom(dto =>
            dto.Size == 50 &&
            dto.WithExif == true &&
            dto.WithPeople == true &&
            dto.Filter!.Or == null &&
            dto.Filter.TrashedAt != null &&
            dto.Filter.AlbumIds == null &&
            dto.Filter.Visibility!.In!.Contains(AssetVisibility.Timeline) &&
            !dto.Filter.Visibility.In!.Contains(AssetVisibility.Archive) &&
            dto.Filter.Type!.In!.Contains(AssetTypeEnum.IMAGE) &&
            !dto.Filter.Type.In!.Contains(AssetTypeEnum.VIDEO));
    }

    [Test]
    public async Task GetAssets_ShowVideos_AddsVideoType()
    {
        _settings.SetupGet(s => s.ShowVideos).Returns(true);

        await _pool.GetAssets(1);

        VerifyRandom(dto =>
            dto.Filter!.Type!.In!.Contains(AssetTypeEnum.IMAGE) &&
            dto.Filter.Type.In!.Contains(AssetTypeEnum.VIDEO));
    }

    [Test]
    public async Task GetAssets_ShowArchived_AddsArchiveVisibility()
    {
        _settings.SetupGet(s => s.ShowArchived).Returns(true);

        await _pool.GetAssets(1);

        VerifyRandom(dto =>
            dto.Filter!.Visibility!.In!.Contains(AssetVisibility.Timeline) &&
            dto.Filter.Visibility.In!.Contains(AssetVisibility.Archive));
    }

    [Test]
    public async Task GetAssets_Rating_SetsGte()
    {
        _settings.SetupGet(s => s.Rating).Returns(3);

        await _pool.GetAssets(1);

        VerifyRandom(dto => dto.Filter!.Rating!.Gte == 3);
    }

    [Test]
    public async Task GetAssets_ImagesFromDays_SetsTakenAfter()
    {
        _settings.SetupGet(s => s.ImagesFromDays).Returns(10);
        var expected = DateTime.Today.AddDays(-10);

        await _pool.GetAssets(1);

        VerifyRandom(dto => dto.Filter!.TakenAt!.Gt.HasValue && dto.Filter.TakenAt.Gt.Value.Date == expected.Date);
    }

    [Test]
    public async Task GetAssets_ImagesFromDate_WinsOverFromDays()
    {
        var fromDate = new DateTime(2020, 6, 1);
        _settings.SetupGet(s => s.ImagesFromDate).Returns(fromDate);
        _settings.SetupGet(s => s.ImagesFromDays).Returns(10);

        await _pool.GetAssets(1);

        VerifyRandom(dto => dto.Filter!.TakenAt!.Gt.HasValue && dto.Filter.TakenAt.Gt.Value.Date == fromDate.Date);
    }

    [Test]
    public async Task GetAssets_ImagesUntilDate_SetsTakenBefore()
    {
        var until = new DateTime(2024, 1, 1);
        _settings.SetupGet(s => s.ImagesUntilDate).Returns(until);

        await _pool.GetAssets(1);

        VerifyRandom(dto => dto.Filter!.TakenAt!.Lt.HasValue && dto.Filter.TakenAt.Lt.Value.Date == until.Date);
    }

    [Test]
    public async Task GetAssets_ExcludedAlbums_SentAsNone()
    {
        var excludedAlbumId = Guid.NewGuid();
        _settings.SetupGet(s => s.ExcludedAlbums).Returns(new List<Guid> { excludedAlbumId });

        await _pool.GetAssets(1);

        VerifyRandom(dto => dto.Filter!.AlbumIds!.None!.Contains(excludedAlbumId));
    }

    [Test]
    public async Task GetAssets_EmptyExcludedAlbums_OmitsAlbumFilter()
    {
        await _pool.GetAssets(1);

        VerifyRandom(dto => dto.Filter!.AlbumIds == null);
    }

    [Test]
    public async Task GetAssets_NullExcludedAlbums_OmitsAlbumFilter()
    {
        _settings.SetupGet(s => s.ExcludedAlbums).Returns((List<Guid>)null!);

        await _pool.GetAssets(1);

        VerifyRandom(dto => dto.Filter!.AlbumIds == null);
    }

    [Test]
    public async Task GetAssets_WithSources_OrsOnlyConfiguredBranches()
    {
        var albumId = Guid.NewGuid();
        var personId = Guid.NewGuid();
        var excludedAlbumId = Guid.NewGuid();
        _settings.SetupGet(s => s.ShowFavorites).Returns(true);
        _settings.SetupGet(s => s.Albums).Returns(new List<Guid> { albumId });
        _settings.SetupGet(s => s.People).Returns(new List<Guid> { personId });
        _settings.SetupGet(s => s.ExcludedAlbums).Returns(new List<Guid> { excludedAlbumId });

        await _pool.GetAssets(1);

        VerifyRandom(dto =>
            dto.Filter!.AlbumIds!.None!.Contains(excludedAlbumId) &&
            dto.Filter.Or!.Count == 3 &&
            dto.Filter.Or!.Any(branch => branch.IsFavorite != null && branch.IsFavorite.Eq == true) &&
            dto.Filter.Or!.Any(branch => branch.AlbumIds != null && branch.AlbumIds.Any!.Contains(albumId) && branch.AlbumIds.None == null) &&
            dto.Filter.Or!.Any(branch => branch.PersonIds != null && branch.PersonIds.Any!.Contains(personId)));
    }

    [Test]
    public async Task GetAssets_Tags_MatchFullPathCaseSensitively()
    {
        var match = Guid.NewGuid();
        var wrongCase = Guid.NewGuid();
        var wrongParent = Guid.NewGuid();
        _settings.SetupGet(s => s.Tags).Returns(new List<string> { "Parent/Child" });
        _api.Setup(a => a.GetAllTagsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TagResponseDto>
            {
                new() { Id = match, Value = "Parent/Child" },
                new() { Id = wrongCase, Value = "parent/child" },
                new() { Id = wrongParent, Value = "Other/Child" }
            });

        await _pool.GetAssets(1);

        VerifyRandom(dto =>
            dto.Filter!.Or!.Count == 1 &&
            dto.Filter.Or!.Single().TagIds!.Any!.Contains(match) &&
            !dto.Filter.Or!.Single().TagIds!.Any!.Contains(wrongCase) &&
            !dto.Filter.Or!.Single().TagIds!.Any!.Contains(wrongParent));
    }

    [Test]
    public async Task GetAssets_UnmatchedTagsOnly_DoesNotSearch()
    {
        _settings.SetupGet(s => s.Tags).Returns(new List<string> { "missing" });
        _api.Setup(a => a.GetAllTagsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TagResponseDto>());

        var result = await _pool.GetAssets(5);

        Assert.That(result, Is.Empty);
        _api.Verify(a => a.SearchRandomAsync(It.IsAny<RandomSearchDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task GetAssetCount_UsesTheSameFilter()
    {
        _settings.SetupGet(s => s.ShowFavorites).Returns(true);
        _api.Setup(a => a.CountAssetsAsync(It.IsAny<StatisticsSearchDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(12L);

        var count = await _pool.GetAssetCount();

        Assert.That(count, Is.EqualTo(12));
        _api.Verify(a => a.CountAssetsAsync(It.Is<StatisticsSearchDto>(dto =>
            dto.Filter!.Or!.Any(branch => branch.IsFavorite != null && branch.IsFavorite.Eq == true) &&
            dto.Filter.Visibility!.In!.Contains(AssetVisibility.Timeline)
        ), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task GetAssetCount_UnmatchedTagsOnly_IsZeroWithoutStatisticsCall()
    {
        _settings.SetupGet(s => s.Tags).Returns(new List<string> { "missing" });
        _api.Setup(a => a.GetAllTagsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TagResponseDto>());

        var count = await _pool.GetAssetCount();

        Assert.That(count, Is.EqualTo(0));
        _api.Verify(a => a.CountAssetsAsync(It.IsAny<StatisticsSearchDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task GetAssetCount_SameFilter_IsServedFromCache()
    {
        using var cache = new ApiCache(TimeSpan.FromHours(1));
        using var pool = CreatePool(cache);
        _api.Setup(a => a.CountAssetsAsync(It.IsAny<StatisticsSearchDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(7L);

        Assert.That(await pool.GetAssetCount(), Is.EqualTo(7));
        Assert.That(await pool.GetAssetCount(), Is.EqualTo(7));

        _api.Verify(a => a.CountAssetsAsync(It.IsAny<StatisticsSearchDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private AccountSearchPool CreatePool(IApiCache cache) =>
        new(cache, _api.Object, _settings.Object, new AssetRound(new NullShownAssetStore(), "test"),
            TimeSpan.FromHours(1), NullLogger.Instance);

    /// <summary>Serves the library through the paged listing and the filtered random search.</summary>
    private void ServeLibrary(List<AssetResponseDto> library, int pageSize = 1000)
    {
        _api.Setup(a => a.SearchAssetsAsync(It.IsAny<MetadataSearchDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((MetadataSearchDto dto, CancellationToken _) =>
            {
                var start = dto.Cursor == null ? 0 : int.Parse(dto.Cursor);
                var next = start + pageSize;
                return new AssetPage(library.Skip(start).Take(pageSize).ToList(), next < library.Count ? next.ToString() : null);
            });
        _api.Setup(a => a.SearchRandomAsync(It.IsAny<RandomSearchDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RandomSearchDto dto, CancellationToken _) => library
                .Where(a => dto.Filter!.Id == null || dto.Filter.Id.Eq == a.Id)
                .Where(a => a.Type == ImmichFrame.Core.Models.AssetTypeEnum.Image || dto.Filter!.Type!.In!.Contains(AssetTypeEnum.VIDEO))
                .Take(dto.Size!.Value).ToList());
    }

    private static List<AssetResponseDto> Library(int images, int videos = 0) =>
        Enumerable.Range(0, images + videos).Select(i => new AssetResponseDto
        {
            Id = Guid.NewGuid(),
            Type = i < images ? ImmichFrame.Core.Models.AssetTypeEnum.Image : ImmichFrame.Core.Models.AssetTypeEnum.Video
        }).ToList();

    [Test]
    public async Task Round_ShowsEveryAssetOnceBeforeAnyRepeats()
    {
        var library = Library(60);
        ServeLibrary(library, pageSize: 7);

        for (var round = 0; round < 2; round++)
        {
            var shown = new List<Guid>();
            while (shown.Count < library.Count)
            {
                foreach (var asset in await _pool.GetAssets(25))
                {
                    shown.Add(asset.Id);
                    await _pool.MarkShown(asset.Id);
                }
            }

            Assert.That(shown, Is.EquivalentTo(library.Select(a => a.Id)));
        }
    }

    [Test]
    public async Task GetAssets_ListedButNeverRequested_StaysInTheRound()
    {
        ServeLibrary(Library(10));
        await _pool.GetAssets(10);

        Assert.That((await _pool.GetAssets(10)).Count(), Is.EqualTo(10));
    }

    [Test]
    public async Task GetNextImage_OnlyVideosLeft_StartsNewImageRoundAndKeepsVideosWaiting()
    {
        _settings.SetupGet(s => s.ShowVideos).Returns(true);
        var library = Library(images: 3, videos: 20);
        ServeLibrary(library);
        foreach (var image in library.Take(3))
        {
            await _pool.MarkShown(image.Id);
        }
        await _pool.MarkShown(library[3].Id);

        var next = await _pool.GetNextImage();

        Assert.That(next!.Type, Is.EqualTo(ImmichFrame.Core.Models.AssetTypeEnum.Image));
        Assert.That((await _pool.GetAssets(100)).Select(a => a.Id), Does.Not.Contain(library[3].Id));
    }

    [Test]
    public async Task GetNextImage_EverythingShown_RestartsVideosToo()
    {
        _settings.SetupGet(s => s.ShowVideos).Returns(true);
        var library = Library(images: 3, videos: 2);
        ServeLibrary(library);
        foreach (var asset in library)
        {
            await _pool.MarkShown(asset.Id);
        }

        await _pool.GetNextImage();

        Assert.That((await _pool.GetAssets(100)).Count(), Is.EqualTo(5));
    }

    [Test]
    public async Task GetAssets_AssetNoLongerMatches_IsSkipped()
    {
        var library = Library(5);
        ServeLibrary(library);
        await _pool.GetAssets(1);
        var gone = library[0];
        library.RemoveAt(0);

        for (var i = 0; i < 3; i++)
        {
            Assert.That((await _pool.GetAssets(5)).Select(a => a.Id), Does.Not.Contain(gone.Id).And.Not.Empty);
        }
    }

    [Test]
    public async Task GetAssets_IndexNotAvailable_PrefersAssetsNotShown()
    {
        var library = Library(6);
        ServeLibrary(library);
        _api.Setup(a => a.SearchAssetsAsync(It.IsAny<MetadataSearchDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("no index"));
        foreach (var asset in library.Take(5))
        {
            await _pool.MarkShown(asset.Id);
        }

        Assert.That((await _pool.GetAssets(1)).Single().Id, Is.EqualTo(library[5].Id));
    }

    private void VerifyRandom(Func<RandomSearchDto, bool> match) =>
        _api.Verify(a => a.SearchRandomAsync(It.Is<RandomSearchDto>(dto => match(dto)), It.IsAny<CancellationToken>()), Times.Once);
}
