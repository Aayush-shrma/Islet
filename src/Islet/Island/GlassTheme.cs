using System.Windows;
using System.Windows.Media;

namespace Islet
{
    /// <summary>
    /// The Glass theme: a see-through pane, a little lighter at the top as if lit from above,
    /// faintly tinted by the cover's colour, with a thin bright rim along its upper edge.
    ///
    /// It's drawn rather than blurred: Windows' blur-behind covers a window's whole rectangle,
    /// and the island's window is much larger than the island, so it would blur a box around it.
    /// The pane is kept dark enough for white text to read over a bright desktop.
    /// </summary>
    public static class GlassTheme
    {
        /// <summary>How see-through the pane is at its top and bottom (0–255).</summary>
        public const byte TopAlpha = 150, BottomAlpha = 178;

        public static Brush Background(Color tint)
        {
            var top = Mix(Color.FromRgb(74, 74, 86), tint, 0.18);
            var bottom = Mix(Color.FromRgb(22, 22, 30), tint, 0.12);

            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(TopAlpha, top.R, top.G, top.B), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(BottomAlpha, bottom.R, bottom.G, bottom.B), 1));
            brush.Freeze();
            return brush;
        }

        /// <summary>Bright at the top edge, fading out down the sides.</summary>
        public static readonly Brush Rim = CreateRim();

        static Brush CreateRim()
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, 255, 255, 255), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 255, 255, 255), 0.5));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x0C, 255, 255, 255), 1));
            brush.Freeze();
            return brush;
        }

        /// <summary><paramref name="share"/> of the way from <paramref name="a"/> to <paramref name="b"/>.</summary>
        public static Color Mix(Color a, Color b, double share)
        {
            share = Math.Clamp(share, 0, 1);
            byte Lerp(byte x, byte y) => (byte)Math.Round(x + (y - x) * share);
            return Color.FromRgb(Lerp(a.R, b.R), Lerp(a.G, b.G), Lerp(a.B, b.B));
        }
    }
}
