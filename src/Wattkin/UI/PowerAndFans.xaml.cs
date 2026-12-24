using System.Windows;
using System.Windows.Controls;
using Wattkin.Features;
using Wattkin.Settings;

namespace Wattkin.UI;

/// <summary>Same live choices in the tray flyout and both settings views. The parent drives refresh.</summary>
public partial class PowerAndFans : UserControl
{
    private bool _loading;
    private bool _applying;
    private (List<FanProfile>? Profiles, FanOptions Caps, string? Unavailable) _fanOptions;

    public PowerAndFans()
    {
        InitializeComponent();
        ModeBox.Items.Add(Choices.Item("Follow profile", WindowsPowerMode.Unchanged));
        ModeBox.Items.Add(Choices.Item("Performance", WindowsPowerMode.BestPerformance));
        ModeBox.Items.Add(Choices.Item("Balanced", WindowsPowerMode.Balanced));
        ModeBox.Items.Add(Choices.Item("Energy efficient", WindowsPowerMode.BestEfficiency));
    }

    public void Refresh()
    {
        var hardware = App.Current.Hardware;
        var state = hardware.State;
        var settings = App.Current.Store.Current;
        var caps = state.Caps?.FanOptions ?? default;
        var unavailable = caps.Supports(settings.FanOverride) ? null : settings.FanOverride;
        var canWrite = hardware.ControlsHardware && state.CanWrite && !_applying;
        var forced = hardware.FanTestRunning || hardware.ForcedFans != FanForce.None;
        ModeBox.IsEnabled = canWrite;
        FansBox.IsEnabled = canWrite && !forced && (caps.HasMode || unavailable is not null);
        _loading = true;
        try
        {
            Choices.Select(ModeBox, settings.PowerOverride);
            var options = (settings.FanProfiles, caps, unavailable);
            if (_fanOptions != options)
            {
                _fanOptions = options;
                FansBox.Items.Clear();
                FansBox.Items.Add(Choices.Item("Follow profile", null));
                void Add(string text, string choice)
                {
                    if (caps.Supports(choice))
                    {
                        FansBox.Items.Add(Choices.Item(text, choice));
                    }
                }
                Add("Auto", "auto");
                Add("Silent", "silent");
                Add(FanProfile.LaptopDefault, "default");
                foreach (var fan in settings.FanProfiles)
                {
                    Add($"Curve: {fan.Name}", "fan:" + fan.Name);
                }
                Add("Full speed", "full");
                if (unavailable is not null)
                {
                    var missing = Choices.Item("Unavailable", unavailable);
                    missing.IsEnabled = false;
                    FansBox.Items.Add(missing);
                }
            }
            Choices.Select(FansBox, settings.FanOverride);
        }
        finally
        {
            _loading = false;
        }

        var fixedMode = settings.PowerOverride != WindowsPowerMode.Unchanged;
        Hint.Text = fixedMode ? "Power mode fixed on AC and battery. Automatic switching paused."
            : settings.FanOverride is not null ? "Fan choice stays on when profiles change." : "";
        Hint.Visibility = Hint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var expected = settings.EffectiveProfile();
        Warning.Text = !canWrite || expected is null ? ""
            : forced ? "A fan test or temporary Debug setting is controlling the fans."
            : unavailable is not null ? "Fan choice unavailable. Select Follow profile to clear it."
            : fixedMode && state.Shift is { } shift && shift != expected.Performance ? $"The laptop reports CPU mode {shift}, not the selected mode."
            : (settings.FanOverride is not null || expected.Fan == Hardware.FanMode.Custom) && (state.Fan != expected.Fan || (state.CoolerBoost ?? false) != expected.CoolerBoost)
                ? $"Fan choice not active. Laptop reports: {(state.CoolerBoost == true ? "Full speed" : state.Fan?.ToString() ?? "unknown")}."
            : "";
        Warning.Visibility = Warning.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnChoice(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _applying || sender is not ComboBox { SelectedItem: ComboBoxItem item } box || !box.IsEnabled)
        {
            return;
        }

        _applying = true;
        ModeBox.IsEnabled = FansBox.IsEnabled = false;
        try
        {
            var hardware = App.Current.Hardware;
            if (box == ModeBox && item.Tag is WindowsPowerMode mode)
            {
                await hardware.SetPowerOverrideAsync(mode);
            }
            else if (box == FansBox)
            {
                await hardware.SetFanOverrideAsync(item.Tag as string);
            }
        }
        finally
        {
            _applying = false;
            Refresh();
        }
    }
}
