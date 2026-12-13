using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Islet
{
    /// <summary>How much music played in one day, and what.</summary>
    public sealed record DaySummary(TimeSpan Total, string? TopArtist, string? TopSong)
    {
        public static readonly DaySummary Empty = new(TimeSpan.Zero, null, null);
    }

    public enum RankedKind { Song, Artist, Album }

    /// <summary>
    /// A song, artist or album in a top list, with how long it played. Artist is null for an
    /// artist's own entry. Cover is a saved picture of its album, when there is one.
    /// </summary>
    public sealed record Ranked(string Name, string? Artist, TimeSpan Time)
    {
        public RankedKind Kind { get; init; }

        /// <summary>How many times it was played, counting a play once it has gone on for half a minute.</summary>
        public int Plays { get; init; }

        /// <summary>The full path of its cover, saved on this PC, or null.</summary>
        public string? Cover { get; init; }

        /// <summary>A song's album, when it named one.</summary>
        public string? Album { get; init; }

        /// <summary>How often a song was switched away from in its first half minute.</summary>
        public int Skips { get; init; }

        /// <summary>The most times a song was played in a row.</summary>
        public int Streak { get; init; }

        /// <summary>Heard for the first time in this period.</summary>
        public bool IsNew { get; init; }

        /// <summary>The day it was first heard, as far back as Islet knows.</summary>
        public DateTime? FirstHeard { get; init; }
    }

    /// <summary>
    /// Everything that played over one or more days: the total, every song, artist and album
    /// longest first, how it spread over the hours of the day and the players it came from, and
    /// the longest stretch of music without a break.
    /// </summary>
    public sealed record ListeningPeriod(
        TimeSpan Total,
        IReadOnlyList<Ranked> Songs,
        IReadOnlyList<Ranked> Artists,
        IReadOnlyList<TimeSpan> Hours)
    {
        public IReadOnlyList<Ranked> Albums { get; init; } = Array.Empty<Ranked>();

        /// <summary>Time by genre (each artist's genre), longest first; artists whose genre isn't known yet are left out.</summary>
        public IReadOnlyList<(string Genre, TimeSpan Time)> Genres { get; init; } = Array.Empty<(string, TimeSpan)>();

        /// <summary>Time by player ("Spotify", "Apple Music", "Chrome"…), longest first.</summary>
        public IReadOnlyList<(string Source, TimeSpan Time)> Sources { get; init; } = Array.Empty<(string, TimeSpan)>();

        public TimeSpan LongestSession { get; init; }
        public DateTime? LongestSessionStart { get; init; }

        /// <summary>Every play of every song in the period.</summary>
        public int Plays => Songs.Sum(s => s.Plays);

        /// <summary>The hour of the day with the most music, or null with none counted.</summary>
        public int? PeakHour
        {
            get
            {
                int peak = 0;

                for (int hour = 1; hour < Hours.Count; hour++)
                    if (Hours[hour] > Hours[peak])
                        peak = hour;

                return Hours.Count > 0 && Hours[peak] > TimeSpan.Zero ? peak : null;
            }
        }
    }

    /// <summary>
    /// Keeps count of how long songs actually play each day, by song, artist, album, hour and
    /// player, with plays, skips, repeats and listening sessions, and a small copy of each album's
    /// cover, for the daily summary and the Listening page. Only playing time counts, and only
    /// songs: not videos or other media. Everything is kept, for all time: each month's days in a
    /// file of their own (listening\2026-11.json), so only the month going on is ever rewritten, and
    /// what's known of every song (album, cover, first heard) in listening.json, with a folder of
    /// covers. Saved safely (see SafeFile), and nowhere else: none of it leaves the PC.
    /// </summary>
    public sealed class ListeningStats
    {
        /// <summary>The folder of month files, beside listening.json.</summary>
        public const string MonthFolderName = "listening";

        /// <summary>How long a song plays before it counts as a play.</summary>
        public static readonly TimeSpan PlayAfter = TimeSpan.FromSeconds(30);

        /// <summary>A pause longer than this ends a listening session.</summary>
        public static readonly TimeSpan SessionBreak = TimeSpan.FromMinutes(5);

        // Switched away from after less than this isn't a skip, just flicking past
        static readonly TimeSpan SkipAtLeast = TimeSpan.FromSeconds(3);

        // Only this many songs' first-heard dates are kept, the most recent

        const string Separator = " — ";
        const int CoverSize = 192;

        sealed class Day
        {
            public double Seconds { get; set; }
            public Dictionary<string, double> Artists { get; set; } = new();
            public Dictionary<string, double> Songs { get; set; } = new();
            public Dictionary<string, double> Albums { get; set; } = new();
            public Dictionary<string, double> Sources { get; set; } = new();
            public Dictionary<string, int> Plays { get; set; } = new();
            public Dictionary<string, int> Skips { get; set; } = new();
            public Dictionary<string, int> Streaks { get; set; } = new();
            public double LongestSession { get; set; }
            public DateTime? LongestSessionStart { get; set; }

            // Missing from days counted before hours were
            public double[]? Hours { get; set; }
        }

        // What's known of a song beyond its name: its album, and the cover saved for it
        sealed class Song
        {
            public string Album { get; set; } = "";
            public string? Cover { get; set; }

            /// <summary>When a cover was last looked for online and not found, so it isn't asked for again soon.</summary>
            public string? NotFoundOn { get; set; }
        }

        /// <summary>How long before a cover that wasn't found online is looked for again.</summary>
        public static readonly TimeSpan LookAgainAfter = TimeSpan.FromDays(7);

        sealed class Store
        {
            /// <summary>Every day counted, from the month files; not written into listening.json itself.</summary>
            [JsonIgnore]
            public Dictionary<string, Day> Days { get; set; } = new();

            /// <summary>Days as listening.json used to hold them, before the month files: moved out on reading.</summary>
            [JsonPropertyName("Days")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Dictionary<string, Day>? OldDays { get; set; }
            public Dictionary<string, Song> Songs { get; set; } = new();

            // Day first heard, by song and by artist, kept longer than the days themselves
            public Dictionary<string, string> FirstHeard { get; set; } = new();
            public Dictionary<string, string> FirstHeardArtists { get; set; } = new();

            /// <summary>The first day counted, so "new" means new and not just the start of counting.</summary>
            public string? CountingSince { get; set; }

            /// <summary>The last day the evening summary was shown, so it's shown once.</summary>
            public string? SummaryShownOn { get; set; }

            /// <summary>Each song's own genre, by song; "" when the catalog doesn't have the song.</summary>
            public Dictionary<string, string> SongGenres { get; set; } = new();

            /// <summary>When a song's genre was last looked for and not found.</summary>
            public Dictionary<string, string> SongGenreMissedOn { get; set; } = new();

            /// <summary>Each artist's genre, as the catalog has it; "" when the catalog doesn't know the artist.</summary>
            public Dictionary<string, string> ArtistGenres { get; set; } = new();

            /// <summary>When an artist's genre was last looked for and not found, so it's tried again only later.</summary>
            public Dictionary<string, string> GenreMissedOn { get; set; } = new();

            /// <summary>The last year whose "year in music" was shown.</summary>
            public int? WrappedShownYear { get; set; }

            /// <summary>The last year whose "year in music" was opened and watched.</summary>
            public int? WrappedViewedYear { get; set; }

            /// <summary>The day the year in music was first opened, and that day as it stood then: the recap stops there.</summary>
            public string? WrappedFrozenOn { get; set; }
            public Day? WrappedFrozenDay { get; set; }
        }

        readonly string path;
        readonly string monthFolder;
        readonly string coverFolder;

        // Months with a day changed since the last save: only their files are written
        readonly HashSet<string> dirtyMonths = new(StringComparer.Ordinal);

        // Months you've taken something out of (Forget): written as they are, smaller than on disk
        readonly HashSet<string> trimmedMonths = new(StringComparer.Ordinal);

        // The day the last snapshot was taken, so there's one a day
        string? snapshotDay;

        /// <summary>Snapshots kept: the last this many days.</summary>
        public const int SnapshotsKept = 30;


        readonly Func<DateTime> clock;
        Store store = new();
        DateTime lastSaved = DateTime.MinValue;
        string? lastWritten;
        bool dirty;

        // The song playing now, and for how long without a break, to count plays and skips
        string? runSong;
        double runSeconds;
        bool runCounted;
        TimeSpan? lastPosition;

        // The song counted as played last, and how many times in a row
        string? streakSong;
        int streakCount;

        // The listening session going on now
        DateTime? sessionStart;
        DateTime sessionLast;
        double sessionSeconds;

        public ListeningStats(string folder, Func<DateTime>? clock = null)
        {
            path = Path.Combine(folder, "listening.json");
            monthFolder = Path.Combine(folder, MonthFolderName);
            coverFolder = Path.Combine(folder, "covers");
            this.clock = clock ?? (() => DateTime.Now);
            Load();
        }

        static string Key(DateTime day) => day.ToString("yyyy-MM-dd");

        static DateTime? FromKey(string? key) =>
            DateTime.TryParseExact(key, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var day) ? day : null;

        static string MonthOf(string dayKey) => dayKey[..7];

        string MonthPath(string month) => Path.Combine(monthFolder, month + ".json");

        /// <summary>
        /// Whether a track is a song, and so counts in these stats. The Spotify and Apple Music apps
        /// count when they name an artist, which their ads don't. Anything else has to look like
        /// music: an album, or an artist with a real square cover. Videos on YouTube come with a wide
        /// thumbnail, and clips on Instagram or X with no artist at all.
        /// </summary>
        public static bool Counts(TrackInfo track)
        {
            // A mix or full album isn't one song; a sped-up or slowed edit isn't the song as
            // released; and on a music video, anything this short is the ad before it
            if (track.Mix || track.Edited || track.Site == BrowserPreviews.Twitch || (track.Source == MediaSource.Browser && track.Duration > TimeSpan.Zero && track.Duration < TimeSpan.FromSeconds(40)))
                return false;

            // An empty artist is filled in with the player's name for the island
            string artist = track.Artist == track.SourceName ? "" : track.Artist;

            if (track.Source is MediaSource.Spotify or MediaSource.AppleMusic)
                return !string.IsNullOrWhiteSpace(artist) && track.Title != MediaController.UnknownTitle;

            bool squareCover = track.Artwork != null && ArtworkService.IsSquare(track.Artwork) && !ArtworkService.LooksLikeIcon(track.Artwork);
            return BrowserPreviews.IsMusic(artist, track.Album, squareCover);
        }

        /// <summary>
        /// Counts <paramref name="played"/> of a song. <paramref name="position"/> is where in the
        /// song it is, which tells a song starting over (on repeat) from it carrying on.
        /// </summary>
        public void Add(DateTime when, string artist, string title, TimeSpan played, string album = "",
            BitmapSource? cover = null, string source = "", TimeSpan? position = null)
        {
            if (played <= TimeSpan.Zero)
                return;

            var day = DayOf(when);
            double seconds = played.TotalSeconds;
            day.Seconds += seconds;

            day.Hours ??= new double[24];
            day.Hours[when.Hour] += seconds;

            artist = artist.Trim();
            title = title.Trim();
            album = album.Trim();
            source = source.Trim();

            store.CountingSince ??= Key(when);

            if (source.Length > 0)
                day.Sources[source] = day.Sources.GetValueOrDefault(source) + seconds;

            if (artist.Length > 0)
            {
                day.Artists[artist] = day.Artists.GetValueOrDefault(artist) + seconds;
                store.FirstHeardArtists.TryAdd(artist, Key(when));
            }

            if (album.Length > 0)
            {
                string albumKey = artist.Length > 0 ? album + Separator + artist : album;
                day.Albums[albumKey] = day.Albums.GetValueOrDefault(albumKey) + seconds;
            }

            if (title.Length > 0)
            {
                string song = SongKey(title, artist);
                day.Songs[song] = day.Songs.GetValueOrDefault(song) + seconds;
                store.FirstHeard.TryAdd(song, Key(when));

                CountPlay(when, day, song, seconds, position);

                // Right as a song changes the player can still be showing the last one's cover,
                // so it's only kept once the song has been going a few seconds
                Remember(song, title, artist, album, runSeconds >= 4 ? cover : null);
            }

            CountSession(when, seconds);
            dirty = true;

            // Written now and then rather than every second; on quitting too
            if (DateTime.UtcNow - lastSaved > TimeSpan.FromMinutes(1))
                Save();
        }

        Day DayOf(DateTime when)
        {
            string key = Key(when);

            if (!store.Days.TryGetValue(key, out var day))
                store.Days[key] = day = new Day();

            // Whatever is done with it, its month is written on the next save
            dirtyMonths.Add(MonthOf(key));
            return day;
        }

        static string SongKey(string title, string? artist) =>
            string.IsNullOrEmpty(artist) ? title : title + Separator + artist;

        // A play is counted once a song has gone on for half a minute. Switching away sooner is a
        // skip; starting the same song over is another play, and the plays in a row are its streak.
        void CountPlay(DateTime when, Day day, string song, double seconds, TimeSpan? position)
        {
            bool startedOver = song == runSong && position is TimeSpan now && lastPosition is TimeSpan before &&
                               now < before - TimeSpan.FromSeconds(10) && now < TimeSpan.FromSeconds(15);

            if (song != runSong || startedOver)
            {
                if (runSong != null && song != runSong && !runCounted && runSeconds >= SkipAtLeast.TotalSeconds)
                {
                    var skippedOn = DayOf(when);
                    skippedOn.Skips[runSong] = skippedOn.Skips.GetValueOrDefault(runSong) + 1;
                }

                runSong = song;
                runSeconds = 0;
                runCounted = false;
            }

            lastPosition = position;
            runSeconds += seconds;

            if (runCounted || runSeconds < PlayAfter.TotalSeconds)
                return;

            runCounted = true;
            day.Plays[song] = day.Plays.GetValueOrDefault(song) + 1;

            if (song == streakSong)
                streakCount++;
            else
            {
                streakSong = song;
                streakCount = 1;
            }

            day.Streaks[song] = Math.Max(day.Streaks.GetValueOrDefault(song), streakCount);
        }

        // Music with no pause longer than a few minutes is one session, kept on the day it began
        void CountSession(DateTime when, double seconds)
        {
            if (sessionStart == null || when - sessionLast > SessionBreak)
            {
                sessionStart = when.AddSeconds(-seconds);
                sessionSeconds = 0;
            }

            sessionLast = when;
            sessionSeconds += seconds;

            var day = DayOf(sessionStart.Value);

            if (sessionSeconds > day.LongestSession)
            {
                day.LongestSession = sessionSeconds;
                day.LongestSessionStart = sessionStart;
            }
        }

        // The song's album, and a small copy of its cover, shared by every song on the album
        void Remember(string song, string title, string artist, string album, BitmapSource? cover)
        {
            if (!store.Songs.TryGetValue(song, out var known))
                store.Songs[song] = known = new Song();

            if (album.Length > 0)
                known.Album = album;

            if (cover == null || (known.Cover != null && File.Exists(Path.Combine(coverFolder, known.Cover))))
                return;

            string name = Hash(album.Length > 0 ? $"{album}|{artist}" : $"{title}|{artist}") + ".jpg";
            string file = Path.Combine(coverFolder, name);

            try
            {
                if (!File.Exists(file))
                {
                    Directory.CreateDirectory(coverFolder);
                    SaveCover(cover, file);
                }

                known.Cover = name;
            }
            catch (Exception ex)
            {
                Log.Error("Saving a cover for the listening stats failed", ex);
            }
        }

        /// <summary>
        /// Songs played from <paramref name="first"/> to <paramref name="last"/> that have no cover
        /// yet (played before covers were kept, or the player had none), longest played first,
        /// leaving out those looked for lately and not found.
        /// </summary>
        public IReadOnlyList<(string Title, string? Artist, string? Album)> MissingCovers(DateTime first, DateTime last)
        {
            var songs = new Dictionary<string, double>();

            foreach (var day in DaysBetween(first, last))
                Merge(songs, day.Songs);

            string retryBefore = Key(clock() - LookAgainAfter);

            return Ranking(songs)
                .Where(s => CoverOf(s.Key) == null)
                .Where(s => !store.Songs.TryGetValue(s.Key, out var known) || known.NotFoundOn == null ||
                            string.CompareOrdinal(known.NotFoundOn, retryBefore) <= 0)
                .Select(s =>
                {
                    var (title, artist) = Split(s.Key);
                    string album = AlbumOf(s.Key);
                    return (title, artist, album.Length > 0 ? album : null);
                })
                .ToList();
        }

        /// <summary>A cover found for a song some other way, e.g. looked up online; null if none was found.</summary>
        public void SetCover(string title, string? artist, BitmapSource? cover)
        {
            string song = SongKey(title, artist);

            if (!store.Songs.TryGetValue(song, out var known))
                store.Songs[song] = known = new Song();

            if (cover == null)
                known.NotFoundOn = Key(clock());
            else
            {
                known.NotFoundOn = null;
                Remember(song, title, artist ?? "", known.Album, cover);
            }

            dirty = true;
        }

        /// <summary>
        /// Takes something out of the stats that turned out not to be a song: a video counted
        /// before videos were left out, whose "artist" neither music catalog has heard of. Only for
        /// something with no album, which songs from music players always have.
        /// </summary>
        /// <summary>
        /// Takes a song out of every day, when you ask to: nothing is ever removed by itself. Its
        /// time comes off its days, its artist's and its hours. False when it wasn't there.
        /// </summary>
        public bool Forget(string title, string? artist)
        {
            string song = SongKey(title, artist);
            bool forgot = false;

            foreach (var (key, day) in store.Days)
            {
                if (!TakeOut(day))
                    continue;

                forgot = true;
                dirtyMonths.Add(MonthOf(key));
                trimmedMonths.Add(MonthOf(key));
            }

            // The recap's copy of its day too
            if (store.WrappedFrozenDay != null)
                forgot |= TakeOut(store.WrappedFrozenDay);

            bool TakeOut(Day day)
            {
                if (!day.Songs.Remove(song, out double seconds))
                    return false;

                // Its hours aren't kept apart from the rest; they're taken off in proportion
                if (day.Hours != null && day.Seconds > 0)
                {
                    double share = Math.Min(1, seconds / day.Seconds);

                    for (int hour = 0; hour < day.Hours.Length; hour++)
                        day.Hours[hour] *= 1 - share;
                }

                day.Seconds = Math.Max(0, day.Seconds - seconds);

                if (artist != null && day.Artists.TryGetValue(artist, out double heard))
                {
                    if (heard - seconds < 1)
                        day.Artists.Remove(artist);
                    else
                        day.Artists[artist] = heard - seconds;
                }

                day.Plays.Remove(song);
                day.Skips.Remove(song);
                day.Streaks.Remove(song);
                return true;
            }

            store.Songs.Remove(song);
            store.FirstHeard.Remove(song);
            dirty |= forgot;

            if (forgot)
                Save();

            return forgot;
        }

        /// <summary>
        /// Clears the whole listening history, when you ask to. What's there is first copied into a
        /// dated folder beside it (listening\cleared-…), so a mistake can be undone by hand.
        /// </summary>
        public void ClearAll()
        {
            try
            {
                string kept = Path.Combine(monthFolder, $"cleared-{clock():yyyyMMdd-HHmmss}");
                Directory.CreateDirectory(kept);

                if (File.Exists(path))
                    File.Copy(path, Path.Combine(kept, "listening.json"), overwrite: true);

                foreach (var file in Directory.GetFiles(monthFolder, "????-??.json"))
                {
                    File.Copy(file, Path.Combine(kept, Path.GetFileName(file)), overwrite: true);
                    File.Delete(file);
                    File.Delete(file + ".bak");
                }

                Log.Info("Listening history cleared, a copy kept in " + Path.GetFileName(kept));
            }
            catch (Exception ex)
            {
                Log.Error("Keeping a copy of the listening history before clearing it failed; nothing was cleared", ex);
                return;
            }

            store = new Store();
            dirtyMonths.Clear();
            dirty = true;
            Save();
        }

        static string Hash(string text) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant())))[..20].ToLowerInvariant();

        static void SaveCover(BitmapSource cover, string file)
        {
            double scale = Math.Min(1, (double)CoverSize / Math.Max(cover.PixelWidth, cover.PixelHeight));
            BitmapSource small = scale < 1 ? new TransformedBitmap(cover, new ScaleTransform(scale, scale)) : cover;

            var jpeg = new JpegBitmapEncoder { QualityLevel = 88 };
            jpeg.Frames.Add(BitmapFrame.Create(small));

            using var stream = File.Create(file);
            jpeg.Save(stream);
        }

        string? CoverOf(string song) =>
            store.Songs.TryGetValue(song, out var known) && known.Cover != null && File.Exists(Path.Combine(coverFolder, known.Cover))
                ? Path.Combine(coverFolder, known.Cover)
                : null;

        string AlbumOf(string song) => store.Songs.TryGetValue(song, out var known) ? known.Album : "";

        public DaySummary For(DateTime when)
        {
            if (!store.Days.TryGetValue(Key(when), out var day))
                return DaySummary.Empty;

            return new DaySummary(
                TimeSpan.FromSeconds(day.Seconds),
                Top(day.Artists),
                Top(day.Songs));
        }

        static string? Top(Dictionary<string, double> counts) =>
            counts.Count == 0 ? null : Ranking(counts).First().Key;

        static IEnumerable<KeyValuePair<string, double>> Ranking(Dictionary<string, double> counts) =>
            counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal);

        IEnumerable<Day> DaysBetween(DateTime first, DateTime last, bool recap = false)
        {
            for (var date = first.Date; date <= last.Date; date = date.AddDays(1))
                if (DayAt(Key(date), recap) is Day day)
                    yield return day;
        }

        // For the recap, the day it was first opened is that day as it stood then
        Day? DayAt(string key, bool recap) =>
            recap && key == store.WrappedFrozenOn ? store.WrappedFrozenDay : store.Days.GetValueOrDefault(key);

        /// <summary>
        /// Everything that played from <paramref name="first"/> to <paramref name="last"/>, both days included;
        /// with <paramref name="recap"/>, the day the year in music was first opened only up to that moment.
        /// </summary>
        public ListeningPeriod Period(DateTime first, DateTime last, bool recap = false)
        {
            double seconds = 0;
            var songs = new Dictionary<string, double>();
            var artists = new Dictionary<string, double>();
            var albums = new Dictionary<string, double>();
            var sources = new Dictionary<string, double>();
            var plays = new Dictionary<string, int>();
            var skips = new Dictionary<string, int>();
            var streaks = new Dictionary<string, int>();
            var hours = new double[24];
            double longest = 0;
            DateTime? longestStart = null;

            foreach (var day in DaysBetween(first, last, recap))
            {
                seconds += day.Seconds;
                Merge(songs, day.Songs);
                Merge(artists, day.Artists);
                Merge(albums, day.Albums);
                Merge(sources, day.Sources);
                AddCounts(plays, day.Plays);
                AddCounts(skips, day.Skips);

                foreach (var (song, streak) in day.Streaks)
                    streaks[song] = Math.Max(streaks.GetValueOrDefault(song), streak);

                if (day.Hours != null)
                    for (int hour = 0; hour < 24 && hour < day.Hours.Length; hour++)
                        hours[hour] += day.Hours[hour];

                if (day.LongestSession > longest)
                {
                    longest = day.LongestSession;
                    longestStart = day.LongestSessionStart;
                }
            }

            // "New" only once counting began before the period did, or everything would be
            bool knowsWhatsNew = store.CountingSince != null && string.CompareOrdinal(store.CountingSince, Key(first)) < 0;
            bool IsNew(string? heard) => knowsWhatsNew && heard != null &&
                string.CompareOrdinal(heard, Key(first)) >= 0 && string.CompareOrdinal(heard, Key(last)) <= 0;

            var songList = Ranking(songs).Select(s =>
            {
                var (name, artist) = Split(s.Key);
                string? heard = store.FirstHeard.GetValueOrDefault(s.Key);
                string album = AlbumOf(s.Key);

                return new Ranked(name, artist, TimeSpan.FromSeconds(s.Value))
                {
                    Kind = RankedKind.Song,
                    Plays = plays.GetValueOrDefault(s.Key),
                    Skips = skips.GetValueOrDefault(s.Key),
                    Streak = streaks.GetValueOrDefault(s.Key),
                    Cover = CoverOf(s.Key),
                    Album = album.Length > 0 ? album : null,
                    IsNew = IsNew(heard),
                    FirstHeard = FromKey(heard)
                };
            }).ToList();

            // An artist's picture, and an album's cover, is that of their most played song that has one
            string? CoverFor(Func<Ranked, bool> matches) =>
                songList.FirstOrDefault(s => s.Cover != null && matches(s))?.Cover;

            var artistList = Ranking(artists).Select(a =>
            {
                string? heard = store.FirstHeardArtists.GetValueOrDefault(a.Key);

                return new Ranked(a.Key, null, TimeSpan.FromSeconds(a.Value))
                {
                    Kind = RankedKind.Artist,
                    Plays = songList.Where(s => s.Artist == a.Key).Sum(s => s.Plays),
                    Cover = CoverFor(s => s.Artist == a.Key),
                    IsNew = IsNew(heard),
                    FirstHeard = FromKey(heard)
                };
            }).ToList();

            var albumList = Ranking(albums).Select(a =>
            {
                var (name, artist) = Split(a.Key);

                return new Ranked(name, artist, TimeSpan.FromSeconds(a.Value))
                {
                    Kind = RankedKind.Album,
                    Plays = songList.Where(s => s.Artist == artist && s.Album == name).Sum(s => s.Plays),
                    Cover = CoverFor(s => s.Artist == artist && s.Album == name)
                };
            }).ToList();

            // Genres: each song's time counted towards its own genre, or its artist's when the song's isn't known
            var genres = new Dictionary<string, double>();

            foreach (var (song, time) in songs)
                if (GenreOf(song) is string genre)
                    genres[genre] = genres.GetValueOrDefault(genre) + time;

            return new ListeningPeriod(TimeSpan.FromSeconds(seconds), songList, artistList, hours.Select(TimeSpan.FromSeconds).ToList())
            {
                Albums = albumList,
                Genres = Ranking(genres).Select(g => (g.Key, TimeSpan.FromSeconds(g.Value))).ToList(),
                Sources = Ranking(sources).Select(s => (s.Key, TimeSpan.FromSeconds(s.Value))).ToList(),
                LongestSession = TimeSpan.FromSeconds(longest),
                LongestSessionStart = longestStart
            };
        }

        /// <summary>
        /// How long a song, artist or album played on each of the <paramref name="days"/> days up to
        /// <paramref name="last"/>, oldest first.
        /// </summary>
        public IReadOnlyList<(DateTime Day, TimeSpan Time)> History(Ranked item, DateTime last, int days)
        {
            string key = item.Kind == RankedKind.Artist ? item.Name : SongKey(item.Name, item.Artist);

            return Enumerable.Range(0, days)
                .Select(i => last.Date.AddDays(i - days + 1))
                .Select(d =>
                {
                    double s = 0;

                    if (store.Days.TryGetValue(Key(d), out var day))
                        s = item.Kind switch
                        {
                            RankedKind.Artist => day.Artists.GetValueOrDefault(key),
                            RankedKind.Album => day.Albums.GetValueOrDefault(key),
                            _ => day.Songs.GetValueOrDefault(key)
                        };

                    return (d, TimeSpan.FromSeconds(s));
                })
                .ToList();
        }

        static void Merge(Dictionary<string, double> into, Dictionary<string, double>? from)
        {
            if (from == null)
                return;

            foreach (var (key, s) in from)
                into[key] = into.GetValueOrDefault(key) + s;
        }

        static void AddCounts(Dictionary<string, int> into, Dictionary<string, int>? from)
        {
            if (from == null)
                return;

            foreach (var (key, n) in from)
                into[key] = into.GetValueOrDefault(key) + n;
        }

        // "Title — Artist" back into its title and artist
        static (string Name, string? Artist) Split(string key)
        {
            int split = key.LastIndexOf(Separator, StringComparison.Ordinal);
            return split < 0 ? (key, null) : (key[..split], key[(split + Separator.Length)..]);
        }

        /// <summary>How long music played on each of the <paramref name="days"/> days up to <paramref name="last"/>, oldest first.</summary>
        public IReadOnlyList<(DateTime Day, TimeSpan Total)> Daily(DateTime last, int days) =>
            Enumerable.Range(0, days)
                .Select(i => last.Date.AddDays(i - days + 1))
                .Select(d => (d, store.Days.TryGetValue(Key(d), out var day) ? TimeSpan.FromSeconds(day.Seconds) : TimeSpan.Zero))
                .ToList();

        /// <summary>The first day anything was counted, or null with nothing yet.</summary>
        public DateTime? FirstDay =>
            FromKey(store.CountingSince) ??
            (store.Days.Count > 0 ? FromKey(store.Days.Keys.Min(StringComparer.Ordinal)) : null);

        /// <summary>
        /// The time listened in each stretch from <paramref name="first"/> to <paramref name="last"/>,
        /// stretches starting where <paramref name="startOf"/> puts each day (its week, month or year).
        /// Stretches with nothing are included, so a chart has no gaps.
        /// </summary>
        public IReadOnlyList<(DateTime Start, TimeSpan Total)> Totals(DateTime first, DateTime last, Func<DateTime, DateTime> startOf, bool recap = false)
        {
            var totals = new SortedDictionary<DateTime, double>();

            for (var d = startOf(first.Date); d <= last.Date; d = NextStart(d, startOf))
                totals[d] = 0;

            foreach (var key in store.Days.Keys)
            {
                if (FromKey(key) is not DateTime date || date < first.Date || date > last.Date || DayAt(key, recap) is not Day day)
                    continue;

                var start = startOf(date);
                totals[start] = totals.GetValueOrDefault(start) + day.Seconds;
            }

            return totals.Select(t => (t.Key, TimeSpan.FromSeconds(t.Value))).ToList();
        }

        // The start of the stretch after the one starting at start
        static DateTime NextStart(DateTime start, Func<DateTime, DateTime> startOf)
        {
            var next = start.AddDays(1);

            while (startOf(next) == start)
                next = next.AddDays(1);

            return startOf(next);
        }

        public static DateTime WeekOf(DateTime day) => day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7));

        public static DateTime MonthOf(DateTime day) => new(day.Year, day.Month, 1);

        public static DateTime YearOf(DateTime day) => new(day.Year, 1, 1);

        /// <summary>Whether there's anything counted from <paramref name="day"/> or before, to compare against.</summary>
        public bool CountedBy(DateTime day) => store.CountingSince != null && string.CompareOrdinal(store.CountingSince, Key(day)) <= 0;

        /// <summary>The songs that played longest on that day, longest first, each split into title and artist.</summary>
        public IReadOnlyList<Ranked> TopSongs(DateTime when, int count) => Period(when, when).Songs.Take(count).ToList();

        /// <summary>The artists heard longest on that day, longest first.</summary>
        public IReadOnlyList<Ranked> TopArtists(DateTime when, int count) => Period(when, when).Artists.Take(count).ToList();

        public bool SummaryShown(DateTime when) => store.SummaryShownOn == Key(when);

        public void MarkSummaryShown(DateTime when)
        {
            store.SummaryShownOn = Key(when);
            dirty = true;
            Save();
        }

        // ================= Genres and the year in music =================

        /// <summary>How long before an artist the catalog didn't know is looked for again.</summary>
        public static readonly TimeSpan GenreLookAgainAfter = TimeSpan.FromDays(30);

        // A song's genre: its own, or its artist's
        string? GenreOf(string song)
        {
            if (store.SongGenres.TryGetValue(song, out var own) && own.Length > 0)
                return own;

            int split = song.LastIndexOf(Separator, StringComparison.Ordinal);
            string artist = split > 0 ? song[(split + Separator.Length)..] : "";

            return artist.Length > 0 && store.ArtistGenres.TryGetValue(artist, out var theirs) && theirs.Length > 0 ? theirs : null;
        }

        /// <summary>Songs whose own genre hasn't been looked for yet, the most played first, as title and artist.</summary>
        public IReadOnlyList<(string Title, string Artist)> SongsWithoutGenre(int count)
        {
            var listened = new Dictionary<string, double>();

            foreach (var day in store.Days.Values)
                foreach (var (song, seconds) in day.Songs)
                    listened[song] = listened.GetValueOrDefault(song) + seconds;

            var today = clock().Date;

            return listened
                .Where(s => !store.SongGenres.TryGetValue(s.Key, out var genre) ||
                            (genre.Length == 0 && (FromKey(store.SongGenreMissedOn.GetValueOrDefault(s.Key)) is not DateTime missed ||
                                                   today - missed >= GenreLookAgainAfter)))
                .OrderByDescending(s => s.Value)
                .Take(count)
                .Select(s =>
                {
                    int split = s.Key.LastIndexOf(Separator, StringComparison.Ordinal);
                    return split > 0 ? (s.Key[..split], s.Key[(split + Separator.Length)..]) : (s.Key, "");
                })
                .ToList();
        }

        /// <summary>A song's own genre as found, or null when the catalog doesn't have the song.</summary>
        public void SetSongGenre(string title, string artist, string? genre)
        {
            string song = SongKey(title, artist.Length > 0 ? artist : null);
            store.SongGenres[song] = genre ?? "";

            if (genre == null)
                store.SongGenreMissedOn[song] = Key(clock());
            else
                store.SongGenreMissedOn.Remove(song);

            dirty = true;
        }

        /// <summary>Whether a song's genre comes only from its artist's, which is then worth knowing.</summary>
        public bool NeedsArtistGenre(string artist) =>
            artist.Length > 0 && !store.ArtistGenres.ContainsKey(artist);

        /// <summary>Artists whose genre isn't known yet, the most listened to first.</summary>
        public IReadOnlyList<string> ArtistsWithoutGenre(int count)
        {
            var listened = new Dictionary<string, double>();

            foreach (var day in store.Days.Values)
                foreach (var (artist, seconds) in day.Artists)
                    listened[artist] = listened.GetValueOrDefault(artist) + seconds;

            var today = clock().Date;

            return listened
                .Where(a => !store.ArtistGenres.TryGetValue(a.Key, out var genre) ||
                            (genre.Length == 0 && (FromKey(store.GenreMissedOn.GetValueOrDefault(a.Key)) is not DateTime missed ||
                                                   today - missed >= GenreLookAgainAfter)))
                .OrderByDescending(a => a.Value)
                .Take(count)
                .Select(a => a.Key)
                .ToList();
        }

        /// <summary>An artist's genre as found, or null when the catalog doesn't know the artist.</summary>
        public void SetGenre(string artist, string? genre)
        {
            store.ArtistGenres[artist] = genre ?? "";

            if (genre == null)
                store.GenreMissedOn[artist] = Key(clock());
            else
                store.GenreMissedOn.Remove(artist);

            dirty = true;
        }

        public bool WrappedShown(int year) => store.WrappedShownYear >= year;

        public void MarkWrappedShown(int year)
        {
            store.WrappedShownYear = year;
            dirty = true;
            Save();
        }

        /// <summary>Whether this year's year in music has been opened; until then it isn't offered in the settings.</summary>
        public bool WrappedViewed(int year) => store.WrappedViewedYear >= year;

        public void MarkWrappedViewed(int year)
        {
            var now = clock();

            if (WrappedViewed(year) && (WrappedFrozenAt(year) != null || now.Year != year))
                return;

            store.WrappedViewedYear = year;

            if (now.Year == year)
            {
                // Today as it stands now: the recap won't take in anything played after this
                store.WrappedFrozenOn = Key(now);
                store.WrappedFrozenDay = store.Days.TryGetValue(store.WrappedFrozenOn, out var today)
                    ? JsonSerializer.Deserialize<Day>(JsonSerializer.Serialize(today))
                    : new Day();
            }

            dirty = true;
            Save();
        }

        /// <summary>The day this year's year in music was first opened, the last day it counts; null before.</summary>
        public DateTime? WrappedFrozenAt(int year) =>
            FromKey(store.WrappedFrozenOn) is DateTime day && day.Year == year ? day : null;

        /// <summary>
        /// Whether the year in music is ready to show by itself: from 5 December, once a year, and only
        /// with a real year to look back on (an hour of music at least).
        /// </summary>
        public bool WrappedDue(DateTime now) =>
            now.Month == 12 && now.Day >= 5 && !WrappedShown(now.Year) &&
            Period(new DateTime(now.Year, 1, 1), now.Date).Total >= TimeSpan.FromHours(1);

        /// <summary>"2 h 14 min", "45 min", "under a minute".</summary>
        public static string Duration(TimeSpan time) =>
            time.TotalMinutes < 1 ? "under a minute"
            : time.TotalHours < 1 ? $"{(int)time.TotalMinutes} min"
            : time.Minutes == 0 ? $"{(int)time.TotalHours} h"
            : $"{(int)time.TotalHours} h {time.Minutes} min";

        /// <summary>"2 h 14 min", "45 min", "0 min": the same, where space is short.</summary>
        public static string ShortDuration(TimeSpan time) =>
            time.TotalHours < 1 ? $"{(int)time.TotalMinutes} min" : Duration(time);

        /// <summary>"2 h 14 min today · Arctic Monkeys", for where there's little room; null with nothing played yet.</summary>
        public static string? DescribeShort(DaySummary today)
        {
            if (today.Total.TotalMinutes < 1)
                return null;

            string text = $"{Duration(today.Total)} today";
            return today.TopArtist == null ? text : $"{text} · {today.TopArtist}";
        }

        /// <summary>"Today: 2 h 14 min of music · mostly Arctic Monkeys", or null with nothing played yet.</summary>
        public static string? Describe(DaySummary today)
        {
            if (today.Total.TotalMinutes < 1)
                return null;

            string text = $"Today: {Duration(today.Total)} of music";
            return today.TopArtist == null ? text : $"{text} · mostly {today.TopArtist}";
        }

        public void Save()
        {
            if (!dirty)
                return;

            // Nothing is dropped, ever: only you take things out (Forget, ClearAll)

            // Changed on disk since it was read or written (restored from a backup, say): that is read
            // in, not saved over
            if (ChangedOnDisk())
            {
                Log.Info("listening.json was changed outside Islet; taking it in rather than saving over it");
                TakeInChangedFile();
                lastWritten = null;
            }

            TakeSnapshot();

            try
            {
                // The months first, so listening.json never speaks of days that aren't written yet
                foreach (var month in dirtyMonths.ToList())
                {
                    // Whatever is already on disk is kept: a day missing from memory, or counted higher
                    // there, can't be written over with less (unless you took something out yourself)
                    if (!trimmedMonths.Contains(month))
                        TakeInFromDisk(month);

                    var days = store.Days
                        .Where(d => d.Key.StartsWith(month, StringComparison.Ordinal))
                        .ToDictionary(d => d.Key, d => d.Value);

                    SafeFile.WriteAllText(MonthPath(month), JsonSerializer.Serialize(days));
                    dirtyMonths.Remove(month);
                    trimmedMonths.Remove(month);
                }

                // Most minutes only the day counts (in the month files) change: the rest isn't rewritten unchanged
                string json = JsonSerializer.Serialize(store);

                if (json != lastWritten || !File.Exists(path))
                {
                    SafeFile.WriteAllText(path, json);
                    lastWritten = json;
                }

                NoteOnDisk();
                dirty = false;
                lastSaved = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                Log.Error("Saving listening stats failed", ex);
            }

        }

        // listening.json changed by something else (a backup put back, say): combined with what's in memory,
        // never in place of it, so nothing counted since the last save is lost
        void TakeInChangedFile()
        {
            var disk = SafeFile.Read(path, text => JsonSerializer.Deserialize<Store>(text), "listening stats");
            NoteOnDisk();

            if (disk == null)
                return;

            static string Earlier(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? a : b;

            foreach (var (song, known) in disk.Songs)
                store.Songs.TryAdd(song, known);

            foreach (var (artist, genre) in disk.ArtistGenres)
                if (genre.Length > 0 || !store.ArtistGenres.ContainsKey(artist))
                    store.ArtistGenres[artist] = genre;

            foreach (var (song, genre) in disk.SongGenres)
                if (genre.Length > 0 || !store.SongGenres.ContainsKey(song))
                    store.SongGenres[song] = genre;

            if (disk.WrappedShownYear > store.WrappedShownYear || store.WrappedShownYear == null)
                store.WrappedShownYear = disk.WrappedShownYear;

            if (disk.WrappedViewedYear > store.WrappedViewedYear || store.WrappedViewedYear == null)
                store.WrappedViewedYear = disk.WrappedViewedYear;

            if (string.CompareOrdinal(disk.WrappedFrozenOn, store.WrappedFrozenOn) > 0)
                (store.WrappedFrozenOn, store.WrappedFrozenDay) = (disk.WrappedFrozenOn, disk.WrappedFrozenDay);

            foreach (var (song, day) in disk.FirstHeard)
                store.FirstHeard[song] = store.FirstHeard.TryGetValue(song, out var had) ? Earlier(had, day) : day;

            foreach (var (artist, day) in disk.FirstHeardArtists)
                store.FirstHeardArtists[artist] = store.FirstHeardArtists.TryGetValue(artist, out var had) ? Earlier(had, day) : day;

            if (disk.CountingSince != null)
                store.CountingSince = store.CountingSince == null ? disk.CountingSince : Earlier(store.CountingSince, disk.CountingSince);

            // Days in the old single-file form (a backup from before the month files)
            if (disk.OldDays is { Count: > 0 } old)
            {
                foreach (var (key, day) in old)
                {
                    if (store.Days.TryGetValue(key, out var counted))
                        Merge(counted, day);
                    else
                        store.Days[key] = day;

                    dirtyMonths.Add(MonthOf(key));
                }

                string first = old.Keys.Min(StringComparer.Ordinal)!;
                store.CountingSince = store.CountingSince == null ? first : Earlier(store.CountingSince, first);
                Log.Info($"Took in {old.Count} days from the changed listening.json");
            }
        }

        // The month's file as it is on disk, combined into what's in memory before it's written over
        void TakeInFromDisk(string month)
        {
            string file = MonthPath(month);

            if (!File.Exists(file))
                return;

            var onDisk = SafeFile.Read(file, text => JsonSerializer.Deserialize<Dictionary<string, Day>>(text),
                "listening stats for " + month);

            if (onDisk == null)
                return;

            foreach (var (key, day) in onDisk)
            {
                if (store.Days.TryGetValue(key, out var inMemory))
                {
                    if (day.Seconds > inMemory.Seconds + 1)
                        Log.Info($"Kept the listening on disk for {key}: more was counted there than here");

                    Merge(inMemory, day);
                }
                else
                {
                    store.Days[key] = day;
                    Log.Info($"Kept {key} from disk: it wasn't in memory");
                }
            }
        }

        // Once a day, before the first save: a copy of everything, in listening\snapshots\<day>. The
        // last 30 are kept, so anything that goes wrong can be put back from the day before.
        void TakeSnapshot()
        {
            string today = Key(clock());

            if (snapshotDay == today)
                return;

            snapshotDay = today;

            try
            {
                string folder = Path.Combine(monthFolder, "snapshots", today);

                if (Directory.Exists(folder) || !File.Exists(path))
                    return;

                Directory.CreateDirectory(folder);
                File.Copy(path, Path.Combine(folder, "listening.json"));

                foreach (var file in Directory.GetFiles(monthFolder, "????-??.json"))
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));

                // Only the snapshots themselves are ever tidied away, never the stats
                foreach (var old in Directory.GetDirectories(Path.Combine(monthFolder, "snapshots"))
                             .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
                             .Skip(SnapshotsKept))
                    Directory.Delete(old, recursive: true);
            }
            catch (Exception ex)
            {
                Log.Error("Taking the daily snapshot of the listening stats failed", ex);
            }
        }

        // listening.json as last read or written, to notice it being changed by something else
        DateTime onDiskTime;
        long onDiskLength = -1;

        void NoteOnDisk()
        {
            try
            {
                var info = new FileInfo(path);
                (onDiskTime, onDiskLength) = info.Exists ? (info.LastWriteTimeUtc, info.Length) : (default, -1);
            }
            catch
            {
            }
        }

        bool ChangedOnDisk()
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists && (info.LastWriteTimeUtc != onDiskTime || info.Length != onDiskLength);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Two copies of the same day (one on disk and one in memory, or a restored backup and what was
        /// counted since) made one, keeping the higher count of everything. Counts only ever grow, so
        /// the higher one is the more complete; and taking in the same copy twice changes nothing,
        /// where adding them would count the day double. Songs only one copy has are all kept, so two
        /// different parts of a day (a morning restored, an evening counted) still add up.
        /// </summary>
        static void Merge(Day into, Day from)
        {
            static void Higher<T>(Dictionary<string, T> a, Dictionary<string, T> b) where T : IComparable<T>
            {
                foreach (var (key, value) in b)
                    if (!a.TryGetValue(key, out var had) || value.CompareTo(had) > 0)
                        a[key] = value;
            }

            Higher(into.Artists, from.Artists);
            Higher(into.Songs, from.Songs);
            Higher(into.Albums, from.Albums);
            Higher(into.Sources, from.Sources);
            Higher(into.Plays, from.Plays);
            Higher(into.Skips, from.Skips);
            Higher(into.Streaks, from.Streaks);

            // The day's time: the higher of the two, or what its songs now add up to, if that's more
            into.Seconds = Math.Max(Math.Max(into.Seconds, from.Seconds), into.Songs.Values.Sum());

            if (from.LongestSession > into.LongestSession)
            {
                into.LongestSession = from.LongestSession;
                into.LongestSessionStart = from.LongestSessionStart;
            }

            if (from.Hours != null)
            {
                into.Hours ??= new double[from.Hours.Length];

                for (int h = 0; h < Math.Min(into.Hours.Length, from.Hours.Length); h++)
                    into.Hours[h] = Math.Max(into.Hours[h], from.Hours[h]);
            }
        }

        void Load()
        {
            store = SafeFile.Read(path, text => JsonSerializer.Deserialize<Store>(text), "listening stats") ?? new Store();
            NoteOnDisk();

            // Every month's days
            if (Directory.Exists(monthFolder))
            {
                foreach (var file in Directory.GetFiles(monthFolder, "????-??.json").Order(StringComparer.Ordinal))
                {
                    var days = SafeFile.Read(file, text => JsonSerializer.Deserialize<Dictionary<string, Day>>(text),
                        "listening stats for " + Path.GetFileNameWithoutExtension(file));

                    if (days == null)
                        continue;

                    foreach (var (key, day) in days)
                        store.Days[key] = day;
                }
            }

            // From before the month files: the days move out of listening.json into them
            if (store.OldDays is { Count: > 0 } old)
            {
                // A day already in the months: the two copies made one, never counted twice
                foreach (var (key, day) in old)
                {
                    if (store.Days.TryGetValue(key, out var counted))
                        Merge(counted, day);
                    else
                        store.Days[key] = day;

                    dirtyMonths.Add(MonthOf(key));
                }

                // Counting began when the older copy says it did
                string? first = old.Keys.Min(StringComparer.Ordinal);

                if (first != null && (store.CountingSince == null || string.CompareOrdinal(first, store.CountingSince) < 0))
                    store.CountingSince = first;

                Log.Info($"Moved {old.Count} days of listening stats into monthly files");
                dirty = true;
            }

            store.OldDays = null;

            // Stats from before first-heard dates were kept: what's there was heard on those days
            if (store.CountingSince == null && store.Days.Count > 0)
            {
                foreach (var (key, day) in store.Days.OrderBy(d => d.Key, StringComparer.Ordinal))
                {
                    foreach (var song in day.Songs.Keys)
                        store.FirstHeard.TryAdd(song, key);

                    foreach (var artist in day.Artists.Keys)
                        store.FirstHeardArtists.TryAdd(artist, key);
                }

                store.CountingSince = store.Days.Keys.Min(StringComparer.Ordinal);
            }
        }
    }
}
