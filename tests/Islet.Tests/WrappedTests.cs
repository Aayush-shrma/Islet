using System.IO;
using System.Text.Json;
using Islet;
using Xunit;

public class GenreServiceTests
{
    static JsonElement Results(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void A_songs_own_genre_is_taken_from_the_matching_result()
    {
        var root = Results("""
            {"results":[
              {"trackName":"November Rain (Live)","artistName":"Guns N' Roses","primaryGenreName":"Metal"},
              {"trackName":"November Rain","artistName":"Guns N' Roses","primaryGenreName":"Rock"}
            ]}
            """);

        // "(Live)" and "- Remastered" are versions of the same song
        Assert.Equal("Metal", GenreService.PickSong(root, "November Rain - Remastered 2022", "Guns N' Roses"));
    }

    [Fact]
    public void Another_artists_song_of_the_same_name_isnt_taken()
    {
        var root = Results("""{"results":[{"trackName":"Hello","artistName":"Lionel Richie","primaryGenreName":"R&B/Soul"}]}""");

        Assert.Null(GenreService.PickSong(root, "Hello", "Adele"));
    }

    [Fact]
    public void An_artists_genre_matches_their_name_whatever_the_the_and_accents()
    {
        var root = Results("""{"results":[{"artistName":"Strokes","primaryGenreName":"Alternative"},{"artistName":"Beyoncé","primaryGenreName":"Pop"}]}""");

        Assert.Equal("Alternative", GenreService.Pick(root, "The Strokes"));
        Assert.Equal("Pop", GenreService.Pick(root, "Beyonce"));
        Assert.Null(GenreService.Pick(root, "Daft Punk"));
    }
}

public class GenreThemeTests
{
    [Theory]
    [InlineData("Rock", GenreScene.Lightning)]
    [InlineData("Hard Rock", GenreScene.Lightning)]
    [InlineData("Metal", GenreScene.Shards)]
    [InlineData("Hip-Hop/Rap", GenreScene.Stripes)]
    [InlineData("Electronic", GenreScene.Grid)]
    [InlineData("K-Pop", GenreScene.Bubbles)]
    [InlineData("R&B/Soul", GenreScene.Spotlights)]
    [InlineData("Soundtrack", GenreScene.Arcs)]
    [InlineData("Worldwide", GenreScene.Confetti)]
    [InlineData("Singer/Songwriter", GenreScene.Waves)]
    [InlineData("Something New", GenreScene.Aurora)]
    public void Each_genre_gets_its_scene(string genre, GenreScene scene) =>
        Assert.Equal(scene, GenreTheme.For(genre).Scene);
}

public sealed class YearInMusicTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), "IsletWrappedTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(folder, recursive: true); } catch { }
    }

    [Fact]
    public void Genres_add_up_by_song_with_the_artists_genre_standing_in()
    {
        var day = new DateTime(2026, 6, 1, 12, 0, 0);
        var stats = new ListeningStats(folder, () => day);
        stats.Add(day, "Queen", "Bohemian Rhapsody", TimeSpan.FromMinutes(30));
        stats.Add(day, "Queen", "Another One Bites the Dust", TimeSpan.FromMinutes(10));

        stats.SetSongGenre("Bohemian Rhapsody", "Queen", "Rock");
        stats.SetSongGenre("Another One Bites the Dust", "Queen", null);
        stats.SetGenre("Queen", "Pop");

        var genres = stats.Period(day, day).Genres;
        Assert.Equal(("Rock", TimeSpan.FromMinutes(30)), genres[0]);
        Assert.Equal(("Pop", TimeSpan.FromMinutes(10)), genres[1]);
    }

    [Fact]
    public void It_is_due_from_the_fifth_of_December_once_a_year_with_an_hour_of_music()
    {
        var march = new DateTime(2026, 3, 1, 12, 0, 0);
        var stats = new ListeningStats(folder, () => march);
        stats.Add(march, "A", "Song", TimeSpan.FromMinutes(90));

        Assert.False(stats.WrappedDue(new DateTime(2026, 12, 4, 10, 0, 0)));
        Assert.True(stats.WrappedDue(new DateTime(2026, 12, 5, 10, 0, 0)));

        stats.MarkWrappedShown(2026);
        Assert.False(stats.WrappedDue(new DateTime(2026, 12, 20, 10, 0, 0)));
    }

    [Fact]
    public void It_is_offered_again_only_once_watched_and_that_is_kept()
    {
        var december = new DateTime(2026, 12, 6, 12, 0, 0);
        var stats = new ListeningStats(folder, () => december);
        stats.Add(december, "A", "Song", TimeSpan.FromMinutes(90));

        Assert.False(stats.WrappedViewed(2026));
        stats.MarkWrappedShown(2026);
        Assert.False(stats.WrappedViewed(2026));

        stats.MarkWrappedViewed(2026);
        Assert.True(stats.WrappedViewed(2026));
        Assert.True(new ListeningStats(folder, () => december).WrappedViewed(2026));
        Assert.False(stats.WrappedViewed(2027));
    }

    [Fact]
    public void Not_due_with_hardly_any_music()
    {
        var march = new DateTime(2026, 3, 1, 12, 0, 0);
        var stats = new ListeningStats(folder, () => march);
        stats.Add(march, "A", "Song", TimeSpan.FromMinutes(20));

        Assert.False(stats.WrappedDue(new DateTime(2026, 12, 5, 10, 0, 0)));
    }

    [Fact]
    public void The_year_counts_its_days_from_when_counting_began()
    {
        var start = new DateTime(2026, 11, 9, 12, 0, 0);
        var stats = new ListeningStats(folder, () => start);
        stats.Add(start, "A", "Song", TimeSpan.FromMinutes(30));
        stats.Add(start.AddDays(3), "A", "Song", TimeSpan.FromMinutes(45));

        var year = YearInMusic.From(stats, 2026, new DateTime(2026, 12, 5));

        Assert.Equal(2, year.DaysWithMusic);
        Assert.Equal(27, year.DaysCounted);
        Assert.Equal(start.AddDays(3).Date, year.BusiestDay);
    }

    [Fact]
    public void The_year_stops_where_it_was_first_opened_while_the_stats_go_on()
    {
        var now = new DateTime(2026, 12, 5, 10, 0, 0);
        var stats = new ListeningStats(folder, () => now);
        stats.Add(now.AddDays(-1), "A", "Song", TimeSpan.FromMinutes(60));
        stats.Add(now, "A", "Song", TimeSpan.FromMinutes(30));

        stats.MarkWrappedViewed(2026);

        // Later that day and the days after: in the stats, not in the year
        now = now.AddHours(5);
        stats.Add(now, "B", "Later", TimeSpan.FromMinutes(20));
        now = now.AddDays(2);
        stats.Add(now, "B", "Later", TimeSpan.FromMinutes(40));
        stats.MarkWrappedViewed(2026);
        stats.Save();

        foreach (var s in new[] { stats, new ListeningStats(folder, () => now) })
        {
            var year = YearInMusic.From(s, 2026, now.Date);
            Assert.Equal(TimeSpan.FromMinutes(90), year.Total);
            Assert.Equal(1, year.Songs);
            Assert.Equal(TimeSpan.FromMinutes(50), s.For(new DateTime(2026, 12, 5)).Total);
            Assert.Equal(TimeSpan.FromMinutes(150), s.Period(new DateTime(2026, 1, 1), now.Date).Total);
        }
    }

    static JsonElement Results(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void A_preview_is_the_same_song_by_the_same_artist()
    {
        var root = Results("""
            {"results":[
              {"trackName":"November Rain (Live)","artistName":"Guns N' Roses","previewUrl":"https://example.com/live.m4a"},
              {"trackName":"November Rain","artistName":"Some Cover Band","previewUrl":"https://example.com/cover.m4a"},
              {"trackName":"November Rain","artistName":"Guns N' Roses","previewUrl":"https://example.com/song.m4a"}
            ]}
            """);

        Assert.Equal("https://example.com/song.m4a", SongPreviews.Pick(root, "November Rain - Remastered", "Guns N' Roses")?.ToString());
    }

    [Fact]
    public void A_preview_falls_back_to_a_version_of_the_song_and_never_another_artist()
    {
        var root = Results("""
            {"results":[
              {"trackName":"Purple Rain","artistName":"A Tribute Band","previewUrl":"https://example.com/tribute.m4a"},
              {"trackName":"Purple Rain Live","artistName":"Prince","previewUrl":"https://example.com/live.m4a"}
            ]}
            """);

        Assert.Equal("https://example.com/live.m4a", SongPreviews.Pick(root, "Purple Rain", "Prince")?.ToString());
        Assert.Null(SongPreviews.Pick(root, "Purple Rain", "Someone Else"));
    }

    [Fact]
    public void An_artist_alone_gets_their_first_song_and_only_https_previews_count()
    {
        var root = Results("""
            {"results":[
              {"trackName":"Wish You Were Here","artistName":"Pink Floyd","previewUrl":"http://example.com/plain.m4a"},
              {"trackName":"Money","artistName":"Pink Floyd","previewUrl":"https://example.com/money.m4a"}
            ]}
            """);

        Assert.Equal("https://example.com/money.m4a", SongPreviews.Pick(root, null, "Pink Floyd")?.ToString());
        Assert.Null(SongPreviews.Pick(Results("{}"), "Money", "Pink Floyd"));
    }
}
