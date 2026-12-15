using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Islet
{
    /// <summary>
    /// Time-synced lyrics: from Better Lyrics (api.betterlyrics.org), timed word by word where it has
    /// the song, and otherwise from LRCLIB (lrclib.net), timed by the line. Both free, no API key.
    /// </summary>
    public static class LyricsService
    {
        /// <summary>A line, and when each of its words is sung, if that's known.</summary>
        public sealed record Line(TimeSpan Time, string Text, IReadOnlyList<Word>? Words = null)
        {
            /// <summary>The line, and its words, sung <paramref name="by"/> later.</summary>
            public Line Shifted(TimeSpan by) => this with
            {
                Time = Time + by,
                Words = Words?.Select(w => w with { Begin = w.Begin + by, End = w.End + by }).ToList()
            };
        }

        /// <summary>A word (or syllable) of a line: where in its text, and when it's sung.</summary>
        public sealed record Word(int Start, int Length, TimeSpan Begin, TimeSpan End);

        const double MaxLengthGapSeconds = 3;

        static readonly HttpClient http = CreateClient();

        static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            // LRCLIB asks clients to identify themselves
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                $"Islet/{UpdateService.CurrentVersion} (https://github.com/Prathambist/Islet)");
            return client;
        }

        static readonly Regex Noise = new(
            @"\s*[\(\[][^\)\]]*(official|video|audio|lyric|visuali[sz]er|remaster|hd|hq|4k|explicit|mv|live)[^\)\]]*[\)\]]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex TimeTag = new(@"\[(\d+):(\d+(?:\.\d+)?)\]", RegexOptions.Compiled);

        // "Song - Remastered 2011", "Song - Live at ..." are versions, not "Artist - Song"
        static readonly Regex VersionSuffix = new(
            @"^(\d{4}\s+)?(remaster|live|version|edit|mix|remix|mono|stereo|demo|acoustic|bonus|radio|single|instrumental|from)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Turns web-player metadata such as "The Strokes - Selfless (Official Audio)"
        /// by "thestrokesVEVO" into a clean artist / title pair.
        /// </summary>
        public static (string Artist, string Title) Clean(string artist, string title, bool fromBrowser)
        {
            title = Noise.Replace(title, "").Trim();
            artist = Regex.Replace(artist, @"(VEVO|\s*-\s*Topic)$", "", RegexOptions.IgnoreCase).Trim();

            int dash = title.IndexOf(" - ", StringComparison.Ordinal);

            if (fromBrowser && dash > 0 && !VersionSuffix.IsMatch(title[(dash + 3)..].Trim()))
            {
                artist = title[..dash].Trim();
                title = title[(dash + 3)..].Trim();
            }
            else if (dash > 0 && VersionSuffix.IsMatch(title[(dash + 3)..].Trim()))
            {
                title = title[..dash].Trim();
            }

            return (artist, title);
        }

        /// <summary>
        /// Null means "no synced lyrics for this song". Network / server failures
        /// throw instead, so callers don't remember an outage as "no lyrics".
        /// </summary>
        public static async Task<IReadOnlyList<Line>?> GetAsync(
            string artist, string title, string album, TimeSpan duration, bool fromBrowser) =>
            (await GetWithLengthAsync(artist, title, album, duration, fromBrowser)).Lines;

        /// <summary>The same, with the length of the recording the lyrics were timed to.</summary>
        public static async Task<(IReadOnlyList<Line>? Lines, TimeSpan Length)> GetWithLengthAsync(
            string artist, string title, string album, TimeSpan duration, bool fromBrowser)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return await LookupAsync(artist, title, album, duration, fromBrowser);
                }
                catch (HttpRequestException ex) when (attempt == 0 && (ex.StatusCode == null || (int)ex.StatusCode >= 500))
                {
                    // LRCLIB is occasionally briefly unavailable (503)
                    await Task.Delay(2500);
                }
            }
        }

        static TimeSpan LengthOf(JsonElement item, TimeSpan fallback) =>
            item.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number
                ? TimeSpan.FromSeconds(d.GetDouble())
                : fallback;

        static async Task<(IReadOnlyList<Line>? Lines, TimeSpan Length)> LookupAsync(
            string artist, string title, string album, TimeSpan duration, bool fromBrowser)
        {
            (artist, title) = Clean(artist, title, fromBrowser);

            if (title.Length == 0)
                return (null, TimeSpan.Zero);

            // Timed word by word, if Better Lyrics has the song; otherwise LRCLIB's lines
            if (await BetterLyricsAsync(artist, title, album, duration) is { Lines: not null } timed)
                return timed;

            try
            {
                // 1. Exact match (needs the right duration)
                if (duration > TimeSpan.Zero)
                {
                    string url = "https://lrclib.net/api/get" +
                        "?track_name=" + Uri.EscapeDataString(title) +
                        "&artist_name=" + Uri.EscapeDataString(artist) +
                        (album.Length > 0 ? "&album_name=" + Uri.EscapeDataString(album) : "") +
                        "&duration=" + (int)Math.Round(duration.TotalSeconds);

                    using var response = await http.GetAsync(url);

                    if (response.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                        var lines = Parse(doc.RootElement);

                        if (lines != null)
                            return (lines, LengthOf(doc.RootElement, duration));
                    }
                }

                // 2. Search, preferring the closest duration
                string search = "https://lrclib.net/api/search" +
                    "?track_name=" + Uri.EscapeDataString(title) +
                    (artist.Length > 0 ? "&artist_name=" + Uri.EscapeDataString(artist) : "");

                using var results = JsonDocument.Parse(await http.GetStringAsync(search));
                var best = PickSearchResult(results.RootElement, artist, title, duration);
                return best != null ? (Parse(best.Value), LengthOf(best.Value, duration)) : (null, TimeSpan.Zero);
            }
            catch (Exception ex)
            {
                // LRCLIB being busy, or no network, is expected now and then
                if (ex is HttpRequestException or TaskCanceledException)
                    Log.Info($"Lyrics lookup didn't get an answer for {artist} - {title}: {ex.Message}");
                else
                    Log.Error($"Lyrics lookup failed for {artist} - {title}", ex);
                throw;
            }
        }

        /// <summary>
        /// The search result with synced lyrics for the same song (and the same
        /// artist when the length is unknown) whose length is closest.
        /// </summary>
        internal static JsonElement? PickSearchResult(JsonElement results, string artist, string title, TimeSpan duration)
        {
            JsonElement? best = null;
            double bestGap = double.MaxValue;
            string wantTitle = ArtworkService.Normalize(title);
            string wantArtist = ArtworkService.Normalize(artist);

            foreach (var item in results.EnumerateArray())
            {
                string name = ArtworkService.Normalize(
                    item.TryGetProperty("trackName", out var tn) ? tn.GetString() : null);
                string by = ArtworkService.Normalize(
                    item.TryGetProperty("artistName", out var an) ? an.GetString() : null);

                // Search is fuzzy: insist on the same song, and the same artist
                // when we can't confirm it by length
                bool sameSong = name.Length > 0 &&
                                (name == wantTitle || name.StartsWith(wantTitle) || wantTitle.StartsWith(name));
                bool sameArtist = wantArtist.Length > 0 && by.Length > 0 &&
                                  (by.Contains(wantArtist) || wantArtist.Contains(by));

                if (!sameSong || (duration <= TimeSpan.Zero && !sameArtist))
                    continue;

                if (item.TryGetProperty("syncedLyrics", out var synced) &&
                    synced.ValueKind == JsonValueKind.String)
                {
                    double gap = duration > TimeSpan.Zero && item.TryGetProperty("duration", out var d) &&
                                 d.ValueKind == JsonValueKind.Number
                        ? Math.Abs(d.GetDouble() - duration.TotalSeconds)
                        : 0;

                    if (gap < bestGap)
                    {
                        best = item.Clone();
                        bestGap = gap;
                    }
                }
            }

            // A different length is probably another recording or a video with an
            // intro, whose lines would run early or late for the whole song
            return bestGap <= MaxLengthGapSeconds ? best : null;
        }

        internal static IReadOnlyList<Line>? Parse(JsonElement item)
        {
            if (item.TryGetProperty("instrumental", out var instrumental) &&
                instrumental.ValueKind == JsonValueKind.True)
                return null;

            if (!item.TryGetProperty("syncedLyrics", out var synced) ||
                synced.ValueKind != JsonValueKind.String)
                return null;

            return ParseLrc(synced.GetString() ?? "");
        }

        /// <summary>
        /// Better Lyrics' copy of the song, or nothing: without a key it only answers for songs it already
        /// holds, so a miss, a refusal (401, 429) or no answer at all just means LRCLIB is asked instead.
        /// </summary>
        static async Task<(IReadOnlyList<Line>? Lines, TimeSpan Length)> BetterLyricsAsync(
            string artist, string title, string album, TimeSpan duration)
        {
            try
            {
                string url = "https://api.betterlyrics.org/getLyrics" +
                    "?s=" + Uri.EscapeDataString(title) +
                    "&a=" + Uri.EscapeDataString(artist) +
                    "&al=" + Uri.EscapeDataString(album) +
                    "&d=" + (int)Math.Round(duration.TotalSeconds);

                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var response = await http.GetAsync(url, wait.Token);

                if (!response.IsSuccessStatusCode)
                    return (null, TimeSpan.Zero);

                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(wait.Token));
                var root = doc.RootElement;

                // A weak match is likely another song
                if (root.TryGetProperty("score", out var score) && score.ValueKind == JsonValueKind.Number && score.GetDouble() < 0.6)
                    return (null, TimeSpan.Zero);

                if (!root.TryGetProperty("ttml", out var ttml) || ttml.ValueKind != JsonValueKind.String)
                    return (null, TimeSpan.Zero);

                var (lines, length) = ParseTtml(ttml.GetString()!);
                return (lines, length > TimeSpan.Zero ? length : duration);
            }
            catch (Exception ex)
            {
                Log.Info($"Better Lyrics had no answer for {artist} - {title}: {ex.Message}");
                return (null, TimeSpan.Zero);
            }
        }

        static readonly XNamespace Tt = "http://www.w3.org/ns/ttml";
        static readonly XNamespace Ttm = "http://www.w3.org/ns/ttml#metadata";

        // A silence this long between lines gets a "♪" line, as LRCLIB's lyrics have
        static readonly TimeSpan BreakAfter = TimeSpan.FromSeconds(4);

        /// <summary>
        /// Parses Apple-style TTML: a &lt;p&gt; per line, and in word-timed lyrics a &lt;span&gt; per
        /// word or syllable, the spaces between them in the text in between. Background vocals are left out.
        /// </summary>
        internal static (IReadOnlyList<Line>? Lines, TimeSpan Length) ParseTtml(string ttml)
        {
            var doc = XDocument.Parse(ttml, LoadOptions.PreserveWhitespace);
            var lines = new List<Line>();
            TimeSpan? lastEnd = null;

            foreach (var p in doc.Descendants(Tt + "p"))
            {
                if (ClockTime(p.Attribute("begin")?.Value) is not TimeSpan begin)
                    continue;

                if (lastEnd is TimeSpan quiet && begin - quiet >= BreakAfter)
                    lines.Add(new Line(quiet, ""));

                var text = new StringBuilder();
                var words = new List<Word>();

                foreach (var node in p.Nodes())
                {
                    if (node is XText part)
                        text.Append(part.Value);
                    else if (node is XElement span && span.Attribute(Ttm + "role") == null)
                    {
                        string word = span.Value;

                        if (ClockTime(span.Attribute("begin")?.Value) is TimeSpan from && ClockTime(span.Attribute("end")?.Value) is TimeSpan to)
                            words.Add(new Word(text.Length, word.Length, from, to));

                        text.Append(word);
                    }
                }

                lines.Add(new Line(begin, text.ToString().TrimEnd(), words.Count > 0 ? words : null));
                lastEnd = ClockTime(p.Attribute("end")?.Value);
            }

            var length = ClockTime(doc.Descendants(Tt + "body").FirstOrDefault()?.Attribute("dur")?.Value) ?? TimeSpan.Zero;
            lines.Sort((a, b) => a.Time.CompareTo(b.Time));
            return (lines.Count > 0 ? lines : null, length);
        }

        // "11.630", "3:29.868", "1:02:03.5"
        static TimeSpan? ClockTime(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            double seconds = 0;

            foreach (var part in value.Split(':'))
            {
                if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double n))
                    return null;

                seconds = seconds * 60 + n;
            }

            return TimeSpan.FromSeconds(seconds);
        }

        /// <summary>Parses "[mm:ss.xx] text" lines, sorted by time.</summary>
        internal static IReadOnlyList<Line>? ParseLrc(string lrc)
        {
            var lines = new List<Line>();

            foreach (var raw in lrc.Split('\n'))
            {
                var matches = TimeTag.Matches(raw);

                if (matches.Count == 0)
                    continue;

                string text = TimeTag.Replace(raw, "").Trim();

                // A line can carry several timestamps when it repeats
                foreach (Match m in matches)
                {
                    var time = TimeSpan.FromMinutes(int.Parse(m.Groups[1].Value)) +
                               TimeSpan.FromSeconds(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                    lines.Add(new Line(time, text));
                }
            }

            lines.Sort((a, b) => a.Time.CompareTo(b.Time));
            return lines.Count > 0 ? lines : null;
        }

        /// <summary>The line being sung at <paramref name="position"/>, or null before the first.</summary>
        public static Line? LineAt(IReadOnlyList<Line> lines, TimeSpan position)
        {
            int index = IndexAt(lines, position);
            return index >= 0 ? lines[index] : null;
        }

        /// <summary>Index of the line being sung at <paramref name="position"/>, or -1 before the first.</summary>
        public static int IndexAt(IReadOnlyList<Line> lines, TimeSpan position)
        {
            int lo = 0, hi = lines.Count - 1, found = -1;

            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;

                if (lines[mid].Time <= position)
                {
                    found = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return found;
        }
    }
}
