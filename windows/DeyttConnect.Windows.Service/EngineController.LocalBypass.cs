using System.Diagnostics;
using System.Text.Json;
using DeyttConnect.Protocol;

namespace DeyttConnect.Windows.Service;

internal sealed partial class EngineController
{
    private const string LocalProcessStopError = "не удалось подтвердить остановку winws2 и его процессов";
    private sealed class LocalProcessStopException() : InvalidOperationException(LocalProcessStopError) { }
    private Process? _localProcess;
    private EngineProcessLifetime? _localLifetime;
    private CancellationTokenSource? _localCancellation;
    private long _localGeneration;
    private long _localProgressAt;
    private readonly object _localProgressLock = new();
    private readonly List<LocalStrategyResult> _localResults = [];
    private sealed record Strategy(string Id, string[] Arguments);
    private static string LocalDirectory => Path.Combine(AppContext.BaseDirectory, "local-bypass");

    private static Strategy[] ReadLocalStrategies() => JsonSerializer.Deserialize<Strategy[]>(
        File.ReadAllText(Path.Combine(LocalDirectory, "strategies.json")))
        ?? throw new InvalidDataException("не найдены стратегии запрета");

    private long CancelLocalOperation()
    {
        var generation = Interlocked.Increment(ref _localGeneration);
        try { Volatile.Read(ref _localCancellation)?.Cancel(); }
        catch (ObjectDisposedException) { }
        return generation;
    }

    public ServiceSnapshot LocalProgress()
    {
        Interlocked.Exchange(ref _localProgressAt, Environment.TickCount64);
        lock (_localProgressLock)
            return Snapshot with { LocalResults = _localResults.ToArray() };
    }

    public ServiceSnapshot CancelLocal()
    {
        CancelLocalOperation();
        return new ServiceSnapshot("stopping", "останавливаем замер");
    }

    public async Task<ServiceSnapshot> StartLocalAsync(string strategy, bool measure, CancellationToken token)
    {
        var generation = CancelLocalOperation();
        CancelProbe();
        try { _verification?.Cancel(); } catch (ObjectDisposedException) { }
        await _gate.WaitAsync(token).ConfigureAwait(false);
        var operationOwnsGate = false;
        try
        {
            if (generation != Volatile.Read(ref _localGeneration)) return Snapshot;
            StopCore();
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (measure) cancellation.CancelAfter(TimeSpan.FromMinutes(20));
            Interlocked.Exchange(ref _localProgressAt, Environment.TickCount64);
            Volatile.Write(ref _localCancellation, cancellation);
            if (generation != Volatile.Read(ref _localGeneration)) cancellation.Cancel();
            lock (_localProgressLock) _localResults.Clear();
            SetSnapshot(new ServiceSnapshot(measure ? "probing" : "starting", measure ? "замер стратегий" : "запуск запрета", LocalBypass.RouteId));
            // Keep the pipe responsive to stop/cancel while one exclusive operation owns the gate.
            _ = Task.Run(async () =>
            {
                using var heartbeat = measure ? new Timer(_ =>
                {
                    if (Environment.TickCount64 - Volatile.Read(ref _localProgressAt) > 15000)
                        try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
                }, null, 15000, 5000) : null;
                try
                {
                    EnsureNoExternalZapret();
                    var strategies = ReadLocalStrategies();
                    if (!measure)
                    {
                        var selected = strategies.FirstOrDefault(item => item.Id == strategy)
                            ?? strategies.FirstOrDefault(item => item.Id == LocalBypass.DefaultStrategy)
                            ?? strategies.FirstOrDefault()
                            ?? throw new InvalidDataException("не найдены стратегии запрета");
                        strategies = [selected];
                    }
                    foreach (var item in strategies)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        lock (_localProgressLock) _localResults.Add(new(item.Id, "running", []));
                        try
                        {
                            await LaunchLocalAsync(item, cancellation.Token, measure).ConfigureAwait(false);
                            if (!measure)
                            {
                                cancellation.Token.ThrowIfCancellationRequested();
                                var connectedAt = DateTimeOffset.UtcNow;
                                SetSnapshot(new ServiceSnapshot("connected", "запрет · без смены ip", LocalBypass.RouteId,
                                    connectedAt, HealthCheckedAt: connectedAt));
                                _ = MonitorLocalAsync(_localProcess!);
                                return;
                            }
                            var resources = await CheckLocalResourcesAsync(cancellation.Token, resource =>
                            {
                                lock (_localProgressLock)
                                {
                                    var progress = _localResults[^1];
                                    _localResults[^1] = progress with { Resources = [.. progress.Resources, resource] };
                                }
                            }).ConfigureAwait(false);
                            lock (_localProgressLock) _localResults[^1] = new(item.Id, "complete", resources);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception error)
                        {
                            if (!measure) throw;
                            lock (_localProgressLock) _localResults[^1] = new(item.Id, "complete",
                                [new("engine", false, null, error.Message)]);
                        }
                        finally
                        {
                            if (measure && !StopLocalProcess())
                                throw new LocalProcessStopException();
                        }
                    }
                    SetSnapshot(new ServiceSnapshot("disconnected", "замер завершён · отключено"));
                }
                catch (OperationCanceledException)
                {
                    if (!StopLocalProcess()) { SetLocalStopFailure(); return; }
                    lock (_localProgressLock)
                        if (_localResults.LastOrDefault()?.State == "running")
                            _localResults[^1] = _localResults[^1] with { State = "cancelled" };
                    SetSnapshot(new ServiceSnapshot("disconnected", "замер отменён · отключено"));
                }
                catch (Exception error)
                {
                    if (StopLocalProcess()) SetError(error.Message);
                    else SetLocalStopFailure();
                }
                finally
                {
                    if (ReferenceEquals(_localCancellation, cancellation)) _localCancellation = null;
                    cancellation.Dispose();
                    _gate.Release();
                }
            });
            operationOwnsGate = true;
            return Snapshot;
        }
        catch (LocalProcessStopException) { return Snapshot; }
        finally
        {
            if (!operationOwnsGate) _gate.Release();
        }
    }

    private static void EnsureNoExternalZapret()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("запрет доступен на windows и android");
        foreach (var name in new[] { "winws", "winws2" })
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                if (processes.Length != 0)
                    throw new InvalidOperationException("обнаружен сторонний zapret. остановите его и повторите подключение");
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
    }

    private async Task LaunchLocalAsync(Strategy strategy, CancellationToken token, bool measuring = false)
    {
        EnsureNoExternalZapret();
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(Path.Combine(LocalDirectory, "bin", "winws2.exe"))
        {
            WorkingDirectory = Path.Combine(LocalDirectory, "bin"),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
        };
        // Paths originate exclusively from the installed pinned bundle, never from pipe arguments.
        foreach (var argument in strategy.Arguments)
        {
            // Flowseal standard tests temporarily use ipset=any for every target.
            if (measuring && argument.StartsWith("--ipset=", StringComparison.Ordinal)) continue;
            start.ArgumentList.Add(argument.Replace("bin/", Path.Combine(LocalDirectory, "bin") + Path.DirectorySeparatorChar)
                .Replace("lists/", Path.Combine(LocalDirectory, "lists") + Path.DirectorySeparatorChar)
                .Replace("lua/", Path.Combine(LocalDirectory, "lua") + Path.DirectorySeparatorChar));
        }
        var owned = Process.Start(start) ?? throw new InvalidOperationException("не удалось запустить winws2");
        _localProcess = owned;
        var stderrLines = new Queue<string>(4);
        owned.ErrorDataReceived += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(args.Data)) return;
            lock (stderrLines)
            {
                if (stderrLines.Count == 4) stderrLines.Dequeue();
                stderrLines.Enqueue(args.Data.Trim());
            }
        };
        try
        {
            _localLifetime = EngineProcessLifetime.Attach(owned);
            owned.BeginErrorReadLine();
            await Task.Delay(750, token).ConfigureAwait(false);
            if (owned.HasExited)
            {
                string detail;
                lock (stderrLines) detail = string.Join(" · ", stderrLines);
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                    ? $"winws2 завершился: {owned.ExitCode}. проверьте WinDivert и права службы"
                    : $"winws2 завершился ({owned.ExitCode}): {detail}");
            }
        }
        catch
        {
            if (!StopLocalProcess()) throw new LocalProcessStopException();
            throw;
        }
    }

    private async Task MonitorLocalAsync(Process process)
    {
        try
        {
            var exitTask = process.WaitForExitAsync();
            while (!exitTask.IsCompleted)
            {
                var finished = await Task.WhenAny(exitTask, Task.Delay(TimeSpan.FromSeconds(45))).ConfigureAwait(false);
                if (finished == exitTask) break;
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (!ReferenceEquals(_localProcess, process) || process.HasExited) return;
                    if (Snapshot.State == "connected" && Snapshot.RouteTag == LocalBypass.RouteId)
                        SetSnapshot(Snapshot with { HealthCheckedAt = DateTimeOffset.UtcNow });
                }
                finally { _gate.Release(); }
            }
            await exitTask.ConfigureAwait(false);
        }
        catch (InvalidOperationException) { return; }
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(_localProcess, process))
            {
                if (StopLocalProcess()) SetError("движок запрета остановился. подключение выключено");
                else SetLocalStopFailure();
            }
        }
        finally { _gate.Release(); }
    }

    private static async Task<LocalResourceResult[]> CheckLocalResourcesAsync(CancellationToken token, Action<LocalResourceResult> onResult)
    {
        const int parallelProbes = 6;
        using var limit = new SemaphoreSlim(parallelProbes);
        return await Task.WhenAll(LocalBypass.Resources.Select(async resource =>
        {
            await limit.WaitAsync(token).ConfigureAwait(false);
            LocalResourceResult result;
            try
            {
                var pingOnly = resource.Url.StartsWith("ping:", StringComparison.Ordinal);
                var http = pingOnly ? (State: "—", Code: (int?)null) : await CurlLocalAsync(resource.Url, null, token).ConfigureAwait(false);
                var tls12 = pingOnly ? (State: "—", Code: (int?)null) : await CurlLocalAsync(resource.Url, "1.2", token).ConfigureAwait(false);
                var tls13 = pingOnly ? (State: "—", Code: (int?)null) : await CurlLocalAsync(resource.Url, "1.3", token).ConfigureAwait(false);
                long? pingMs = null;
                using var ping = new System.Net.NetworkInformation.Ping();
                try
                {
                    var reply = await ping.SendPingAsync(pingOnly ? resource.Url[5..] : new Uri(resource.Url).Host, TimeSpan.FromSeconds(1), cancellationToken: token).ConfigureAwait(false);
                    if (reply.Status == System.Net.NetworkInformation.IPStatus.Success) pingMs = reply.RoundtripTime;
                }
                catch (Exception) when (!token.IsCancellationRequested) { }
                result = new(resource.Name, pingOnly ? pingMs.HasValue : http.State == "ok", pingMs, http.State == "ok" ? null : http.State,
                    http.Code, http.State, tls12.State, tls13.State);
            }
            finally { limit.Release(); }
            onResult(result);
            return result;
        })).ConfigureAwait(false);
    }

    private static async Task<(string State, int? Code)> CurlLocalAsync(string url, string? tls, CancellationToken token)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "curl.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-q", "--noproxy", "*", "-I", "-s", "-m", "4", "--connect-timeout", "2", "-o", "NUL", "-w", "%{http_code}", "--show-error" })
            start.ArgumentList.Add(argument);
        foreach (var argument in tls is null ? new[] { "--http1.1" } : new[] { "--tlsv" + tls, "--tls-max", tls })
            start.ArgumentList.Add(argument);
        start.ArgumentList.Add(url);
        using var process = Process.Start(start) ?? throw new IOException("curl could not start");
        using var cancelled = token.Register(() => TryKill(process));
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        var body = (await output.ConfigureAwait(false)).Trim();
        var error = await errors.ConfigureAwait(false);
        int? code = int.TryParse(body, out var value) && value >= 100 ? value : null;
        if (process.ExitCode == 0) return ("ok", code);
        if (process.ExitCode is 6 or 60 or 51 || error.Contains("certificate", StringComparison.OrdinalIgnoreCase)) return ("ssl", code);
        if (process.ExitCode == 35 || error.Contains("not supported", StringComparison.OrdinalIgnoreCase) || error.Contains("schannel", StringComparison.OrdinalIgnoreCase)) return ("unsupported", code);
        return ("error", code);
    }

    private void SetLocalStopFailure() =>
        SetSnapshot(new ServiceSnapshot("degraded", LocalProcessStopError, LocalBypass.RouteId, Snapshot.ConnectedAt));

    private bool StopLocalProcess()
    {
        var process = _localProcess;
        var lifetime = _localLifetime;
        try
        {
            if (lifetime is not null)
            {
                if (!lifetime.TerminateAndWait(TimeSpan.FromSeconds(5))) return false;
            }
            else if (process is not null)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                if (!process.WaitForExit(5000)) return false;
            }
            _localProcess = null;
            _localLifetime = null;
            process?.Dispose();
            lifetime?.Dispose();
            return true;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or
            ObjectDisposedException or AggregateException)
        {
            return false;
        }
    }
}
