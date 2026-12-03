using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Threading;

namespace Islet
{
    /// <summary>
    /// Short previews of songs from Apple's iTunes catalog (the half minute Apple picks, usually
    /// the hook or chorus), for the year in music. Only the song's and artist's names are sent.
    /// </summary>
    public static class SongPreviews
    {
        static readonly HttpClient http = CreateClient();

        static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"Islet/{UpdateService.CurrentVersion}");
            return client;
        }

        /// <summary>The preview of this song by this artist; with no title, the artist's best-known song. Null when there's none.</summary>
        public static async Task<Uri?> FindAsync(string? title, string artist)
        {
            if (string.IsNullOrWhiteSpace(artist) && string.IsNullOrWhiteSpace(title))
                return null;

            try
            {
                string term = string.IsNullOrWhiteSpace(title) ? artist : $"{artist} {GenreService.Plain(title)}";
                string url = "https://itunes.apple.com/search?media=music&entity=song&limit=15&term=" +
                             Uri.EscapeDataString(term.Trim());

                using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
                return Pick(doc.RootElement, title, artist);
            }
            catch
            {
                return null;
            }
        }

        static string Folder => Path.Combine(Path.GetTempPath(), "Islet", "Previews");

        /// <summary>
        /// The preview of this song, saved to a file to play from (WPF's player won't stream from the
        /// web: it fails with "only site-of-origin pack URIs"). Null when there's none.
        /// </summary>
        public static async Task<Uri?> FetchAsync(string? title, string artist)
        {
            if (await FindAsync(title, artist) is not { } web)
                return null;

            try
            {
                Directory.CreateDirectory(Folder);
                string file = Path.Combine(Folder, Convert.ToHexString(
                    System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(web.AbsoluteUri)))[..16] + ".m4a");

                if (!File.Exists(file))
                {
                    var bytes = await http.GetByteArrayAsync(web);
                    await File.WriteAllBytesAsync(file, bytes);
                }

                return new Uri(file);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>The saved previews go, once nothing is playing them.</summary>
        public static void ClearSaved()
        {
            try
            {
                if (Directory.Exists(Folder))
                    Directory.Delete(Folder, recursive: true);
            }
            catch
            {
                // One still open; it goes next time
            }
        }

        /// <summary>
        /// The preview of the result that is this song by this artist: the very title first, then the
        /// song without a version's marks, then a version ("Song (Live)"), then one that starts with
        /// the title; with no title, the artist's first song.
        /// </summary>
        internal static Uri? Pick(JsonElement root, string? title, string artist)
        {
            if (!root.TryGetProperty("results", out var results))
                return null;

            string wantedTitle = title == null ? "" : GenreService.Normalize(GenreService.Plain(title));
            string wantedArtist = GenreService.Normalize(artist);
            string wantedExactly = title == null ? "" : GenreService.Normalize(title);
            Uri? clean = null, version = null, close = null;

            foreach (var result in results.EnumerateArray())
            {
                if (!result.TryGetProperty("trackName", out var track) ||
                    !result.TryGetProperty("artistName", out var name) ||
                    !result.TryGetProperty("previewUrl", out var preview) ||
                    !Uri.TryCreate(preview.GetString(), UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps)
                    continue;

                string foundArtist = GenreService.Normalize(name.GetString() ?? "");
                bool sameArtist = wantedArtist.Length == 0 || foundArtist == wantedArtist ||
                                  (wantedArtist.Length > 0 && foundArtist.Contains(wantedArtist, StringComparison.Ordinal));

                if (!sameArtist)
                    continue;

                if (wantedTitle.Length == 0)
                    return uri;

                string found = track.GetString() ?? "";
                string foundTitle = GenreService.Normalize(GenreService.Plain(found));

                if (GenreService.Normalize(found) == wantedExactly)
                    return uri;

                if (foundTitle == wantedTitle)
                {
                    if (GenreService.Plain(found) == found.Trim())
                        clean ??= uri;
                    else
                        version ??= uri;
                }
                else if (foundTitle.StartsWith(wantedTitle, StringComparison.Ordinal))
                    close ??= uri;
            }

            return clean ?? version ?? close;
        }
    }

    /// <summary>
    /// Plays one preview at a time, fading in and out; a new one cross-fades with the last.
    /// Pausing holds where it is.
    /// </summary>
    public sealed class PreviewPlayer
    {
        const double Loud = 0.7;

        MediaPlayer? current;
        bool paused;

        public void Play(Uri uri)
        {
            FadeOut();

            var player = new MediaPlayer { Volume = 0 };
            player.MediaOpened += (s, e) =>
            {
                if (player != current)
                    return;

                if (!paused)
                    player.Play();

                Fade(player, 0, Loud, 900, close: false);
            };
            player.MediaFailed += (s, e) => player.Close();
            player.Open(uri);
            current = player;
        }

        /// <summary>The one playing fades out and closes.</summary>
        public void FadeOut(int ms = 700)
        {
            if (current is { } player)
            {
                current = null;
                Fade(player, player.Volume, 0, ms, close: true);
            }
        }

        public void Pause(bool on)
        {
            paused = on;

            if (current == null)
                return;

            if (on)
                current.Pause();
            else
                current.Play();
        }

        public void Stop()
        {
            current?.Close();
            current = null;
        }

        static void Fade(MediaPlayer player, double from, double to, int ms, bool close)
        {
            var started = DateTime.Now;
            var ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };

            ticker.Tick += (s, e) =>
            {
                double t = Math.Min(1, (DateTime.Now - started).TotalMilliseconds / ms);
                player.Volume = from + (to - from) * t;

                if (t < 1)
                    return;

                ticker.Stop();

                if (close)
                    player.Close();
            };

            ticker.Start();
        }
    }
}
