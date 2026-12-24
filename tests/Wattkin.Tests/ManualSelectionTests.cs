using System.IO;
using Wattkin.Features;
using Wattkin.Hardware;
using Wattkin.Settings;
using Xunit;

namespace Wattkin.Tests;

public sealed class ManualSelectionTests
{
    [Theory]
    [InlineData(WindowsPowerMode.BestPerformance, ShiftMode.Turbo, true)]
    [InlineData(WindowsPowerMode.Balanced, ShiftMode.Balanced, true)]
    [InlineData(WindowsPowerMode.BestEfficiency, ShiftMode.Eco, false)]
    public void FixedModeSurvivesAcBatteryLowBatteryAndRenamedProfiles(WindowsPowerMode mode, ShiftMode shift, bool boost)
    {
        var original = new Profile { Name = "My setup", Performance = null, WindowsMode = WindowsPowerMode.Unchanged,
            Fan = FanMode.Silent, MaxCpuPercent = 85, RefreshRate = 60, KeyboardLevel = 2 };
        var s = new AppSettings { Profiles = [original, .. Profile.Defaults()], ActiveProfile = original.Name,
            AcProfile = "Performance", BatteryProfile = "Balanced", LowBatteryProfile = "Battery saver", PowerOverride = mode };
        foreach (var (ac, level) in new[] { (true, 100), (false, 80), (false, 20), (true, 10) })
        {
            s.ActiveProfileOnAc = !ac;
            Assert.Null(s.AutoProfile(ac, level));
            var name = HardwareService.StartupProfile(s, ac, level);
            Assert.Equal(original.Name, name);
            var live = s.EffectiveProfile(name)!;
            Assert.Equal(mode, live.WindowsMode);
            Assert.Equal(shift, live.Performance);
            Assert.Equal(boost, live.CpuBoost);
            Assert.Equal(FanMode.Silent, live.Fan);
            Assert.Equal(85, live.MaxCpuPercent);
            Assert.Equal(60, live.RefreshRate);
            Assert.Equal(2, live.KeyboardLevel);
        }
        Assert.Null(original.Performance);
        Assert.Null(original.CpuBoost);
        Assert.Equal(WindowsPowerMode.Unchanged, original.WindowsMode);
        s.PowerOverride = WindowsPowerMode.Unchanged;
        Assert.Equal("Performance", s.AutoProfile(true, 10));
        Assert.Equal("Balanced", s.AutoProfile(false, 80));
        Assert.Equal("Battery saver", s.AutoProfile(false, 10));
        s.AutoSwitchProfiles = false;
        Assert.Null(s.AutoProfile(false, 10));
        Assert.Null(s.EffectiveProfile()!.Performance);
    }

    [Theory]
    [InlineData("auto", FanMode.Auto, false, null)]
    [InlineData("silent", FanMode.Silent, false, null)]
    [InlineData("default", FanMode.Custom, false, null)]
    [InlineData("fan:Quiet", FanMode.Custom, false, "Quiet")]
    [InlineData("fan:Cool", FanMode.Custom, false, "Cool")]
    [InlineData("full", FanMode.Auto, true, null)]
    public void FansStayIndependentAcrossProfileChanges(string choice, FanMode fan, bool boost, string? curve)
    {
        var s = new AppSettings { FanOverride = choice, AcProfile = "Performance", BatteryProfile = "Quiet" };
        s.Normalize();
        foreach (var (ac, percent) in new[] { (true, 100), (false, 70), (false, 5) })
        {
            var name = s.AutoProfile(ac, percent);
            Assert.NotNull(name);
            var saved = s.FindProfile(name)!;
            var live = s.EffectiveProfile(name)!;
            Assert.Equal(fan, live.Fan);
            Assert.Equal(boost, live.CoolerBoost);
            Assert.Equal(curve, live.FanProfileName);
            Assert.Equal(saved.Performance, live.Performance);
            Assert.Equal(saved.WindowsMode, live.WindowsMode);
        }
        s.FanOverride = null;
        Assert.Equal(FanMode.Custom, s.EffectiveProfile("Quiet")!.Fan);
        Assert.Equal(FanMode.Auto, s.EffectiveProfile("Performance")!.Fan);
    }

    [Fact]
    public void FixedChoicesSurviveRestartAndTrackEditsWithoutChangingTheBaseProfile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wattkin-overrides-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir);
            store.Update(s =>
            {
                s.ActiveProfile = "Battery saver";
                s.ActiveProfileOnAc = false;
                s.PowerOverride = WindowsPowerMode.BestPerformance;
                s.FanOverride = "fan:quiet";
                s.AcProfile = "Quiet";
                s.BatteryProfile = null;
            });
            var s = new SettingsStore(dir).Current;
            Assert.Equal("Battery saver", HardwareService.StartupProfile(s, true));
            Assert.Equal(ShiftMode.Turbo, s.EffectiveProfile()!.Performance);
            Assert.Equal("fan:Quiet", s.FanOverride);
            Assert.Equal(ShiftMode.Eco, s.FindProfile(s.ActiveProfile)!.Performance);
            Assert.Equal("Quiet", s.AcProfile);
            Assert.Null(s.BatteryProfile);
            s.FindFanProfile("Quiet")!.Name = "Focus";
            s.RenameFanProfile("Quiet", "Focus");
            Assert.Equal("Focus", s.EffectiveProfile()!.FanProfileName);
            Assert.Same(s.FindFanProfile("Focus")!.Speeds, s.ResolveFanCurve(s.EffectiveProfile()!).Speeds);
            s.RenameFanProfile("focus", null);
            Assert.Equal("default", s.FanOverride);
            Assert.Equal(FanMode.Custom, s.EffectiveProfile()!.Fan);
            Assert.Null(s.EffectiveProfile()!.FanProfileName);
            Assert.Equal(WindowsPowerMode.BestPerformance, s.PowerOverride);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("off")]
    [InlineData("fan:Off")]
    [InlineData("fan:Deleted")]
    [InlineData("unchanged")]
    public void InvalidShortcutsDoNotBypassTheEditor(string choice)
    {
        var s = new AppSettings { FanOverride = choice, PowerOverride = (WindowsPowerMode)99 };
        s.Normalize();
        Assert.Null(s.FanOverride);
        Assert.Equal(WindowsPowerMode.Unchanged, s.PowerOverride);
        Assert.Equal(FanMode.Auto, s.EffectiveProfile()!.Fan);
    }

    [Fact]
    public void Prestige16AiStudioB1VfgFitsBothFanPresetsToItsOwnFirmwareLimits()
    {
        // WMI 2.8, EC 15A2EMS1.111. Only the eight relevant bytes of each read-only response.
        var laptop = new FanCurves(
            FanCurve.Parse(Convert.FromHexString("005A7832373D4350"), Convert.FromHexString("5020202D3741505A"))!,
            FanCurve.Parse(Convert.FromHexString("0050642A2F333A4B"), Convert.FromHexString("2D0020282D3C4650"))!);
        Assert.True(laptop.Sane);
        Assert.True(laptop.HasGpuFan);
        Assert.Equal([50, 55, 61, 67, 80, 90], laptop.Cpu.Temps);
        Assert.Equal([42, 47, 51, 58, 75, 80], laptop.Gpu.Temps);
        Assert.Equal([32, 32, 45, 55, 65, 80, 90], laptop.Cpu.Speeds);
        Assert.Equal([0, 32, 40, 45, 60, 70, 80], laptop.Gpu.Speeds);
        Assert.True(EmbeddedController.ShiftRegisterLooksRight(EcModels.MsiStandardWmi2, 0xC4));
        var s = new AppSettings { FactoryFanCurve = FanSpeeds.From(laptop) };
        Assert.Equal(["Quiet", "Cool"], s.FitDefaultFanProfiles(laptop));
        foreach (var choice in new[] { "default", "fan:Quiet", "fan:Cool" })
        {
            s.FanOverride = choice;
            var (speeds, unrestricted) = s.ResolveFanCurve(s.EffectiveProfile()!);
            Assert.False(unrestricted);
            Assert.True(speeds!.Fits(laptop));
        }
        Assert.Equal([50, 50, 60, 70, 80, 90], s.FindFanProfile("Cool")!.Speeds.Cpu);
        Assert.Equal([15, 50, 55, 60, 75, 80], s.FindFanProfile("Cool")!.Speeds.Gpu);
    }

    [Fact]
    public void AcAndDcReapplyOnlyFixedChoicesWhenRulesArePausedOrLeaveAsIs()
    {
        var s = new AppSettings { ActiveProfile = "Quiet", PowerOverride = WindowsPowerMode.BestPerformance };
        foreach (var ac in new[] { true, false })
        {
            var action = HardwareService.SourceChangeProfile(s, ac, 15);
            Assert.NotNull(action);
            Assert.Equal(("Quiet", HardwareService.ProfileScope.Manual, false), action.Value);
        }
        s.PowerOverride = WindowsPowerMode.Unchanged;
        s.AutoSwitchProfiles = false;
        Assert.Null(HardwareService.SourceChangeProfile(s, false, 15));
        s.FanOverride = "fan:Cool";
        Assert.Equal(HardwareService.ProfileScope.Manual, HardwareService.SourceChangeProfile(s, true, 80)?.Scope);
        s.AutoSwitchProfiles = true;
        Assert.Equal(HardwareService.ProfileScope.Full, HardwareService.SourceChangeProfile(s, false, 15)?.Scope);
        s.AcProfile = null;
        Assert.Equal(HardwareService.ProfileScope.Manual, HardwareService.SourceChangeProfile(s, true, 80)?.Scope);
    }

    [Fact]
    public void AManualClickWinsOverAnAlreadyQueuedAutomaticSwitch()
    {
        var s = new AppSettings { ActiveProfile = "Quiet" };
        var queued = HardwareService.SourceChangeProfile(s, false, 10);
        Assert.NotNull(queued);
        Assert.Equal("Battery saver", HardwareService.PendingProfile(s, queued.Value).Name);
        s.PowerOverride = WindowsPowerMode.Balanced;
        var actual = HardwareService.PendingProfile(s, queued.Value);
        Assert.Null(actual.Name); // read the active profile under the lock
        Assert.False(actual.Announce);
        Assert.Equal(HardwareService.ProfileScope.Manual, actual.Scope);
        Assert.Equal("Quiet", s.EffectiveProfile(actual.Name)!.Name);
    }

    [Fact]
    public void UnsupportedFanChoicesCannotBeReplayedButCanAlwaysBeCleared()
    {
        var noModeRegister = new FanOptions(false, true, true, true);
        Assert.False(noModeRegister.Supports("full"));
        Assert.True(noModeRegister.Supports(null));
        var limited = new FanOptions(true, false, false, true);
        Assert.True(limited.Supports("auto"));
        Assert.True(limited.Supports("full"));
        Assert.False(limited.Supports("silent"));
        Assert.False(limited.Supports("fan:Cool"));
        Assert.False(limited.Supports("default"));
        Assert.False(limited.Supports("off"));
    }

    [Fact]
    public void RevokingExperimentalCurvesAlsoProtectsRestoredFanSnapshots()
    {
        var s = new AppSettings { UnrestrictedFanCurves = true };
        var saved = FanProfile.OffSpeeds();
        Assert.Null(saved.Problem(s.AllowUnrestrictedRestore(null)));
        s.UnrestrictedFanCurves = false;
        Assert.NotNull(saved.Problem(s.AllowUnrestrictedRestore(null)));
        Assert.Null(FanSpeeds.Cool().Problem(s.AllowUnrestrictedRestore(null)));
    }
}
