using System.Windows;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Islet
{
    public partial class MainWindow
    {
        readonly ListeningStats listening = new(AppSettings.Folder);

        /// <summary>What has played today and yesterday, for the Listening page in Settings.</summary>
        public ListeningStats Listening => listening;
        DateTime lastCounted = DateTime.Now;
        AlbumScreensaver? screensaver;

        // When the day's summary drops out of the island
        const int SummaryHour = 21;
        static readonly TimeSpan SummaryAtLeast = TimeSpan.FromMinutes(10);
        static readonly Color SummaryBadge = Color.FromRgb(0x1D, 0xB9, 0x54);

        void SetUpListening()
        {
            Closed += (s, e) =>
            {
                listening.Save();
                screensaver?.Dismiss();
            };

            // Shutting down or restarting Windows ends Islet without it closing, so the stats are
            // saved the moment Windows says it's going
            Application.Current.SessionEnding += (s, e) => listening.Save();
            Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => Dispatcher.Invoke(listening.Save);
        }

        // Called every second from the clock
        void TickListening()
        {
            var now = DateTime.Now;
            double gap = (now - lastCounted).TotalSeconds;
            lastCounted = now;

            // A long gap means the PC was asleep, not that music played all that time.
            // Only songs count: not videos, clips or other media.
            if (track != null && playing && gap > 0 && gap < 5 && ListeningStats.Counts(track))
                listening.Add(now, track.Artist, track.Title, TimeSpan.FromSeconds(gap), track.Album, EffectiveArt(track, trackKey),
                    track.Site ?? track.SourceName, track.PositionAt(DateTimeOffset.Now));

            AmbientCaption.Text = (Settings.DailyMusicSummary ? ListeningStats.DescribeShort(listening.For(now)) : null)
                ?? "Nothing playing";

            ShowEveningSummary(now);
            ShowYearInMusicWhenDue(now);
            LookUpGenres(now);
            StartScreensaverIfAway();
        }

        // The cover for the full-screen player: the player's own at full size, as the island's copy is
        // small and would show blurry that large
        BitmapSource? ScreensaverArt(TrackInfo shown)
        {
            var art = EffectiveArt(shown, trackKey) ?? shown.Artwork;
            return art != null && ReferenceEquals(art, shown.Artwork) ? media.SharpArtwork(1024) ?? art : art;
        }

        // ================= The year in music =================

        DateTime yearCheckedAt = DateTime.MinValue;
        WrappedWindow? wrapped;

        // From 5 December, once a year: the year in music opens by itself, the first time you're at the
        // PC and not in a full-screen app; after that it's in the settings, under Listening
        void ShowYearInMusicWhenDue(DateTime now)
        {
            // Working out a year's stats isn't free: looked at once an hour
            if (now - yearCheckedAt < TimeSpan.FromHours(1))
                return;

            yearCheckedAt = now;

            if (!listening.WrappedDue(now))
                return;

            // Due, but you're away or in a game or film: tried again in five minutes
            if (AlbumScreensaver.IdleFor() > TimeSpan.FromMinutes(2) ||
                (fullscreen.ProcessName != null && Settings.ShouldHideFor(fullscreen.ProcessName)))
            {
                yearCheckedAt = now - TimeSpan.FromMinutes(55);
                return;
            }

            listening.MarkWrappedShown(now.Year);
            OpenYearInMusic(now.Year);
            Log.Info($"The {now.Year} year in music opened by itself");
        }

        /// <summary>The year in music, as a slideshow: the year so far, or a past year whole.</summary>
        public void OpenYearInMusic(int year)
        {
            if (wrapped != null)
            {
                wrapped.Activate();
                return;
            }

            try
            {
                var summary = YearInMusic.From(listening, year, DateTime.Today);
                // Previews of the top songs play as they're shown, with lookups allowed; what was
                // playing pauses for them, and goes on when the year in music closes
                wrapped = new WrappedWindow(summary, file => CoverImage(file),
                    sound: Settings.LookUpOnline,
                    pauseMusic: media.PauseIfPlayingAsync,
                    resumeMusic: media.ResumeAsync);
                wrapped.Closed += (s, e) => wrapped = null;
                wrapped.Show();
                listening.MarkWrappedViewed(year);
                Log.Info($"Year in music opened for {year}");
            }
            catch (Exception ex)
            {
                Log.Error("Opening the year in music failed", ex);
                wrapped = null;
            }
        }

        // ================= Genres =================

        // Each song's genre, from Apple's catalog, a few at a time in the background, the most played
        // first; an artist's only when the catalog doesn't have its song. Only with lookups allowed.
        DateTime nextGenreLook = DateTime.Now.AddMinutes(2);
        bool lookingUpGenres;

        async void LookUpGenres(DateTime now)
        {
            if (lookingUpGenres || now < nextGenreLook || !Settings.LookUpOnline)
                return;

            lookingUpGenres = true;
            nextGenreLook = now.AddMinutes(5);

            try
            {
                foreach (var (title, artist) in listening.SongsWithoutGenre(12))
                {
                    var (answered, genre) = await GenreService.ForSongAsync(title, artist);

                    // Offline, or the catalog busy: tried again in a while
                    if (!answered)
                    {
                        nextGenreLook = DateTime.Now.AddMinutes(30);
                        break;
                    }

                    listening.SetSongGenre(title, artist, genre);

                    if (genre == null && listening.NeedsArtistGenre(artist))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(4));
                        var (known, theirs) = await GenreService.ForArtistAsync(artist);

                        if (known)
                            listening.SetGenre(artist, theirs);
                    }

                    // Gently: a few seconds apart, so the catalog isn't asked too often
                    await Task.Delay(TimeSpan.FromSeconds(4));
                }

                listening.Save();
            }
            catch (Exception ex)
            {
                Log.Error("Looking up genres failed", ex);
            }
            finally
            {
                lookingUpGenres = false;
            }
        }

        // Once a day, in the evening, if there was enough music to talk about
        void ShowEveningSummary(DateTime now)
        {
            if (!Settings.DailyMusicSummary || now.Hour < SummaryHour || listening.SummaryShown(now))
                return;

            var today = listening.For(now);

            if (today.Total < SummaryAtLeast)
                return;

            // Not over a game; it'll come once that's closed
            if (fullscreen.ProcessName != null && Settings.ShouldHideFor(fullscreen.ProcessName))
                return;

            listening.MarkSummaryShown(now);

            // On Sundays, the whole week instead of the day
            bool week = now.DayOfWeek == DayOfWeek.Sunday;
            var period = week ? listening.Period(now.AddDays(1 - 7), now) : listening.Period(now, now);
            var song = period.Songs.FirstOrDefault();
            var artist = period.Artists.FirstOrDefault();
            var detail = new List<string>();

            if (artist != null)
                detail.Add($"Mostly {artist.Name}");

            if (song != null)
                detail.Add($"top song: {song.Name}");

            Enqueue(new NotifyItem(
                week ? "Your week in music" : "Your day in music",
                $"{ListeningStats.Duration(period.Total)} of music {(week ? "this week" : "today")}",
                detail.Count > 0 ? string.Join(" · ", detail) : "Thanks for the company",
                CoverImage(song?.Cover),
                SummaryBadge,
                0xE8D6,
                () => OpenSettings("Listening")));
        }

        static System.Windows.Media.Imaging.BitmapImage? CoverImage(string? file)
        {
            if (file == null)
                return null;

            try
            {
                var image = new System.Windows.Media.Imaging.BitmapImage();
                image.BeginInit();
                image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(file);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch
            {
                return null;
            }
        }

        // ================= Screensaver =================

        void StartScreensaverIfAway()
        {
            if (!Settings.ScreensaverEnabled || screensaver != null || track == null || !playing)
                return;

            if (AlbumScreensaver.IdleFor() < TimeSpan.FromMinutes(Math.Max(1, Settings.ScreensaverMinutes)))
                return;

            if (!ScreensaverMayShow())
                return;

            // Not over a video you're watching in the browser in front of you
            if (track.Source == MediaSource.Browser &&
                string.Equals(ForegroundProcessName(), track.ProcessName, StringComparison.OrdinalIgnoreCase))
                return;

            ShowScreensaver();
        }

        // Sitting still on a call, or watching a video or a game, isn't being away
        bool ScreensaverMayShow()
        {
            if (privacy.Current.Any)
                return false;

            if (fullscreen.ProcessName != null)
                return false;

            // Video players, browsers showing a video and call apps all ask for the screen to be kept on
            return !DisplayRequest.IsHeld();
        }

        // The song full screen, with its controls: the screensaver's view, to be used
        void FullScreen_Click(object sender, RoutedEventArgs e) => ShowScreensaver(byHand: true, player: true);

        /// <summary>Starts the screensaver, whether or not you've been away; or, as the player, the song full screen.</summary>
        void ShowScreensaver(bool byHand = false, bool player = false)
        {
            // Low keeps to the island itself: no full-screen player or screensaver
            if (screensaver != null || track == null || Settings.Performance == PerformanceMode.Low)
                return;

            // Opened from the card: the card closes behind it
            if (player)
            {
                hovering = false;

                if (openedFromTaskbar)
                    CloseFromTaskbar(stillOpen: false);

                UpdateSurface();
            }

            try
            {
                // The island's shape on screen: the screensaver grows out of it
                double w = Math.Max(1, width.Value), h = Math.Max(1, height.Value);
                var island = new Rect(Left + islandLeft, Top + IslandTopInWindow(h), w, h);

                // The player stays for as long as there's a song: it was asked for, so a call or a
                // game doesn't end it the way it ends the screensaver
                screensaver = new AlbumScreensaver(
                    () => track == null || (!player && (privacy.Current.Any || fullscreen.ProcessName != null))
                        ? null
                        : new NowPlaying(track, ScreensaverArt(track), lyrics),
                    island,
                    byHand ? TimeSpan.FromSeconds(3) : TimeSpan.Zero,
                    player
                        ? new PlayerControls(
                            () => PlayPause_Click(this, new RoutedEventArgs()),
                            () => Next_Click(this, new RoutedEventArgs()),
                            () => Previous_Click(this, new RoutedEventArgs()),
                            at => _ = SeekToAsync(at))
                        : null);

                // The island stays out of sight until it has gone, then shows what came in meanwhile
                screensaver.Closed += (s, e) =>
                {
                    screensaver = null;
                    SyncHiddenForApp();

                    if (currentNotify == null && notifyQueue.Count > 0)
                        ShowNextNotification();
                };

                screensaver.Show();
                SyncHiddenForApp();
                Log.Info(player ? "Full-screen player opened" : byHand ? "Screensaver opened from the menu" : "Screensaver started");
            }
            catch (Exception ex)
            {
                Log.Error("Starting the screensaver failed", ex);
                screensaver = null;
            }
        }

        static string? ForegroundProcessName()
        {
            try
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
                using var process = Process.GetProcessById((int)pid);
                return process.ProcessName;
            }
            catch
            {
                return null;
            }
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    }
}
