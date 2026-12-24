using ImmichFrame.Core.Exceptions;
using ImmichFrame.Core.Interfaces;
using ImmichFrame.WebApi.Helpers.Config;
using ImmichFrame.WebApi.Services;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace ImmichFrame.WebApi.Tests.Services
{
    [TestFixture]
    public class FileSettingsTests
    {
        private string _configDir;
        private ILoggerFactory _loggerFactory;

        [SetUp]
        public void Setup()
        {
            _configDir = Path.Combine(Path.GetTempPath(), "immichframe-tests", Guid.NewGuid().ToString());
            Directory.CreateDirectory(_configDir);
            _loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
        }

        [TearDown]
        public void TearDown()
        {
            _loggerFactory.Dispose();
            if (Directory.Exists(_configDir))
            {
                Directory.Delete(_configDir, true);
            }
        }

        private SettingsService Create(string? configDir = null)
        {
            return new SettingsService(
                null,
                new ConfigLoader(_loggerFactory.CreateLogger<ConfigLoader>()),
                _loggerFactory.CreateLogger<SettingsService>(),
                new SettingsServiceOptions(configDir ?? _configDir, SettingsSource.File));
        }

        [Test]
        public async Task InitializeAsync_LoadsFileAndDoesNotCreateDatabase()
        {
            await File.WriteAllTextAsync(Path.Combine(_configDir, "Settings.yml"), """
                General:
                  Interval: 17
                Accounts:
                  - ImmichServerUrl: http://immich.local
                    ApiKey: key123
                """);

            var provider = Create();
            await provider.InitializeAsync();

            Assert.Multiple(() =>
            {
                Assert.That(provider.Current.GeneralSettings.Interval, Is.EqualTo(17));
                Assert.That(provider.Current.Accounts.Single().ApiKey, Is.EqualTo("key123"));
                Assert.That(File.Exists(Path.Combine(_configDir, "immichframe.db")), Is.False);
            });
        }

        private Task WriteSettings(string album) =>
            File.WriteAllTextAsync(Path.Combine(_configDir, "Settings.yml"), $"""
                Accounts:
                  - ImmichServerUrl: http://immich.local
                    ApiKey: key123
                    Albums:
                      - {album}
                """);

        [Test]
        public async Task ReloadChangedFile_AppliesNewAlbumOnceSettled()
        {
            await WriteSettings("85c85b29-c95d-4a8b-90f7-c87da1d518ba");
            var provider = Create();
            await provider.InitializeAsync();
            SettingsChangedEventArgs? received = null;
            provider.SettingsChanged += (_, args) => received = args;
            Assert.That(provider.ReloadChangedFile() || provider.ReloadChangedFile(), Is.False, "unchanged file");

            await WriteSettings("11111111-1111-4111-8111-111111111111");

            Assert.That(provider.ReloadChangedFile(), Is.False, "may still be written");
            Assert.That(provider.ReloadChangedFile(), Is.True);
            Assert.That(provider.ReloadChangedFile(), Is.False);
            Assert.Multiple(() =>
            {
                Assert.That(provider.Current.Accounts.Single().Albums,
                    Is.EqualTo(new[] { Guid.Parse("11111111-1111-4111-8111-111111111111") }));
                Assert.That(received!.AccountsChanged, Is.True);
            });
        }

        [Test]
        public async Task ReloadChangedFile_InvalidOrMissingFile_KeepsSettingsUntilFixed()
        {
            const string album = "85c85b29-c95d-4a8b-90f7-c87da1d518ba";
            await WriteSettings(album);
            var provider = Create();
            await provider.InitializeAsync();
            var before = provider.Current;

            await WriteSettings("not-an-id");
            Assert.That(provider.ReloadChangedFile() || provider.ReloadChangedFile(), Is.False);
            File.Delete(Path.Combine(_configDir, "Settings.yml"));
            Assert.That(provider.ReloadChangedFile() || provider.ReloadChangedFile(), Is.False);
            Assert.That(provider.Current, Is.SameAs(before));

            await WriteSettings(album);
            Assert.That(provider.ReloadChangedFile() || provider.ReloadChangedFile(), Is.True);
        }

        [Test]
        public async Task InitializeAsync_LeavesExistingDatabaseUntouched()
        {
            await File.WriteAllTextAsync(Path.Combine(_configDir, "Settings.json"), """
                {
                    "General": { "Interval": 10 },
                    "Accounts": [ { "ImmichServerUrl": "http://immich.local", "ApiKey": "key123" } ]
                }
                """);
            var dbPath = Path.Combine(_configDir, "immichframe.db");
            var original = new byte[] { 1, 2, 3, 4 };
            await File.WriteAllBytesAsync(dbPath, original);

            await Create().InitializeAsync();

            Assert.That(await File.ReadAllBytesAsync(dbPath), Is.EqualTo(original));
        }

        [Test]
        public void InitializeAsync_MissingFile_ThrowsAndDoesNotCreateDirectory()
        {
            var missing = Path.Combine(Path.GetTempPath(), "immichframe-tests", Guid.NewGuid().ToString());

            var ex = Assert.ThrowsAsync<ImmichFrameException>(() => Create(missing).InitializeAsync());

            Assert.Multiple(() =>
            {
                Assert.That(ex!.Message, Does.Contain(SettingsSourceParser.EnvVar));
                Assert.That(Directory.Exists(missing), Is.False);
            });
        }

        [Test]
        public async Task InitializeAsync_InvalidFile_ThrowsAndDoesNotCreateDatabase()
        {
            await File.WriteAllTextAsync(Path.Combine(_configDir, "Settings.json"), """
                {
                    "Accounts": [ { "ImmichServerUrl": "http://immich.local" } ]
                }
                """);

            Assert.ThrowsAsync<ImmichFrameException>(() => Create().InitializeAsync());
            Assert.That(File.Exists(Path.Combine(_configDir, "immichframe.db")), Is.False);
        }

        [Test]
        public async Task InitializeAsync_MultipleFiles_ThrowsAndLeavesDatabaseUntouched()
        {
            await File.WriteAllTextAsync(Path.Combine(_configDir, "Settings.json"), """
                {
                    "General": { "Interval": 10 },
                    "Accounts": [ { "ImmichServerUrl": "http://immich.local", "ApiKey": "from-json" } ]
                }
                """);
            await File.WriteAllTextAsync(Path.Combine(_configDir, "Settings.yml"), """
                General:
                  Interval: 17
                Accounts:
                  - ImmichServerUrl: http://immich.local
                    ApiKey: from-yml
                """);
            var dbPath = Path.Combine(_configDir, "immichframe.db");
            var original = new byte[] { 1, 2, 3, 4 };
            await File.WriteAllBytesAsync(dbPath, original);

            var ex = Assert.ThrowsAsync<ImmichFrameException>(() => Create().InitializeAsync());
            var bytes = await File.ReadAllBytesAsync(dbPath);

            Assert.Multiple(() =>
            {
                Assert.That(ex!.Message, Does.Contain("Settings.json"));
                Assert.That(ex.Message, Does.Contain("Settings.yml"));
                Assert.That(bytes, Is.EqualTo(original));
            });
        }

        [Test]
        public async Task InitializeAsync_UnknownJsonKey_ThrowsAndDoesNotCreateDatabase()
        {
            await File.WriteAllTextAsync(Path.Combine(_configDir, "Settings.json"), """
                {
                    "General": { "Interval": 10, "NotARealSetting": true },
                    "Accounts": [ { "ImmichServerUrl": "http://immich.local", "ApiKey": "key123" } ]
                }
                """);

            var ex = Assert.ThrowsAsync<ImmichFrameException>(() => Create().InitializeAsync());

            Assert.Multiple(() =>
            {
                Assert.That(ex!.Message, Does.Contain("invalid"));
                Assert.That(ex.Message, Does.Contain("NotARealSetting"));
                Assert.That(File.Exists(Path.Combine(_configDir, "immichframe.db")), Is.False);
            });
        }

        [Test]
        public async Task InitializeAsync_UnknownYamlKey_ThrowsAndDoesNotCreateDatabase()
        {
            await File.WriteAllTextAsync(Path.Combine(_configDir, "Settings.yml"), """
                General:
                  Interval: 10
                  NotARealSetting: true
                Accounts:
                  - ImmichServerUrl: http://immich.local
                    ApiKey: key123
                """);

            var ex = Assert.ThrowsAsync<ImmichFrameException>(() => Create().InitializeAsync());

            Assert.Multiple(() =>
            {
                Assert.That(ex!.Message, Does.Contain("invalid"));
                Assert.That(ex.Message, Does.Contain("NotARealSetting"));
                Assert.That(File.Exists(Path.Combine(_configDir, "immichframe.db")), Is.False);
            });
        }

        [Test]
        public void Parse_RejectsUnknownValue()
        {
            var ex = Assert.Throws<ImmichFrameException>(() => SettingsSourceParser.Parse("yaml"));
            Assert.That(ex!.Message, Does.Contain("yaml"));
        }

        [Test]
        public void Parse_DefaultsToDatabase()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingsSourceParser.Parse(null), Is.EqualTo(SettingsSource.Database));
                Assert.That(SettingsSourceParser.Parse("  "), Is.EqualTo(SettingsSource.Database));
                Assert.That(SettingsSourceParser.Parse("FILE"), Is.EqualTo(SettingsSource.File));
            });
        }

    }
}
