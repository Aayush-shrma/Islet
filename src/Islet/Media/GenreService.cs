using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Islet
{
    /// <summary>
    /// Genres from Apple's iTunes catalog, for the listening stats: each song's own genre where the
    /// catalog has the song ("Rock", "Alternative", "Hip-Hop/Rap"…), else its artist's main genre.
    /// Only the song's and artist's names are sent.
    /// </summary>
    public static class GenreService
    {
        static readonly HttpClient http = CreateClient();

        static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"Islet/{UpdateService.CurrentVersion}");
            return client;
        }

        /// <summary>
        /// The artist's genre. Answered false when the catalog couldn't be asked (offline, say), so
        /// it's asked again later; answered with a null genre when the catalog doesn't know the artist.
        /// </summary>
        public static async Task<(bool Answered, string? Genre)> ForArtistAsync(string artist)
        {
            if (string.IsNullOrWhiteSpace(artist))
                return (true, null);

            try
            {
                string url = "https://itunes.apple.com/search?media=music&entity=musicArtist&limit=5&term=" +
                             Uri.EscapeDataString(artist.Trim());

                using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
                return (true, Pick(doc.RootElement, artist));
            }
            catch
            {
                return (false, null);
            }
        }

        /// <summary>
        /// The song's own genre. Answered false when the catalog couldn't be asked; a null genre when
        /// it doesn't have the song (then the artist's genre stands in).
        /// </summary>
        public static async Task<(bool Answered, string? Genre)> ForSongAsync(string title, string artist)
        {
            if (string.IsNullOrWhiteSpace(title))
                return (true, null);

            try
            {
                string url = "https://itunes.apple.com/search?media=music&entity=song&limit=10&term=" +
                             Uri.EscapeDataString($"{artist} {Plain(title)}".Trim());

                using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
                return (true, PickSong(doc.RootElement, title, artist));
            }
            catch
            {
                return (false, null);
            }
        }

        /// <summary>The genre of the result that is this song by this artist; null with none.</summary>
        internal static string? PickSong(JsonElement root, string title, string artist)
        {
            if (!root.TryGetProperty("results", out var results))
                return null;

            string wantedTitle = Normalize(Plain(title));
            string wantedArtist = Normalize(artist);

            foreach (var result in results.EnumerateArray())
            {
                if (!result.TryGetProperty("trackName", out var track) ||
                    !result.TryGetProperty("artistName", out var name) ||
                    !result.TryGetProperty("primaryGenreName", out var genre))
                    continue;

                string foundTitle = Normalize(Plain(track.GetString() ?? ""));
                string foundArtist = Normalize(name.GetString() ?? "");

                bool sameArtist = foundArtist == wantedArtist ||
                                  (wantedArtist.Length > 0 && foundArtist.Contains(wantedArtist, StringComparison.Ordinal));

                if (sameArtist && foundTitle == wantedTitle && genre.GetString() is { Length: > 0 } found)
                    return found;
            }

            return null;
        }

        // A title without what versions add: "Song - Remastered 2011", "Song (Live)", "Song [feat. X]"
        internal static string Plain(string title)
        {
            int cut = title.Length;

            foreach (var mark in new[] { " - ", " – ", " (", " [" })
            {
                int at = title.IndexOf(mark, StringComparison.Ordinal);

                if (at > 0 && at < cut)
                    cut = at;
            }

            return title[..cut].Trim();
        }

        /// <summary>The genre of the result that is this artist, by name; null with none.</summary>
        internal static string? Pick(JsonElement root, string artist)
        {
            if (!root.TryGetProperty("results", out var results))
                return null;

            string wanted = Normalize(artist);

            foreach (var result in results.EnumerateArray())
            {
                if (!result.TryGetProperty("artistName", out var name) ||
                    !result.TryGetProperty("primaryGenreName", out var genre))
                    continue;

                if (Normalize(name.GetString() ?? "") == wanted && genre.GetString() is { Length: > 0 } found)
                    return found;
            }

            return null;
        }

        // "The Strokes", "the strokes" and "Strokes" alike; accents and punctuation aside
        internal static string Normalize(string name)
        {
            var text = name.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var plain = new StringBuilder(text.Length);

            foreach (char c in text)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                    continue;

                if (char.IsLetterOrDigit(c) || c == ' ')
                    plain.Append(c);
                else if (c == '&')
                    plain.Append(" and ");
            }

            string result = string.Join(' ', plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return result.StartsWith("the ", StringComparison.Ordinal) ? result[4..] : result;
        }
    }
}
