using DeyttConnect.Protocol;

namespace DeyttConnect.Windows.Services;

internal readonly record struct WindowsRouteMetricKey(string RouteTag, string Configuration);

internal sealed class WindowsRouteMetricCache
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);
    private readonly Dictionary<WindowsRouteMetricKey, (Value? Latency, Value? Speed)> _samples = new();
    private sealed record Value(long Number, long Sequence, DateTimeOffset MeasuredAt);

    internal static bool ShouldProbe(bool hasFreshValue, bool inFlight, bool force, bool canRetry) =>
        !inFlight && (force || !hasFreshValue && canRetry);

    internal void Store(WindowsRouteMetricKey key, WindowsRouteProbeResult sample, long sequence, DateTimeOffset now)
    {
        if (sample.RouteTag != key.RouteTag) return;
        var (latency, speed) = _samples.GetValueOrDefault(key);
        if (sample.LatencyMilliseconds is > 0 && (latency is null || sequence >= latency.Sequence))
            latency = new(sample.LatencyMilliseconds.Value, sequence, now);
        if (sample.BytesPerSecond is > 0 && (speed is null || sequence >= speed.Sequence))
            speed = new(sample.BytesPerSecond.Value, sequence, now);
        if (latency is not null || speed is not null)
            _samples[key] = (latency, speed);
    }

    internal WindowsRouteProbeResult? Read(WindowsRouteMetricKey key, DateTimeOffset now, bool freshOnly = false)
    {
        var (latency, speed) = _samples.GetValueOrDefault(key);
        long? Number(Value? value) => value is not null &&
            (!freshOnly || now >= value.MeasuredAt && now - value.MeasuredAt <= MaxAge) ? value.Number : null;
        var response = Number(latency);
        var throughput = Number(speed);
        return response is null && throughput is null ? null : new(key.RouteTag, response, throughput, null, "complete");
    }

    internal bool HasStaleValue(WindowsRouteMetricKey key, DateTimeOffset now)
    {
        var (latency, speed) = _samples.GetValueOrDefault(key);
        static bool IsStale(Value? value, DateTimeOffset now) => value is not null &&
            (now < value.MeasuredAt || now - value.MeasuredAt > MaxAge);
        return IsStale(latency, now) || IsStale(speed, now);
    }
}
