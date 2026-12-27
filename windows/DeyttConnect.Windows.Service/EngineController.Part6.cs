using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.AccessControl;
using System.Security.Principal;
using DeyttConnect.Protocol;
namespace DeyttConnect.Windows.Service;

internal sealed partial class EngineController
{
    internal static async Task<IReadOnlyList<ServiceProbeResult>> MeasureRoutesAsync(
        IReadOnlyList<ProbeRouteEndpoint> endpoints, string method, string token,
        CancellationToken cancellationToken, Action<ServiceProbeResult> publish,
        Func<ProbeRouteEndpoint, string, CancellationToken, Action<int, long?>, Task<long?>> measureLatency,
        Func<ProbeRouteEndpoint, string, CancellationToken, Action<long, long, long?>,
            Task<DownloadMeasurement>> measureDownload,
        Func<ProbeRouteEndpoint, string?>? latencyFailure = null)
    {
        var canMeasureSpeed = CanMeasureSpeedToken(token);
        var latencyResults = new System.Collections.Concurrent.ConcurrentDictionary<string, ServiceProbeResult>(
            StringComparer.Ordinal);
        using var latencyConcurrency = new SemaphoreSlim(Math.Max(1, endpoints.Count), Math.Max(1, endpoints.Count));

        async Task MeasureLatencyForEndpointAsync(ProbeRouteEndpoint endpoint)
        {
            long? latency;
            var acquired = false;
            try
            {
                await latencyConcurrency.WaitAsync(cancellationToken).ConfigureAwait(false);
                acquired = true;
                latency = await measureLatency(endpoint, method, cancellationToken,
                (attempt, value) => publish(new ServiceProbeResult(endpoint.RouteTag, value, null, null,
                    attempt == 1 ? "latency" : "retry", attempt))).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                var cancelled = new ServiceProbeResult(endpoint.RouteTag, null, null, null, "cancelled");
                latencyResults[endpoint.RouteTag] = cancelled;
                publish(cancelled);
                return;
            }
            finally
            {
                if (acquired)
                    latencyConcurrency.Release();
            }

            var error = latency is null ? latencyFailure?.Invoke(endpoint) ?? "Маршрут не ответил на HTTPS-проверку." :
                canMeasureSpeed ? null : "Скорость недоступна для этой сессии.";
            var result = new ServiceProbeResult(endpoint.RouteTag, latency, null, error,
                latency is null || error is not null ? "error" : "waiting_speed");
            latencyResults[endpoint.RouteTag] = result;
            publish(result);
        }

        // Measure all route latencies in parallel first, then measure download speed
        // sequentially from top to bottom so concurrent downloads do not split bandwidth.
        await Task.WhenAll(endpoints.Select(MeasureLatencyForEndpointAsync)).ConfigureAwait(false);

        foreach (var endpoint in endpoints)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            var result = latencyResults[endpoint.RouteTag];
            if (result.LatencyMilliseconds is null || !canMeasureSpeed)
                continue;

            long received = 0;
            long totalBytes = 0;
            long? liveSpeed = null;
            string? error = null;
            long? speed = null;
            var cancelled = false;
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                received = 0;
                totalBytes = 0;
                liveSpeed = null;
                publish(result with { BytesPerSecond = liveSpeed, Error = null,
                    Stage = attempt == 1 ? "waiting_speed" : "retry", Attempt = attempt });
                try
                {
                    var download = await measureDownload(endpoint, token, cancellationToken,
                        (currentReceived, currentTotal, currentSpeed) =>
                        {
                            received = currentReceived;
                            totalBytes = currentTotal;
                            liveSpeed = currentSpeed;
                            publish(result with { BytesPerSecond = liveSpeed, Error = null, Stage = "download",
                                Attempt = attempt, BytesReceived = received, TotalBytes = totalBytes });
                        }).ConfigureAwait(false);
                    speed = download.BytesPerSecond;
                    error = download.Error;
                    if (speed is not null || !download.Retryable)
                        break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                catch (OperationCanceledException)
                {
                    error = "Сервер скорости не ответил вовремя.";
                }
                catch (HttpRequestException)
                {
                    error = "HTTPS-запрос скорости не прошёл через маршрут.";
                }
                catch (IOException)
                {
                    error = "Соединение с сервером скорости прервалось.";
                }
            }

            result = result with
            {
                BytesPerSecond = cancelled || error is not null ? null : speed,
                Error = cancelled ? null : error,
                Stage = cancelled ? "cancelled" : error is null ? "complete" : "error",
                Attempt = null,
                BytesReceived = received == 0 ? null : received,
                TotalBytes = totalBytes == 0 ? null : totalBytes,
            };
            latencyResults[endpoint.RouteTag] = result;
            publish(result);
            if (cancelled)
                break;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            foreach (var endpoint in endpoints)
            {
                var result = latencyResults[endpoint.RouteTag];
                if (result.Stage is "complete" or "error" or "cancelled")
                    continue;
                result = result with { Error = null, Stage = "cancelled" };
                latencyResults[endpoint.RouteTag] = result;
                publish(result);
            }
        }

        return endpoints.Select(endpoint => latencyResults[endpoint.RouteTag]).ToArray();
    }

    internal readonly record struct DownloadMeasurement(long? BytesPerSecond, string? Error, bool Retryable);

    private static async Task WarmSpeedConnectionAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var warmTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        warmTimeout.CancelAfter(TimeSpan.FromMilliseconds(2200));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://speed.cloudflare.com/cdn-cgi/trace");
            request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
            using var response = await client.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, warmTimeout.Token).ConfigureAwait(false);
            if (response.Content is not null)
                await response.Content.CopyToAsync(Stream.Null, warmTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Best-effort connection warm-up; MeasureDownloadWithClientAsync establishes its own socket if needed.
        }
    }

    private static HttpRequestMessage CreateSpeedDownloadRequest(string url, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(token))
            request.Headers.TryAddWithoutValidation("X-TG-App-Token", token);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        return request;
    }

    private static DownloadMeasurement? ValidateSpeedResponse(HttpResponseMessage response, bool isFallback)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return new DownloadMeasurement(null,
                isFallback ? "Сессия для замера скорости недействительна. Обновите вход." : "Сервер скорости временно недоступен.",
                !isFallback);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            return new DownloadMeasurement(null, "Лимит частых замеров. Попробуйте через минуту.", true);
        if (response.StatusCode != HttpStatusCode.OK)
            return new DownloadMeasurement(null, "Сервер скорости временно недоступен.", true);
        return null;
    }

    private static long ComputeSteadySpeed(long totalReceived, double totalElapsedMs, long warmupEndedAt, long warmupBytes)
    {
        if (warmupEndedAt != 0)
        {
            var steadyElapsed = Stopwatch.GetElapsedTime(warmupEndedAt).TotalMilliseconds;
            var steadyBytes = totalReceived - warmupBytes;
            if (steadyElapsed >= DownloadMinSteadyMilliseconds && steadyBytes >= DownloadMinSteadyBytes)
                return (long)(steadyBytes * 1000d / steadyElapsed);
        }
        return (long)(totalReceived * 1000d / totalElapsedMs);
    }

    internal static async Task<DownloadMeasurement> MeasureDownloadWithClientAsync(HttpClient client, string token,
        CancellationToken cancellationToken, Action<long, long, long?> reportProgress,
        TimeSpan headerTimeout, TimeSpan sampleDuration, int streamCount = 1)
    {
        var primary = await TryMeasureEndpointAsync(client, PrimarySpeedDownloadUrl, null, false,
            cancellationToken, reportProgress, headerTimeout, sampleDuration, streamCount).ConfigureAwait(false);
        if (primary.BytesPerSecond is not null || !primary.Retryable || string.IsNullOrEmpty(token) ||
            cancellationToken.IsCancellationRequested)
            return primary;

        return await TryMeasureEndpointAsync(client, FallbackSpeedDownloadUrl, token, true,
            cancellationToken, reportProgress, headerTimeout, sampleDuration, streamCount).ConfigureAwait(false);
    }

    private static async Task<DownloadMeasurement> TryMeasureEndpointAsync(HttpClient client, string url,
        string? endpointToken, bool isFallback, CancellationToken cancellationToken,
        Action<long, long, long?> reportProgress, TimeSpan headerTimeout, TimeSpan sampleDuration, int streamCount)
    {
        // Keep the header-wait budget separate from sampleDuration so slow TTFB/TLS handshakes
        // cannot cut off or abort an actively streaming speed measurement window.
        HttpResponseMessage response;
        try
        {
            using var headerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerCancellation.CancelAfter(headerTimeout);
            using var request = CreateSpeedDownloadRequest(url, endpointToken);
            response = await client.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, headerCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            if (isFallback)
                throw;
            return new DownloadMeasurement(null, "Сервер скорости временно недоступен.", true);
        }

        using (response)
        {
            if (ValidateSpeedResponse(response, isFallback) is { } statusFailure)
                return statusFailure;

            Stream body;
            try
            {
                using var streamHeaderCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                streamHeaderCancellation.CancelAfter(headerTimeout);
                body = await response.Content.ReadAsStreamAsync(streamHeaderCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                if (isFallback)
                    throw;
                return new DownloadMeasurement(null, "Сервер скорости временно недоступен.", true);
            }

            await using (body)
            {
                if (streamCount <= 1)
                    return await ReadDownloadSampleAsync(body, response.Content.Headers.ContentLength,
                        cancellationToken, reportProgress, sampleDuration).ConfigureAwait(false);

                return await ReadMultiStreamDownloadSampleAsync(client, url, endpointToken,
                    response.Content.Headers.ContentLength, body, cancellationToken,
                    reportProgress, headerTimeout, sampleDuration, streamCount).ConfigureAwait(false);
            }
        }
    }

    private static async Task<DownloadMeasurement> ReadMultiStreamDownloadSampleAsync(
        HttpClient client, string url, string? endpointToken, long? primaryContentLength, Stream primaryBody,
        CancellationToken cancellationToken, Action<long, long, long?> reportProgress,
        TimeSpan headerTimeout, TimeSpan sampleDuration, int streamCount)
    {
        const long maximumSampleBytesPerStream = 32L * 1024 * 1024;
        const long minimumReliableBytes = 256L * 1024;
        var expectedBytes = primaryContentLength is > 0
            ? Math.Min(primaryContentLength.Value, maximumSampleBytesPerStream) * streamCount
            : maximumSampleBytesPerStream * streamCount;

        using var sampleTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sampleTimeout.CancelAfter(sampleDuration);
        var sampleStarted = Stopwatch.GetTimestamp();
        long totalReceived = 0;
        long warmupEndedAt = 0;
        long warmupBytes = 0;
        long lastProgress = 0;
        int timedOutFlag = 0;

        void RecordBytes(int count)
        {
            var received = Interlocked.Add(ref totalReceived, count);
            var elapsedMs = Stopwatch.GetElapsedTime(sampleStarted).TotalMilliseconds;
            if (Volatile.Read(ref warmupEndedAt) == 0 && elapsedMs >= DownloadWarmupMilliseconds)
            {
                if (Interlocked.CompareExchange(ref warmupEndedAt, Stopwatch.GetTimestamp(), 0) == 0)
                    Volatile.Write(ref warmupBytes, received);
            }
            var prevProgress = Volatile.Read(ref lastProgress);
            if (prevProgress == 0 || Stopwatch.GetElapsedTime(prevProgress).TotalMilliseconds >= 200)
            {
                if (Interlocked.CompareExchange(ref lastProgress, Stopwatch.GetTimestamp(), prevProgress) == prevProgress)
                {
                    long? currentRate = elapsedMs >= 200
                        ? ComputeSteadySpeed(received, elapsedMs, Volatile.Read(ref warmupEndedAt), Volatile.Read(ref warmupBytes))
                        : null;
                    reportProgress(received, expectedBytes, currentRate);
                }
            }
        }

        async Task ReadStreamAsync(Stream stream)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            long streamReceived = 0;
            try
            {
                while (streamReceived < maximumSampleBytesPerStream)
                {
                    int count;
                    try
                    {
                        count = await stream.ReadAsync(buffer.AsMemory(), sampleTimeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        Interlocked.Exchange(ref timedOutFlag, 1);
                        break;
                    }
                    if (count <= 0)
                        break;
                    streamReceived += count;
                    RecordBytes(count);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        async Task RunSecondaryStreamAsync()
        {
            try
            {
                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(sampleTimeout.Token);
                headerCts.CancelAfter(headerTimeout);
                using var req = CreateSpeedDownloadRequest(url, endpointToken);
                using var resp = await client.SendAsync(req,
                    HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.OK)
                    return;
                await using var stream = await resp.Content.ReadAsStreamAsync(headerCts.Token).ConfigureAwait(false);
                await ReadStreamAsync(stream).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                // Best-effort secondary stream; primary stream still completes the measurement.
            }
        }

        var tasks = new Task[streamCount];
        tasks[0] = ReadStreamAsync(primaryBody);
        for (var i = 1; i < streamCount; i++)
            tasks[i] = RunSecondaryStreamAsync();

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var received = Volatile.Read(ref totalReceived);
        var timedOut = Volatile.Read(ref timedOutFlag) != 0;
        if (received == 0)
            return new DownloadMeasurement(null,
                timedOut ? "Сервер скорости не передал данные за пять секунд." : "Сервер скорости вернул пустой ответ.", true);

        var elapsed = Stopwatch.GetElapsedTime(sampleStarted).TotalMilliseconds;
        if (elapsed < 100 || (!timedOut && received < minimumReliableBytes))
            return new DownloadMeasurement(null, "Недостаточно данных для точного замера скорости.", true);

        var speed = ComputeSteadySpeed(received, elapsed, Volatile.Read(ref warmupEndedAt), Volatile.Read(ref warmupBytes));
        return new DownloadMeasurement(speed, null, false);
    }

}
