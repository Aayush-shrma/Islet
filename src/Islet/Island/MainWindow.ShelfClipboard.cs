using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Islet
{
    public partial class MainWindow
    {
        // ================= The shelf's Clipboard tab =================
        //
        // The shelf has two tabs: its files (screenshots land there too) and the text copied
        // lately, so a copy is a click away without opening Settings or the history window.

        /// <summary>Recent copies shown on the tab; the rest are in the full history window.</summary>
        const int ClipTabItems = 40;

        bool clipTab;

        // Copying a card again moves it to the front; waiting a moment first lets "Copied" be seen
        readonly System.Windows.Threading.DispatcherTimer clipRebuildTimer = new() { Interval = TimeSpan.FromSeconds(1.3) };
        DateTime clipCopiedAt = DateTime.MinValue;

        // Worth opening the shelf for: clipboard history is on and has something in it
        bool ClipTabUseful => Settings.ClipboardHistoryEnabled && clipboardHistory.Items.Count > 0;

        void SetUpShelfClipboard()
        {
            clipboardHistory.Changed += () => Dispatcher.BeginInvoke(ClipboardChanged);

            clipRebuildTimer.Tick += (s, e) =>
            {
                clipRebuildTimer.Stop();
                ClipboardChanged();
            };

            Closed += (s, e) => clipRebuildTimer.Stop();
        }

        void ClipboardChanged()
        {
            ShowShelfPill();

            if (surface != Surface.Shelf || !clipTab)
                return;

            if (DateTime.UtcNow - clipCopiedAt < clipRebuildTimer.Interval)
            {
                clipRebuildTimer.Stop();
                clipRebuildTimer.Start();
                return;
            }

            // Nothing left anywhere: the shelf closes, as it does when its last file goes
            if (!ShelfHasSomething && shelfOpen && !shelfDragOver)
            {
                CloseShelf();
                return;
            }

            BuildClipItems();
        }

        void ShelfTabFiles_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ShowShelfTab(clipboard: false);
        }

        void ShelfTabClip_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ShowShelfTab(clipboard: true);
        }

        void ShowShelfTab(bool clipboard)
        {
            bool changed = clipTab != clipboard;
            clipTab = clipboard;

            var on = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255));
            ShelfTabFiles.Background = clipboard ? Brushes.Transparent : on;
            ShelfTabClip.Background = clipboard ? on : Brushes.Transparent;

            ShelfScroller.Visibility = clipboard ? Visibility.Collapsed : Visibility.Visible;
            ClipOpenAll.Visibility = clipboard && Settings.ClipboardHistoryEnabled ? Visibility.Visible : Visibility.Collapsed;
            ShelfDragAll.Visibility = !clipboard && shelf.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

            if (clipboard)
                BuildClipItems();
            else
                ClipEmpty.Visibility = ClipScroller.Visibility = Visibility.Collapsed;

            // Each tab starts at its beginning
            if (changed)
            {
                shelfScroll.Snap(0);
                ActiveShelfScroller.ScrollToHorizontalOffset(0);
            }

            ShowScrollArrows();
        }

        void BuildClipItems()
        {
            ClipItems.Children.Clear();

            int total = clipboardHistory.Items.Count;
            ClipCount.Text = Settings.ClipboardHistoryEnabled && total > 0 ? total.ToString() : "";

            if (!Settings.ClipboardHistoryEnabled || total == 0)
            {
                ClipScroller.Visibility = Visibility.Collapsed;
                ClipEmpty.Visibility = Visibility.Visible;
                ClipEmptyText.Text = Settings.ClipboardHistoryEnabled
                    ? "Nothing copied yet. Text you copy shows up here."
                    : "Clipboard history is off.";
                ClipTurnOn.Visibility = Settings.ClipboardHistoryEnabled ? Visibility.Collapsed : Visibility.Visible;
                ShowScrollArrows();
                return;
            }

            ClipEmpty.Visibility = Visibility.Collapsed;
            ClipScroller.Visibility = Visibility.Visible;

            foreach (var entry in clipboardHistory.Search(null).Take(ClipTabItems))
                ClipItems.Children.Add(ClipCard(entry));

            Dispatcher.BeginInvoke(ShowScrollArrows, System.Windows.Threading.DispatcherPriority.Loaded);
        }

        FrameworkElement ClipCard(ClipboardEntry entry)
        {
            var idle = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
            var hover = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255));

            var text = new TextBlock
            {
                Text = ClipPreview.Of(entry.Text),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 44,
                LineHeight = 14.5,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };

            var when = new TextBlock
            {
                Text = (entry.Pinned ? "îœ˜  " : "") + ClipPreview.Ago(entry.CopiedAt, DateTime.UtcNow),
                FontSize = 9.5,
                FontFamily = new FontFamily("Segoe UI, Segoe Fluent Icons, Segoe MDL2 Assets"),
                Foreground = new SolidColorBrush(Color.FromArgb(128, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Bottom
            };

            var grid = new Grid();
            grid.Children.Add(text);
            grid.Children.Add(when);

            var card = new Border
            {
                Width = 150,
                Height = 70,
                CornerRadius = new CornerRadius(12),
                Background = idle,
                Padding = new Thickness(9, 7, 9, 6),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                ToolTip = "Click to copy again",
                Child = grid
            };

            card.MouseEnter += (s, e) => card.Background = hover;
            card.MouseLeave += (s, e) => card.Background = idle;
            card.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;

                if (CopyClip(entry.Text))
                    FlashCopied(card, when);
            };
            card.ContextMenu = ClipMenu(entry, card, when);
            return card;
        }

        ContextMenu ClipMenu(ClipboardEntry entry, Border card, TextBlock when)
        {
            var menu = new ContextMenu();

            void Add(string header, Action action)
            {
                var item = new MenuItem { Header = header };
                item.Click += (s, e) => action();
                menu.Items.Add(item);
            }

            Add("Copy", () => { if (CopyClip(entry.Text)) FlashCopied(card, when); });
            Add(entry.Pinned ? "Unpin" : "Pin (never expires)", () => clipboardHistory.SetPinned(entry.Id, !entry.Pinned));
            menu.Items.Add(new Separator());
            Add("Remove", () => clipboardHistory.Remove(entry.Id));

            // Keeps the shelf open while the menu is up
            menu.Opened += (s, e) => shelfWatch.Stop();
            menu.Closed += (s, e) => { if (shelfOpen) shelfWatch.Start(); };
            return menu;
        }

        static bool CopyClip(string text)
        {
            // The clipboard can be busy for a moment with another app
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    return true;
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    Thread.Sleep(50);
                }
            }

            Log.Info("The clipboard stayed busy, so a copy from the shelf didn't go through");
            return false;
        }

        // "Copied" for a moment in place of the time, and a little pulse
        void FlashCopied(Border card, TextBlock when)
        {
            clipCopiedAt = DateTime.UtcNow;
            string before = when.Text;
            when.Text = "Copied";
            when.Foreground = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58));

            card.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(260)));

            var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            back.Tick += (s, e) =>
            {
                back.Stop();
                when.Text = before;
                when.Foreground = new SolidColorBrush(Color.FromArgb(128, 255, 255, 255));
            };
            back.Start();
        }

        void ClipOpenAll_Click(object sender, RoutedEventArgs e)
        {
            CloseShelf();
            OpenClipboardHistory();
        }

        void ClipTurnOn_Click(object sender, RoutedEventArgs e)
        {
            Settings.ClipboardHistoryEnabled = true;
            Settings.Save();
        }
    }

    /// <summary>How a copy is shown on the shelf's Clipboard tab.</summary>
    public static class ClipPreview
    {
        /// <summary>Runs of spaces, tabs and line breaks become one space, so more of the text fits.</summary>
        public static string Of(string text)
        {
            var preview = System.Text.RegularExpressions.Regex.Replace(text.Length > 400 ? text[..400] : text, @"\s+", " ").Trim();
            return preview;
        }

        /// <summary>"Just now", "5m ago", "3h ago", "2d ago".</summary>
        public static string Ago(DateTime copiedUtc, DateTime nowUtc)
        {
            var age = nowUtc - copiedUtc;

            if (age < TimeSpan.FromMinutes(1))
                return "Just now";

            if (age < TimeSpan.FromHours(1))
                return $"{(int)age.TotalMinutes}m ago";

            if (age < TimeSpan.FromDays(1))
                return $"{(int)age.TotalHours}h ago";

            return $"{(int)age.TotalDays}d ago";
        }
    }
}
