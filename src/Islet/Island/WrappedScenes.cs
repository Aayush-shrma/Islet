using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Islet
{
    /// <summary>How a genre looks: its colours, an accent, and the kind of scene drawn behind it.</summary>
    public sealed record GenreTheme(string Name, Color Top, Color Middle, Color Bottom, Color Accent, GenreScene Scene)
    {
        /// <summary>The theme for a genre's name, as the catalog has it ("Hip-Hop/Rap", "Alternative"…).</summary>
        public static GenreTheme For(string genre)
        {
            string g = genre.ToLowerInvariant();
            bool Has(params string[] words) => words.Any(w => g.Contains(w));

            static Color C(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

            if (Has("metal", "hardcore"))
                return new(genre, C(0x050507), C(0x1E1F26), C(0x4A4E5A), C(0xC9D1E0), GenreScene.Shards);

            if (Has("rock", "punk", "grunge"))
                return new(genre, C(0x14030A), C(0x5E0B15), C(0xB3122E), C(0xFFD23F), GenreScene.Lightning);

            if (Has("hip-hop", "hip hop", "rap", "trap", "grime"))
                return new(genre, C(0x0B0B0B), C(0x2A2208), C(0x6B5410), C(0xF5C518), GenreScene.Stripes);

            if (Has("electronic", "dance", "house", "techno", "edm", "trance", "dubstep", "synth"))
                return new(genre, C(0x0D0221), C(0x2D0B59), C(0xC71E8E), C(0x2DE2E6), GenreScene.Grid);

            if (Has("k-pop", "j-pop", "pop"))
                return new(genre, C(0xFF5F9E), C(0xB06AB3), C(0x4FC3F7), C(0xFFFFFF), GenreScene.Bubbles);

            if (Has("jazz", "blues", "soul", "r&b", "funk", "gospel"))
                return new(genre, C(0x0A0F2C), C(0x23185C), C(0x5A2D82), C(0xF7B267), GenreScene.Spotlights);

            if (Has("classical", "soundtrack", "opera", "orchestral", "instrumental", "piano"))
                return new(genre, C(0x1A140B), C(0x3D2F17), C(0x7A5C2E), C(0xF2D49B), GenreScene.Arcs);

            if (Has("latin", "reggae", "reggaeton", "salsa", "afro", "world", "bollywood", "worldwide"))
                return new(genre, C(0xFF6B35), C(0xF7931E), C(0x2EC4B6), C(0xFFFFFF), GenreScene.Confetti);

            if (Has("alternative", "indie", "folk", "country", "singer", "songwriter", "americana", "acoustic"))
                return new(genre, C(0x14363E), C(0x2E6B5E), C(0xE07A3F), C(0xFFE3B3), GenreScene.Waves);

            return new(genre, C(0x0F2027), C(0x203A43), C(0x2C5364), C(0x9BE7FF), GenreScene.Aurora);
        }
    }

    /// <summary>The shapes on a flat slide.</summary>
    public enum Motif { None, Burst, Rings, Blobs, Stripes, Squiggle }

    public enum GenreScene { Aurora, Lightning, Shards, Stripes, Grid, Bubbles, Spotlights, Arcs, Confetti, Waves }

    /// <summary>
    /// The backgrounds the year in music is played over: a flat colour with big shapes moving on it
    /// (a starburst, rings, balls, stripes, a squiggle), and a drawn scene for the top genre.
    /// </summary>
    sealed class WrappedScenes
    {
        readonly double w, h, u;
        readonly Random random = new(7);

        public WrappedScenes(double width, double height)
        {
            w = width;
            h = height;
            u = width / 420;
        }

        static Color C(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        static Color A(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

        Grid Base(Color top, Color middle, Color bottom)
        {
            var scene = new Grid { Width = w, Height = h, ClipToBounds = true, IsHitTestVisible = false };
            scene.Background = new LinearGradientBrush
            {
                StartPoint = new Point(0.15, 0),
                EndPoint = new Point(0.85, 1),
                GradientStops = { new(top, 0), new(middle, 0.55), new(bottom, 1) }
            };
            return scene;
        }

        static DoubleAnimation Loop(double from, double to, double seconds, bool reverse = true, double begin = 0) => new(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = reverse,
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = TimeSpan.FromSeconds(begin),
            EasingFunction = reverse ? new SineEase { EasingMode = EasingMode.EaseInOut } : null
        };

        // A soft dark fade at the foot, so text at the bottom always reads
        void Shade(Grid scene, byte alpha = 120)
        {
            scene.Children.Add(new Border
            {
                Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(alpha, 0, 0, 0), 90)
            });
        }

        // ================= Flat: one bold colour, big shapes moving on it =================

        /// <summary>A flat colour with big shapes of another moving on it, kept to the edges.</summary>
        public FrameworkElement Flat(Color paper, Color shape, Motif motif)
        {
            var scene = new Grid { Width = w, Height = h, ClipToBounds = true, IsHitTestVisible = false, Background = new SolidColorBrush(paper) };
            var canvas = new Canvas();
            scene.Children.Add(canvas);
            var fill = new SolidColorBrush(shape);

            void Drift(UIElement element, double dx, double dy, double seconds)
            {
                var move = new TranslateTransform();
                element.RenderTransform = move;
                move.BeginAnimation(TranslateTransform.XProperty, Loop(0, dx, seconds));
                move.BeginAnimation(TranslateTransform.YProperty, Loop(0, dy, seconds * 1.3));
            }

            switch (motif)
            {
                case Motif.Burst:
                {
                    // A starburst turning, low in the corner, and a ball across from it
                    double r = w * 0.42;
                    var star = new Polygon { Fill = fill, RenderTransformOrigin = new Point(0.5, 0.5) };
                    int points = 14;

                    for (int i = 0; i < points * 2; i++)
                    {
                        double angle = Math.PI * i / points;
                        double radius = i % 2 == 0 ? r : r * 0.78;
                        star.Points.Add(new Point(r + radius * Math.Cos(angle), r + radius * Math.Sin(angle)));
                    }

                    Canvas.SetLeft(star, w * 1.0 - r);
                    Canvas.SetTop(star, h * 1.02 - r);
                    var turn = new RotateTransform();
                    star.RenderTransform = turn;
                    turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(60)) { RepeatBehavior = RepeatBehavior.Forever });
                    canvas.Children.Add(star);

                    var ball = new Ellipse { Width = w * 0.3, Height = w * 0.3, Fill = fill };
                    Canvas.SetLeft(ball, -w * 0.1);
                    Canvas.SetTop(ball, h * 0.06);
                    Drift(ball, 18 * u, 26 * u, 5);
                    canvas.Children.Add(ball);
                    break;
                }

                case Motif.Rings:
                {
                    // Thick rings from the top corner, breathing
                    for (int i = 0; i < 5; i++)
                    {
                        double size = w * (0.5 + i * 0.36);
                        var ring = new Ellipse { Width = size, Height = size, Stroke = fill, StrokeThickness = 16 * u, Opacity = 1 - i * 0.16, RenderTransformOrigin = new Point(0.5, 0.5) };
                        Canvas.SetLeft(ring, w * 1.02 - size / 2);
                        Canvas.SetTop(ring, h * 0.98 - size / 2);
                        var grow = new ScaleTransform(1, 1);
                        ring.RenderTransform = grow;
                        grow.BeginAnimation(ScaleTransform.ScaleXProperty, Loop(1, 1.06, 2.2, begin: i * 0.25));
                        grow.BeginAnimation(ScaleTransform.ScaleYProperty, Loop(1, 1.06, 2.2, begin: i * 0.25));
                        canvas.Children.Add(ring);
                    }

                    break;
                }

                case Motif.Blobs:
                {
                    // Big balls at the foot and the corner, drifting
                    var spots = new (double X, double Y, double Size)[] { (0.62, 0.78, 0.9), (-0.2, 0.9, 0.55), (0.86, -0.08, 0.34) };

                    foreach (var (x, y, size) in spots)
                    {
                        var blob = new Ellipse { Width = w * size, Height = w * size, Fill = fill };
                        Canvas.SetLeft(blob, w * x);
                        Canvas.SetTop(blob, h * y);
                        Drift(blob, (random.NextDouble() - 0.5) * 40 * u, (random.NextDouble() - 0.5) * 40 * u, 4 + random.NextDouble() * 3);
                        canvas.Children.Add(blob);
                    }

                    break;
                }

                case Motif.Stripes:
                {
                    // Wide diagonal bands sliding along the foot
                    var band = new Canvas { Width = w * 3, Height = h * 0.5 };
                    double stripe = 34 * u;

                    for (double x = 0; x < w * 3; x += stripe * 2.2)
                    {
                        var bar = new Rectangle { Width = stripe, Height = h * 0.9, Fill = fill };
                        Canvas.SetLeft(bar, x);
                        band.Children.Add(bar);
                    }

                    band.RenderTransform = new TransformGroup
                    {
                        Children = { new SkewTransform(-28, 0), new TranslateTransform() }
                    };
                    ((TranslateTransform)((TransformGroup)band.RenderTransform).Children[1])
                        .BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-w, -w + stripe * 2.2 * 4, TimeSpan.FromSeconds(6)) { RepeatBehavior = RepeatBehavior.Forever });
                    band.Clip = new RectangleGeometry(new Rect(-w * 2, 0, w * 6, h * 0.36));
                    Canvas.SetTop(band, h * 0.72);
                    canvas.Children.Add(band);
                    break;
                }

                case Motif.Squiggle:
                {
                    // A fat wavy line running across the foot
                    var line = new Polyline { Stroke = fill, StrokeThickness = 26 * u, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                    double wave = w * 0.5;

                    for (double x = 0; x <= w * 3; x += 6 * u)
                        line.Points.Add(new Point(x, Math.Sin(x / wave * Math.PI * 2) * 34 * u));

                    var move = new TranslateTransform();
                    line.RenderTransform = move;
                    move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -wave, TimeSpan.FromSeconds(3)) { RepeatBehavior = RepeatBehavior.Forever });
                    Canvas.SetLeft(line, -w * 0.2);
                    Canvas.SetTop(line, h * 0.9);
                    canvas.Children.Add(line);

                    var second = new Polyline { Stroke = fill, StrokeThickness = 14 * u, StrokeLineJoin = PenLineJoin.Round, Opacity = 0.55 };

                    foreach (var point in line.Points)
                        second.Points.Add(new Point(point.X, -point.Y * 0.7));

                    var back = new TranslateTransform();
                    second.RenderTransform = back;
                    back.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-wave, 0, TimeSpan.FromSeconds(4)) { RepeatBehavior = RepeatBehavior.Forever });
                    Canvas.SetLeft(second, -w * 0.4);
                    Canvas.SetTop(second, h * 0.06);
                    canvas.Children.Add(second);
                    break;
                }
            }

            return scene;
        }

        // ================= Genres: a scene for the top genre =================

        public FrameworkElement Genre(GenreTheme theme)
        {
            var scene = Base(theme.Top, theme.Middle, theme.Bottom);
            var canvas = new Canvas();
            scene.Children.Add(canvas);

            switch (theme.Scene)
            {
                case GenreScene.Lightning: Lightning(canvas, theme.Accent); break;
                case GenreScene.Shards: Shards(canvas, theme.Accent); break;
                case GenreScene.Stripes: Stripes(canvas, theme.Accent); break;
                case GenreScene.Grid: SynthGrid(canvas, theme.Accent); break;
                case GenreScene.Bubbles: Bubbles(canvas); break;
                case GenreScene.Spotlights: Spotlights(canvas, theme.Accent); break;
                case GenreScene.Arcs: Arcs(canvas, theme.Accent); break;
                case GenreScene.Confetti: Confetti(canvas); break;
                case GenreScene.Waves: Waves(canvas, theme.Accent); break;
                default: Aurora(canvas, theme.Accent); break;
            }

            Shade(scene, 90);
            return scene;
        }

        void Lightning(Canvas canvas, Color accent)
        {
            var storm = new Ellipse
            {
                Width = w * 1.4,
                Height = w * 1.1,
                Fill = new RadialGradientBrush(Color.FromArgb(120, 255, 40, 60), Color.FromArgb(0, 255, 40, 60)),
                RenderTransform = new TranslateTransform(-w * 0.2, h * 0.45)
            };
            storm.BeginAnimation(UIElement.OpacityProperty, Loop(0.5, 1, 2.2));
            canvas.Children.Add(storm);

            for (int b = 0; b < 5; b++)
            {
                double x = w * (0.05 + 0.22 * b) + random.NextDouble() * 30 * u, y = -10;
                var points = new PointCollection { new(x, y) };

                while (y < h * 0.8)
                {
                    x += (random.NextDouble() - 0.5) * 70 * u;
                    y += 30 * u + random.NextDouble() * 40 * u;
                    points.Add(new Point(x, y));
                }

                var bolt = new Polyline
                {
                    Points = points,
                    Stroke = new SolidColorBrush(accent),
                    StrokeThickness = (b % 2 == 0 ? 4 : 2.5) * u,
                    StrokeLineJoin = PenLineJoin.Miter,
                    Effect = new DropShadowEffect { Color = accent, BlurRadius = 24, ShadowDepth = 0, Opacity = 1 },
                    Opacity = 0
                };

                // A flash, a flicker, then dark, again and again
                // Always faintly there; now and then a flash and a flicker
                var flash = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(b * 0.9) };
                flash.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.28, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                flash.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.1))));
                flash.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.4, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.18))));
                flash.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.26))));
                flash.KeyFrames.Add(new LinearDoubleKeyFrame(0.28, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.1))));
                flash.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.28, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3.4))));
                bolt.BeginAnimation(UIElement.OpacityProperty, flash);
                canvas.Children.Add(bolt);
            }
        }

        void Shards(Canvas canvas, Color accent)
        {
            for (int i = 0; i < 14; i++)
            {
                double x = random.NextDouble() * w, y = random.NextDouble() * h, s = (30 + random.Next(80)) * u;
                var shard = new Polygon
                {
                    Points = { new(0, 0), new(s * 0.35, s), new(-s * 0.2, s * 0.7) },
                    Fill = new LinearGradientBrush(A(accent, 90), A(accent, 10), 70),
                    Stroke = new SolidColorBrush(A(accent, 120)),
                    StrokeThickness = 1
                };

                var turn = new RotateTransform(random.Next(360));
                var group = new TransformGroup { Children = { turn, new TranslateTransform(x, y) } };
                shard.RenderTransform = group;
                turn.BeginAnimation(RotateTransform.AngleProperty, Loop(turn.Angle, turn.Angle + 25, 5 + random.NextDouble() * 4));
                canvas.Children.Add(shard);
            }
        }

        void Stripes(Canvas canvas, Color accent)
        {
            var stripes = new Canvas { Width = w * 3, Height = h * 2 };

            for (int i = 0; i < 16; i++)
            {
                stripes.Children.Add(new Rectangle
                {
                    Width = 26 * u,
                    Height = h * 2.2,
                    Fill = new SolidColorBrush(A(accent, (byte)(i % 3 == 0 ? 120 : 40))),
                    RenderTransform = new TranslateTransform(i * 70 * u, -h * 0.2)
                });
            }

            var slide = new TranslateTransform();
            stripes.RenderTransform = new TransformGroup { Children = { new RotateTransform(-28), slide } };
            slide.BeginAnimation(TranslateTransform.XProperty, Loop(-w * 0.6, -w * 0.6 + 70 * u * 3, 6, reverse: false));
            Canvas.SetLeft(stripes, -w * 0.2);
            canvas.Children.Add(stripes);

            // A crown of light at the top
            canvas.Children.Add(new Ellipse
            {
                Width = w * 1.2,
                Height = w * 0.8,
                Fill = new RadialGradientBrush(A(accent, 90), A(accent, 0)),
                RenderTransform = new TranslateTransform(-w * 0.1, -w * 0.4)
            });
        }

        void SynthGrid(Canvas canvas, Color accent)
        {
            double horizon = h * 0.58;

            // The sun, striped, setting
            double sun = w * 0.7;
            var disc = new Ellipse
            {
                Width = sun,
                Height = sun,
                Fill = new LinearGradientBrush(C(0xFFD319), C(0xFF2975), 90),
                Effect = new DropShadowEffect { Color = C(0xFF2975), BlurRadius = 60, ShadowDepth = 0, Opacity = 0.9 }
            };
            Canvas.SetLeft(disc, w / 2 - sun / 2);
            Canvas.SetTop(disc, horizon - sun * 0.72);
            canvas.Children.Add(disc);

            for (int i = 0; i < 6; i++)
            {
                var gap = new Rectangle { Width = sun, Height = (3 + i * 1.6) * u, Fill = new SolidColorBrush(C(0x2D0B59)) };
                Canvas.SetLeft(gap, w / 2 - sun / 2);
                Canvas.SetTop(gap, horizon - sun * 0.4 + i * 14 * u);
                canvas.Children.Add(gap);
            }

            // The floor: lines running to the horizon, and rows rolling towards you
            var floor = new Canvas { Width = w, Height = h - horizon, ClipToBounds = true, Background = new SolidColorBrush(C(0x0D0221)) };
            Canvas.SetTop(floor, horizon);
            var line = new SolidColorBrush(accent);

            for (int i = -10; i <= 10; i++)
                floor.Children.Add(new Line { X1 = w / 2 + i * 8 * u, Y1 = 0, X2 = w / 2 + i * 70 * u, Y2 = h - horizon, Stroke = line, StrokeThickness = 1.2, Opacity = 0.7 });

            var rows = new Canvas();
            for (int i = 0; i < 12; i++)
            {
                double y = Math.Pow(i / 11.0, 2) * (h - horizon);
                rows.Children.Add(new Line { X1 = 0, Y1 = y, X2 = w, Y2 = y, Stroke = line, StrokeThickness = 1.2, Opacity = 0.7 });
            }

            var roll = new TranslateTransform();
            rows.RenderTransform = roll;
            roll.BeginAnimation(TranslateTransform.YProperty, Loop(0, (h - horizon) / 11.0, 1.2, reverse: false));
            floor.Children.Add(rows);
            floor.Effect = new DropShadowEffect { Color = accent, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9 };
            canvas.Children.Add(floor);
        }

        void Bubbles(Canvas canvas)
        {
            for (int i = 0; i < 16; i++)
            {
                double s = (20 + random.Next(70)) * u, x = random.NextDouble() * w;
                var bubble = new Ellipse
                {
                    Width = s,
                    Height = s,
                    Fill = new RadialGradientBrush(Color.FromArgb(10, 255, 255, 255), Color.FromArgb(70, 255, 255, 255)) { GradientOrigin = new Point(0.3, 0.3) },
                    Stroke = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
                    StrokeThickness = 1.2
                };

                var move = new TranslateTransform(x, h);
                bubble.RenderTransform = move;
                double seconds = 6 + random.NextDouble() * 6;
                move.BeginAnimation(TranslateTransform.YProperty, Loop(h + s, -s, seconds, reverse: false, begin: random.NextDouble() * seconds));
                move.BeginAnimation(TranslateTransform.XProperty, Loop(x, x + 24 * u, 2.5, begin: random.NextDouble()));
                canvas.Children.Add(bubble);
            }
        }

        void Spotlights(Canvas canvas, Color accent)
        {
            for (int i = 0; i < 3; i++)
            {
                var light = new Polygon
                {
                    Points = { new(0, 0), new(-w * 0.35, h * 1.1), new(w * 0.35, h * 1.1) },
                    Fill = new LinearGradientBrush(A(i == 1 ? accent : Colors.White, 90), A(Colors.White, 0), 90),
                    Opacity = 0.7
                };

                var swing = new RotateTransform(-20 + i * 20);
                light.RenderTransform = new TransformGroup { Children = { swing, new TranslateTransform(w * (0.2 + i * 0.3), -20 * u) } };
                swing.BeginAnimation(RotateTransform.AngleProperty, Loop(-18 + i * 14, 8 + i * 8, 4 + i, begin: i * 0.7));
                canvas.Children.Add(light);
            }

            // Haze, low down
            canvas.Children.Add(new Rectangle
            {
                Width = w,
                Height = h * 0.4,
                Fill = new LinearGradientBrush(Color.FromArgb(0, 255, 255, 255), Color.FromArgb(40, 255, 255, 255), 90),
                RenderTransform = new TranslateTransform(0, h * 0.6)
            });
        }

        void Arcs(Canvas canvas, Color accent)
        {
            for (int i = 0; i < 8; i++)
            {
                double s = w * (0.5 + i * 0.22);
                var arc = new Ellipse
                {
                    Width = s,
                    Height = s,
                    Stroke = new SolidColorBrush(A(accent, (byte)(110 - i * 10))),
                    StrokeThickness = (i % 2 == 0 ? 2 : 1) * u,
                    StrokeDashArray = new DoubleCollection { 6, 3 + i }
                };

                var turn = new RotateTransform();
                arc.RenderTransform = turn;
                arc.RenderTransformOrigin = new Point(0.5, 0.5);
                turn.BeginAnimation(RotateTransform.AngleProperty, Loop(0, i % 2 == 0 ? 360 : -360, 40 + i * 6, reverse: false));
                Canvas.SetLeft(arc, w / 2 - s / 2);
                Canvas.SetTop(arc, h * 1.02 - s / 2);
                canvas.Children.Add(arc);
            }
        }

        void Confetti(Canvas canvas)
        {
            Color[] colours = { C(0xFFFFFF), C(0xFFE66D), C(0xFF6B6B), C(0x4ECDC4), C(0x1A535C) };

            for (int i = 0; i < 34; i++)
            {
                double x = random.NextDouble() * w;
                var piece = new Rectangle
                {
                    Width = (6 + random.Next(6)) * u,
                    Height = (10 + random.Next(8)) * u,
                    Fill = new SolidColorBrush(colours[i % colours.Length]),
                    RadiusX = 2,
                    RadiusY = 2
                };

                var turn = new RotateTransform(random.Next(360));
                var move = new TranslateTransform(x, -20);
                piece.RenderTransform = new TransformGroup { Children = { turn, move } };
                double seconds = 4 + random.NextDouble() * 4;
                move.BeginAnimation(TranslateTransform.YProperty, Loop(-30 * u, h + 30 * u, seconds, reverse: false, begin: random.NextDouble() * seconds));
                move.BeginAnimation(TranslateTransform.XProperty, Loop(x, x + 40 * u, 1.6 + random.NextDouble(), begin: random.NextDouble()));
                turn.BeginAnimation(RotateTransform.AngleProperty, Loop(0, 360, 1.5 + random.NextDouble() * 2, reverse: false));
                canvas.Children.Add(piece);
            }
        }

        void Waves(Canvas canvas, Color accent)
        {
            for (int layer = 0; layer < 4; layer++)
            {
                var figure = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true };
                double amplitude = (14 + layer * 6) * u, length = w * 0.8;

                for (double x = 0; x <= w * 2.2; x += 12 * u)
                    figure.Segments.Add(new LineSegment(new Point(x, Math.Sin(x / length * 2 * Math.PI + layer) * amplitude), true));

                figure.Segments.Add(new LineSegment(new Point(w * 2.2, h), true));
                figure.Segments.Add(new LineSegment(new Point(0, h), true));

                var wave = new Path
                {
                    Data = new PathGeometry { Figures = { figure } },
                    Fill = new SolidColorBrush(A(layer % 2 == 0 ? accent : Colors.White, (byte)(28 + layer * 14)))
                };

                var drift = new TranslateTransform(0, h * (0.5 + layer * 0.12));
                wave.RenderTransform = drift;
                drift.BeginAnimation(TranslateTransform.XProperty, Loop(0, -length, 6 + layer * 2, reverse: false));
                canvas.Children.Add(wave);
            }
        }

        void Aurora(Canvas canvas, Color accent)
        {
            Color[] colours = { accent, C(0x7CFFCB), C(0xB388FF) };

            for (int i = 0; i < 3; i++)
            {
                double s = w * 1.2;
                var blob = new Ellipse { Width = s, Height = s * 0.6, Fill = new RadialGradientBrush(A(colours[i], 110), A(colours[i], 0)) };
                var move = new TranslateTransform(-w * 0.1, h * (0.05 + i * 0.25));
                blob.RenderTransform = move;
                move.BeginAnimation(TranslateTransform.XProperty, Loop(-w * 0.3, w * 0.1, 7 + i * 2));
                canvas.Children.Add(blob);
            }
        }

    }
}
