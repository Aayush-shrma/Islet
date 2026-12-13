using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Islet
{
    /// <summary>Everything the year in music shows, worked out from the listening stats.</summary>
    public sealed record YearInMusic(
        int Year,
        ListeningPeriod Period,
        DateTime? BusiestDay,
        TimeSpan BusiestDayTime,
        int DaysWithMusic,
        int DaysCounted)
    {
        public TimeSpan Total => Period.Total;
        public int Songs => Period.Songs.Count;
        public int Artists => Period.Artists.Count;
        public int Albums => Period.Albums.Count;
        public int Genres => Period.Genres.Count;

        /// <summary>
        /// From 1 January to the moment it was first opened (before that, today; for a past year never
        /// opened, the year's end); counting from when it began, if later.
        /// </summary>
        public static YearInMusic From(ListeningStats stats, int year, DateTime today)
        {
            var first = new DateTime(year, 1, 1);
            var last = stats.WrappedFrozenAt(year) ?? (today.Year == year ? today.Date : new DateTime(year, 12, 31));
            var period = stats.Period(first, last, recap: true);
            var days = stats.Totals(first, last, d => d.Date, recap: true);
            var busiest = days.OrderByDescending(d => d.Total).FirstOrDefault();

            var counting = stats.FirstDay is DateTime began && began > first ? began : first;
            int counted = Math.Max(1, (int)(last - counting.Date).TotalDays + 1);

            return new YearInMusic(year, period,
                busiest.Total > TimeSpan.Zero ? busiest.Start : null, busiest.Total,
                days.Count(d => d.Total >= TimeSpan.FromMinutes(1)), counted);
        }
    }

    /// <summary>
    /// The year in music, as a story: a phone-shaped card in the middle of the screen, over a blurred
    /// copy of the top artist, going through the year one slide at a time, each over a scene of its
    /// own (see WrappedScenes): a turning record, an equalizer, a dashboard, a scene for the top genre,
    /// stage lights, the top song's record, the top albums fanned out, and a poster to keep. Numbers
    /// count up, rings and bars fill, cards and rows come in one after another.
    ///
    /// It moves on by itself (the bars at the top show how far); a click on the right or → goes on,
    /// on the left or ← goes back, holding the mouse down pauses, and Esc closes it.
    /// </summary>
    public sealed class WrappedWindow : Window
    {
        const double SlideSeconds = 7;

        // The top artists and songs count down, 5 to 1, each a while on its own, then the list whole
        const double StepSeconds = 5.5, NumberOneSeconds = 7.5, ListSeconds = 6;
        const string DisplayFont = "Segoe UI Variable Display, Segoe UI";

        readonly YearInMusic year;
        readonly Func<string?, BitmapSource?> cover;
        readonly double cardWidth, cardHeight, u;
        readonly WrappedScenes scenes;

        readonly Grid card = new();
        readonly Grid backgrounds = new();
        readonly Grid stage = new();
        readonly UniformGrid progress = new() { Rows = 1 };
        readonly List<Border> fills = new();
        readonly List<(Func<FrameworkElement> Slide, Func<FrameworkElement> Scene, Look Look)> slides = new();
        readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
        readonly TextBlock savedNote = new();
        readonly List<Border> tracks = new();
        TextBlock brand = new();

        int index = -1;
        DateTime slideStarted;
        TimeSpan pausedFor;
        DateTime? pausedAt;
        DateTime pressedAt;
        FrameworkElement? shownScene;
        FrameworkElement? shown;

        // The cover it opens on; the slides wait for "Let's go"
        bool started;
        FrameworkElement? gate;
        TextBlock? hint;

        // Previews of the top songs, played as each comes up in a countdown
        readonly bool sound;
        readonly Func<Task<bool>>? pauseMusic;
        readonly Func<Task>? resumeMusic;
        readonly PreviewPlayer player = new();
        readonly Dictionary<Ranked, TaskCompletionSource<Uri?>> previews = new();
        bool soundOn, askedToPause, pausedMusic;
        TextBlock? soundButton;
        FrameworkElement? playingChip;

        // The slide's countdown, when it has one: where each step ends, and what to show on each
        Countdown? countdown;

        sealed class Countdown
        {
            public required double[] Ends;
            public required Action<int> Enter;
            public int Step = -1;
            public double Seconds => Ends[^1];

            public int StepAt(double elapsed)
            {
                for (int i = 0; i < Ends.Length; i++)
                    if (elapsed < Ends[i])
                        return i;

                return Ends.Length - 1;
            }
        }

        /// <param name="cover">A saved cover or artist photo by its file, or null.</param>
        /// <param name="sound">Whether previews of the top songs may be looked up and played.</param>
        /// <param name="pauseMusic">Pauses what's playing, true if it did; the previews play over nothing.</param>
        /// <param name="resumeMusic">Plays it again, when the year in music closes.</param>
        public WrappedWindow(YearInMusic year, Func<string?, BitmapSource?> cover,
            bool sound = false, Func<Task<bool>>? pauseMusic = null, Func<Task>? resumeMusic = null)
        {
            this.year = year;
            this.cover = cover;
            this.sound = soundOn = sound;
            this.pauseMusic = pauseMusic;
            this.resumeMusic = resumeMusic;

            double screenWidth = SystemParameters.PrimaryScreenWidth;
            double screenHeight = SystemParameters.PrimaryScreenHeight;
            cardHeight = Math.Min(screenHeight * 0.88, 860);
            cardWidth = cardHeight * 0.5625;
            u = cardWidth / 420;
            scenes = new WrappedScenes(cardWidth, cardHeight);

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Background = Brushes.Black;
            Topmost = true;
            ShowInTaskbar = false;
            Title = $"Your {year.Year} in music";
            Left = 0;
            Top = 0;
            Width = screenWidth;
            Height = screenHeight;

            BuildSlides();
            Content = BuildRoot();

            KeyDown += (s, e) =>
            {
                if (!started)
                {
                    switch (e.Key)
                    {
                        case Key.Escape: Close(); break;
                        case Key.Right or Key.Space or Key.Enter: Start(); break;
                        case Key.M: ToggleSound(); break;
                    }

                    return;
                }

                switch (e.Key)
                {
                    case Key.Escape: Close(); break;
                    case Key.Right or Key.Space or Key.Enter: Move(forward: true); break;
                    case Key.Left or Key.Back: Move(forward: false); break;
                    case Key.M: ToggleSound(); break;
                }
            };

            timer.Tick += (s, e) => Tick();
            Loaded += (s, e) =>
            {
                Activate();

                // Looked for while the cover waits, so the first ones are ready
                if (sound)
                    LookUpPreviews();
            };
            Closed += (s, e) =>
            {
                timer.Stop();
                player.Stop();
                SongPreviews.ClearSaved();

                if (pausedMusic)
                    _ = resumeMusic?.Invoke();
            };
        }

        // The top artists' and songs' previews, one after another in the order they'll be wanted,
        // so the catalog isn't asked all at once. An artist plays their most played song this year.
        async void LookUpPreviews()
        {
            var wanted = new List<(Ranked Item, string? Title, string Artist)>();

            foreach (var artist in year.Period.Artists.Take(5).Reverse())
                wanted.Add((artist, year.Period.Songs.FirstOrDefault(s => s.Artist == artist.Name)?.Name, artist.Name));

            foreach (var song in year.Period.Songs.Take(5).Reverse())
                wanted.Add((song, song.Name, song.Artist ?? ""));

            foreach (var (item, _, _) in wanted)
                previews.TryAdd(item, new TaskCompletionSource<Uri?>());

            foreach (var (item, title, artist) in wanted)
            {
                if (!IsLoaded)
                    return;

                previews[item].TrySetResult(await SongPreviews.FetchAsync(title, artist));
                await Task.Delay(250);
            }
        }

        // The sound on or off; off, what was playing before goes on again
        void ToggleSound()
        {
            if (!sound || soundButton == null)
                return;

            soundOn = !soundOn;
            soundButton.Text = soundOn ? "\uE767" : "\uE74F";
            soundButton.ToolTip = soundOn ? "Mute previews (M)" : "Play previews (M)";

            if (soundOn)
                return;

            player.FadeOut(300);

            if (playingChip != null)
                playingChip.Visibility = Visibility.Collapsed;

            if (pausedMusic)
                _ = resumeMusic?.Invoke();

            pausedMusic = askedToPause = false;
        }

        // A song's preview for a step of a countdown, once it's found, while that step is still showing
        async void PlayPreview(Ranked item, FrameworkElement chip)
        {
            player.FadeOut();

            if (!soundOn || !previews.TryGetValue(item, out var find))
                return;

            var uri = await find.Task;

            if (uri == null || playingChip != chip || !soundOn)
                return;

            if (!askedToPause && pauseMusic != null)
            {
                askedToPause = true;
                pausedMusic = await pauseMusic();
            }

            if (playingChip != chip || !soundOn)
                return;

            player.Play(uri);
            chip.Visibility = Visibility.Visible;
            chip.BeginAnimation(OpacityProperty, Ease(0, 1, 400));
        }

        /// <summary>Goes to a slide, past the cover; for drawing them to pictures.</summary>
        public void Show(int slide)
        {
            if (!started)
            {
                started = true;
                card.Children.Remove(gate);
            }

            Go(slide);
        }

        // "Let's go": the cover lifts away and the first slide starts
        void Start()
        {
            if (started)
                return;

            started = true;

            if (gate is { } cover)
            {
                cover.IsHitTestVisible = false;
                var lift = new TranslateTransform();
                cover.RenderTransform = lift;
                lift.BeginAnimation(TranslateTransform.YProperty, Ease(0, -cardHeight, 650, easing: new QuinticEase { EasingMode = EasingMode.EaseIn }));
                var gone = Ease(1, 0, 650, delay: 150);
                gone.Completed += (s, e) => card.Children.Remove(cover);
                cover.BeginAnimation(OpacityProperty, gone);
            }

            if (hint != null)
                hint.Text = "Click or → for next  ·  ← to go back  ·  hold to pause  ·  " + (sound ? "M to mute  ·  " : "") + "Esc to close";

            Go(0);
            timer.Start();
        }

        // The cover: the year, huge, and a button to begin
        FrameworkElement Gate()
        {
            var startLook = look;
            look = Night;

            var page = new Grid { Background = new SolidColorBrush(Night.Paper) };
            page.Children.Add(scenes.Flat(Night.Paper, C(0x2A2A2A), Motif.Rings));

            var name = Text("ISLET  ·  " + year.Year, 11, FontWeights.Black, 0.85);
            name.Margin = new Thickness(20 * u, 28 * u, 0, 0);
            name.HorizontalAlignment = HorizontalAlignment.Left;
            name.VerticalAlignment = VerticalAlignment.Top;
            page.Children.Add(name);

            var panel = Stack(top: -40);
            panel.Children.Add(Rise(Text("YOUR", 58, FontWeights.Black, 1), 200));

            // The year a digit at a time
            var digits = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-6 * u, -26 * u, 0, -34 * u) };
            string number = year.Year.ToString();

            for (int i = 0; i < number.Length; i++)
            {
                var digit = Coloured(Text(number[i].ToString(), 190, FontWeights.Black, 1), Night.Accent);
                digit.Margin = new Thickness(0, 0, -4 * u, 0);
                digits.Children.Add(Slam(digit, 500 + i * 130));
            }

            panel.Children.Add(Fit(digits));

            panel.Children.Add(Rise(Text("IN MUSIC.", 58, FontWeights.Black, 1), 1000));
            panel.Children.Add(Spaced(Rise(Text("A whole year of listening, counted up and played back to you.", 20, FontWeights.SemiBold, 0.85, wrap: true), 1500), 22));
            page.Children.Add(panel);

            // The button, breathing, at the foot
            var foot = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(30 * u, 0, 30 * u, 40 * u) };

            if (sound)
            {
                var loud = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14 * u) };
                var speaker = Glyph("", 14, 0.75);
                speaker.VerticalAlignment = VerticalAlignment.Center;
                loud.Children.Add(speaker);
                var words = Text("Sound on: your top songs play as they come up", 13, FontWeights.SemiBold, 0.75);
                words.Margin = new Thickness(8 * u, 0, 0, 0);
                words.VerticalAlignment = VerticalAlignment.Center;
                loud.Children.Add(words);
                foot.Children.Add(Revealed(loud, 1900));
            }

            var label = Text("Let's go", 24, FontWeights.Black, 1);
            label.Foreground = new SolidColorBrush(Night.Paper);
            var arrow = Glyph("", 20, 1);
            arrow.Foreground = new SolidColorBrush(Night.Paper);
            arrow.Margin = new Thickness(12 * u, 0, 0, 0);
            arrow.VerticalAlignment = VerticalAlignment.Center;
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(label);
            row.Children.Add(arrow);

            var button = new Border
            {
                Background = new SolidColorBrush(Night.Accent),
                CornerRadius = new CornerRadius(40 * u),
                Padding = new Thickness(0, 18 * u, 0, 18 * u),
                Child = row,
                Cursor = Cursors.Hand,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };

            var breathe = new ScaleTransform(1, 1);
            button.RenderTransform = breathe;
            var pulse = new DoubleAnimation(1, 1.04, TimeSpan.FromMilliseconds(900))
            {
                BeginTime = TimeSpan.FromMilliseconds(2400),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            breathe.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
            breathe.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);

            button.MouseEnter += (s, e) => button.Opacity = 0.9;
            button.MouseLeave += (s, e) => button.Opacity = 1;
            button.MouseLeftButtonDown += (s, e) => e.Handled = true;
            button.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                Start();
            };

            foot.Children.Add(Revealed(new Border { Child = button }, 1800));
            page.Children.Add(foot);

            look = startLook;
            return page;
        }

        /// <summary>How many slides there are.</summary>
        public int SlideCount => slides.Count;

        // ================= The frame: backdrop, card, progress, close =================

        Grid BuildRoot()
        {
            var root = new Grid();

            var art = cover(year.Period.Artists.FirstOrDefault()?.Cover) ?? cover(year.Period.Songs.FirstOrDefault()?.Cover);

            if (art != null)
                root.Children.Add(new Image { Source = MainWindow.BlurredCover(art, 160), Stretch = Stretch.UniformToFill, Opacity = 0.55 });

            root.Children.Add(new Border
            {
                Background = new RadialGradientBrush(Color.FromArgb(140, 0, 0, 0), Color.FromArgb(235, 0, 0, 0)) { RadiusX = 0.8, RadiusY = 0.8 }
            });

            card.Width = cardWidth;
            card.Height = cardHeight;
            card.Clip = new RectangleGeometry(new Rect(0, 0, cardWidth, cardHeight), 28 * u, 28 * u);
            card.Children.Add(backgrounds);
            card.Children.Add(stage);
            card.Cursor = Cursors.Hand;

            // Progress, one bar a slide, at the top
            progress.Margin = new Thickness(14 * u, 14 * u, 14 * u, 0);
            progress.VerticalAlignment = VerticalAlignment.Top;
            progress.Height = 3.5 * u;

            for (int i = 0; i < slides.Count; i++)
            {
                var track = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)),
                    CornerRadius = new CornerRadius(2 * u),
                    Margin = new Thickness(2.5 * u, 0, 2.5 * u, 0),
                    ClipToBounds = true
                };

                var fill = new Border
                {
                    Background = Brushes.White,
                    CornerRadius = new CornerRadius(2 * u),
                    RenderTransformOrigin = new Point(0, 0.5),
                    RenderTransform = new ScaleTransform(0, 1)
                };

                track.Child = fill;
                fills.Add(fill);
                tracks.Add(track);
                progress.Children.Add(track);
            }

            card.Children.Add(progress);

            brand = Text("ISLET  ·  " + year.Year, 11, FontWeights.Black, 0.85);
            brand.Margin = new Thickness(20 * u, 28 * u, 0, 0);
            brand.HorizontalAlignment = HorizontalAlignment.Left;
            brand.VerticalAlignment = VerticalAlignment.Top;
            card.Children.Add(brand);

            gate = Gate();
            card.Children.Add(gate);

            // A click: on the left back, elsewhere on; held, a pause
            card.MouseLeftButtonDown += (s, e) =>
            {
                if (!started)
                    return;

                pressedAt = DateTime.Now;
                Pause(true);
            };
            card.MouseLeftButtonUp += (s, e) =>
            {
                if (!started)
                    return;

                Pause(false);

                if ((DateTime.Now - pressedAt).TotalMilliseconds > 350 || e.Handled)
                    return;

                Move(forward: e.GetPosition(card).X >= cardWidth * 0.3);
            };
            card.MouseLeave += (s, e) => Pause(false);

            root.Children.Add(new Border
            {
                Width = cardWidth,
                Height = cardHeight,
                CornerRadius = new CornerRadius(28 * u),
                Background = Brushes.Black,
                Effect = new DropShadowEffect { BlurRadius = 60, ShadowDepth = 0, Opacity = 0.6 },
                Child = card,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });

            var close = Glyph("", 18, 0.85, scaled: false);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.VerticalAlignment = VerticalAlignment.Top;
            close.Margin = new Thickness(0, 28, 32, 0);
            close.Cursor = Cursors.Hand;
            close.ToolTip = "Close (Esc)";
            close.MouseLeftButtonUp += (s, e) => Close();
            root.Children.Add(close);

            if (sound)
            {
                soundButton = Glyph("\uE767", 18, 0.85, scaled: false);
                soundButton.HorizontalAlignment = HorizontalAlignment.Right;
                soundButton.VerticalAlignment = VerticalAlignment.Top;
                soundButton.Margin = new Thickness(0, 28, 76, 0);
                soundButton.Cursor = Cursors.Hand;
                soundButton.ToolTip = "Mute previews (M)";
                soundButton.MouseLeftButtonUp += (s, e) => ToggleSound();
                root.Children.Add(soundButton);
            }

            hint = Text("Enter to start  ·  " + (sound ? "M to mute  ·  " : "") + "Esc to close", 12.5, FontWeights.Normal, 0.5, scaled: false);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.VerticalAlignment = VerticalAlignment.Bottom;
            hint.Margin = new Thickness(0, 0, 0, 22);
            root.Children.Add(hint);

            return root;
        }

        // ================= Moving between slides =================

        void Pause(bool on)
        {
            player.Pause(on);

            if (on && pausedAt == null)
                pausedAt = DateTime.Now;
            else if (!on && pausedAt is DateTime since)
            {
                pausedFor += DateTime.Now - since;
                pausedAt = null;
            }
        }

        // On or back: a step of the slide's countdown, or else a slide
        void Move(bool forward)
        {
            if (countdown is { Step: >= 0 } c)
            {
                int target = c.Step + (forward ? 1 : -1);

                if (target >= 0 && target < c.Ends.Length)
                {
                    // The clock moves to the step's start, so the progress and what follows agree
                    double start = target == 0 ? 0 : c.Ends[target - 1];
                    slideStarted += TimeSpan.FromSeconds(Elapsed - start);
                    c.Step = target;
                    c.Enter(target);
                    return;
                }
            }

            Go(index + (forward ? 1 : -1));
        }

        // Time on this slide, less any pause: by the clock, so a busy moment can't slow it
        double Elapsed => ((pausedAt ?? DateTime.Now) - slideStarted - pausedFor).TotalSeconds;

        void Go(int next)
        {
            if (next < 0 || next >= slides.Count || next == index)
                return;

            bool forward = next > index;
            index = next;
            slideStarted = DateTime.Now;
            pausedFor = TimeSpan.Zero;
            pausedAt = null;
            countdown = null;
            playingChip = null;
            player.FadeOut();

            for (int i = 0; i < fills.Count; i++)
                ((ScaleTransform)fills[i].RenderTransform).ScaleX = i < index ? 1 : 0;

            // The scenes cross-fade
            // The slide's colours, for its words and the frame's progress and name
            look = slides[index].Look;
            brand.Foreground = new SolidColorBrush(Color.FromArgb(220, look.Ink.R, look.Ink.G, look.Ink.B));

            for (int i = 0; i < fills.Count; i++)
            {
                fills[i].Background = new SolidColorBrush(look.Ink);
                tracks[i].Background = new SolidColorBrush(Color.FromArgb(70, look.Ink.R, look.Ink.G, look.Ink.B));
            }

            var scene = slides[index].Scene();
            scene.Opacity = 0;
            backgrounds.Children.Add(scene);
            scene.BeginAnimation(OpacityProperty, Ease(0, 1, 650));

            var before = shownScene;
            shownScene = scene;

            if (before != null)
            {
                var fade = Ease(1, 0, 650);
                fade.Completed += (s, e) => backgrounds.Children.Remove(before);
                before.BeginAnimation(OpacityProperty, fade);
            }

            // The old slide slides away; the new one slides in
            var leaving = shown;

            if (leaving != null)
            {
                var shift = new TranslateTransform();
                leaving.RenderTransform = shift;
                leaving.IsHitTestVisible = false;
                shift.BeginAnimation(TranslateTransform.XProperty, Ease(0, (forward ? -60 : 60) * u, 320));
                var gone = Ease(1, 0, 280);
                gone.Completed += (s, e) => stage.Children.Remove(leaving);
                leaving.BeginAnimation(OpacityProperty, gone);
            }

            var slide = slides[index].Slide();
            var group = new TransformGroup();
            var scale = new ScaleTransform(0.96, 0.96);
            var move = new TranslateTransform((forward ? 70 : -70) * u, 0);
            group.Children.Add(scale);
            group.Children.Add(move);
            slide.RenderTransform = group;
            slide.RenderTransformOrigin = new Point(0.5, 0.5);
            slide.Opacity = 0;
            stage.Children.Add(slide);

            move.BeginAnimation(TranslateTransform.XProperty, Ease((forward ? 70 : -70) * u, 0, 520));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Ease(0.96, 1, 520));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Ease(0.96, 1, 520));
            slide.BeginAnimation(OpacityProperty, Ease(0, 1, 420, delay: 80));
            shown = slide;
        }

        void Tick()
        {
            // A press whose release was missed (it ended outside the window) doesn't hold it paused
            if (pausedAt != null && Mouse.LeftButton == MouseButtonState.Released)
                Pause(false);

            // The last slide (the summary) stays
            if (pausedAt != null || index < 0 || index >= slides.Count - 1)
                return;

            double elapsed = Elapsed;

            if (countdown is { } c && c.StepAt(elapsed) is int step && step != c.Step)
            {
                c.Step = step;
                c.Enter(step);
            }

            double seconds = countdown?.Seconds ?? SlideSeconds;
            ((ScaleTransform)fills[index].RenderTransform).ScaleX = Math.Clamp(elapsed / seconds, 0, 1);

            if (elapsed >= seconds)
                Go(index + 1);
        }

        // ================= The looks: a flat colour, an accent, the ink words are in =================

        sealed record Look(Color Paper, Color Accent, Color Ink);

        static Color C(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        static readonly Color Black = C(0x121212), White = Colors.White;
        static readonly Look Night = new(Black, C(0xC6F432), White);                  // lime on black
        static readonly Look Bubblegum = new(C(0xFF4F9A), C(0x2A0B5E), C(0x2A0B5E));  // violet on pink
        static readonly Look Cream = new(C(0xF4EBDD), C(0xFF5A1F), Black);            // orange on cream
        static readonly Look Cobalt = new(C(0x2340FF), C(0xFFE14D), White);           // yellow on blue
        static readonly Look Lime = new(C(0xC6F432), Black, Black);                   // black on lime
        static readonly Look Forest = new(C(0x0E5C4A), C(0xFFB3D9), White);           // pink on green
        static readonly Look Tangerine = new(C(0xFF6B2C), C(0x2A0B5E), Black);        // violet on orange
        static readonly Look Grape = new(C(0x6A2BE0), C(0xC6F432), White);            // lime on purple

        // A look from a picture's colour: deep paper, a bright accent of the same colour
        static Look From(Color colour) => new(AlbumPalette.Tone(colour, 0.24, 0.5, 0.95), AlbumPalette.Tone(colour, 0.74, 0.7, 1), White);

        Look look = Night;

        // ================= The slides =================

        void BuildSlides()
        {
            var period = year.Period;
            var artist = period.Artists.FirstOrDefault();
            var artistArt = artist != null ? cover(artist.Cover) : null;
            var artistColour = artistArt != null ? AlbumPalette.From(artistArt).Primary
                : artist != null ? GeneratedCover.Colour(artist.Name) : C(0x6E46C8);

            void Add(Look l, Func<FrameworkElement> slide, Func<FrameworkElement> scene) => slides.Add((slide, scene, l));

            Add(Bubblegum, Minutes, () => scenes.Flat(Bubblegum.Paper, C(0xFF8FC1), Motif.Rings));

            // Each count on its own, then the best of it
            if (period.Genres.Count > 0)
            {
                Add(Forest, GenreCount, () => scenes.Flat(Forest.Paper, C(0x177A63), Motif.Blobs));
                var theme = GenreTheme.For(period.Genres[0].Genre);
                Add(new Look(theme.Middle, theme.Accent, White), () => Genres(theme), () => scenes.Genre(theme));
            }

            if (artist != null)
            {
                Add(Tangerine, ArtistCount, () => scenes.Flat(Tangerine.Paper, C(0xFF8F5C), Motif.Squiggle));
                var artistLook = From(artistColour);
                Add(artistLook, TopArtist, () => scenes.Flat(artistLook.Paper, AlbumPalette.Tone(artistColour, 0.36, 0.5, 0.95), Motif.Squiggle));
                Add(new Look(Black, Night.Accent, White), TopArtists, () => scenes.Flat(Black, Black, Motif.None));
            }

            if (period.Songs.Count > 0)
            {
                Add(Cream, SongCount, () => scenes.Flat(Cream.Paper, C(0xFFC9A6), Motif.Burst));
                Add(new Look(Black, Night.Accent, White), TopSongs, () => scenes.Flat(Black, Black, Motif.None));
            }

            if (period.Albums.Count > 0)
            {
                Add(Grape, AlbumCount, () => scenes.Flat(Grape.Paper, C(0x7D45EA), Motif.Rings));
                Add(Cobalt, TopAlbums, () => scenes.Flat(Cobalt.Paper, C(0x3B5BFF), Motif.Stripes));
            }

            Add(Lime, Summary, () => scenes.Flat(Lime.Paper, C(0xB4E21C), Motif.Burst));
        }

        // ---- Type that moves: lines rise from behind a mask, big things slam in, wide things fit ----

        // The line rises into view from just below its own foot
        FrameworkElement Rise(FrameworkElement content, int delay)
        {
            var mask = new Border { ClipToBounds = true, Child = content, HorizontalAlignment = content.HorizontalAlignment };
            var shift = new TranslateTransform(0, 400 * u);
            content.RenderTransform = shift;

            mask.Loaded += (s, e) =>
            {
                double from = Math.Max(20 * u, content.ActualHeight * 1.05);
                shift.BeginAnimation(TranslateTransform.YProperty, Ease(from, 0, 700, delay, new QuinticEase { EasingMode = EasingMode.EaseOut }));
            };

            return mask;
        }

        // Big, then down to size with a thump
        T Slam<T>(T element, int delay, double from = 1.6) where T : UIElement
        {
            var scale = new ScaleTransform(from, from);
            element.RenderTransform = scale;
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            element.Opacity = 0;

            var thump = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
            element.BeginAnimation(OpacityProperty, Ease(0, 1, 160, delay));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Ease(from, 1, 520, delay, thump));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Ease(from, 1, 520, delay, thump));
            return element;
        }

        // As wide as there's room for, never wider
        static Viewbox Fit(UIElement content) => new()
        {
            Child = content,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        static TextBlock Coloured(TextBlock text, Color colour)
        {
            text.Foreground = new SolidColorBrush(colour);
            return text;
        }

        StackPanel Stack(double left = 30, double top = 0, double right = 30, double bottom = 0, VerticalAlignment alignment = VerticalAlignment.Center) => new()
        {
            VerticalAlignment = alignment,
            Margin = new Thickness(left * u, top * u, right * u, bottom * u)
        };

        T Spaced<T>(T element, double top) where T : FrameworkElement
        {
            element.Margin = new Thickness(element.Margin.Left, top * u, element.Margin.Right, element.Margin.Bottom);
            return element;
        }

        // A picture on a block of colour set off behind it; square unless it's round
        FrameworkElement Picture(Ranked item, double size, Color block, bool round = false)
        {
            var holder = new Grid { Width = (size + 14) * u, Height = (size + 14) * u, HorizontalAlignment = HorizontalAlignment.Left };
            holder.Children.Add(new Border
            {
                Width = size * u,
                Height = size * u,
                Background = new SolidColorBrush(block),
                CornerRadius = new CornerRadius(round ? size * u / 2 : 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom
            });

            var art = Square(Art(item, size, round), round);
            art.HorizontalAlignment = HorizontalAlignment.Left;
            art.VerticalAlignment = VerticalAlignment.Top;
            holder.Children.Add(art);
            return holder;
        }

        // Covers with square corners, as on a poster
        static FrameworkElement Square(FrameworkElement art, bool round = false)
        {
            if (!round && art is Border frame)
            {
                frame.CornerRadius = new CornerRadius(0);
                frame.Clip = null;
            }

            return art;
        }

        // ---- The minutes, as big as they'll go ----

        FrameworkElement Minutes()
        {
            var panel = Stack(top: 10);
            panel.Children.Add(Rise(Text("You listened for", 30, FontWeights.Black, 1), 150));

            var number = Text("0", 150, FontWeights.Black, 1);
            number.Margin = new Thickness(-4 * u, -14 * u, 0, -22 * u);
            panel.Children.Add(Fit(Slam(number, 500, from: 1.3)));
            CountUp(number, Math.Round(year.Total.TotalMinutes), v => v.ToString("N0"), 550, 1700);

            panel.Children.Add(Rise(Text("minutes.", 56, FontWeights.Black, 1), 900));

            string time = year.Total.TotalDays >= 1
                ? $"That's {year.Total.Days} day{(year.Total.Days == 1 ? "" : "s")} and {year.Total.Hours} hour{(year.Total.Hours == 1 ? "" : "s")} of music, back to back."
                : $"That's {Math.Floor(year.Total.TotalHours):N0} hours of music, back to back.";
            panel.Children.Add(Spaced(Rise(Text(time, 20, FontWeights.Bold, 0.9, wrap: true), 1900), 20));

            if (year.BusiestDay is DateTime day)
            {
                panel.Children.Add(Spaced(Rise(Text("YOUR BIGGEST DAY", 12, FontWeights.Black, 0.75), 2500), 30));
                panel.Children.Add(Rise(Text($"{day:dddd, MMM d}", 26, FontWeights.Black, 1), 2600));
                panel.Children.Add(Rise(Text($"{ListeningStats.Duration(year.BusiestDayTime)} of music in one day.", 16, FontWeights.SemiBold, 0.85), 2700));
            }

            return Page(panel);
        }

        // ---- Counts, each its own slide: a lead-in, the number as big as it goes, what it means ----

        FrameworkElement Count(string lead, int count, string unit, string line, string? more = null)
        {
            var panel = Stack(top: 10);
            panel.Children.Add(Rise(Text(lead, 30, FontWeights.Black, 1), 150));

            var number = Coloured(Text("0", 190, FontWeights.Black, 1), look.Accent);
            number.Margin = new Thickness(-6 * u, -20 * u, 0, -30 * u);
            panel.Children.Add(Fit(Slam(number, 500, from: 1.3)));
            CountUp(number, count, v => v.ToString("N0"), 550, 1500);

            panel.Children.Add(Rise(Fit(Text(unit, 60, FontWeights.Black, 1)), 950));
            panel.Children.Add(Spaced(Rise(Text(line, 22, FontWeights.Black, 1, wrap: true), 1700), 26));

            if (more != null)
                panel.Children.Add(Spaced(Rise(Text(more, 17, FontWeights.SemiBold, 0.85, wrap: true), 2100), 8));

            return Page(panel);
        }

        FrameworkElement GenreCount()
        {
            var genres = year.Period.Genres;
            string line = genres.Count > 1
                ? $"From {genres[0].Genre} to {genres[^1].Genre}, and everything between."
                : "You found your sound and stayed in it.";
            return Count("You explored", year.Genres, year.Genres == 1 ? "genre." : "genres.", line, "But one of them came out on top.");
        }

        FrameworkElement ArtistCount()
        {
            string line = year.Artists >= 200 ? "You didn't stick to one lane."
                : year.Artists >= 50 ? "A wide mix, with a few you kept coming back to."
                : "You know exactly what you like.";
            return Count("You listened to", year.Artists, year.Artists == 1 ? "artist." : "artists.", line, "One of them, more than any other.");
        }

        FrameworkElement SongCount()
        {
            string more = year.Period.PeakHour is int hour
                ? $"{year.Period.Plays:N0} plays in all, most of them around {Hour(hour)}."
                : $"{year.Period.Plays:N0} plays in all.";
            return Count("You played", year.Songs, year.Songs == 1 ? "song." : "different songs.", "Some once. Some on repeat.", more);
        }

        FrameworkElement AlbumCount() =>
            Count("Your music came from", year.Albums, year.Albums == 1 ? "album." : "albums.",
                "A few you kept going back to.", "These are the ones.");

        static string Hour(int hour) => hour == 0 ? "12 AM" : hour < 12 ? $"{hour} AM" : hour == 12 ? "12 PM" : $"{hour - 12} PM";

        // ---- 4. The genre, over its own scene ----

        FrameworkElement Genres(GenreTheme theme)
        {
            var genres = year.Period.Genres.Take(5).ToList();
            double known = Math.Max(1, year.Period.Genres.Sum(g => g.Time.TotalSeconds));
            var panel = Stack(top: 20);

            panel.Children.Add(Rise(Text("Your top genre was", 26, FontWeights.Black, 1), 150));

            var top = Coloured(Text(genres[0].Genre.ToUpperInvariant(), 110, FontWeights.Black, 1), theme.Accent);
            top.Margin = new Thickness(-3 * u, -6 * u, 0, -14 * u);
            panel.Children.Add(Fit(Slam(top, 500)));

            panel.Children.Add(Rise(Text($"{genres[0].Time.TotalSeconds / known:P0} of everything you played.", 19, FontWeights.Bold, 0.9), 1000));

            for (int i = 1; i < genres.Count; i++)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42 * u) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                row.Children.Add(Coloured(Text((i + 1).ToString(), 30, FontWeights.Black, 1), theme.Accent));

                var name = Text(genres[i].Genre, 30, FontWeights.Black, 1, trim: true);
                Grid.SetColumn(name, 1);
                row.Children.Add(name);

                var share = Text($"{genres[i].Time.TotalSeconds / known:P0}", 18, FontWeights.Bold, 0.75);
                share.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(share, 2);
                row.Children.Add(share);

                row.Margin = new Thickness(0, i == 1 ? 30 * u : 6 * u, 0, 0);
                panel.Children.Add(Rise(row, 1300 + i * 180));
            }

            return Page(panel);
        }

        // ---- 5. The top artist ----

        FrameworkElement TopArtist()
        {
            var artist = year.Period.Artists[0];
            var panel = Stack(top: 30);

            panel.Children.Add(Rise(Text("Your top artist was", 26, FontWeights.Black, 1), 150));

            var picture = Picture(artist, 250, look.Accent);
            picture.Margin = new Thickness(0, 20 * u, 0, 18 * u);
            panel.Children.Add(Slam(picture, 450, from: 1.25));

            var name = Text(artist.Name.ToUpperInvariant(), 80, FontWeights.Black, 1);
            name.Margin = new Thickness(-2 * u, -8 * u, 0, -12 * u);
            panel.Children.Add(Rise(Fit(name), 900));

            var minutes = new StackPanel { Orientation = Orientation.Horizontal };
            var number = Coloured(Text("0", 26, FontWeights.Black, 1), look.Accent);
            minutes.Children.Add(number);
            minutes.Children.Add(Coloured(Text(" minutes together.", 26, FontWeights.Black, 1), look.Accent));
            panel.Children.Add(Spaced(Rise(minutes, 1300), 8));
            CountUp(number, Math.Round(artist.Time.TotalMinutes), v => v.ToString("N0"), 1350, 1200);

            var favourite = year.Period.Songs.FirstOrDefault(s => string.Equals(s.Artist, artist.Name, StringComparison.OrdinalIgnoreCase));

            if (favourite != null)
                panel.Children.Add(Spaced(Rise(Text($"On repeat: {favourite.Name}.", 18, FontWeights.Bold, 0.9, trim: true), 2000), 16));

            if (artist.FirstHeard is DateTime first)
                panel.Children.Add(Rise(Text($"You first played them on {first:MMMM d}.", 18, FontWeights.Bold, 0.9), 2200));

            return Page(panel);
        }

        // A part of the year's listening, as a share of it all
        string ShareOf(IEnumerable<Ranked> items) =>
            year.Total.TotalSeconds > 0 ? (items.Sum(i => i.Time.TotalSeconds) / year.Total.TotalSeconds).ToString("P0") : "–";

        // ---- 6, 7. Top artists and songs: a countdown, 5 to 1, each playing ----

        FrameworkElement TopArtists()
        {
            var top = year.Period.Artists.Take(5).ToList();
            Func<Ranked, string> detail = r => $"{Math.Round(r.Time.TotalMinutes):N0} minutes";

            return CountdownList("Your top artists", top, round: true, detail,
                r => year.Period.Songs.FirstOrDefault(s => s.Artist == r.Name)?.Name,
                accent => RankedList("Your top artists", top, round: true, detail,
                    $"Together, they were {ShareOf(top)} of everything you played.", accent, titled: false));
        }

        FrameworkElement TopSongs()
        {
            var top = year.Period.Songs.Take(5).ToList();
            int plays = top.Sum(t => t.Plays);
            Func<Ranked, string> detail = r => r.Plays > 0
                ? $"{r.Plays} play{(r.Plays == 1 ? "" : "s")} · {Math.Round(r.Time.TotalMinutes):N0} min"
                : $"{Math.Round(r.Time.TotalMinutes):N0} min";

            return CountdownList("Your top songs", top, round: false, detail, r => null,
                accent => RankedList("Your top songs", top, round: false, detail,
                    plays > 0 ? $"You played these {plays} times between them." : $"Together, they were {ShareOf(top)} of your listening.",
                    accent, titled: false));
        }

        // Each in turn over a flat colour of its own picture, its rank huge behind it, its preview
        // playing; the next pushes it aside. Then the list whole. A click goes a step on, or back.
        FrameworkElement CountdownList(string title, IReadOnlyList<Ranked> items, bool round,
            Func<Ranked, string> detail, Func<Ranked, string?> topSong, Func<Color, FrameworkElement> list)
        {
            var page = new Grid();
            var backdrop = new Grid();
            var heroes = new Grid();
            var listHolder = new Grid();
            page.Children.Add(backdrop);
            page.Children.Add(heroes);

            var heading = Rise(Text(title, 34, FontWeights.Black, 1), 100);
            heading.VerticalAlignment = VerticalAlignment.Top;
            heading.HorizontalAlignment = HorizontalAlignment.Left;
            heading.Margin = new Thickness(26 * u, 58 * u, 26 * u, 0);
            page.Children.Add(heading);
            page.Children.Add(listHolder);

            int n = items.Count;
            var ends = new double[n + 1];
            double at = 0;

            for (int i = 0; i < n; i++)
                ends[i] = at += i == n - 1 ? NumberOneSeconds : StepSeconds;

            ends[n] = at + ListSeconds;

            var looks = items.Select(item => cover(item.Cover) is { } art ? From(AlbumPalette.From(art).Primary)
                : From(GeneratedCover.Colour(item.Artist ?? item.Name))).ToList();

            FrameworkElement? hero = null, shownList = null, shownBackdrop = null;

            void Leave(FrameworkElement element, Panel from, double toX)
            {
                element.IsHitTestVisible = false;
                var shift = new TranslateTransform();
                element.RenderTransform = shift;
                shift.BeginAnimation(TranslateTransform.XProperty, Ease(0, toX * u, 380, easing: new CubicEase { EasingMode = EasingMode.EaseIn }));
                var gone = Ease(1, 0, 340);
                gone.Completed += (s, e) => from.Children.Remove(element);
                element.BeginAnimation(OpacityProperty, gone);
            }

            void Paint(Color paper)
            {
                var before = shownBackdrop;

                if (before != null)
                {
                    var fade = Ease(1, 0, 500);
                    fade.Completed += (s, e) => backdrop.Children.Remove(before);
                    before.BeginAnimation(OpacityProperty, fade);
                }

                shownBackdrop = new Border { Background = new SolidColorBrush(paper), Opacity = 0 };
                backdrop.Children.Add(shownBackdrop);
                shownBackdrop.BeginAnimation(OpacityProperty, Ease(0, 1, 420));
            }

            countdown = new Countdown
            {
                Ends = ends,
                Enter = step =>
                {
                    if (hero != null)
                    {
                        Leave(hero, heroes, step < n ? -120 : 0);
                        hero = null;
                    }

                    if (step < n)
                    {
                        if (shownList != null)
                        {
                            Leave(shownList, listHolder, 0);
                            shownList = null;
                        }

                        int at = n - 1 - step;
                        var item = items[at];
                        var chip = NowPlaying();
                        Paint(looks[at].Paper);
                        hero = Hero(item, n - step, round, detail(item), topSong(item), chip, looks[at].Accent);
                        heroes.Children.Add(hero);
                        playingChip = chip;
                        PlayPreview(item, chip);
                    }
                    else
                    {
                        // The list whole, in the number one's colours; its song plays on
                        shownList = list(looks[0].Accent);
                        listHolder.Children.Add(shownList);
                    }
                }
            };

            return page;
        }

        // One of the countdown: its rank huge behind, the picture on a block of colour, the name big
        FrameworkElement Hero(Ranked item, int rank, bool round, string detail, string? topSong, FrameworkElement chip, Color accent)
        {
            var hero = new Grid();

            var number = Coloured(Text(rank.ToString(), 380, FontWeights.Black, 1), accent);
            number.HorizontalAlignment = HorizontalAlignment.Right;
            number.VerticalAlignment = VerticalAlignment.Top;
            number.Margin = new Thickness(0, 40 * u, 4 * u, 0);
            hero.Children.Add(Slam(number, 0, from: 1.35));

            var panel = Stack(left: 26, right: 26, bottom: 44, alignment: VerticalAlignment.Bottom);

            if (rank == 1)
                panel.Children.Add(Rise(Coloured(Text("YOUR NUMBER ONE", 14, FontWeights.Black, 1), accent), 200));

            var picture = Picture(item, 210, accent, round);
            picture.Margin = new Thickness(0, 8 * u, 0, 16 * u);
            panel.Children.Add(Slam(picture, 160, from: 1.2));

            var name = Text(item.Name.ToUpperInvariant(), 46, FontWeights.Black, 1, wrap: true);
            name.MaxHeight = 46 * u * 2.1;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.LineHeight = 46 * u;
            name.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            panel.Children.Add(Rise(name, 380));

            var under = item.Artist ?? (topSong != null ? "♪  " + topSong : null);

            if (under != null)
                panel.Children.Add(Spaced(Rise(Text(under, 19, FontWeights.Bold, 0.9, trim: true), 480), 4));

            panel.Children.Add(Spaced(Rise(Coloured(Text(detail.ToUpperInvariant(), 14, FontWeights.Black, 1), accent), 580), 10));

            chip.Margin = new Thickness(0, 12 * u, 0, 0);
            chip.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(chip);

            hero.Children.Add(panel);
            return hero;
        }

        // "Playing" with a little equalizer; shown once the preview plays
        FrameworkElement NowPlaying()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var bars = new StackPanel { Orientation = Orientation.Horizontal, Height = 13 * u, VerticalAlignment = VerticalAlignment.Center };

            for (int i = 0; i < 4; i++)
            {
                var bar = new Border
                {
                    Width = 3 * u,
                    Height = 13 * u,
                    Margin = new Thickness(1 * u, 0, 1 * u, 0),
                    Background = new SolidColorBrush(look.Ink),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    RenderTransformOrigin = new Point(0.5, 1)
                };
                var scale = new ScaleTransform(1, 0.4);
                bar.RenderTransform = scale;
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(320 + i * 90))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                });
                bars.Children.Add(bar);
            }

            row.Children.Add(bars);
            var words = Text("PLAYING A PREVIEW", 11.5, FontWeights.Black, 0.85);
            words.Margin = new Thickness(8 * u, 0, 0, 0);
            words.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(words);
            row.Visibility = Visibility.Collapsed;
            return row;
        }

        // ---- 8. Top albums ----

        FrameworkElement TopAlbums()
        {
            var top = year.Period.Albums.Take(5).ToList();
            return RankedList("Your top albums", top, round: false,
                r => $"{Math.Round(r.Time.TotalMinutes):N0} minutes",
                $"{year.Albums:N0} albums in all, and these five were {ShareOf(top)} of it.", look.Accent);
        }

        // A title, five rows filling the card (a big rank in the accent, the picture, the name; the
        // first larger), and a closing line
        FrameworkElement RankedList(string title, IReadOnlyList<Ranked> items, bool round, Func<Ranked, string> detail,
            string closing, Color accent, bool titled = true)
        {
            var layout = new Grid { Margin = new Thickness(26 * u, 58 * u, 26 * u, 30 * u) };
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Untitled, the title's room is kept (the countdown's own title stays above)
            var heading = Text(title, 34, FontWeights.Black, 1);
            heading.Margin = new Thickness(0, 0, 0, 10 * u);

            if (titled)
                layout.Children.Add(Rise(heading, 100));
            else
            {
                heading.Opacity = 0;
                layout.Children.Add(heading);
            }

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                bool first = i == 0;
                double size = first ? 104 : 66;

                layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(first ? 1.5 : 1, GridUnitType.Star) });

                var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48 * u) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((size + 14) * u) });
                row.ColumnDefinitions.Add(new ColumnDefinition());

                var number = Coloured(Text((i + 1).ToString(), first ? 54 : 36, FontWeights.Black, 1), accent);
                number.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(number);

                var art = Square(Art(item, size, round), round);
                art.HorizontalAlignment = HorizontalAlignment.Left;
                art.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(art, 1);
                row.Children.Add(art);

                var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                words.Children.Add(Text(item.Name, first ? 24 : 18, FontWeights.Black, 1, trim: true));

                if (item.Artist != null)
                    words.Children.Add(Text(item.Artist, first ? 16 : 14, FontWeights.SemiBold, 0.8, trim: true));

                var amount = Text(detail(item).ToUpperInvariant(), 11.5, FontWeights.Black, 0.65, trim: true);
                amount.Margin = new Thickness(0, 4 * u, 0, 0);
                words.Children.Add(amount);

                Grid.SetColumn(words, 2);
                row.Children.Add(words);
                Grid.SetRow(row, i + 1);
                layout.Children.Add(Revealed(row, 300 + i * 130, fromX: 60));
            }

            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var closingLine = Rise(Text(closing, 20, FontWeights.Black, 1, wrap: true), 300 + items.Count * 130 + 200);
            closingLine.Margin = new Thickness(0, 14 * u, 0, 0);
            Grid.SetRow(closingLine, items.Count + 1);
            layout.Children.Add(closingLine);

            return Page(layout);
        }

        // ---- 9. The card to keep ----

        FrameworkElement Summary()
        {
            var panel = Stack(left: 26, top: 58, right: 26, alignment: VerticalAlignment.Top);

            var title = Text($"My {year.Year}\nin music", 44, FontWeights.Black, 1);
            title.LineHeight = 46 * u;
            title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            panel.Children.Add(Rise(title, 100));

            // The top artist, big, beside the top albums' covers
            var top = new Grid { Margin = new Thickness(0, 18 * u, 0, 18 * u) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition());

            if (year.Period.Artists.FirstOrDefault() is { } artist)
                top.Children.Add(Picture(artist, 150, look.Ink));

            var covers = new UniformGrid { Rows = 2, Columns = 2, Margin = new Thickness(14 * u, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };

            foreach (var album in year.Period.Albums.Take(4))
            {
                var tile = Square(Art(album, 74, round: false));
                tile.Margin = new Thickness(0, 0, 6 * u, 6 * u);
                covers.Children.Add(tile);
            }

            Grid.SetColumn(covers, 1);
            top.Children.Add(covers);
            panel.Children.Add(Slam(top, 300, from: 1.1));

            panel.Children.Add(Rise(Figures(new FrameworkElement[]
            {
                NameList("Top artists", year.Period.Artists.Take(5).Select(a => a.Name)),
                NameList("Top songs", year.Period.Songs.Take(5).Select(s => s.Name))
            }), 600));

            var facts = Figures(new[]
            {
                Figure("Minutes listened", Math.Round(year.Total.TotalMinutes).ToString("N0"), 30),
                Figure("Top genre", year.Period.Genres.Count > 0 ? year.Period.Genres[0].Genre : "–", 30)
            });
            var factsLine = Rise(facts, 850);
            factsLine.Margin = new Thickness(0, 20 * u, 0, 0);
            panel.Children.Add(factsLine);

            var grid = Page(panel);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(26 * u, 0, 0, 28 * u)
            };

            buttons.Children.Add(Pill("Save & copy picture", true, SaveSummary));
            var again = Pill("Watch again", false, () => Go(0));
            again.Margin = new Thickness(10 * u, 0, 0, 0);
            buttons.Children.Add(again);
            grid.Children.Add(Revealed(buttons, 1100));

            savedNote.FontSize = 12 * u;
            savedNote.Foreground = new SolidColorBrush(look.Ink);
            savedNote.Opacity = 0;
            savedNote.HorizontalAlignment = HorizontalAlignment.Left;
            savedNote.VerticalAlignment = VerticalAlignment.Bottom;
            savedNote.Margin = new Thickness(30 * u, 0, 0, 10 * u);
            grid.Children.Add(savedNote);

            return grid;
        }

        StackPanel NameList(string title, IEnumerable<string> names)
        {
            var list = new StackPanel();
            list.Children.Add(Text(title.ToUpperInvariant(), 11, FontWeights.Bold, 0.7));

            int i = 1;
            foreach (var name in names)
            {
                var line = Text($"{i++}  {name}", 15, FontWeights.SemiBold, 1, trim: true);
                line.Margin = new Thickness(0, 5 * u, 0, 0);
                list.Children.Add(line);
            }

            return list;
        }

        // A small capitals label over a value, and maybe a line under it
        StackPanel Figure(string label, string value, double size, string? under = null, bool centred = false)
        {
            var figure = new StackPanel();
            var alignment = centred ? HorizontalAlignment.Center : HorizontalAlignment.Left;

            var name = Text(label.ToUpperInvariant(), 11, FontWeights.Bold, 0.6);
            name.HorizontalAlignment = alignment;
            figure.Children.Add(name);

            var big = Text(value, size, FontWeights.Black, 1, trim: true);
            big.HorizontalAlignment = alignment;
            big.Margin = new Thickness(0, 2 * u, 0, 0);
            figure.Children.Add(big);

            if (under != null)
            {
                var small = Text(under, 13, FontWeights.SemiBold, 0.7, trim: true);
                small.HorizontalAlignment = alignment;
                figure.Children.Add(small);
            }

            return figure;
        }

        // Side by side, in equal columns, a hairline between each
        Grid Figures(FrameworkElement[] cells)
        {
            var grid = new Grid();

            for (int i = 0; i < cells.Length; i++)
            {
                if (i > 0)
                {
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(29 * u) });
                    var line = new Border { Width = Math.Max(1, u), Background = new SolidColorBrush(Color.FromArgb(80, look.Ink.R, look.Ink.G, look.Ink.B)) };
                    Grid.SetColumn(line, grid.ColumnDefinitions.Count - 1);
                    grid.Children.Add(line);
                }

                grid.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(cells[i], grid.ColumnDefinitions.Count - 1);
                grid.Children.Add(cells[i]);
            }

            return grid;
        }

        // A hairline across
        Border Rule(double top = 0, double bottom = 0) => new()
        {
            Height = Math.Max(1, u),
            Background = new SolidColorBrush(Color.FromArgb(80, look.Ink.R, look.Ink.G, look.Ink.B)),
            Margin = new Thickness(0, top * u, 0, bottom * u)
        };

        // The summary as a picture: saved in Pictures\Islet and copied, ready to share
        void SaveSummary()
        {
            try
            {
                const double Scale = 2.5;
                card.UpdateLayout();

                var picture = new RenderTargetBitmap((int)(cardWidth * Scale), (int)(cardHeight * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
                var visual = new DrawingVisual();

                using (var dc = visual.RenderOpen())
                {
                    dc.PushClip(new RectangleGeometry(new Rect(0, 0, cardWidth, cardHeight), 28 * u, 28 * u));
                    dc.DrawRectangle(new VisualBrush(card), null, new Rect(0, 0, cardWidth, cardHeight));
                }

                picture.Render(visual);
                picture.Freeze();

                string folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Islet");
                Directory.CreateDirectory(folder);
                string file = System.IO.Path.Combine(folder, $"Islet {year.Year} in music.png");

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(picture));
                using (var stream = File.Create(file))
                    encoder.Save(stream);

                Clipboard.SetImage(picture);
                Note("Saved in Pictures\\Islet, and copied");
            }
            catch (Exception ex)
            {
                Log.Error("Saving the year in music picture failed", ex);
                Note("Couldn't save the picture");
            }
        }

        void Note(string text)
        {
            savedNote.Text = text;
            var show = new DoubleAnimationUsingKeyFrames();
            show.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200))));
            show.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2600))));
            show.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(3200))));
            savedNote.BeginAnimation(OpacityProperty, show);
        }

        // ================= Pieces =================

        Grid Page(FrameworkElement content, string? footer = null)
        {
            var page = new Grid();
            page.Children.Add(content);

            if (footer != null)
            {
                var foot = Text(footer, 14, FontWeights.SemiBold, 0.75);
                foot.HorizontalAlignment = HorizontalAlignment.Center;
                foot.VerticalAlignment = VerticalAlignment.Bottom;
                foot.Margin = new Thickness(0, 0, 0, 34 * u);
                page.Children.Add(Revealed(foot, 1500));
            }

            return page;
        }

        StackPanel Column(VerticalAlignment alignment) => new()
        {
            VerticalAlignment = alignment,
            Margin = new Thickness(30 * u, 56 * u, 30 * u, 40 * u)
        };

        TextBlock Text(string text, double size, FontWeight weight, double opacity, bool wrap = false, bool trim = false, bool scaled = true) => new()
        {
            Text = text,
            FontSize = scaled ? size * u : size,
            FontWeight = weight,
            FontFamily = new FontFamily(DisplayFont),
            Foreground = new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), look.Ink.R, look.Ink.G, look.Ink.B)),
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = trim ? TextTrimming.CharacterEllipsis : TextTrimming.None
        };

        TextBlock Glyph(string glyph, double size, double opacity, bool scaled = true) => new()
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = scaled ? size * u : size,
            Foreground = new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), look.Ink.R, look.Ink.G, look.Ink.B))
        };

        // A cover or photo, round for artists; the drawn stand-in when there's no picture
        FrameworkElement Art(Ranked item, double size, bool round)
        {
            double s = size * u;
            var image = cover(item.Cover);
            var radius = round ? s / 2 : Math.Max(6 * u, s * 0.14);
            var frame = new Border { Width = s, Height = s, CornerRadius = new CornerRadius(radius) };
            frame.Clip = new RectangleGeometry(new Rect(0, 0, s, s), radius, radius);

            if (image != null)
            {
                frame.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            }
            else
            {
                var (background, initials) = GeneratedCover.For(item.Name, item.Artist);
                frame.Background = background;
                frame.Child = new TextBlock
                {
                    Text = initials,
                    FontSize = s * 0.34,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            return frame;
        }

        Border Pill(string text, bool primary, Action click)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 14 * u,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(primary ? look.Paper : look.Ink)
            };

            var pill = new Border
            {
                Background = new SolidColorBrush(primary ? look.Ink : Color.FromArgb(40, look.Ink.R, look.Ink.G, look.Ink.B)),
                CornerRadius = new CornerRadius(22 * u),
                Padding = new Thickness(20 * u, 11 * u, 20 * u, 11 * u),
                Child = label,
                Cursor = Cursors.Hand
            };

            pill.MouseEnter += (s, e) => pill.Opacity = 0.85;
            pill.MouseLeave += (s, e) => pill.Opacity = 1;
            pill.MouseLeftButtonDown += (s, e) => e.Handled = true;
            pill.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                click();
            };

            return pill;
        }

        // ================= Motion =================

        static DoubleAnimation Ease(double from, double to, int ms, int delay = 0, IEasingFunction? easing = null) => new(from, to, TimeSpan.FromMilliseconds(ms))
        {
            BeginTime = TimeSpan.FromMilliseconds(delay),
            EasingFunction = easing ?? new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };

        T Revealed<T>(T element, int delay, double fromX = 0, double fromY = 24) where T : UIElement
        {
            Reveal(element, delay, fromX, fromY);
            return element;
        }

        void Reveal(UIElement element, int delay, double fromX = 0, double fromY = 24)
        {
            var shift = new TranslateTransform(fromX * u, fromX == 0 ? fromY * u : 0);
            element.RenderTransform = shift;
            element.Opacity = 0;

            var settle = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
            element.BeginAnimation(OpacityProperty, Ease(0, 1, 450, delay));

            if (fromX != 0)
                shift.BeginAnimation(TranslateTransform.XProperty, Ease(fromX * u, 0, 650, delay, settle));
            else
                shift.BeginAnimation(TranslateTransform.YProperty, Ease(fromY * u, 0, 650, delay, settle));
        }

        void Pop(UIElement element, int delay, double from = 0.5)
        {
            var scale = new ScaleTransform(from, from);
            element.RenderTransform = scale;
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            element.Opacity = 0;

            var bounce = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut };
            element.BeginAnimation(OpacityProperty, Ease(0, 1, 350, delay));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Ease(from, 1, 750, delay, bounce));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Ease(from, 1, 750, delay, bounce));
        }

        // A value eased from 0 to 1 over the time given, handed to apply as it goes
        void Animate(int delay, int duration, Action<double> apply)
        {
            var started = DateTime.Now.AddMilliseconds(delay);
            var ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };

            ticker.Tick += (s, e) =>
            {
                double t = (DateTime.Now - started).TotalMilliseconds / duration;

                if (t < 0)
                    return;

                t = Math.Min(1, t);
                apply(1 - Math.Pow(1 - t, 3));

                if (t >= 1)
                    ticker.Stop();
            };

            apply(0);
            ticker.Start();
        }

        void CountUp(TextBlock text, double to, Func<double, string> format, int delay, int duration) =>
            Animate(delay, duration, t => text.Text = format(to * t));
    }
}
