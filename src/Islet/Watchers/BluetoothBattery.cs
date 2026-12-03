using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace Islet
{
    public enum DeviceKind
    {
        Other,
        Headphones,
        Mouse,
        Keyboard,
        Controller
    }

    /// <summary>A wireless device's charge, as Windows reports it.</summary>
    public sealed record DeviceBattery(string Name, int Percent, DeviceKind Kind);

    /// <summary>The decisions about battery levels, kept apart from Windows so they can be tested.</summary>
    public static class BatteryRules
    {
        /// <summary>Warnings at these levels, each once as the charge falls past it.</summary>
        public static readonly int[] WarnAt = { 20, 10 };

        /// <summary>
        /// The level to warn about now, or null. <paramref name="warned"/> is the lowest level already
        /// warned about for this device (or null); it resets once the device is charged above the top one.
        /// </summary>
        public static int? Warning(int percent, int? warned)
        {
            int? due = null;

            foreach (int level in WarnAt)
                if (percent <= level && (warned == null || level < warned))
                    due = level;

            return due;
        }

        /// <summary>Charged back up past every warning level, so the next fall warns again.</summary>
        public static bool Recharged(int percent) => percent > WarnAt.Max() + 5;

        public static string Glyph(DeviceKind kind) => kind switch
        {
            DeviceKind.Headphones => "",
            DeviceKind.Mouse => "",
            DeviceKind.Keyboard => "",
            DeviceKind.Controller => "",
            _ => ""
        };

        /// <summary>A battery glyph filled to about the level (Segoe's ten-step battery icons).</summary>
        public static string BatteryGlyph(int percent) =>
            ((char)(0xE850 + Math.Clamp((int)Math.Round(percent / 10.0), 0, 10))).ToString();

        /// <summary>One device per name, the first reading kept: a device can answer both ways.</summary>
        public static IReadOnlyList<DeviceBattery> Merge(IEnumerable<DeviceBattery> readings) =>
            readings
                .Where(r => r.Percent is >= 0 and <= 100 && !string.IsNullOrWhiteSpace(r.Name))
                .GroupBy(r => r.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>What a Bluetooth LE device calls itself in its appearance value (Bluetooth assigned numbers).</summary>
        public static DeviceKind FromAppearance(ushort category, ushort subcategory) => category switch
        {
            // Human interface device: keyboard 1, mouse 2, joystick 3, gamepad 4
            15 => subcategory switch
            {
                1 => DeviceKind.Keyboard,
                2 => DeviceKind.Mouse,
                3 or 4 => DeviceKind.Controller,
                _ => DeviceKind.Other
            },
            // Earbuds, headsets and speakers advertise as audio sinks
            0x21 or 0x25 or 0x26 => DeviceKind.Headphones,
            _ => DeviceKind.Other
        };

        /// <summary>From a classic Bluetooth device's major and minor class of device.</summary>
        public static DeviceKind FromClass(BluetoothMajorClass major, BluetoothMinorClass minor) => major switch
        {
            BluetoothMajorClass.AudioVideo => DeviceKind.Headphones,
            BluetoothMajorClass.Peripheral => minor switch
            {
                BluetoothMinorClass.PeripheralJoystick or BluetoothMinorClass.PeripheralGamepad => DeviceKind.Controller,
                _ => (int)minor switch
                {
                    // Bits 6 and 7 of the minor class: keyboard, pointing device, or both
                    var m when (m & 0x20) != 0 => DeviceKind.Mouse,
                    var m when (m & 0x10) != 0 => DeviceKind.Keyboard,
                    _ => DeviceKind.Other
                }
            },
            _ => DeviceKind.Other
        };
    }

    /// <summary>
    /// Reads the charge of connected Bluetooth devices, two ways:
    /// headphones and earbuds report it to Windows over the hands-free profile, where it's kept as a
    /// device property; Bluetooth LE mice, keyboards and earbuds have a standard Battery service to ask.
    /// Devices on their own USB receiver (most Logitech Unifying/Bolt, Razer HyperSpeed) don't tell
    /// Windows at all, so they can't be shown.
    /// </summary>
    public static class BluetoothBattery
    {
        // DEVPKEY_Bluetooth_Battery: the level Windows shows in Settings → Bluetooth & devices
        const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
        const string ContainerKey = "System.Devices.ContainerId";
        const string EndpointContainerKey = "System.Devices.Aep.ContainerId";
        const string InstanceKey = "System.Devices.DeviceInstanceId";

        public static async Task<IReadOnlyList<DeviceBattery>> ReadAsync()
        {
            var readings = new List<DeviceBattery>();

            try { readings.AddRange(await ReadReportedAsync()); }
            catch (Exception ex) { Log.Info("Reading reported battery levels failed: " + ex.Message); }

            try { readings.AddRange(await ReadLowEnergyAsync()); }
            catch (Exception ex) { Log.Info("Reading Bluetooth LE battery levels failed: " + ex.Message); }

            return BatteryRules.Merge(readings);
        }

        // Every device node that carries a battery level; named after the device it belongs to
        static async Task<List<DeviceBattery>> ReadReportedAsync()
        {
            var found = new List<DeviceBattery>();

            // Bluetooth's own device nodes only. Not filtered to "present" ones: Windows can list the
            // hands-free node that holds the level as not present while the earbuds are connected.
            // Whether the device is connected is checked below, by its container.
            var nodes = await DeviceInformation.FindAllAsync(
                $"{InstanceKey}:~<\"BTHENUM\\\"",
                new[] { BatteryKey, ContainerKey },
                DeviceInformationKind.Device);

            // The name and kind come from the connected Bluetooth device in the same container
            var connected = await ConnectedClassicAsync();

            foreach (var node in nodes)
            {
                if (!node.Properties.TryGetValue(BatteryKey, out var value) || value is not byte level)
                    continue;

                string? name = null;
                var kind = DeviceKind.Headphones;

                if (node.Properties.TryGetValue(ContainerKey, out var container) && container is Guid id &&
                    connected.TryGetValue(id, out var device))
                {
                    name = device.Name;
                    kind = device.Kind == DeviceKind.Other ? DeviceKind.Headphones : device.Kind;
                }

                // Only devices that are connected now: Windows keeps the last level of ones that aren't
                if (name != null)
                    found.Add(new DeviceBattery(name, level, kind));
            }

            return found;
        }

        static async Task<Dictionary<Guid, (string Name, DeviceKind Kind)>> ConnectedClassicAsync()
        {
            var result = new Dictionary<Guid, (string, DeviceKind)>();

            // Bluetooth devices are association endpoints, whose container is under its own name
            var devices = await DeviceInformation.FindAllAsync(
                BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
                new[] { EndpointContainerKey });

            foreach (var info in devices)
            {
                if (!info.Properties.TryGetValue(EndpointContainerKey, out var container) || container is not Guid id)
                    continue;

                var kind = DeviceKind.Other;

                try
                {
                    using var device = await BluetoothDevice.FromIdAsync(info.Id);

                    if (device != null)
                        kind = BatteryRules.FromClass(device.ClassOfDevice.MajorClass, device.ClassOfDevice.MinorClass);
                }
                catch
                {
                }

                result[id] = (info.Name, kind);
            }

            return result;
        }

        // Connected LE devices with the standard Battery service
        static async Task<List<DeviceBattery>> ReadLowEnergyAsync()
        {
            var found = new List<DeviceBattery>();

            var devices = await DeviceInformation.FindAllAsync(
                BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));

            foreach (var info in devices)
            {
                try
                {
                    using var device = await BluetoothLEDevice.FromIdAsync(info.Id);

                    if (device == null)
                        continue;

                    var services = await device.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Cached);

                    if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
                        continue;

                    int? level = null;

                    foreach (var service in services.Services)
                    {
                        using (service)
                        {
                            if (level != null)
                                continue;

                            var characteristics = await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Cached);

                            if (characteristics.Status != GattCommunicationStatus.Success || characteristics.Characteristics.Count == 0)
                                continue;

                            var read = await characteristics.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);

                            if (read.Status == GattCommunicationStatus.Success && read.Value.Length > 0)
                                level = read.Value.ToArray()[0];
                        }
                    }

                    if (level != null)
                        found.Add(new DeviceBattery(
                            string.IsNullOrWhiteSpace(device.Name) ? info.Name : device.Name,
                            level.Value,
                            BatteryRules.FromAppearance(device.Appearance.Category, device.Appearance.SubCategory)));
                }
                catch (Exception ex)
                {
                    Log.Info($"No battery level from {info.Name}: {ex.Message}");
                }
            }

            return found;
        }
    }
}
