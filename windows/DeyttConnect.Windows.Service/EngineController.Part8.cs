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
    private void StopCore()
    {
        if (!StopLocalProcess())
        {
            SetLocalStopFailure();
            throw new LocalProcessStopException();
        }
        _healthMonitor?.Stop();
        _healthMonitor?.Dispose();
        _healthMonitor = null;
        _activeRouteTelemetry?.Dispose();
        _activeRouteTelemetry = null;
        _connectedProbe = null;
        SetSnapshot(Snapshot with
        {
            ActiveRouteTag = null,
            TunnelLatencyMilliseconds = null,
            TunnelLatencyError = null,
        });
        _verification?.Cancel();
        _verification?.Dispose();
        _verification = null;

        StopOwnedEngineProcess();
        StopOwnedXrayProcess();
        StopOwnedL3apSidecars();

        if (_profilePath is { } path)
        {
            try { File.Delete(path); }
            catch { }
            _profilePath = null;
        }
        if (_xrayProfilePath is { } xrayPath)
        {
            try { File.Delete(xrayPath); }
            catch { }
            _xrayProfilePath = null;
        }
        _routeTag = null;
        _tunAddresses = null;
        _canaryAddresses = null;
        _tunStartupCollisionRetries = 0;
    }

    private void StopOwnedL3apSidecars()
    {
        try { _l3apSidecar?.Dispose(); }
        catch { }
        _l3apSidecar = null;
        foreach (var sidecar in _probeL3apSidecars)
        {
            try { sidecar.Dispose(); }
            catch { }
        }
        _probeL3apSidecars.Clear();
    }

    private static int AllocateLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    internal readonly record struct XrayDialerCandidate(
        string Name,
        bool HasGateway,
        bool HasIpv4Gateway,
        IReadOnlyList<IPAddress> DnsAddresses);

    private static (string InterfaceName, string DnsEndpoint) FindXrayDialer(string? preferredInterface)
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(item => item.OperationalStatus == OperationalStatus.Up &&
                           item.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                           !IsOwnedTunInterface(item.Name))
            .Select(item =>
            {
                var ip = item.GetIPProperties();
                var gateways = ip.GatewayAddresses.Select(g => g.Address).Where(a => !IsAnyAddress(a)).ToArray();
                return new XrayDialerCandidate(
                    item.Name,
                    gateways.Length > 0,
                    gateways.Any(a => a.AddressFamily == AddressFamily.InterNetwork),
                    ip.DnsAddresses.ToArray());
            })
            .ToArray();
        return SelectXrayDialer(candidates, preferredInterface, OperatingSystem.IsLinux());
    }

    internal static (string InterfaceName, string DnsEndpoint) SelectXrayDialer(
        IReadOnlyList<XrayDialerCandidate> candidates, string? preferredInterface, bool isLinux)
    {
        if (preferredInterface is not null)
        {
            var preferred = candidates.FirstOrDefault(item =>
                string.Equals(item.Name, preferredInterface, StringComparison.OrdinalIgnoreCase));
            if (preferred == default)
                throw new InvalidOperationException("Не найдена сеть для LTE Xray.");
            if (isLinux)
                return (preferred.Name, string.Empty);
            var dns = SelectXrayDnsEndpoint(preferred.DnsAddresses)
                ?? throw new InvalidOperationException("У сети LTE Xray не найден DNS-сервер.");
            return (preferred.Name, dns);
        }

        var withGateway = candidates.Where(item => item.HasGateway).ToArray();
        if (withGateway.Length == 0)
            throw new InvalidOperationException("Не найдена сеть для LTE Xray.");
        if (isLinux)
            return (withGateway[0].Name, string.Empty);

        var resolved = withGateway
            .Select(item => (Candidate: item, Dns: SelectXrayDnsEndpoint(item.DnsAddresses)))
            .Where(pair => pair.Dns is not null)
            .OrderByDescending(pair => pair.Candidate.HasIpv4Gateway)
            .ThenByDescending(pair => pair.Candidate.DnsAddresses.Any(IsUsableIpv4Dns))
            .FirstOrDefault();
        if (resolved.Dns is null)
            throw new InvalidOperationException("У сети LTE Xray не найден DNS-сервер.");
        return (resolved.Candidate.Name, resolved.Dns);
    }

    internal static string? SelectXrayDnsEndpoint(IEnumerable<IPAddress> addresses)
    {
        var usable = addresses.Where(IsUsableDns).ToArray();
        var selected = usable.FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork)
            ?? usable.FirstOrDefault();
        if (selected is null)
            return null;
        if (selected.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var normalized = selected.ScopeId != 0 ? new IPAddress(selected.GetAddressBytes()) : selected;
            return $"[{normalized}]:53";
        }
        return $"{selected}:53";
    }

    private static bool IsUsableIpv4Dns(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && IsUsableDns(address);

    private static bool IsUsableDns(IPAddress address) =>
        !IsAnyAddress(address) &&
        !IPAddress.IsLoopback(address) &&
        !address.IsIPv6LinkLocal &&
        !address.IsIPv6SiteLocal;

    private static bool IsAnyAddress(IPAddress address) =>
        address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);

    private async Task<Process> StartProfileXrayAsync(string config, IReadOnlyList<int> ports,
        CancellationToken cancellationToken)
    {
        var dialer = FindXrayDialer(null);
        if (OperatingSystem.IsLinux())
        {
            var profile = JsonNode.Parse(config)!.AsObject();
            // The upstream addresses were resolved before TUN starts. Keep their sockets on the uplink.
            if (profile["outbounds"] is JsonArray outbounds)
            {
                foreach (var node in outbounds)
                {
                    if (node is not JsonObject outbound)
                        continue;
                    if (outbound["streamSettings"] is not JsonObject streamSettings)
                    {
                        streamSettings = new JsonObject();
                        outbound["streamSettings"] = streamSettings;
                    }
                    if (streamSettings["sockopt"] is not JsonObject sockopt)
                    {
                        sockopt = new JsonObject();
                        streamSettings["sockopt"] = sockopt;
                    }
                    sockopt["interface"] = dialer.InterfaceName;
                }
            }
            config = profile.ToJsonString();
        }
        _xrayProfilePath = WritePrivateProfile(config);
        var diagnostic = new EngineRuntimeDiagnostic();
        var process = StartOwnedXray(_xrayProfilePath, dialer.InterfaceName, dialer.DnsEndpoint, diagnostic);
        await Task.WhenAll(ports.Select(port => WaitForXraySocksAsync(process, port, diagnostic, cancellationToken)))
            .ConfigureAwait(false);
        return process;
    }

    private Process StartOwnedXray(string profilePath, string interfaceName, string dnsEndpoint,
        EngineRuntimeDiagnostic diagnostic)
    {
        var xrayPath = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "xray.exe" : "xray");
        if (!File.Exists(xrayPath))
            throw new FileNotFoundException("Не найден компонент CDN Xray. Переустановите Connect.", xrayPath);
        var process = StartXrayProcess(xrayPath, profilePath, interfaceName, dnsEndpoint, diagnostic);
        try
        {
            _xrayLifetime = EngineProcessLifetime.Attach(process);
            _xray = process;
            return process;
        }
        catch
        {
            TryKill(process);
            process.Dispose();
            throw;
        }
    }

    private static Process StartXrayProcess(string xrayPath, string profilePath, string interfaceName,
        string dnsEndpoint, EngineRuntimeDiagnostic diagnostic)
    {
        var start = new ProcessStartInfo
        {
            FileName = xrayPath,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("run");
        if (OperatingSystem.IsWindows())
        {
            start.ArgumentList.Add("-dns");
            start.ArgumentList.Add(dnsEndpoint);
            start.ArgumentList.Add("-interface");
            start.ArgumentList.Add(interfaceName);
        }
        start.ArgumentList.Add("-config");
        start.ArgumentList.Add(profilePath);
        var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить CDN Xray.");
        diagnostic.Attach(process.StandardOutput, process.StandardError);
        return process;
    }

    private static async Task WaitForXraySocksAsync(Process process, int port, EngineRuntimeDiagnostic diagnostic,
        CancellationToken cancellationToken)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        var attempt = 0;
        while (deadline.Elapsed < TimeSpan.FromSeconds(15))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                await diagnostic.WaitForDrainAsync().ConfigureAwait(false);
                var reason = diagnostic.ExitReason;
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(reason)
                    ? $"CDN Xray завершился при запуске (код {process.ExitCode})."
                    : $"CDN Xray завершился при запуске: {reason}");
            }
            using var socket = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(attempt++ < 25 ? 20 : 50, cancellationToken).ConfigureAwait(false);
            }
        }
        throw new TimeoutException("CDN Xray не открыл локальный SOCKS-порт.");
    }

    private async Task MonitorXrayAsync(Process process)
    {
        try { await process.WaitForExitAsync().ConfigureAwait(false); }
        catch { return; }
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_xray, process))
                return;
            StopCore();
            SetError("LTE-маршрут отключился. Повторите подключение.");
        }
        finally
        {
            _gate.Release();
        }
    }

    private void StopOwnedXrayProcess()
    {
        var process = _xray;
        _xray = null;
        _xrayLifetime?.Dispose();
        _xrayLifetime = null;
        if (process is null)
            return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5_000);
            }
        }
        catch
        {
            // Continue clearing service state and private profile data.
        }
        process.Dispose();
    }

    private void StopOwnedEngineProcess()
    {
        var process = _engine;
        _engine = null;
        var lifetime = _engineLifetime;
        _engineLifetime = null;
        if (OperatingSystem.IsLinux() && lifetime is not null)
        {
            try { lifetime.TerminateAndWait(TimeSpan.FromSeconds(5)); }
            catch { /* Continue with forced cleanup below. */ }
        }
        lifetime?.Dispose();
        if (process is null)
            return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5_000);
            }
        }
        catch
        {
            // Continue clearing service state and private profile data.
        }
        process.Dispose();
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // The caller reports the validation timeout without leaking process output.
        }
    }

    private ServiceSnapshot SetError(string detail)
    {
        var snapshot = new ServiceSnapshot("error", detail);
        SetSnapshot(snapshot);
        return snapshot;
    }

    private void SetSnapshot(ServiceSnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);
}
