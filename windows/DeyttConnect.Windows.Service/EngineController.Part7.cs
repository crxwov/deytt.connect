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
    internal static async Task<DownloadMeasurement> ReadDownloadSampleAsync(Stream body, long? contentLength,
        CancellationToken cancellationToken, Action<long, long, long?> reportProgress, TimeSpan sampleDuration)
    {
        const long maximumSampleBytes = 32L * 1024 * 1024;
        const long minimumReliableBytes = 256L * 1024;
        var expectedBytes = contentLength is > 0 ? Math.Min(contentLength.Value, maximumSampleBytes) : maximumSampleBytes;
        using var sampleTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sampleTimeout.CancelAfter(sampleDuration);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        long received = 0;
        long lastProgress = 0;
        long warmupEndedAt = 0;
        long warmupBytes = 0;
        var sampleStarted = Stopwatch.GetTimestamp();
        var timedOut = false;
        try
        {
            while (received < maximumSampleBytes)
            {
                int count;
                try
                {
                    count = await body.ReadAsync(buffer.AsMemory(), sampleTimeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && received > 0)
                {
                    timedOut = true;
                    break;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return new DownloadMeasurement(null, "Сервер скорости не передал данные за пять секунд.", true);
                }
                if (count <= 0)
                    break;
                received += count;
                var elapsedMs = Stopwatch.GetElapsedTime(sampleStarted).TotalMilliseconds;
                if (warmupEndedAt == 0 && elapsedMs >= DownloadWarmupMilliseconds)
                {
                    warmupEndedAt = Stopwatch.GetTimestamp();
                    warmupBytes = received;
                }
                if (lastProgress == 0 || Stopwatch.GetElapsedTime(lastProgress).TotalMilliseconds >= 200)
                {
                    reportProgress(received, expectedBytes,
                        elapsedMs >= 200 ? ComputeSteadySpeed(received, elapsedMs, warmupEndedAt, warmupBytes) : null);
                    lastProgress = Stopwatch.GetTimestamp();
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (received == 0)
            return new DownloadMeasurement(null, "Сервер скорости вернул пустой ответ.", true);

        if (!timedOut && contentLength is > 0 && received < expectedBytes && received < minimumReliableBytes)
            return new DownloadMeasurement(null, "Сервер скорости вернул неполный объём данных.", true);

        var elapsed = Stopwatch.GetElapsedTime(sampleStarted).TotalMilliseconds;
        if (elapsed < 100 || (!timedOut && received < minimumReliableBytes))
            return new DownloadMeasurement(null, "Недостаточно данных для точного замера скорости.", true);

        return new DownloadMeasurement(ComputeSteadySpeed(received, elapsed, warmupEndedAt, warmupBytes), null, false);
    }

    private void PublishProbeProgress(ServiceProbeResult result)
    {
        if (string.IsNullOrEmpty(result.RouteTag) || result.RouteTag.Length > 256)
            return;
        var safe = result with
        {
            Stage = result.Stage is "latency" or "retry" or "waiting_speed" or "download" or "complete" or "error" or "cancelled"
                ? result.Stage : null,
            Attempt = result.Attempt is { } attempt ? Math.Clamp(attempt, 1, 3) : null,
            BytesReceived = result.BytesReceived is { } received ? Math.Clamp(received, 0, 32L * 1024 * 1024) : null,
            TotalBytes = result.TotalBytes is { } total ? Math.Clamp(total, 0, 32L * 1024 * 1024) : null,
            Error = result.Error is null ? null : result.Error.Length <= 120 ? result.Error : result.Error[..120],
        };
        lock (_probeProgressLock)
        {
            if (!_probeProgress.ContainsKey(safe.RouteTag))
                return;
            if (_probeProgress.Count <= WindowsPipeProtocol.MaximumProbeRouteCount)
                _probeProgress[safe.RouteTag] = safe;
        }
    }

    private static ServiceSnapshot ProbeError(string detail) =>
        new("probe_error", detail, ProbeResults: []);

    private static Process StartEngine(string enginePath, string command, string profilePath,
        out Task<string> standardError, bool captureStandardError = false,
        EngineRuntimeDiagnostic? runtimeDiagnostic = null)
    {
        var start = new ProcessStartInfo
        {
            FileName = enginePath,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(command);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(profilePath);

        var process = Process.Start(start) ?? throw new InvalidOperationException("Engine did not start.");
        if (captureStandardError)
        {
            process.OutputDataReceived += static (_, _) => { };
            process.BeginOutputReadLine();
            standardError = ReadBoundedStandardErrorAsync(process.StandardError);
        }
        else
        {
            standardError = Task.FromResult(string.Empty);
            if (runtimeDiagnostic is not null)
                runtimeDiagnostic.Attach(process.StandardOutput, process.StandardError);
            else
            {
                process.OutputDataReceived += static (_, _) => { };
                process.ErrorDataReceived += static (_, _) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
        }
        return process;
    }

    private static async Task<string> ReadBoundedStandardErrorAsync(StreamReader reader)
    {
        const int maximumCharacters = 16_384;
        var output = new System.Text.StringBuilder(maximumCharacters);
        var buffer = new char[2_048];
        while (output.Length < maximumCharacters)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(0,
                Math.Min(buffer.Length, maximumCharacters - output.Length))).ConfigureAwait(false);
            if (count == 0)
                break;
            output.Append(buffer, 0, count);
        }

        if (output.Length == maximumCharacters)
        {
            while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0)
            {
                // Drain additional output without retaining it or blocking the engine process.
            }
        }
        return output.ToString();
    }

    private static string SummarizeEngineDiagnostic(string standardError)
    {
        var lines = standardError.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        var diagnostic = lines.LastOrDefault(line =>
            System.Text.RegularExpressions.Regex.IsMatch(line,
                @"(?i)\b(fatal|error|failed|invalid|unsupported|unknown|missing|decode|parse)\b"))
            ?? lines.LastOrDefault();
        if (string.IsNullOrWhiteSpace(diagnostic))
            return "Причина ядра не получена.";

        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\))", string.Empty);
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]", string.Empty);
        var configLocation = System.Text.RegularExpressions.Regex.Match(diagnostic,
            @"(?i)\bdecode config at .+?\.json:\s*");
        if (configLocation.Success)
        {
            diagnostic = "decode config: " + diagnostic[(configLocation.Index + configLocation.Length)..].Trim();
        }
        else
        {
            diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
                @"(?i)^\s*(?:FATAL|ERROR)\[\d+\]\s*", string.Empty);
        }

        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)\b(?:https?|socks5?|vless|trojan|hysteria2?|anytls)://[^\s<>]+", "[URL скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)(?<prefix>[""']?(?:password|passwd|username|user|token|secret|private[_-]?key|public[_-]?key|preshared[_-]?key|uuid|short[_-]?id|client[_-]?id|psk|alter[_-]?id|authorization)[""']?\s*[:=]\s*[""']?)[^,""'\s;}]+",
            "${prefix}[скрыто]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)(?<prefix>[""']?(?:server|host|endpoint|peer|address)[""']?\s*[:=]\s*[""']?)[^,""'\s;}]+",
            "${prefix}[адрес скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"\b(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?::\d{1,5})?\b",
            "[IP скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)(?<![0-9a-f])(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?:%[0-9a-z_-]+)?(?![0-9a-f])",
            "[IPv6 скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)(?:[a-z]:\\|\\\\)[^\s:]+", "[путь скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"\b[0-9a-f]{32,}\b", "[идентификатор скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b", "[идентификатор скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"(?i)\b(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,63}\b", "[домен скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic,
            @"\b[A-Za-z0-9_+/=-]{64,}\b", "[секрет скрыт]");
        diagnostic = System.Text.RegularExpressions.Regex.Replace(diagnostic, @"\s{2,}", " ").Trim();
        // Nested transport errors usually end with the actionable DNS/TLS/WS cause.
        // Keep enough sanitized context to distinguish those failures in the UI.
        const int maximumLength = 256;
        if (diagnostic.Length > maximumLength)
            diagnostic = diagnostic[..maximumLength] + "…";
        return diagnostic;
    }

    private static string FormatProbeStartupFailure(int exitCode, string standardError) =>
        $"Ядро VPN остановилось до начала диагностики (код {exitCode}): {SummarizeEngineDiagnostic(standardError)}";

    internal static string FormatEngineExit(int exitCode, EngineRuntimeDiagnostic diagnostic)
    {
        if (IsTunDeviceNotFunctioning(diagnostic.ExitReason))
            return "Не удалось подготовить VPN-адаптер Windows после повторной попытки. Закройте другие VPN-приложения и повторите подключение. Если ошибка сохраняется, перезагрузите Windows.";
        var detail = diagnostic.ExitReason is { } reason
            ? $"Ядро: {reason}"
            : "Причина завершения ядра не получена.";
        return $"{detail} Код завершения: 0x{unchecked((uint)exitCode):X8}.";
    }

    internal sealed class EngineRuntimeDiagnostic
    {
        private string? _latestError;
        private string? _latestLine;
        private Task _drain = Task.CompletedTask;

        public string? LatestError => Volatile.Read(ref _latestError);
        public string? ExitReason => LatestError ?? Volatile.Read(ref _latestLine);

        public void Attach(TextReader standardOutput, TextReader standardError) =>
            _drain = Task.WhenAll(DrainAsync(standardOutput), DrainAsync(standardError));

        public async Task WaitForDrainAsync()
        {
            try { await _drain.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception error) when (error is TimeoutException or IOException or ObjectDisposedException) { }
        }

        private async Task DrainAsync(TextReader reader)
        {
            // ReadLineAsync can allocate an unbounded line. Keep bounded chunks,
            // drain both pipes continuously, and retain sanitized summaries only.
            var buffer = new char[1_024];
            var line = new System.Text.StringBuilder(4_096);
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            {
                for (var index = 0; index < count; index++)
                {
                    var character = buffer[index];
                    if (character is '\r' or '\n')
                    {
                        if (line.Length != 0)
                        {
                            Record(line.ToString());
                            line.Clear();
                        }
                    }
                    else if (line.Length < 4_096)
                        line.Append(character);
                }
            }
            if (line.Length != 0)
                Record(line.ToString());
        }

        public void Record(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;
            Console.WriteLine($"[engine] {line}");
            var summary = SummarizeEngineDiagnostic(line);
            Volatile.Write(ref _latestLine, summary);
            if (System.Text.RegularExpressions.Regex.IsMatch(line,
                    @"(?i)\b(fatal|error|failed|invalid|unsupported|unknown|missing|decode|parse|panic)\b"))
            {
                // Engine shutdown can emit a final DNS "exchange failed: context canceled"
                // after the actionable startup failure. Keep cancellation as a fallback only.
                if (IsCancellationCleanup(line))
                    Interlocked.CompareExchange(ref _latestError, summary, null);
                else
                    Volatile.Write(ref _latestError, summary);
            }
        }

        private static bool IsCancellationCleanup(string line) =>
            System.Text.RegularExpressions.Regex.IsMatch(line,
                @"(?i)\b(?:context|operation|request)\s+(?:was\s+)?cancel(?:ed|led)\b");
    }

    private static string GetEnginePath()
    {
        var exeName = OperatingSystem.IsWindows() ? "DeyttVpnEngine.exe" : "DeyttVpnEngine";
        var localPath = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(localPath)) return localPath;

        if (OperatingSystem.IsLinux())
        {
            var systemPath = Path.Combine("/usr/lib/deytt-connect", exeName);
            if (File.Exists(systemPath)) return systemPath;
            var binPath = Path.Combine("/usr/bin", exeName);
            if (File.Exists(binPath)) return binPath;
        }

        return localPath;
    }

    private static string WritePrivateProfile(string content)
    {
        string directoryPath;
        if (OperatingSystem.IsWindows())
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var deyttDir = Path.Combine(programData, "DEYTT");
            var connectDir = Path.Combine(deyttDir, "Connect");
            directoryPath = Path.Combine(connectDir, "runtime");
            foreach (var segment in new[] { deyttDir, connectDir, directoryPath })
            {
                if (Directory.Exists(segment) && (File.GetAttributes(segment) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Runtime folder hierarchy cannot contain a reparse point.");
            }
            var directory = new DirectoryInfo(directoryPath);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));

            directory.Create(security);
            if ((File.GetAttributes(directoryPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Runtime folder cannot be a reparse point.");
            directory.SetAccessControl(security);

            var path = Path.Combine(directoryPath, $"{Guid.NewGuid():N}.json");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
                writer.Write(content);

            var fileSecurity = new FileSecurity();
            fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            fileSecurity.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));
            fileSecurity.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(fileSecurity);
            return path;
        }
        else
        {
            directoryPath = Path.Combine("/run/deytt-connect", "runtime");
            Directory.CreateDirectory(directoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var path = Path.Combine(directoryPath, $"{Guid.NewGuid():N}.json");
            using var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            using var writer = new StreamWriter(stream);
            writer.Write(content);
            return path;
        }
    }

    private Process StartOwnedEngine(string enginePath, string profilePath, EngineRuntimeDiagnostic diagnostic)
    {
        var process = StartEngine(enginePath, "run", profilePath, out _, runtimeDiagnostic: diagnostic);
        try
        {
            _engineLifetime = EngineProcessLifetime.Attach(process);
            _engine = process;
            return process;
        }
        catch
        {
            TryKill(process);
            process.Dispose();
            throw;
        }
    }

    private static async Task WatchProbeEngineAsync(Process process, CancellationTokenSource measurement,
        CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            measurement.Cancel();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

}
