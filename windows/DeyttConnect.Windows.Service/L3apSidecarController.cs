using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace DeyttConnect.Windows.Service;

internal sealed record L3apProfile(
    string ServerAddr,
    string ServerName,
    string PskHex,
    string TunnelPath = "/api/v1/sync",
    string LaneMode = "adaptive",
    bool FragEnabled = true,
    IReadOnlyList<int>? HopPorts = null,
    string? TuningJson = null)
{
    public override string ToString() =>
        $"L3apProfile(ServerAddr={ServerAddr}, ServerName={ServerName}, TunnelPath={TunnelPath}, LaneMode={LaneMode}, FragEnabled={FragEnabled})";
}

/// <summary>
/// Manages an isolated l3ap.exe sidecar exposing an authenticated loopback SOCKS5 proxy.
/// Secrets (PSK and SOCKS5 credentials) are passed strictly via process environment variables.
/// </summary>
internal sealed class L3apSidecarController : IDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private EngineProcessLifetime? _lifetime;
    private bool _disposing;

    public event Action<int>? UnexpectedExit;

    public int Port { get; private set; }
    public string Username { get; private set; }
    public string Password { get; private set; }
    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _process is { HasExited: false };
        }
    }

    public L3apSidecarController()
    {
        Username = GenerateSecretToken();
        Password = GenerateSecretToken();
    }

    public static void ValidateProfile(L3apProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.ServerAddr))
            throw new ArgumentException("ServerAddr is required.", nameof(profile));
        if (string.IsNullOrWhiteSpace(profile.PskHex) || profile.PskHex.Length != 64 ||
            !profile.PskHex.All(Uri.IsHexDigit))
            throw new ArgumentException("PskHex must be 64 hex characters.", nameof(profile));
        if (profile.HopPorts is { Count: > 0 } && profile.HopPorts.Any(p => p <= 0 || p > 65535))
            throw new ArgumentException("HopPorts entries must be in 1..65535.", nameof(profile));
    }

    private static string ExtractHost(string addr)
    {
        if (addr.StartsWith('['))
        {
            var end = addr.IndexOf(']');
            if (end > 1) return addr[1..end];
        }
        var colon = addr.LastIndexOf(':');
        return colon > 0 && addr.IndexOf(':') == colon ? addr[..colon] : addr;
    }

    public static IReadOnlyList<string> BuildArguments(L3apProfile profile, int localPort)
    {
        ValidateProfile(profile);
        var sni = string.IsNullOrWhiteSpace(profile.ServerName)
            ? ExtractHost(profile.ServerAddr)
            : profile.ServerName;
        var lane = string.IsNullOrWhiteSpace(profile.LaneMode) ||
                   string.Equals(profile.LaneMode, "auto", StringComparison.OrdinalIgnoreCase)
            ? "adaptive"
            : profile.LaneMode;
        var args = new List<string>
        {
            "client",
            "--server", profile.ServerAddr,
            "--sni", sni,
            "--path", string.IsNullOrWhiteSpace(profile.TunnelPath) ? "/api/v1/sync" : profile.TunnelPath,
            "--socks", $"127.0.0.1:{localPort}",
            "--lane", lane,
            profile.FragEnabled ? "--frag=true" : "--frag=false",
        };
        if (profile.HopPorts is { Count: > 0 })
        {
            args.Add("--hop-ports");
            args.Add(string.Join(",", profile.HopPorts));
        }
        return args;
    }

    public async Task StartAsync(string executablePath, L3apProfile profile, CancellationToken cancellationToken)
    {
        ValidateProfile(profile);
        if (!File.Exists(executablePath))
            throw new FileNotFoundException("l3ap sidecar executable not found.", executablePath);

        Dispose();

        var port = AllocateLoopbackPort();
        var user = GenerateSecretToken();
        var pass = GenerateSecretToken();

        var psi = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var arg in BuildArguments(profile, port))
            psi.ArgumentList.Add(arg);

        psi.Environment["L3AP_PSK"] = profile.PskHex;
        psi.Environment["L3AP_SOCKS_USER"] = user;
        psi.Environment["L3AP_SOCKS_PASS"] = pass;
        psi.Environment["GOMEMLIMIT"] = "12MiB";
        psi.Environment["GOGC"] = "40";
        if (!string.IsNullOrWhiteSpace(profile.TuningJson))
            psi.Environment["L3AP_TUNING_JSON"] = profile.TuningJson;

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.Exited += (_, _) => HandleProcessExited(proc);
        lock (_gate)
        {
            _disposing = false;
            _process = proc;
            Port = port;
            Username = user;
            Password = pass;
        }
        if (!proc.Start())
        {
            Dispose();
            throw new InvalidOperationException("Failed to start l3ap sidecar.");
        }
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var lifetime = EngineProcessLifetime.Attach(proc);
                lock (_gate)
                {
                    if (ReferenceEquals(_process, proc))
                        _lifetime = lifetime;
                    else
                        lifetime.Dispose();
                }
            }
            catch
            {
                // Keep sidecar functional even if nested job assignment is denied.
            }
        }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        try
        {
            await WaitForPortAsync(port, TimeSpan.FromSeconds(10), () => proc.HasExited, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static int AllocateLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitForPortAsync(int port, TimeSpan timeout, Func<bool> processExited, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (processExited())
                throw new InvalidOperationException($"l3ap sidecar exited prematurely before opening 127.0.0.1:{port}.");
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }
        throw new TimeoutException($"l3ap SOCKS5 proxy did not open on 127.0.0.1:{port} within {timeout.TotalSeconds:0}s.");
    }

    private static string GenerateSecretToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    internal void AttachProcessForExitMonitoring(Process proc, int port = 0)
    {
        proc.EnableRaisingEvents = true;
        proc.Exited += (_, _) => HandleProcessExited(proc);
        lock (_gate)
        {
            _disposing = false;
            _process = proc;
            Port = port;
        }
    }

    private void HandleProcessExited(Process proc)
    {
        int exitCode;
        EngineProcessLifetime? lifetime;
        lock (_gate)
        {
            if (_disposing || !ReferenceEquals(_process, proc))
                return;
            _process = null;
            lifetime = _lifetime;
            _lifetime = null;
            Port = 0;
            try { exitCode = proc.ExitCode; }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { exitCode = -1; }
        }
        lifetime?.Dispose();
        try { proc.Dispose(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        UnexpectedExit?.Invoke(exitCode);
    }

    public void Dispose()
    {
        Process? proc;
        EngineProcessLifetime? lifetime;
        lock (_gate)
        {
            _disposing = true;
            proc = _process;
            _process = null;
            lifetime = _lifetime;
            _lifetime = null;
            Port = 0;
        }
        lifetime?.Dispose();
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(2000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        finally
        {
            proc.Dispose();
        }
    }
}
