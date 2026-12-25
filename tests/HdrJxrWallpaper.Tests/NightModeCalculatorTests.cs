using System;
using Xunit;

namespace HdrJxrWallpaper.Tests;

public class NightModeCalculatorTests
{
    [Fact]
    public void NoaaSolar_MoscowEquinox_ComputesExpectedSunriseAndSunset()
    {
        // March 20 (vernal equinox) in Moscow (55.7558 N, 37.6173 E, UTC+3)
        // Sunrise ~06:30 local (390 min), Sunset ~18:42 local (1122 min)
        var st = NightModeCalculator.ComputeSolarTimes(new DateTime(2026, 3, 20), 55.7558, 37.6173, tzOffsetHours: 3.0);
        Assert.True(st.Valid);
        Assert.False(st.AlwaysDay);
        Assert.False(st.AlwaysNight);
        Assert.InRange(st.SunriseMinutes, 6 * 60 + 10, 6 * 60 + 50);
        Assert.InRange(st.SunsetMinutes, 18 * 60 + 20, 19 * 60 + 5);
    }

    [Fact]
    public void NoaaSolar_PolarDay_SummerSolsticeAboveArcticCircle_ReturnsAlwaysDay()
    {
        // Murmansk / Tromso (~69.65 N) on June 21 -> midnight sun
        var st = NightModeCalculator.ComputeSolarTimes(new DateTime(2026, 6, 21), 69.65, 18.95, tzOffsetHours: 2.0);
        Assert.True(st.Valid);
        Assert.True(st.AlwaysDay);
        Assert.False(st.AlwaysNight);

        var cfg = new AppConfig
        {
            NightModeEnabled = true,
            NightModeType = "Solar",
            SolarLatitude = 69.65,
            SolarLongitude = 18.95
        };
        Assert.Equal(0f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 6, 21, 23, 30, 0)));
    }

    [Fact]
    public void NoaaSolar_PolarNight_WinterSolsticeAboveArcticCircle_ReturnsAlwaysNight()
    {
        // High Arctic (~70.0 N) on Dec 21 -> polar night
        var st = NightModeCalculator.ComputeSolarTimes(new DateTime(2026, 12, 21), 70.0, 33.0, tzOffsetHours: 3.0);
        Assert.True(st.Valid);
        Assert.False(st.AlwaysDay);
        Assert.True(st.AlwaysNight);

        var cfg = new AppConfig
        {
            NightModeEnabled = true,
            NightModeType = "Solar",
            SolarLatitude = 70.0,
            SolarLongitude = 33.0
        };
        Assert.Equal(1f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 12, 21, 12, 0, 0)));
    }

    [Fact]
    public void Schedule_MidnightWrapAround_BlendsSmoothlyAcrossMidnight()
    {
        var cfg = new AppConfig
        {
            NightModeEnabled = true,
            NightModeType = "Schedule",
            NightStartMinutes = 22 * 60, // 22:00
            NightEndMinutes = 7 * 60,    // 07:00
            NightTransitionMinutes = 20
        };

        Assert.Equal(0f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 5, 1, 21, 55, 0)), 3);
        Assert.Equal(0.5f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 5, 1, 22, 10, 0)), 3);
        Assert.Equal(1f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 5, 1, 22, 30, 0)), 3);
        Assert.Equal(1f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 5, 2, 0, 0, 0)), 3);
        Assert.Equal(1f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 5, 2, 3, 15, 0)), 3);
        Assert.Equal(0.5f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 5, 2, 6, 50, 0)), 3);
        Assert.Equal(0f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 5, 2, 7, 5, 0)), 3);
        Assert.Equal(0f, NightModeCalculator.ComputeNightBlend(cfg, new DateTime(2026, 5, 2, 14, 0, 0)), 3);
    }

    [Fact]
    public void EstimateCoordinatesFromTimeZone_ReturnsValidOfflineMeridian()
    {
        var customTz = TimeZoneInfo.CreateCustomTimeZone("SyntheticUTCPlus6", TimeSpan.FromHours(6), "UTC+6", "UTC+6");
        var (lat, lon, city) = NightModeCalculator.EstimateCoordinatesFromTimeZone(customTz, new DateTime(2026, 6, 1));
        Assert.Null(city);
        Assert.InRange(lat, -89.9, 89.9);
        Assert.Equal(90.0, lon, 2);
    }

    [Fact]
    public void PerMonitorPeakCap_NeverRaisedByNightMode_AndExposureScalesProportionally()
    {
        var cfg = new AppConfig
        {
            Exposure = 1.0f,
            PeakNitsCap = 0f,
            NightModeEnabled = true,
            NightExposure = 0.50f,
            NightPeakNitsCap = 400f
        };

        var oledWithStrictCap = new MonitorWallpaperConfig { Exposure = 0.80f, PeakNitsCap = 250f };
        var tvWithHighCap = new MonitorWallpaperConfig { Exposure = 1.20f, PeakNitsCap = 800f };

        // Full night (blend = 1.0):
        // OLED strict 250 nit cap must NOT be raised to 400 nits
        Assert.Equal(250f, EngineMath.ComputeEffectivePeakNitsCap(cfg, oledWithStrictCap, 1.0f), 2);
        // TV 800 nit cap drops to 400 nits at night
        Assert.Equal(400f, EngineMath.ComputeEffectivePeakNitsCap(cfg, tvWithHighCap, 1.0f), 2);
        // Mid-ramp (blend = 0.5): TV smoothly blends 800 -> 600 -> 400
        Assert.Equal(600f, EngineMath.ComputeEffectivePeakNitsCap(cfg, tvWithHighCap, 0.5f), 2);
        // Monitor without custom cap follows global -> 400 nits at full night
        Assert.Equal(400f, EngineMath.ComputeEffectivePeakNitsCap(cfg, null, 1.0f), 2);

        // Exposure scales proportionally at night (0.5x night factor):
        Assert.Equal(0.40f, EngineMath.ComputeEffectiveExposure(cfg, oledWithStrictCap, 1.0f), 3);
        Assert.Equal(0.60f, EngineMath.ComputeEffectiveExposure(cfg, tvWithHighCap, 1.0f), 3);
        Assert.Equal(0.50f, EngineMath.ComputeEffectiveExposure(cfg, null, 1.0f), 3);
    }
}
