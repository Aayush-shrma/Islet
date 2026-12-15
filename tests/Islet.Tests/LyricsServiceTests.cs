using System.Text.Json;
using Islet;

namespace Islet.Tests;

public class LyricsServiceTests
{
    // ---------- Title / artist cleanup ----------

    [Theory]
    [InlineData("thestrokesVEVO", "The Strokes - Selfless (Official Audio)", "The Strokes", "Selfless")]
    [InlineData("Some Lyrics Channel", "Daft Punk - Something About Us [Official Video]", "Daft Punk", "Something About Us")]
    [InlineData("Adele - Topic", "Hello", "Adele", "Hello")]
    [InlineData("Daft Punk", "Something About Us", "Daft Punk", "Something About Us")]
    [InlineData("The Beatles", "Let It Be - Remastered 2009", "The Beatles", "Let It Be")]
    [InlineData("Radiohead", "Creep - Live", "Radiohead", "Creep")]
    [InlineData("Artist", "Song (Lyrics)", "Artist", "Song")]
    public void Clean_handles_web_player_metadata(string artist, string title, string wantArtist, string wantTitle)
    {
        var (a, t) = LyricsService.Clean(artist, title, fromBrowser: true);

        Assert.Equal(wantArtist, a);
        Assert.Equal(wantTitle, t);
    }

    [Fact]
    public void Clean_does_not_split_app_titles_on_dash()
    {
        // The Spotify app reports the real artist; "A - B" is part of the song name
        var (a, t) = LyricsService.Clean("Artist", "Part One - Part Two", fromBrowser: false);

        Assert.Equal("Artist", a);
        Assert.Equal("Part One - Part Two", t);
    }

    // ---------- LRC parsing ----------

    [Fact]
    public void ParseLrc_reads_sorts_and_expands_repeated_timestamps()
    {
        string lrc = @"[ar: Someone]
[00:12.50] Second line
[00:01.00] First line
[01:02.25][00:30.00] Chorus
not a lyric line
[00:40.00]";

        var lines = LyricsService.ParseLrc(lrc)!;

        Assert.Equal(
            new[] { "First line", "Second line", "Chorus", "", "Chorus" },
            lines.Select(l => l.Text));

        Assert.Equal(TimeSpan.FromSeconds(1), lines[0].Time);
        Assert.Equal(TimeSpan.FromSeconds(12.5), lines[1].Time);
        Assert.Equal(TimeSpan.FromSeconds(62.25), lines[4].Time);
    }

    [Fact]
    public void ParseLrc_handles_windows_line_endings()
    {
        var lines = LyricsService.ParseLrc("[00:01.00] One\r\n[00:02.00] Two")!;

        Assert.Equal(new[] { "One", "Two" }, lines.Select(l => l.Text));
    }

    [Fact]
    public void ParseLrc_returns_null_without_timestamps()
    {
        Assert.Null(LyricsService.ParseLrc("just some text"));
    }

    [Fact]
    public void Parse_ignores_instrumentals()
    {
        using var doc = JsonDocument.Parse("""{ "instrumental": true, "syncedLyrics": "[00:01.00] x" }""");

        Assert.Null(LyricsService.Parse(doc.RootElement));
    }

    // ---------- Current line ----------

    [Fact]
    public void LineAt_finds_the_line_being_sung()
    {
        var lines = LyricsService.ParseLrc("[00:01.00] A\n[00:05.00] B\n[00:09.00] C")!;

        Assert.Null(LyricsService.LineAt(lines, TimeSpan.FromSeconds(0.5)));
        Assert.Equal("A", LyricsService.LineAt(lines, TimeSpan.FromSeconds(1))!.Text);
        Assert.Equal("A", LyricsService.LineAt(lines, TimeSpan.FromSeconds(4.99))!.Text);
        Assert.Equal("B", LyricsService.LineAt(lines, TimeSpan.FromSeconds(5))!.Text);
        Assert.Equal("C", LyricsService.LineAt(lines, TimeSpan.FromMinutes(10))!.Text);
    }

    // ---------- Choosing a search result ----------

    static JsonElement Results(string json) => JsonDocument.Parse(json).RootElement.Clone();

    const string SearchResults = """
    [
      { "trackName": "Selfless", "artistName": "The Strokes", "duration": 222, "syncedLyrics": "[00:01.00] album" },
      { "trackName": "Selfless", "artistName": "The Strokes", "duration": 260, "syncedLyrics": "[00:01.00] live" },
      { "trackName": "Selfless", "artistName": "Cover Band", "duration": 223, "syncedLyrics": null },
      { "trackName": "Something Else", "artistName": "The Strokes", "duration": 222, "syncedLyrics": "[00:01.00] other" }
    ]
    """;

    [Fact]
    public void PickSearchResult_prefers_the_closest_length()
    {
        var best = LyricsService.PickSearchResult(Results(SearchResults), "The Strokes", "Selfless", TimeSpan.FromSeconds(224));

        Assert.Equal(222, best!.Value.GetProperty("duration").GetInt32());
    }

    [Fact]
    public void PickSearchResult_rejects_a_very_different_length()
    {
        // e.g. a 6-minute music video with a long intro
        var best = LyricsService.PickSearchResult(Results(SearchResults), "The Strokes", "Selfless", TimeSpan.FromSeconds(360));

        Assert.Null(best);
    }

    [Fact]
    public void PickSearchResult_rejects_a_version_a_few_seconds_longer()
    {
        // Same song, but lines would be about 5 seconds off throughout
        var best = LyricsService.PickSearchResult(Results(SearchResults), "The Strokes", "Selfless", TimeSpan.FromSeconds(227));

        Assert.Null(best);
    }

    [Fact]
    public void PickSearchResult_never_returns_a_different_song()
    {
        var best = LyricsService.PickSearchResult(Results(SearchResults), "The Strokes", "Bad Decisions", TimeSpan.FromSeconds(222));

        Assert.Null(best);
    }

    [Fact]
    public void PickSearchResult_needs_the_artist_when_length_is_unknown()
    {
        var results = Results("""
        [ { "trackName": "Hello", "artistName": "Somebody Else", "duration": 200, "syncedLyrics": "[00:01.00] x" } ]
        """);

        Assert.Null(LyricsService.PickSearchResult(results, "Adele", "Hello", TimeSpan.Zero));
        Assert.Null(LyricsService.PickSearchResult(results, "", "Hello", TimeSpan.Zero));
        Assert.NotNull(LyricsService.PickSearchResult(results, "Somebody Else", "Hello", TimeSpan.Zero));
    }

    [Fact]
    public void A_line_lights_letter_by_letter_over_its_time_but_no_slower_than_singing()
    {
        var start = TimeSpan.FromSeconds(10);
        var next = TimeSpan.FromSeconds(12.2);
        TimeSpan At(double s) => TimeSpan.FromSeconds(s);

        Assert.Equal(0, AlbumScreensaver.SweepFill(start, next, 20, At(9)));
        Assert.Equal(0, AlbumScreensaver.SweepFill(start, next, 20, start));
        Assert.InRange(AlbumScreensaver.SweepFill(start, next, 20, At(11)), 8, 12);
        Assert.Equal(20, AlbumScreensaver.SweepFill(start, next, 20, At(12)));

        // Before a long instrumental gap: done at a singing pace, not stretched over the gap
        Assert.Equal(20, AlbumScreensaver.SweepFill(start, At(60), 20, At(12.5)));
        Assert.Equal(0, AlbumScreensaver.SweepFill(start, next, 0, At(11)));
    }

    const string WordTimed = "<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:ttm=\"http://www.w3.org/ns/ttml#metadata\"><body dur=\"3:36.019\"><div>" +
        "<p begin=\"11.630\" end=\"13.660\"><span begin=\"11.630\" end=\"11.904\">Can't</span> <span begin=\"11.904\" end=\"12.091\">count</span> " +
        "<span begin=\"12.091\" end=\"12.500\">to</span><span begin=\"12.500\" end=\"13.660\">gether</span>" +
        "<span ttm:role=\"x-bg\"><span begin=\"13.0\" end=\"13.5\">(ooh)</span></span></p>" +
        "<p begin=\"1:20.000\" end=\"1:22.000\">Line only</p></div></body></tt>";

    [Fact]
    public void Word_timed_lyrics_keep_each_words_place_and_time()
    {
        var (lines, length) = LyricsService.ParseTtml(WordTimed);

        Assert.Equal(TimeSpan.FromSeconds(216.019), length);
        Assert.Equal(3, lines!.Count);

        var first = lines[0];
        Assert.Equal("Can't count together", first.Text);
        Assert.Equal(TimeSpan.FromSeconds(11.63), first.Time);
        Assert.Equal(4, first.Words!.Count);
        Assert.Equal(new LyricsService.Word(12, 2, TimeSpan.FromSeconds(12.091), TimeSpan.FromSeconds(12.5)), first.Words[2]);
        Assert.Equal("gether", first.Text.Substring(first.Words[3].Start, first.Words[3].Length));

        // A long quiet between lines gets a "♪" line, and a line timed only as a whole has no words
        Assert.Equal(("", TimeSpan.FromSeconds(13.66)), (lines[1].Text, lines[1].Time));
        Assert.Equal(("Line only", TimeSpan.FromSeconds(80)), (lines[2].Text, lines[2].Time));
        Assert.Null(lines[2].Words);
    }

    [Fact]
    public void A_line_moved_later_takes_its_words_with_it()
    {
        var line = LyricsService.ParseTtml(WordTimed).Lines![0].Shifted(TimeSpan.FromSeconds(2));

        Assert.Equal(TimeSpan.FromSeconds(13.63), line.Time);
        Assert.Equal(TimeSpan.FromSeconds(13.63), line.Words![0].Begin);
    }

    [Fact]
    public void Words_light_as_they_are_sung()
    {
        var line = LyricsService.ParseTtml(WordTimed).Lines![0];
        double At(double s) => AlbumScreensaver.WordFill(line.Words!, line.Text.Length, TimeSpan.FromSeconds(s));

        Assert.Equal(0, At(11));
        Assert.Equal(6, At(11.904));
        Assert.Equal(12, At(12.091));
        Assert.InRange(At(13.08), 16.9, 17.1);
        Assert.Equal(line.Text.Length, At(14));
    }
}
