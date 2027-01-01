using System.Diagnostics;
using DeyttConnect.Windows.Service;
using Xunit;

namespace DeyttConnect.Protocol.Tests;

public sealed class L3apSidecarControllerTests
{
    [Fact]
    public async Task UnexpectedExitFiresEventWithExitCodeAndResetsState()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var sidecar = new L3apSidecarController();
        var exitSignal = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        sidecar.UnexpectedExit += code => exitSignal.TrySetResult(code);

        var proc = StartPowerShell("exit 42");
        try
        {
            sidecar.AttachProcessForExitMonitoring(proc, port: 41234);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var exitCode = await exitSignal.Task.WaitAsync(timeout.Token);

            Assert.Equal(42, exitCode);
            Assert.False(sidecar.IsRunning);
            Assert.Equal(0, sidecar.Port);
        }
        finally
        {
            StopAndDisposeSafely(proc);
        }
    }

    [Fact]
    public void DisposeDoesNotFireUnexpectedExit()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var fired = false;
        var sidecar = new L3apSidecarController();
        sidecar.UnexpectedExit += _ => fired = true;

        var proc = StartPowerShell("Start-Sleep -Seconds 120");
        try
        {
            sidecar.AttachProcessForExitMonitoring(proc, port: 41235);
            Assert.True(sidecar.IsRunning);
            Assert.Equal(41235, sidecar.Port);

            sidecar.Dispose();

            Assert.False(sidecar.IsRunning);
            Assert.Equal(0, sidecar.Port);
            Assert.False(fired);
        }
        finally
        {
            sidecar.Dispose();
            StopAndDisposeSafely(proc);
        }
    }

    private static Process StartPowerShell(string command)
    {
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershell))
            throw new FileNotFoundException("Windows PowerShell is required for L3apSidecarController tests.");

        var start = new ProcessStartInfo
        {
            FileName = powershell,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add(command);
        return Process.Start(start)
               ?? throw new InvalidOperationException("Could not start a test-owned PowerShell process.");
    }

    private static void StopAndDisposeSafely(Process? process)
    {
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
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException)
        {
        }
        try { process.Dispose(); }
        catch (ObjectDisposedException) { }
    }
}
