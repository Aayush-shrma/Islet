using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Islet
{
    public enum FullscreenRule
    {
        Default,
        Hide,
        Show
    }

    public enum IdleMode
    {
        /// <summary>
        /// A tiny pill with just the time. (Named for what it used to be, a camera notch;
        /// settings are saved by name, so the name stays.)
        /// </summary>
        Notch,
        Hide,
        Clock,
        ClockWeather,
        Circle
    }

    public enum PerformanceMode
    {
        Low,
        Medium,
        High
    }

    /// <summary>How the island writes the date: the usual calendar, or Nepal's Bikram Sambat.</summary>
    public enum NepaliDateStyle
    {
        Off,

        /// <summary>"Kartik 29".</summary>
        Latin,

        /// <summary>"कात्तिक २९".</summary>
        Devanagari
    }

    /// <summary>Which edge of the screen the island sits on.</summary>
    public enum IslandEdge
    {
        Top,
        Bottom,

        /// <summary>In the taskbar's own strip, moving with it; at the bottom edge when the taskbar isn't along the bottom.</summary>
        Taskbar
    }

    public enum MusicLook
    {
        Pill,
        Disc,
        Small,

        /// <summary>A tiny pill: a round cover and three thin bars.</summary>
        Tiny,

        /// <summary>A slim line at the top of the screen that fills as the song plays.</summary>
        Line
    }

    public enum IslandTheme
    {
        Midnight,
        Graphite,
        AlbumTint,
        Translucent,

        /// <summary>Frosted glass: see-through, with a faint tint from the cover and a lit top edge.</summary>
        Glass
    }

    public enum IslandSize
    {
        Small,
        Default,
        Large
    }

    public enum ScrollTarget
    {
        // Named "Spotify" for settings-file compatibility; means "the player shown on the island"
        Spotify,
        System
    }

    public sealed class FullscreenApp
    {
        public string ProcessName { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public FullscreenRule Rule { get; set; } = FullscreenRule.Default;
    }

    public sealed class AppSettings
    {
        // Full-screen behaviour
        public bool HideInFullscreen { get; set; } = true;
        public List<FullscreenApp> FullscreenApps { get; set; } = new();

        // General
        public bool AutoUpdate { get; set; } = true;

        /// <summary>An update that's found installs itself at a quiet moment and Islet restarts, with no click.</summary>
        public bool AutoInstallUpdates { get; set; } = true;
        public string SettingsPalette { get; set; } = "Graphite";

        // Appearance
        public IslandTheme Theme { get; set; } = IslandTheme.Midnight;
        public IslandSize Size { get; set; } = IslandSize.Default;
        // Where along the top it sits, as a share of the screen's width (0.5 is the middle)
        public double IslandX { get; set; } = 0.5;

        /// <summary>The island's date in Nepal's calendar (Bikram Sambat), in English letters or Nepali.</summary>
        public NepaliDateStyle NepaliDate { get; set; }

        /// <summary>The top of the screen, or the bottom, just above the taskbar, growing upwards.</summary>
        public IslandEdge IslandEdge { get; set; } = IslandEdge.Top;
        public MusicLook MusicLook { get; set; } = MusicLook.Pill;
        public PerformanceMode Performance { get; set; } = PerformanceMode.Medium;
        public bool ShowLyrics { get; set; } = true;
        public bool FindVideoArt { get; set; } = true;

        // Chat notifications
        public bool NotifyDiscord { get; set; } = true;
        public bool NotifyWhatsApp { get; set; } = true;
        public bool NotifyMessenger { get; set; } = true;

        /// <summary>Notifications drop out of the island; off, a yellow dot beside it says some arrived.</summary>
        public bool ShowNotifications { get; set; } = true;

        /// <summary>Every other app's notifications too, not only the chat apps'.</summary>
        public bool NotifyOtherApps { get; set; } = true;

        /// <summary>Clears each notification from Windows once the island has it, so Windows' own pop-up goes.</summary>
        public bool HideWindowsPopups { get; set; }
        public bool NotifyShowMessage { get; set; } = true;

        // Music sources the island follows
        public bool SourceSpotify { get; set; } = true;
        public bool SourceAppleMusic { get; set; } = true;
        public bool SourceBrowsers { get; set; } = true;

        /// <summary>YouTube Music in the browser: everything it plays is music. On its own switch, apart from other sites.</summary>
        public bool SourceYouTubeMusic { get; set; } = true;

        /// <summary>Songs on YouTube (music videos, lyric videos, audio uploads); its other videos never show.</summary>
        public bool SourceYouTube { get; set; } = true;

        /// <summary>Videos in the browser (YouTube, Instagram, X…), not just music from the web.</summary>
        public bool ShowWebVideos { get; set; }

        /// <summary>YouTube music videos, lyric videos and audio uploads shown and counted as the songs they are.</summary>
        public bool MusicVideosAsSongs { get; set; } = true;

        /// <summary>
        /// Covers and song checks looked up online (Deezer, iTunes): covers for music videos and
        /// for songs sent without one, music videos confirmed as songs, the stats' missing covers.
        /// Off, nothing of these leaves the PC.
        /// </summary>
        public bool LookUpOnline { get; set; } = true;

        /// <summary>The version last opened, to say what's new once after an update.</summary>
        public string? LastSeenVersion { get; set; }

        /// <summary>Look up covers the listening stats are missing, on Apple's iTunes catalog.</summary>
        public bool FindStatsCovers { get; set; } = true;
        public bool SourceOtherApps { get; set; }

        // Idle / ambient
        public IdleMode IdleMode { get; set; } = IdleMode.Notch;
        public int IdleDelaySeconds { get; set; } = 15;
        public string WeatherCity { get; set; } = "";
        public double? WeatherLatitude { get; set; }
        public double? WeatherLongitude { get; set; }
        public bool UseFahrenheit { get; set; }
        public bool Use24HourClock { get; set; }

        // Interaction
        public bool ScrollVolumeEnabled { get; set; } = true;
        public bool ShowSystemStatus { get; set; } = true;

        /// <summary>Bluetooth headphones', mice's and keyboards' charge: on connecting, when low, and in the menu.</summary>
        public bool ShowDeviceBattery { get; set; } = true;
        public bool ReplaceVolumePopup { get; set; } = true;
        public ScrollTarget ScrollTarget { get; set; } = ScrollTarget.Spotify;
        public bool RealAudioVisualizer { get; set; } = true;
        public bool TimerSound { get; set; } = true;
        public bool ShowPrivacyDots { get; set; } = true;
        public bool ShelfEnabled { get; set; } = true;
        public bool ShowColorPalette { get; set; } = true;
        public bool FollowDoNotDisturb { get; set; } = true;
        public bool CatchScreenshots { get; set; } = true;
        public bool FindFileLocks { get; set; } = true;
        public bool DailyMusicSummary { get; set; } = true;

        /// <summary>Keep a history of text you copy, to find and copy again later.</summary>
        public bool ClipboardHistoryEnabled { get; set; } = true;

        /// <summary>Hours an unpinned clipboard entry is kept before it's deleted (168 is a week).</summary>
        public int ClipboardRetentionHours { get; set; } = 168;

        /// <summary>Minutes away before the album art screensaver; 0 turns it off.</summary>
        /// <summary>While you're away and music plays, the cover and lyrics fill the screen.</summary>
        public bool ScreensaverEnabled { get; set; } = true;

        /// <summary>Minutes away before the screensaver comes.</summary>
        public int ScreensaverMinutes { get; set; } = 5;

        // Spotify Web API
        public string SpotifyClientId { get; set; } = "";
        public string? SpotifyRefreshToken { get; set; }

        /// <summary>
        /// Where settings, stats and the log live: %APPDATA%\Islet, unless ISLET_DATA names
        /// another folder (the tests use their own, so they never touch the real one).
        /// </summary>
        [JsonIgnore]
        public static string Folder =>
            Environment.GetEnvironmentVariable("ISLET_DATA") is string other && other.Length > 0
                ? other
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Islet");

        static string FilePath => Path.Combine(Folder, "settings.json");

        static readonly JsonSerializerOptions options = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static AppSettings Current { get; private set; } = Load();

        public static event Action? Changed;

        static AppSettings Load()
        {
            try
            {
                var loaded = SafeFile.Read(FilePath, text => JsonSerializer.Deserialize<AppSettings>(text, options), "settings");

                if (loaded != null)
                {
                    // Once 0 minutes meant off; now that's its own switch
                    if (loaded.ScreensaverMinutes <= 0)
                    {
                        loaded.ScreensaverEnabled = false;
                        loaded.ScreensaverMinutes = 5;
                    }

                    return loaded;
                }
            }
            catch
            {
            }

            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                SafeFile.WriteAllText(FilePath, JsonSerializer.Serialize(this, options));
            }
            catch
            {
            }

            Changed?.Invoke();
        }

        public FullscreenApp? FindApp(string processName) =>
            FullscreenApps.Find(a => string.Equals(
                a.ProcessName, processName, StringComparison.OrdinalIgnoreCase));

        // Records an app the first time it is seen full-screen so it shows up in Settings
        public FullscreenApp RememberApp(string processName, string displayName)
        {
            var app = FindApp(processName);

            if (app != null)
                return app;

            app = new FullscreenApp
            {
                ProcessName = processName,
                DisplayName = displayName
            };

            FullscreenApps.Add(app);
            Save();
            return app;
        }

        public bool ShouldHideFor(string processName)
        {
            var rule = FindApp(processName)?.Rule ?? FullscreenRule.Default;

            return rule switch
            {
                FullscreenRule.Hide => true,
                FullscreenRule.Show => false,
                _ => HideInFullscreen
            };
        }
    }
}
