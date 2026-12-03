using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Islet
{
    public partial class MainWindow
    {
        // ================= Wireless device batteries =================
        //
        // Headphones, mice and keyboards on Bluetooth: their charge when they connect, a warning when
        // one runs low, and all of them in the right-click menu under Devices.

        readonly DispatcherTimer batteryTimer = new() { Interval = TimeSpan.FromMinutes(5) };

        IReadOnlyList<DeviceBattery> batteries = Array.Empty<DeviceBattery>();

        // The lowest level each device has been warned about, until it's charged again
        readonly Dictionary<string, int> batteryWarned = new(StringComparer.OrdinalIgnoreCase);

        bool readingBatteries;

        bool BatteryOn => Settings.ShowDeviceBattery;

        void SetUpBattery()
        {
            batteryTimer.Tick += async (s, e) => await RefreshBatteriesAsync();
            Closed += (s, e) => batteryTimer.Stop();
        }

        // Called from ApplySettings
        void SyncBattery()
        {
            if (!BatteryOn)
            {
                batteryTimer.Stop();
                batteries = Array.Empty<DeviceBattery>();
                return;
            }

            if (!batteryTimer.IsEnabled)
            {
                batteryTimer.Start();
                _ = RefreshBatteriesAsync();
            }
        }

        async Task RefreshBatteriesAsync()
        {
            if (!BatteryOn || readingBatteries)
                return;

            readingBatteries = true;

            try
            {
                // Off the UI thread: finding devices and asking each one takes a moment
                batteries = await Task.Run(BluetoothBattery.ReadAsync);
            }
            catch (Exception ex)
            {
                Log.Error("Reading device batteries failed", ex);
            }
            finally
            {
                readingBatteries = false;
            }

            WarnLowBatteries();
        }

        void WarnLowBatteries()
        {
            foreach (var device in batteries)
            {
                if (BatteryRules.Recharged(device.Percent))
                {
                    batteryWarned.Remove(device.Name);
                    continue;
                }

                int? already = batteryWarned.TryGetValue(device.Name, out int level) ? level : null;

                if (BatteryRules.Warning(device.Percent, already) is not int due)
                    continue;

                batteryWarned[device.Name] = due;

                Enqueue(new NotifyItem(
                    "Battery",
                    device.Name,
                    $"{device.Percent}% left. Time to charge it.",
                    null,
                    device.Percent <= 10 ? Color.FromRgb(255, 69, 58) : Color.FromRgb(255, 159, 10),
                    BatteryRules.BatteryGlyph(device.Percent)[0],
                    () => { }));
            }
        }

        DeviceBattery? BatteryOf(string name) =>
            batteries.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

        // A device just connected: its charge, once Windows has it (a few seconds after connecting)
        async Task ShowBatteryAfterConnectAsync(string name)
        {
            if (!BatteryOn)
                return;

            var before = BatteryOf(name);

            await Task.Delay(TimeSpan.FromSeconds(6));
            await RefreshBatteriesAsync();

            // Already said with "Connected" from what was known; only a new level is worth showing again
            if (BatteryOf(name) is DeviceBattery now && (before == null || before.Percent != now.Percent) && Settings.ShowSystemStatus)
                ShowDevice(now.Name, DeviceChange.Connected);
        }

        void BuildDevicesMenu()
        {
            MenuDevices.Visibility = BatteryOn ? Visibility.Visible : Visibility.Collapsed;
            MenuDevices.Items.Clear();

            if (!BatteryOn)
                return;

            foreach (var device in batteries)
            {
                MenuDevices.Items.Add(new MenuItem
                {
                    Header = device.Name,
                    InputGestureText = $"{device.Percent}%",
                    Icon = new TextBlock { Text = BatteryRules.Glyph(device.Kind), Style = (Style)FindResource("MenuGlyph") },
                    Foreground = device.Percent <= 20 ? new SolidColorBrush(Color.FromRgb(255, 159, 10)) : Brushes.White,
                    StaysOpenOnClick = true
                });
            }

            if (batteries.Count == 0)
                MenuDevices.Items.Add(new MenuItem
                {
                    Header = readingBatteries ? "Looking…" : "No battery levels found",
                    IsEnabled = false
                });

            MenuDevices.Items.Add(new Separator { Style = (Style)FindResource("IslandMenuSeparator") });

            var refresh = new MenuItem
            {
                Header = "Check again",
                Icon = new TextBlock { Text = "", Style = (Style)FindResource("MenuGlyph") }
            };
            refresh.Click += async (s, e) => await RefreshBatteriesAsync();
            MenuDevices.Items.Add(refresh);
        }
    }
}
