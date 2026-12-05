using System.Net;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Shirabe.Client.Plugins;
using Shirabe.Client.Services;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Library;
using Shirabe.PluginHost;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

/// <summary>Covers from plugins: what is accepted, when a plugin is asked, and what the library remembers.</summary>
public sealed class PluginCoverTests : PluginHostTestBase
{
    private const string Url = "https://example.com/front.png";

    private static readonly byte[] Picture = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeWeb : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Picture) });
        }
    }

    private readonly FakeWeb _web = new();

    private string Database => Path.Combine(_work, "library", "library.db");

    // A library with one song that has no cover of its own.
    private async Task<(LocalLibrary Library, TrackSummary Song)> LibraryWithASong()
    {
        var music = Path.Combine(_work, "music");
        Directory.CreateDirectory(music);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "a1.flac"), Path.Combine(music, "a1.flac"));
        var library = LocalLibrary.Open(Database, _web);
        await library.ScanFolderAsync(music, cancellationToken: Ct);
        var song = Assert.Single(await library.GetTracksAsync(Ct));
        Assert.Null(song.ArtworkPath);
        return (library, song);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10, Ct);
        Assert.True(done());
    }

    private int TimesAsked() => EventLines().Count(line => line.StartsWith("cover:"));

    private static async Task<List<CoverOffer>> Offers(PluginManager manager, TrackSummary track)
    {
        var offers = new List<CoverOffer>();
        await foreach (var offer in new PluginCoverSource(manager).OffersAsync(track, Ct)) offers.Add(offer);
        return offers;
    }

    private static TrackSummary Song() => new(Guid.NewGuid(), "Song", "Artist", "Album", null, "file:///music/song.flac");

    [Theory]
    [InlineData("cover:http://example.com/front.png")]
    [InlineData("cover:file:///C:/front.png")]
    [InlineData("cover:https://user:secret@example.com/front.png")]
    [InlineData("cover:front.png")]
    [InlineData("cover:https://example.com/front.png ..\\..\\elsewhere")]
    [InlineData("cover:https://example.com/front.png abc")]
    public async Task An_answer_that_is_not_a_plain_https_address_with_a_real_hash_is_ignored(string behavior)
    {
        var manager = await InstalledAndRunning();
        Behave(behavior);

        Assert.Empty(await Offers(manager, Song()));
    }

    [Fact]
    public async Task A_picture_on_a_server_the_plugin_may_not_reach_is_not_offered_and_the_log_says_why()
    {
        var manager = await InstalledAndRunning();
        Behave("cover:https://elsewhere.example.net/front.png?song=Song");

        Assert.Empty(await Offers(manager, Song()));
        Assert.Contains(_services.Logs, line => line.Contains("elsewhere.example.net"));

        Behave("cover:" + Url);
        manager.SetPermission(Id, PluginPermissions.Network("example.com"), false);
        Assert.Empty(await Offers(manager, Song()));
    }

    [Fact]
    public async Task A_good_answer_is_offered_with_the_plugins_id_and_only_while_it_is_allowed()
    {
        var manager = await InstalledAndRunning();
        Behave($"cover:{Url} {new string('A', 64)}");

        Assert.Equal(new CoverOffer(Id, Url, new string('a', 64)), Assert.Single(await Offers(manager, Song())));

        manager.SetPermission(Id, PluginPermissions.CoverProvide, false);
        Assert.Empty(await Offers(manager, Song()));
        Assert.Equal("", new PluginCoverSource(manager).Asking);
    }

    [Fact]
    public async Task A_song_without_a_cover_gets_the_plugins_one_which_is_remembered_and_listed()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var manager = await InstalledAndRunning();
        Behave("cover:" + Url);
        var (library, song) = await LibraryWithASong();
        var player = new PlayerViewModel(new FakeAudioPlayer());
        _ = new LinkedCovers(player, new AppSettings(), library, library, new PluginCoverSource(manager));

        await player.PlayAsync(song);
        await Until(() => player.ArtworkPath is not null);

        var path = player.ArtworkPath;
        Assert.Equal(path, Assert.Single(await library.GetTracksAsync(Ct)).ArtworkPath);
        Assert.Equal(1, TimesAsked());

        // The same song again, as the queue still holds it (without a cover): what was remembered, nobody is asked.
        await player.PlayAsync(song);
        await Until(() => player.ArtworkPath == path);
        Assert.Equal((1, 1), (TimesAsked(), _web.Requests));

        // Remembered covers stay while the plugin is off, and go when its data is deleted.
        await manager.DisableAsync(Id);
        Assert.Equal(path, Assert.Single(await library.GetTracksAsync(Ct)).ArtworkPath);
        await library.ForgetCoversAsync("another.plugin", Ct);
        Assert.NotNull(await library.FindCoverAsync(song.RecordingId, Ct));
        await library.ForgetCoversAsync(Id, Ct);
        Assert.Null(Assert.Single(await library.GetTracksAsync(Ct)).ArtworkPath);
    }

    [Fact]
    public async Task With_downloading_off_no_plugin_is_asked()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var manager = await InstalledAndRunning();
        Behave("cover:" + Url);
        var (library, song) = await LibraryWithASong();
        var player = new PlayerViewModel(new FakeAudioPlayer());
        _ = new LinkedCovers(player, new AppSettings { DownloadArtworkEnabled = false }, library, library,
            new PluginCoverSource(manager));

        await player.PlayAsync(song);
        await Task.Delay(200, Ct);

        Assert.Equal((0, 0), (TimesAsked(), _web.Requests));
        Assert.Null(player.ArtworkPath);
    }

    [Fact]
    public async Task A_song_loaded_before_the_plugins_were_gets_its_cover_once_they_are()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var manager = NewManager();
        var info = await manager.InstallAsync(Pack());
        Behave("cover:" + Url);
        var (library, song) = await LibraryWithASong();
        var player = new PlayerViewModel(new FakeAudioPlayer());
        var covers = new LinkedCovers(player, new AppSettings(), library, library, new PluginCoverSource(manager));

        await player.PlayAsync(song);
        await manager.EnableAsync(Id, AllAllowed(info));
        covers.PluginsChanged();

        await Until(() => player.ArtworkPath is not null);
    }

    [Fact]
    public async Task A_song_outside_the_library_is_not_remembered()
    {
        var (library, _) = await LibraryWithASong();
        var outside = Guid.NewGuid();
        Assert.NotNull(await library.FetchAsync(Url, null, Ct));

        await library.RememberCoverAsync(outside, Id, Url, null, Ct);

        Assert.Null(await library.FindCoverAsync(outside, Ct));
    }

    [Fact]
    public async Task A_library_from_before_plugin_covers_upgrades_keeps_its_songs_and_remembers_covers()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Database)!);
        var recordingId = Guid.CreateVersion7();
        var options = new DbContextOptionsBuilder<LibraryDbContext>().UseSqlite($"Data Source={Database}").Options;
        await using (var old = new LibraryDbContext(options))
        {
            old.GetService<IMigrator>().Migrate("AddPlaylists"); // the schema before plugin covers existed
            var id = recordingId.ToString().ToUpperInvariant();
            await old.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Recordings (Id, Title, Duration, ArtworkFile) VALUES ({id}, 'Old Song', NULL, NULL)", Ct);
            await old.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO MediaSources (Id, RecordingId, Uri, SizeBytes, ModifiedUtcTicks, IsMissing, ScannerVersion) VALUES ({Guid.CreateVersion7().ToString().ToUpperInvariant()}, {id}, 'file:///old.flac', 1, 1, 0, 1)",
                Ct);
        }

        var upgraded = LocalLibrary.Open(Database, _web);
        Assert.NotNull(await upgraded.FetchAsync(Url, null, Ct));
        await upgraded.RememberCoverAsync(recordingId, Id, Url, null, Ct);

        var song = Assert.Single(await upgraded.GetTracksAsync(Ct));
        Assert.Equal("Old Song", song.Title);
        Assert.NotNull(song.ArtworkPath);
        SqliteConnection.ClearAllPools();
    }
}