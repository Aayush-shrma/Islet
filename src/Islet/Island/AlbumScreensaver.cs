using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Islet
{
    /// <summary>What's playing, as the screensaver needs it.</summary>
    public sealed record NowPlaying(TrackInfo Track, BitmapSource? Art, IReadOnlyList<LyricsService.Line>? Lyrics);

    /// <summary>What the full-screen player's controls do. Without them it's the screensaver.</summary>
    public sealed record PlayerControls(Action PlayPause, Action Next, Action Previous, Action<TimeSpan> Seek);

    /// <summary>
    /// The island grown into the whole screen while you're away and music plays: the cover large
    /// over a blurred, slowly drifting copy of itself, the song, and its lyrics scrolling gently so
    /// the line being sung sits a little above the middle. Without lyrics, the clock takes their
    /// place. Any key, mouse movement or click brings you back.
    ///
    /// It never takes the keyboard, so a key pressed to wake it doesn't also go somewhere
    /// unexpected; waking is noticed through Windows' own record of the last input.
    /// </summary>
    public sealed class AlbumScreensaver : Window
    {
        const double OpenSeconds = 1.1;
        const double CloseSeconds = 0.4;
        const double SongFadeSeconds = 1.4;

        readonly Func<NowPlaying?> now;
        readonly Point origin;
        readonly double screenWidth;
        readonly double screenHeight;
        readonly double unit;
        uint openedInput = LastInput();
        readonly DateTime openedAt = DateTime.Now;
        readonly TimeSpan grace;
        readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromMilliseconds(250) };

        // The pieces
        readonly Grid stage = new() { Background = Brushes.Black };
        readonly ScaleTransform grow = new(0.92, 0.92);
        readonly Image backdrop = new() { Stretch = Stretch.UniformToFill };
        readonly Image backdropBefore = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
        readonly ScaleTransform drift = new(1.12, 1.12);
        readonly TranslateTransform driftShift = new();
        readonly SolidColorBrush tintBrush = new(Color.FromRgb(24, 18, 48));
        readonly Canvas content = new();
        readonly Canvas facade = new();
        readonly Border coverFrame = new();
        readonly Image cover = new() { Stretch = Stretch.UniformToFill };
        readonly DropShadowEffect coverGlow = new() { BlurRadius = 90, ShadowDepth = 0, Opacity = 0.4, Color = Color.FromRgb(150, 130, 255) };
        readonly TextBlock title = new();
        readonly TextBlock artist = new();
        readonly Border barTrack = new();
        readonly Border barFill = new();
        readonly SolidColorBrush barBrush = new(Colors.White);
        readonly TextBlock elapsed = new();
        readonly TextBlock remaining = new();
        readonly TextBlock paused = new();
        readonly TextBlock clock = new();
        readonly TextBlock bigClock = new();
        readonly TextBlock bigDate = new();
        readonly Canvas port = new() { ClipToBounds = true };
        readonly Canvas lines = new();
        readonly TranslateTransform scrollShift = new();

        // The lyrics as laid out: where each line sits, how tall, and how lit it is now
        readonly List<TextBlock> blocks = new();
        double[] tops = Array.Empty<double>();
        double[] heights = Array.Empty<double>();
        double[] glow = Array.Empty<double>();
        IReadOnlyList<LyricsService.Line>? laidOut;
        bool laidOutOnce;
        int shownFirst = 1;
        int shownLast = 0;
        double scroll;
        double scrollSpeed;
        double scrollTarget;
        double portHeight;
        double portWidth;
        double barWidth;

        // High performance: the line being sung lights up letter by letter, with a soft glow
        bool sweep;
        bool sweeping;
        int sweptLine = -1;
        readonly List<(SolidColorBrush[] Brushes, int[] At, Pop[] Words)> letters = new();

        // A word of the line, which rises and swells a little as it's sung
        sealed record Pop(ScaleTransform Grow, TranslateTransform Lift, int Start, int End);

        // State
        string shownSong = "";
        double progress;
        double songFade;
        double time;
        bool closing;
        bool closed;
        bool settled;
        TimeSpan lastFrame = TimeSpan.Zero;
        Color tint = Color.FromRgb(24, 18, 48);
        Color tintTarget = Color.FromRgb(24, 18, 48);

        public event Action? Dismissed;

        // ================= The full-screen player =================
        //
        // The same view, opened from the island's button to be used rather than looked at: it stays
        // while the mouse moves, has the song's controls, a bar to seek with and lyric lines to click,
        // and goes with its button or Esc. The controls and the pointer fade while the mouse is still.

        readonly PlayerControls? player;
        readonly List<UIElement> chrome = new();
        readonly TextBlock playGlyph = new();
        DateTime lastMove = DateTime.Now;
        bool chromeShown = true;
        bool scrubbing;
        double scrubFraction;
        static readonly TimeSpan ChromeLinger = TimeSpan.FromSeconds(3);

        /// <summary>The full-screen player rather than the screensaver.</summary>
        public bool IsPlayer => player != null;

        /// <param name="now">What's playing; null once it should go away (nothing playing, a call, a game).</param>
        /// <param name="from">Where the island is on screen: the screensaver grows out of it.</param>
        /// <param name="grace">How long input is ignored at first: opened by hand, a nudge of the mouse isn't "back".</param>
        /// <param name="controls">Makes it the full-screen player, with these doing the song's controls.</param>
        public AlbumScreensaver(Func<NowPlaying?> now, Rect from, TimeSpan grace = default, PlayerControls? controls = null)
        {
            this.now = now;
            this.grace = grace;
            player = controls;

            screenWidth = SystemParameters.PrimaryScreenWidth;
            screenHeight = SystemParameters.PrimaryScreenHeight;
            unit = screenHeight / 1080;
            origin = new Point(Math.Clamp((from.X + from.Width / 2) / screenWidth, 0, 1), Math.Clamp((from.Y + from.Height / 2) / screenHeight, 0, 1));

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            // Opaque: a see-through window this size would be copied by the processor every frame.
            // It fades in and out with Windows' own window alpha instead, which the GPU does.
            Background = Brushes.Black;
            ShowInTaskbar = false;

            // The player takes the keyboard (Esc, Space) and shows the pointer; the screensaver does neither
            ShowActivated = player != null;
            Topmost = true;
            Title = player != null ? "Islet full screen" : "Islet screensaver";
            Cursor = player != null ? Cursors.Arrow : Cursors.None;
            Left = 0;
            Top = 0;
            Width = screenWidth;
            Height = screenHeight;

            Build();
            Content = stage;

            // A click lands here rather than in whatever is underneath
            stage.MouseDown += (s, e) =>
            {
                if (player == null && DateTime.Now - openedAt >= grace)
                    Dismiss();
            };

            if (player != null)
            {
                MouseMove += (s, e) => WakeChrome();

                PreviewKeyDown += (s, e) =>
                {
                    if (e.Key == Key.Escape)
                    {
                        e.Handled = true;
                        Dismiss();
                    }
                    else if (e.Key == Key.Space)
                    {
                        e.Handled = true;
                        player.PlayPause();
                        WakeChrome();
                    }
                };
            }

            SourceInitialized += (s, e) =>
            {
                handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                SetAlpha(0);
            };

            tick.Tick += (s, e) => Tick();
            Loaded += (s, e) =>
            {
                Refresh();
                Step(0);
                Hook();
                tick.Start();

                if (player != null)
                    Activate();
            };
            slow.Tick += (s, e) => OnSlowStep();
            Closed += (s, e) =>
            {
                closed = true;
                slow.Stop();
                CompositionTarget.Rendering -= OnFrame;
            };
        }

        // ================= The pieces =================

        void Build()
        {
            double u = unit;

            stage.Width = screenWidth;
            stage.Height = screenHeight;
            stage.RenderTransformOrigin = origin;
            stage.RenderTransform = grow;

            // The backdrop drifts slowly, larger than the screen so its edges never show
            var drifting = new TransformGroup();
            drifting.Children.Add(drift);
            drifting.Children.Add(driftShift);

            foreach (var image in new[] { backdrop, backdropBefore })
            {
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);
                image.RenderTransformOrigin = new Point(0.5, 0.5);
                image.RenderTransform = drifting;
                stage.Children.Add(image);
            }

            // Darkened, tinted with the cover's own colour, and vignetted towards the corners
            stage.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), IsHitTestVisible = false });
            stage.Children.Add(new Border { Background = tintBrush, Opacity = 0.34, IsHitTestVisible = false });
            stage.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new RadialGradientBrush(
                    new GradientStopCollection
                    {
                        new(Color.FromArgb(0, 0, 0, 0), 0.35),
                        new(Color.FromArgb(170, 0, 0, 0), 1)
                    })
                { RadiusX = 0.85, RadiusY = 0.85 }
            });

            content.Width = screenWidth;
            content.Height = screenHeight;
            content.IsHitTestVisible = player != null;
            stage.Children.Add(content);

            // Sizes: the cover and what belongs to it on the left, the lyrics to the right, together centred
            double side = Math.Min(screenHeight * 0.4, screenWidth * 0.24);
            double gap = side * 0.3;
            portWidth = Math.Min(screenWidth * 0.4, 840 * u * 1.15);
            double left = (screenWidth - (side + gap + portWidth)) / 2;
            // The player's controls take a row under the times
            double columnHeight = side + 202 * u + (player != null ? 76 * u : 0);
            double columnTop = (screenHeight - columnHeight) / 2;

            // Cover
            coverFrame.Width = coverFrame.Height = side;
            coverFrame.CornerRadius = new CornerRadius(22 * u);
            coverFrame.Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
            coverFrame.Child = cover;
            coverFrame.Clip = new RectangleGeometry(new Rect(0, 0, side, side), 22 * u, 22 * u);
            RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);

            // Glows in the cover's colour; a plain dark shadow beneath keeps it lifted off the backdrop
            var coverHost = new Border
            {
                Width = side,
                Height = side,
                CornerRadius = new CornerRadius(22 * u),
                Background = Brushes.Black,
                Effect = coverGlow,
                Child = coverFrame
            };
            Canvas.SetLeft(coverHost, left);
            Canvas.SetTop(coverHost, columnTop);
            facade.Children.Add(coverHost);

            // Title and artist under it
            var words = new StackPanel { Width = side };
            Dress(title, side, 32 * u, FontWeights.SemiBold, 1, maxLines: 2);
            Dress(artist, side, 21 * u, FontWeights.Normal, 0.66, maxLines: 1);
            artist.Margin = new Thickness(0, 6 * u, 0, 0);
            words.Children.Add(title);
            words.Children.Add(artist);
            Canvas.SetLeft(words, left);
            Canvas.SetTop(words, columnTop + side + 28 * u);
            facade.Children.Add(words);

            // Drawn once and kept: only the lyrics and the bar move
            facade.CacheMode = new BitmapCache { RenderAtScale = 1 };
            content.Children.Add(facade);

            // Progress at the foot of the column
            barWidth = side;
            double barTop = columnTop + columnHeight - 36 * u - (player != null ? 76 * u : 0);
            barTrack.Width = barWidth;
            barTrack.Height = 5 * u;
            barTrack.CornerRadius = new CornerRadius(3 * u);
            barTrack.Background = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255));
            Canvas.SetLeft(barTrack, left);
            Canvas.SetTop(barTrack, barTop);
            content.Children.Add(barTrack);

            barFill.Height = 5 * u;
            barFill.CornerRadius = new CornerRadius(3 * u);
            barFill.Background = barBrush;
            barFill.Width = 0;
            Canvas.SetLeft(barFill, left);
            Canvas.SetTop(barFill, barTop);
            content.Children.Add(barFill);

            Dress(elapsed, side / 2, 15 * u, FontWeights.Normal, 0.6, maxLines: 1);
            Dress(remaining, side / 2, 15 * u, FontWeights.Normal, 0.6, maxLines: 1);
            remaining.TextAlignment = TextAlignment.Right;
            Dress(paused, side, 14 * u, FontWeights.SemiBold, 0.55, maxLines: 1);
            paused.TextAlignment = TextAlignment.Center;
            Canvas.SetLeft(elapsed, left);
            Canvas.SetTop(elapsed, barTop + 14 * u);
            Canvas.SetLeft(remaining, left + side / 2);
            Canvas.SetTop(remaining, barTop + 14 * u);
            Canvas.SetLeft(paused, left);
            Canvas.SetTop(paused, barTop + 14 * u);
            content.Children.Add(elapsed);
            content.Children.Add(remaining);
            content.Children.Add(paused);

            // The clock, small in the corner (beside the player's way out)
            Dress(clock, 220 * u, 27 * u, FontWeights.Light, 0.8, maxLines: 1);
            clock.TextAlignment = TextAlignment.Right;
            Canvas.SetLeft(clock, screenWidth - 56 * u - 220 * u - (player != null ? 64 * u : 0));
            Canvas.SetTop(clock, 44 * u);
            content.Children.Add(clock);

            // Lyrics, to the right of the column; or, with none, a large clock
            double portLeft = left + side + gap;
            // The lyrics run the screen's full height. Between the top of the cover and a little below
            // its title they're sharp; past either edge of that band they blur more the further out
            // they go. The line being sung sits in the middle, as in the release, the first one there
            // from the start; sung lines move up into the blur
            portHeight = screenHeight;
            clearTop = columnTop;
            clearBottom = screenHeight * 0.8;
            focusY = screenHeight * 0.44;

            port.Width = portWidth;
            port.Height = portHeight;
            port.OpacityMask = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0, 0, 0, 0), 0),
                    new(Color.FromArgb(255, 0, 0, 0), 0.06),
                    new(Color.FromArgb(255, 0, 0, 0), 0.92),
                    new(Color.FromArgb(0, 0, 0, 0), 1)
                }, new Point(0, 0), new Point(0, portHeight))
            {
                // Measured on the screen, not on the lyrics: relative, it sat on whichever line was first
                // and faded the opening line of every song
                MappingMode = BrushMappingMode.Absolute
            };
            lines.RenderTransform = scrollShift;
            port.Children.Add(lines);

            Canvas.SetLeft(port, portLeft);
            Canvas.SetTop(port, 0);
            content.Children.Add(port);

            Dress(bigClock, portWidth, 150 * u, FontWeights.Light, 1, maxLines: 1);
            Dress(bigDate, portWidth, 32 * u, FontWeights.Normal, 0.65, maxLines: 1);
            Canvas.SetLeft(bigClock, portLeft);
            Canvas.SetTop(bigClock, screenHeight / 2 - 130 * u);
            Canvas.SetLeft(bigDate, portLeft + 6 * u);
            Canvas.SetTop(bigDate, screenHeight / 2 + 40 * u);
            content.Children.Add(bigClock);
            content.Children.Add(bigDate);
            bigClock.Visibility = bigDate.Visibility = Visibility.Collapsed;

            if (player != null)
                BuildPlayer(left, side, barTop);
        }

        // The song's controls under the times, the bar made something to seek with, and the way out
        void BuildPlayer(double left, double side, double barTop)
        {
            double u = unit;

            // Seeking: a taller, invisible strip over the thin bar, so it's easy to catch
            var scrub = new Border
            {
                Width = barWidth,
                Height = 26 * u,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            Canvas.SetLeft(scrub, left);
            Canvas.SetTop(scrub, barTop - 11 * u);
            content.Children.Add(scrub);

            double FractionAt(MouseEventArgs e) => Math.Clamp(e.GetPosition(scrub).X / barWidth, 0, 1);

            scrub.MouseLeftButtonDown += (s, e) =>
            {
                scrubbing = true;
                scrubFraction = FractionAt(e);
                scrub.CaptureMouse();
                ShowScrub();
                e.Handled = true;
            };
            scrub.MouseMove += (s, e) =>
            {
                if (!scrubbing)
                    return;

                scrubFraction = FractionAt(e);
                ShowScrub();
            };
            scrub.MouseLeftButtonUp += (s, e) =>
            {
                if (!scrubbing)
                    return;

                scrubbing = false;
                scrub.ReleaseMouseCapture();

                if (shownNow?.Track.Duration is { } duration && duration > TimeSpan.Zero)
                    player!.Seek(duration * scrubFraction);

                e.Handled = true;
            };

            // Previous, play or pause, next
            double big = 64 * u, small = 48 * u, spacing = 22 * u;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Control("\uE892", small, 20 * u, () => player!.Previous(), "Previous"));
            row.Children.Add(Control("", big, 30 * u, () => player!.PlayPause(), "Play or pause (Space)", playGlyph, spacing));
            row.Children.Add(Control("\uE893", small, 20 * u, () => player!.Next(), "Next"));
            row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(row, left + (side - row.DesiredSize.Width) / 2);
            Canvas.SetTop(row, barTop + 48 * u);
            content.Children.Add(row);
            chrome.Add(row);

            // The way out, in the corner
            var exit = Control("\uE73F", 44 * u, 17 * u, Dismiss, "Exit full screen (Esc)");
            Canvas.SetLeft(exit, screenWidth - 56 * u - 44 * u);
            Canvas.SetTop(exit, 34 * u);
            content.Children.Add(exit);
            chrome.Add(exit);
        }

        // A round icon button: lit a little under the pointer, pressed in on click
        Border Control(string glyph, double size, double fontSize, Action click, string tip, TextBlock? text = null, double margin = 0)
        {
            text ??= new TextBlock();
            text.Text = glyph.Length > 0 ? glyph : text.Text;
            text.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            text.FontSize = fontSize;
            text.Foreground = Brushes.White;
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.VerticalAlignment = VerticalAlignment.Center;

            var press = new ScaleTransform(1, 1);
            var button = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                Background = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255)),
                Margin = new Thickness(margin, 0, margin, 0),
                Cursor = Cursors.Hand,
                ToolTip = tip,
                Child = text,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = press
            };

            var fill = (SolidColorBrush)button.Background;

            void Light(byte alpha) =>
                fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(alpha, 255, 255, 255), TimeSpan.FromMilliseconds(140)));

            void Press(double scale)
            {
                var a = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(110));
                press.BeginAnimation(ScaleTransform.ScaleXProperty, a);
                press.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }

            button.MouseEnter += (s, e) => Light(0x22);
            button.MouseLeave += (s, e) => { Light(0); Press(1); };
            button.MouseLeftButtonDown += (s, e) => { Press(0.9); e.Handled = true; };
            button.MouseLeftButtonUp += (s, e) =>
            {
                Press(1);
                e.Handled = true;
                click();
                WakeChrome();
            };

            return button;
        }

        // The bar and the time follow the pointer while seeking
        void ShowScrub()
        {
            barFill.Width = barWidth * scrubFraction;

            if (shownNow?.Track.Duration is { } duration && duration > TimeSpan.Zero)
            {
                var at = duration * scrubFraction;
                elapsed.Text = Format(at);
                remaining.Text = "-" + Format(duration - at);
            }
        }

        // The controls and the pointer back, for a while
        void WakeChrome()
        {
            lastMove = DateTime.Now;

            if (chromeShown)
                return;

            chromeShown = true;
            Cursor = Cursors.Arrow;

            foreach (var part in chrome)
                part.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        }

        // Faded once the mouse has been still a while, so the music has the screen
        void RestChrome()
        {
            if (!chromeShown || scrubbing || DateTime.Now - lastMove < ChromeLinger)
                return;

            // Not while the pointer rests on one of them
            if (chrome.Any(part => part.IsMouseOver))
                return;

            chromeShown = false;
            Cursor = Cursors.None;

            foreach (var part in chrome)
                part.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(600)));
        }

        static void Dress(TextBlock text, double width, double size, FontWeight weight, double opacity, int maxLines)
        {
            text.Width = width;
            text.FontSize = size;
            text.FontWeight = weight;
            text.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
            text.Foreground = new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), 255, 255, 255));
            text.TextWrapping = maxLines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.MaxHeight = size * 1.45 * maxLines;
        }

        // ================= Frames =================

        // While something moves quickly (opening, a lyric scrolling into place, a new song) every
        // frame is drawn. Otherwise only the backdrop's slow drift is left, about a pixel a second, and
        // four steps a second look the same: every frame would have the whole screen redrawn 60 times a second.
        readonly DispatcherTimer slow = new() { Interval = TimeSpan.FromMilliseconds(250) };
        readonly System.Diagnostics.Stopwatch slowClock = new();
        bool hooked;

        bool Moving => progress < 1 || closing || songFade > 0 || !settled || sweeping || LineChangeSoon();

        // A line is sung a little early, so it's lit as the voice starts
        static readonly TimeSpan LyricLead = TimeSpan.FromMilliseconds(200);

        // Comfortably more than one slow step
        static readonly TimeSpan LineAhead = TimeSpan.FromMilliseconds(400);

        /// <summary>Whether the line being sung changes within the next moment.</summary>
        bool LineChangeSoon()
        {
            if (laidOut is not { Count: > 0 } || shownNow is not { Track.Playing: true } playing)
                return false;

            var position = playing.Track.PositionAt(DateTimeOffset.Now) + LyricLead;
            return LyricsService.IndexAt(laidOut, position) != LyricsService.IndexAt(laidOut, position + LineAhead);
        }

        void Hook()
        {
            if (hooked || closed)
                return;

            hooked = true;
            lastFrame = TimeSpan.Zero;
            slow.Stop();
            CompositionTarget.Rendering += OnFrame;
        }

        void Unhook()
        {
            if (!hooked)
                return;

            hooked = false;
            CompositionTarget.Rendering -= OnFrame;

            if (!closed)
            {
                slowClock.Restart();
                slow.Start();
            }
        }

        void OnSlowStep()
        {
            // The next line is close: every frame is drawn from before it starts, so the move to it
            // begins smoothly instead of with one quarter-second leap
            if (LineChangeSoon())
            {
                Hook();
                return;
            }

            double dt = Math.Min(slowClock.Elapsed.TotalSeconds, 1);
            slowClock.Restart();
            Step(dt);

            if (Moving)
                Hook();
        }

        void OnFrame(object? sender, EventArgs e)
        {
            var at = ((RenderingEventArgs)e).RenderingTime;

            if (at == lastFrame)
                return;

            int cap = PerformanceProfile.For(AppSettings.Current.Performance).ContinuousFps;

            // Only the slow drift is held to the cap: opening, closing, a new song and a line change
            // run at the screen's own rate, or they stutter
            bool changing = progress < 1 || closing || songFade > 0 || !settled;

            if (!changing && cap > 0 && lastFrame != TimeSpan.Zero && (at - lastFrame).TotalSeconds < 1.0 / cap - 0.004)
                return;

            double dt = lastFrame == TimeSpan.Zero ? 1.0 / 60 : Math.Clamp((at - lastFrame).TotalSeconds, 0, 0.1);
            lastFrame = at;
            Step(dt);

            if (!Moving)
                Unhook();
        }

        static double Smooth(double x) => x * x * (3 - 2 * x);

        static double Lerp(double a, double b, double t) => a + (b - a) * t;

        static Color Lerp(Color a, Color b, double t) =>
            Color.FromRgb((byte)Lerp(a.R, b.R, t), (byte)Lerp(a.G, b.G, t), (byte)Lerp(a.B, b.B, t));

        /// <summary>One step of the animation, <paramref name="dt"/> seconds long.</summary>
        public void Step(double dt)
        {
            if (closed)
                return;

            progress = Math.Clamp(progress + (closing ? -dt / CloseSeconds : dt / OpenSeconds), 0, 1);
            time += dt;

            // Grows out of where the island sits, and fades in with it
            if (handle == IntPtr.Zero)
                stage.Opacity = Smooth(progress);
            else
                SetAlpha(Smooth(progress));

            double grown = 1 - Math.Pow(1 - progress, 3);
            grow.ScaleX = grow.ScaleY = Lerp(0.92, 1, grown);

            // The previous song's backdrop fades away behind the new one
            if (songFade > 0)
            {
                songFade = Math.Max(0, songFade - dt / SongFadeSeconds);
                backdropBefore.Opacity = Smooth(songFade);

                if (songFade == 0)
                    backdropBefore.Source = null;
            }

            // The backdrop wanders very slowly; the cover's colours are taken up gradually. In Low,
            // drawn without the graphics card, it holds still: moving it redraws the whole screen
            if (!Plain)
            {
                double scale = 1.12 + 0.035 * Math.Sin(time * 0.07);
                drift.ScaleX = drift.ScaleY = scale;
                driftShift.X = Math.Sin(time * 0.045) * screenWidth * 0.014;
                driftShift.Y = Math.Cos(time * 0.037) * screenHeight * 0.014;
            }

            tint = Lerp(tint, tintTarget, 1 - Math.Exp(-dt * 2.2));
            tintBrush.Color = tint;

            StepInside(dt);

            if (closing && progress <= 0)
                Finish();
        }

        void StepInside(double dt)
        {
            var playing = shownNow;

            if (playing == null)
                return;

            var track = playing.Track;
            var position = track.PositionAt(DateTimeOffset.Now);
            var duration = track.Duration;

            // Seeking, the bar follows the pointer instead
            if (duration > TimeSpan.Zero && !scrubbing)
            {
                double fill = barWidth * Math.Clamp(position / duration, 0, 1);

                if (Math.Abs(barFill.Width - fill) > 0.5)
                    barFill.Width = fill;
            }

            settled = true;

            if (laidOut == null || laidOut.Count == 0)
                return;

            // The line being sung, scrolled to a little above the middle, the ones round it dimmer
            int index = LyricsService.IndexAt(laidOut, position + LyricLead);
            int focus = Math.Max(index, 0);

            scrollTarget = focusY - (tops[focus] + heights[focus] / 2);

            // A critically damped spring: it eases into each line and comes to rest without
            // overshooting and drifting back
            const double stiffness = 55;
            double damping = 2 * Math.Sqrt(stiffness);
            int steps = Math.Max(1, (int)Math.Ceiling(dt / 0.008));
            double h = dt / steps;

            for (int s = 0; s < steps; s++)
            {
                scrollSpeed += (stiffness * (scrollTarget - scroll) - damping * scrollSpeed) * h;
                scroll += scrollSpeed * h;
            }

            if (Math.Abs(scrollTarget - scroll) < 0.08 && Math.Abs(scrollSpeed) < 0.4)
            {
                scroll = scrollTarget;
                scrollSpeed = 0;
            }
            else
            {
                settled = false;
            }

            if (Math.Abs(scrollShift.Y - scroll) > 0.02)
                scrollShift.Y = scroll;

            int first = Math.Max(0, focus - 8);
            int last = Math.Min(laidOut.Count - 1, focus + 9);

            for (int i = shownFirst; i <= shownLast; i++)
                if (i < first || i > last)
                    blocks[i].Visibility = Visibility.Hidden;

            shownFirst = first;
            shownLast = last;

            for (int i = first; i <= last; i++)
            {
                // Before the first line is sung, it waits in the middle as plain as the rest
                int distance = Math.Abs(i - focus) + (index < 0 ? 1 : 0);
                double lit = distance == 0 ? 1 : distance == 1 ? 0.74 : distance == 2 ? 0.66 : 0.6;

                if (!track.Playing)
                    lit *= 0.9;

                if (Math.Abs(glow[i] - lit) > 0.004)
                    settled = false;

                // The finished line dims and the next brightens over about half a second
                glow[i] += (lit - glow[i]) * (1 - Math.Exp(-dt * 5.5));

                var block = blocks[i];

                if (block.Visibility != Visibility.Visible)
                    block.Visibility = Visibility.Visible;

                if (Math.Abs(shaded[i] - glow[i]) > 0.004)
                    Shade(i, glow[i]);

                Blur(i);
            }

            if (sweep)
                Sweep(index, position, track.Playing);
        }

        static bool Plain => AppSettings.Current.Performance == PerformanceMode.Low;

        // How bright each line's text was last drawn
        double[] shaded = Array.Empty<double>();

        // Lines are dimmed by drawing them grey, not by fading them: faded, the backdrop shows through
        // and they look muddy. The line being sung is shaded letter by letter in Sweep instead
        void Shade(int i, double level)
        {
            shaded[i] = level;

            if (sweep && i == sweptLine)
                return;

            var color = Grey(level);

            if (sweep)
                foreach (var brush in letters[i].Brushes)
                    brush.Color = color;
            else
                ((SolidColorBrush)blocks[i].Foreground).Color = color;
        }

        static Color Grey(double level)
        {
            byte v = (byte)(255 * Math.Clamp(level, 0, 1));
            return Color.FromRgb(v, v, v);
        }

        // Letters still to be sung, and where the glow sits
        const double Unsung = 0.66;

        Color glowColor = Colors.White;

        // The sharp band of the lyrics, and where in it the line being sung sits, from the screen's top
        double clearTop, clearBottom, focusY;

        // A line past the sharp band blurs by its distance from it, up to this much
        void Blur(int i)
        {
            double middle = tops[i] + heights[i] / 2 + scroll;
            double past = Math.Max(Math.Max(clearTop - middle, middle - clearBottom), 0);
            double radius = Plain ? 0 : Math.Min(past * 0.035, 7 * unit);
            var block = blocks[i];

            if (radius < 0.5)
            {
                if (block.Effect != null)
                    block.Effect = null;
            }
            else if (block.Effect is BlurEffect blur)
            {
                if (Math.Abs(blur.Radius - radius) > 0.2)
                    blur.Radius = radius;
            }
            else
            {
                block.Effect = new BlurEffect { Radius = radius, RenderingBias = RenderingBias.Performance };
            }
        }

        // The line being sung, lit letter by letter as it's sung; the one before is left whole
        void Sweep(int index, TimeSpan position, bool playing)
        {
            if (index != sweptLine)
            {
                if (sweptLine >= 0 && sweptLine < blocks.Count)
                {
                    int before = sweptLine;
                    sweptLine = -1;
                    Shade(before, glow[before]);

                    // Left as sung, even if the line moved on before it finished
                    foreach (var word in letters[sweptLine].Words)
                        Raise(word, 1);

                    blocks[sweptLine].CacheMode = new BitmapCache { RenderAtScale = 1, SnapsToDevicePixels = false };
                }

                sweptLine = index;

                if (index >= 0)
                {
                    // Redrawn each frame while it fills, so not kept as a picture
                    blocks[index].CacheMode = null;
                    // A tight glow that makes the letters themselves shine, and a wide soft one round them
                    haloBrushes = Array.Empty<SolidColorBrush>();
                    halos.Add((Halo(index, 5 * unit), 1, index));
                    halos.Add((Halo(index, 22 * unit), 0.85, index));
                }
            }

            sweeping = false;

            // Each line's glow follows its brightness: full while it's sung, fading away as it dims
            // after, so a sung line goes back to plain as it moves up
            for (int h = halos.Count - 1; h >= 0; h--)
            {
                var (copy, strength, of) = halos[h];
                double shine = strength * Math.Clamp((glow[of] - 0.74) / 0.26, 0, 1);
                copy.Opacity = shine;

                if (of != index && shine < 0.01)
                {
                    lines.Children.Remove(copy);
                    halos.RemoveAt(h);
                }
            }

            if (index < 0)
                return;

            var (line, at, pops) = letters[index];
            var lyric = laidOut![index];
            var next = index + 1 < laidOut.Count ? laidOut[index + 1].Time : (TimeSpan?)null;
            // A line with no words shows "♪"
            int length = Math.Max(lyric.Text.Length, 1);

            // Timed word by word: each lit as it's sung. Otherwise spread over the line, a little early
            double fill = lyric.Words is { Count: > 0 } words
                ? WordFill(words, length, position)
                : SweepFill(lyric.Time, next, length, position + LyricLead);

            for (int k = 0; k < line.Length; k++)
            {
                var color = Grey(glow[index] * (Unsung + (1 - Unsung) * Smooth(Math.Clamp(fill - at[k], 0, 1))));

                if (line[k].Color != color)
                    line[k].Color = color;

                // Only what's been sung glows
                byte shine = (byte)(255 * Smooth(Math.Clamp(fill - at[k], 0, 1)));

                if (k < haloBrushes.Length && haloBrushes[k].Color != Color.FromArgb(shine, glowColor.R, glowColor.G, glowColor.B))
                    haloBrushes[k].Color = Color.FromArgb(shine, glowColor.R, glowColor.G, glowColor.B);
            }


            foreach (var word in pops)
                Raise(word, Math.Clamp((fill - word.Start) / Math.Max(word.End - word.Start, 1), 0, 1));

            sweeping = playing && fill < length;
        }

        // The glow: blurred copies of the line behind it, lit only where it's been sung. On the line
        // itself an effect would draw its text as a soft picture; this way the text stays sharp
        readonly List<(TextBlock Copy, double Strength, int Line)> halos = new();
        SolidColorBrush[] haloBrushes = Array.Empty<SolidColorBrush>();

        TextBlock Halo(int index, double radius)
        {
            var block = blocks[index];
            var pops = letters[index].Words;
            string text = laidOut![index].Text.Length == 0 ? "♪" : laidOut[index].Text;

            var copy = new TextBlock
            {
                Width = block.Width,
                TextWrapping = block.TextWrapping,
                FontSize = block.FontSize,
                FontWeight = block.FontWeight,
                FontFamily = block.FontFamily,
                RenderTransformOrigin = block.RenderTransformOrigin,
                RenderTransform = block.RenderTransform,
                IsHitTestVisible = false,
                Effect = new BlurEffect { Radius = radius, RenderingBias = RenderingBias.Performance }
            };

            // Laid out as the line is, word for word, and moving with its words; the copies share brushes
            var shared = haloBrushes;
            var brushes = new List<SolidColorBrush>();
            var each = System.Globalization.StringInfo.GetTextElementEnumerator(text);
            TextBlock? word = null;
            int w = -1;

            while (each.MoveNext())
            {
                string letter = each.GetTextElement();
                var brush = brushes.Count < shared.Length ? shared[brushes.Count] : new SolidColorBrush(Colors.Transparent);
                brushes.Add(brush);
                var run = new Run(letter) { Foreground = brush };

                if (string.IsNullOrWhiteSpace(letter))
                {
                    word = null;
                    copy.Inlines.Add(run);
                    continue;
                }

                if (word == null && ++w < pops.Length)
                {
                    word = new TextBlock
                    {
                        RenderTransformOrigin = new Point(0.5, 1),
                        RenderTransform = new TransformGroup { Children = { pops[w].Grow, pops[w].Lift } }
                    };
                    copy.Inlines.Add(new InlineUIContainer(word) { BaselineAlignment = BaselineAlignment.Baseline });
                }

                if (word != null)
                    word.Inlines.Add(run);
                else
                    copy.Inlines.Add(run);
            }

            haloBrushes = brushes.ToArray();
            Canvas.SetTop(copy, tops[index]);
            lines.Children.Insert(lines.Children.IndexOf(block), copy);
            return copy;
        }

        // Rises as it's sung and stays up; swells most halfway through, so each word pops as it goes
        void Raise(Pop word, double sung)
        {
            double lift = -5 * unit * Smooth(sung);
            double grow = 1 + 0.07 * Math.Sin(Math.PI * sung);

            if (Math.Abs(word.Lift.Y - lift) > 0.01)
                word.Lift.Y = lift;

            if (Math.Abs(word.Grow.ScaleX - grow) > 0.0005)
                word.Grow.ScaleX = word.Grow.ScaleY = grow;
        }

        /// <summary>
        /// How much of a line is sung at <paramref name="position"/>, in characters, from when each of
        /// its words is: the word being sung lit across as it goes, the ones before it whole.
        /// </summary>
        internal static double WordFill(IReadOnlyList<LyricsService.Word> words, int length, TimeSpan position)
        {
            if (position >= words[^1].End)
                return length;

            double fill = 0;

            foreach (var word in words)
            {
                if (position < word.Begin)
                    break;

                double span = (word.End - word.Begin).TotalSeconds;
                double part = span <= 0 ? 1 : Math.Clamp((position - word.Begin).TotalSeconds / span, 0, 1);
                fill = word.Start + part * word.Length;
            }

            return fill;
        }

        /// <summary>
        /// How many of a line's <paramref name="count"/> letters are sung at <paramref name="position"/>,
        /// with a part-lit one at the edge. Only when each line starts is known, so the line is spread
        /// evenly over its time, at no slower than a steady singing pace: a line followed by a long gap
        /// isn't drawn out across it.
        /// </summary>
        internal static double SweepFill(TimeSpan start, TimeSpan? next, int count, TimeSpan position)
        {
            if (count == 0)
                return 0;

            double pace = count * 0.085 + 0.25;
            double span = next is TimeSpan n ? Math.Min(Math.Max((n - start).TotalSeconds - 0.2, 0.3), pace) : pace;
            double sung = (position - start).TotalSeconds / span;

            // A soft edge of about two letters, so it reads as a sweep and not letters ticking on
            return Math.Clamp(sung * (count + 2) - 1, 0, count);
        }

        static string Format(TimeSpan time) =>
            time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : $"{(int)time.TotalMinutes}:{time.Seconds:00}";

        // ================= What's playing =================

        NowPlaying? shownNow;

        void Tick()
        {
            if (player != null)
            {
                RestChrome();
                Refresh();
                return;
            }

            // Any key or mouse movement since it opened, anywhere
            if (LastInput() != openedInput)
            {
                if (DateTime.Now - openedAt < grace)
                    openedInput = LastInput();
                else
                {
                    Dismiss();
                    return;
                }
            }

            Refresh();
        }

        void Refresh()
        {
            var playing = now();

            if (playing == null)
            {
                Dismiss();
                return;
            }

            shownNow = playing;

            var track = playing.Track;
            var moment = DateTime.Now;
            string text = moment.ToString(AppSettings.Current.Use24HourClock ? "HH:mm" : "h:mm");

            clock.Text = text;
            bigClock.Text = text;
            bigDate.Text = DateText.IslandLong(moment);

            var position = track.PositionAt(DateTimeOffset.Now);

            if (player != null)
            {
                string glyph = track.Playing ? "\uE769" : "\uE768";

                if (playGlyph.Text != glyph)
                    playGlyph.Text = glyph;
            }

            if (track.Duration > TimeSpan.Zero && !scrubbing)
            {
                string passed = Format(position);

                if (elapsed.Text != passed)
                {
                    elapsed.Text = passed;
                    remaining.Text = "-" + Format(track.Duration > position ? track.Duration - position : TimeSpan.Zero);
                }
            }

            // The player's own button says so
            string pausedText = track.Playing || player != null ? "" : "PAUSED";

            if (paused.Text != pausedText)
                paused.Text = pausedText;

            string song = $"{track.Title}\n{track.Artist}";

            if (song != shownSong)
            {
                bool first = shownSong.Length == 0;
                shownSong = song;

                title.Text = track.Title;
                artist.Text = track.Artist;
                ShowArt(playing.Art, first);

                if (!first)
                    FadeIn(coverFrame, title, artist);
            }
            else if (playing.Art != null && !ReferenceEquals(playing.Art, shownArt))
            {
                // The cover often arrives a moment after the song's name (looked up online, or
                // sent late by the player): it takes its place then, rather than never
                ShowArt(playing.Art, false);
                FadeIn(coverFrame);
            }

            // The lyrics are laid out when they arrive, and again if they change
            if (!laidOutOnce || !ReferenceEquals(laidOut, playing.Lyrics))
                LayOutLyrics(playing.Lyrics);
        }

        BitmapSource? shownArt;

        // The cover, the blurred backdrop made from it, and the colours taken from it
        void ShowArt(BitmapSource? art, bool first)
        {
            shownArt = art;
            cover.Source = art;

            // The old backdrop stays under the new one for a moment, and fades out
            if (!first && backdrop.Source != null)
            {
                backdropBefore.Source = backdrop.Source;
                backdropBefore.Opacity = 1;
                songFade = 1;
                Hook();
            }

            backdrop.Source = art != null ? MainWindow.BlurredCover(art, 240) : null;

            var (primary, _) = AlbumPalette.From(art);
            tintTarget = AlbumPalette.Tone(primary, 0.2, 0.4, 0.75);
            var accent = AlbumPalette.Tone(primary, 0.66, 0.45, 0.95);
            coverGlow.Color = accent;

            // The sung words glow a light tint of the cover's colour
            glowColor = Lerp(accent, Colors.White, 0.45);
            barBrush.Color = Lerp(accent, Colors.White, 0.45);

            if (first)
            {
                tint = tintTarget;
                tintBrush.Color = tint;
            }
            else
            {
                Hook();
            }
        }

        static void FadeIn(params UIElement[] parts)
        {
            foreach (var part in parts)
                part.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(600)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        void LayOutLyrics(IReadOnlyList<LyricsService.Line>? lyrics)
        {
            laidOut = lyrics;
            laidOutOnce = true;
            lines.Children.Clear();
            blocks.Clear();
            shownFirst = 1;
            shownLast = 0;
            scroll = scrollSpeed = 0;

            bool has = lyrics is { Count: > 0 };
            bigClock.Visibility = bigDate.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            clock.Visibility = has ? Visibility.Visible : Visibility.Collapsed;

            if (!has)
            {
                tops = heights = glow = shaded = Array.Empty<double>();
                return;
            }

            tops = new double[lyrics!.Count];
            heights = new double[lyrics.Count];
            glow = new double[lyrics.Count];
            shaded = new double[lyrics.Count];

            double y = 0;
            double gap = 22 * unit;

            sweep = AppSettings.Current.Performance == PerformanceMode.High;
            sweptLine = -1;
            sweeping = false;
            halos.Clear();
            haloBrushes = Array.Empty<SolidColorBrush>();
            letters.Clear();

            for (int i = 0; i < lyrics.Count; i++)
            {
                string text = lyrics[i].Text.Length == 0 ? "♪" : lyrics[i].Text;
                var block = new TextBlock
                {
                    Width = portWidth,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = Math.Clamp(46 * unit, 26, 64),
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                    Foreground = new SolidColorBrush(Grey(0.6)),
                    Visibility = Visibility.Hidden,
                    RenderTransformOrigin = new Point(0, 0.5),
                    // Kept at full size: a line drawn as a picture and then shrunk would blur
                    RenderTransform = new ScaleTransform(1, 1),

                    // Each line drawn once and kept as a picture: scrolling, dimming and growing only move it
                    CacheMode = new BitmapCache { RenderAtScale = 1, SnapsToDevicePixels = false }
                };

                // Each letter with a brush of its own, to light one at a time
                if (sweep)
                {
                    // By what reads as one letter, so an accent or emoji isn't split in two
                    var each = System.Globalization.StringInfo.GetTextElementEnumerator(text);
                    var brushes = new List<SolidColorBrush>();
                    var at = new List<int>();
                    var pops = new List<Pop>();
                    TextBlock? word = null;

                    while (each.MoveNext())
                    {
                        string letter = each.GetTextElement();
                        var brush = new SolidColorBrush(Colors.White);
                        brushes.Add(brush);
                        at.Add(each.ElementIndex);
                        var run = new Run(letter) { Foreground = brush };

                        // Spaces between words, where the line wraps; each word a piece of its own that can move
                        if (string.IsNullOrWhiteSpace(letter))
                        {
                            word = null;
                            block.Inlines.Add(run);
                            continue;
                        }

                        if (word == null)
                        {
                            var grow = new ScaleTransform();
                            var lift = new TranslateTransform();
                            word = new TextBlock
                            {
                                RenderTransformOrigin = new Point(0.5, 1),
                                RenderTransform = new TransformGroup { Children = { grow, lift } }
                            };
                            block.Inlines.Add(new InlineUIContainer(word) { BaselineAlignment = BaselineAlignment.Baseline });
                            pops.Add(new Pop(grow, lift, each.ElementIndex, each.ElementIndex));
                        }

                        word.Inlines.Add(run);
                        pops[^1] = pops[^1] with { End = each.ElementIndex + letter.Length };
                    }

                    letters.Add((brushes.ToArray(), at.ToArray(), pops.ToArray()));
                }
                else
                {
                    block.Text = text;
                }

                // In the player, a line takes the song to it
                if (player != null)
                {
                    var at = lyrics[i].Time;
                    block.Cursor = Cursors.Hand;
                    block.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        player.Seek(at);
                    };
                }

                block.Measure(new Size(portWidth, double.PositiveInfinity));
                tops[i] = y;
                heights[i] = block.DesiredSize.Height;
                y += heights[i] + gap;

                Canvas.SetTop(block, tops[i]);
                lines.Children.Add(block);
                blocks.Add(block);
                glow[i] = 0.6;
                shaded[i] = -1;
            }

            // Starts already in place, rather than sliding in from the top
            scroll = scrollTarget = focusY - (tops[0] + heights[0] / 2);
            scrollShift.Y = scroll;
            settled = false;
            Hook();
        }

        // ================= Opening and closing =================

        /// <summary>Lays the window out without showing it, for drawing it to a picture.</summary>
        public void PrepareLayout()
        {
            var size = new Size(screenWidth, screenHeight);
            stage.Measure(size);
            stage.Arrange(new Rect(size));
            Refresh();
            stage.UpdateLayout();
        }

        /// <summary>The picture it would show now.</summary>
        public BitmapSource Snapshot()
        {
            var bitmap = new RenderTargetBitmap((int)screenWidth, (int)screenHeight, 96, 96, PixelFormats.Pbgra32);
            stage.UpdateLayout();
            bitmap.Render(stage);
            return bitmap;
        }

        /// <summary>Fades away, then goes.</summary>
        public void Dismiss()
        {
            if (closing || closed)
                return;

            closing = true;
            tick.Stop();
            Hook();
            Dismissed?.Invoke();
        }

        void Finish()
        {
            if (closed)
                return;

            closed = true;
            slow.Stop();
            CompositionTarget.Rendering -= OnFrame;

            try
            {
                Close();
            }
            catch (InvalidOperationException)
            {
                // Never shown, so nothing to close
            }
        }

        IntPtr handle;
        int alphaShown = -1;

        // The whole window's opacity, 0 to 1; layered only while partly see-through
        void SetAlpha(double alpha)
        {
            int value = (int)Math.Round(Math.Clamp(alpha, 0, 1) * 255);

            if (value == alphaShown || handle == IntPtr.Zero)
                return;

            alphaShown = value;
            long style = GetWindowLongPtr(handle, ExStyle).ToInt64();

            if (value >= 255)
            {
                SetWindowLongPtr(handle, ExStyle, new IntPtr(style & ~Layered));
                return;
            }

            if ((style & Layered) == 0)
                SetWindowLongPtr(handle, ExStyle, new IntPtr(style | Layered));

            SetLayeredWindowAttributes(handle, 0, (byte)value, LayeredAlpha);
        }

        const int ExStyle = -20;
        const long Layered = 0x80000;
        const uint LayeredAlpha = 0x2;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

        [DllImport("user32.dll")]
        static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);

        /// <summary>When the last key or mouse input happened, in Windows' milliseconds since startup.</summary>
        public static uint LastInput()
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            return GetLastInputInfo(ref info) ? info.dwTime : 0;
        }

        /// <summary>How long since you last touched the keyboard or mouse.</summary>
        public static TimeSpan IdleFor() =>
            TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - LastInput()));

        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    }
}
