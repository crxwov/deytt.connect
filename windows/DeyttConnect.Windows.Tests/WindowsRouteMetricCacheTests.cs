using DeyttConnect.Windows.Services;
using Xunit;

namespace DeyttConnect.Windows.Tests;

public sealed class WindowsRouteMetricCacheTests
{
    [Fact]
    public void MetricsKeepTheirLastSuccessAndRejectLateResultsForTheSameConfiguration()
    {
        var cache = new WindowsRouteMetricCache();
        var now = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        var key = new WindowsRouteMetricKey("route:NL:VLESS", "config-a");
        cache.Store(key, new(key.RouteTag, 31, 400_000, null), 2, now);
        cache.Store(key, new(key.RouteTag, 999, 1, null), 1, now);
        cache.Store(key, new(key.RouteTag, 42, null, "timeout"), 3, now.AddMinutes(10));

        Assert.Equal(42, cache.Read(key, now)?.LatencyMilliseconds);
        Assert.Equal(400_000, cache.Read(key, now)?.BytesPerSecond);
        Assert.Null(cache.Read(key with { Configuration = "config-b" }, now));
        Assert.Null(cache.Read(key with { RouteTag = "route:DE:VLESS" }, now));
        Assert.Equal(42, cache.Read(key, now.AddMinutes(20), freshOnly: true)?.LatencyMilliseconds);
        Assert.Null(cache.Read(key, now.AddMinutes(20), freshOnly: true)?.BytesPerSecond);
        Assert.Equal(400_000, cache.Read(key, now.AddMinutes(20))?.BytesPerSecond);
        Assert.False(cache.HasStaleValue(key, now.AddMinutes(14)));
        Assert.True(cache.HasStaleValue(key, now.AddMinutes(20)));
        Assert.True(cache.HasStaleValue(key, now.AddMinutes(-1)));
    }

    [Fact]
    public void ProbePlanningRespectsFreshValuesInFlightWorkAndManualRetries()
    {
        Assert.True(WindowsRouteMetricCache.ShouldProbe(false, false, false, true));
        Assert.False(WindowsRouteMetricCache.ShouldProbe(true, false, false, true));
        Assert.False(WindowsRouteMetricCache.ShouldProbe(false, true, true, true));
        Assert.False(WindowsRouteMetricCache.ShouldProbe(false, false, false, false));
        Assert.True(WindowsRouteMetricCache.ShouldProbe(true, false, true, false));
    }
}
