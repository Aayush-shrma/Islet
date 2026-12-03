using Islet;
using System.Windows.Media;

namespace Islet.Tests;

public class BatteryRulesTests
{
    [Theory]
    [InlineData(50, null, null)]
    [InlineData(20, null, 20)]
    [InlineData(15, null, 20)]
    [InlineData(9, null, 10)]
    [InlineData(15, 20, null)]
    [InlineData(10, 20, 10)]
    [InlineData(5, 10, null)]
    public void Warns_once_per_level_as_it_falls(int percent, int? warned, int? expected) =>
        Assert.Equal(expected, BatteryRules.Warning(percent, warned));

    [Theory]
    [InlineData(26, true)]
    [InlineData(22, false)]
    public void Charging_past_the_levels_lets_it_warn_again(int percent, bool expected) =>
        Assert.Equal(expected, BatteryRules.Recharged(percent));

    [Fact]
    public void One_reading_per_device_and_bad_ones_dropped()
    {
        var merged = BatteryRules.Merge(new[]
        {
            new DeviceBattery("Buds", 80, DeviceKind.Headphones),
            new DeviceBattery("buds ", 60, DeviceKind.Headphones),
            new DeviceBattery("Mouse", 140, DeviceKind.Mouse),
            new DeviceBattery("", 50, DeviceKind.Other),
            new DeviceBattery("Keys", 30, DeviceKind.Keyboard)
        });

        Assert.Equal(new[] { "Buds", "Keys" }, merged.Select(b => b.Name));
        Assert.Equal(80, merged[0].Percent);
    }

    [Theory]
    [InlineData(15, 1, DeviceKind.Keyboard)]
    [InlineData(15, 2, DeviceKind.Mouse)]
    [InlineData(15, 4, DeviceKind.Controller)]
    [InlineData(0x21, 1, DeviceKind.Headphones)]
    [InlineData(3, 0, DeviceKind.Other)]
    public void Kind_from_a_low_energy_appearance(ushort category, ushort sub, DeviceKind expected) =>
        Assert.Equal(expected, BatteryRules.FromAppearance(category, sub));

    [Theory]
    [InlineData(0, '')]
    [InlineData(54, '')]
    [InlineData(100, '')]
    public void Battery_glyph_follows_the_level(int percent, char expected) =>
        Assert.Equal(expected, BatteryRules.BatteryGlyph(percent)[0]);
}

public class ClipPreviewTests
{
    [Fact]
    public void Whitespace_runs_become_one_space() =>
        Assert.Equal("a b c", ClipPreview.Of("  a\r\n\r\n b\t\tc  "));

    [Fact]
    public void Long_copies_are_cut_for_the_card() =>
        Assert.True(ClipPreview.Of(new string('x', 5000)).Length <= 400);

    [Theory]
    [InlineData(30, "Just now")]
    [InlineData(5 * 60, "5m ago")]
    [InlineData(3 * 3600, "3h ago")]
    [InlineData(2 * 86400, "2d ago")]
    public void Age_is_short(int seconds, string expected)
    {
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, ClipPreview.Ago(now.AddSeconds(-seconds), now));
    }
}

public class GlassThemeTests
{
    [Fact]
    public void Mix_goes_part_of_the_way()
    {
        var mixed = GlassTheme.Mix(Color.FromRgb(0, 0, 0), Color.FromRgb(200, 100, 50), 0.5);
        Assert.Equal(Color.FromRgb(100, 50, 25), mixed);
    }

    [Fact]
    public void The_pane_is_see_through_but_not_too_much()
    {
        var brush = (LinearGradientBrush)GlassTheme.Background(Colors.Red);
        Assert.All(brush.GradientStops, s => Assert.InRange(s.Color.A, (byte)120, (byte)200));
    }
}
