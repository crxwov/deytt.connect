using System.Diagnostics;
using System.Reflection;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.Service;
using Xunit;

namespace DeyttConnect.Protocol.Tests;

public class LocalBypassTests
{
    [Fact]
    public async Task UnconfirmedShutdownKeepsLocalBypassAvailableForRetry()
    {
        var engine = new EngineController();
        using var unassociatedProcess = new Process();
        var processField = typeof(EngineController).GetField("_localProcess", BindingFlags.Instance | BindingFlags.NonPublic)!;
        processField.SetValue(engine, unassociatedProcess);

        var failed = await engine.StopAsync();

        Assert.Equal("degraded", failed.State);
        Assert.Equal(LocalBypass.RouteId, failed.RouteTag);
        Assert.True(WindowsTunnelHealth.IsTunnelActive(failed.State));
        Assert.Same(unassociatedProcess, processField.GetValue(engine));

        processField.SetValue(engine, null);
        Assert.Equal("disconnected", (await engine.StopAsync()).State);
    }

    [Fact]
    public async Task NativeCurlTreatsHttp404AsSuccessfulResponseLikeZapret()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
            using var stream = connection.GetStream();
            var buffer = new byte[4096];
            await stream.ReadAsync(buffer, deadline.Token);
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
                "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), deadline.Token);
        });
        var method = typeof(EngineController).GetMethod("CurlLocalAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var check = (Task<(string State, int? Code)>)method.Invoke(null,
            [$"http://127.0.0.1:{port}/", null, deadline.Token])!;
        var result = await check;
        await server;
        Assert.Equal("ok", result.State);
        Assert.Equal(404, result.Code);
    }
    [Fact]
    public void HttpErrorCountsAsResponseButNotAsAvailabilityOrAverage()
    {
        var result = new LocalStrategyResult("ALT", "complete",
            [new("youtube", true, 40, null, 200), new("discord", true, 80, null, 204),
             new("gstatic", false, 500, "http 403", 403), new("cloudflare", false, null, "timeout")]);
        Assert.Equal(3, result.HttpResponses);
        Assert.Equal(2, result.Successes);
        Assert.Equal(60, result.ResponseTime);
    }
    [Fact] public void BlockedServicesTakePriorityOverControlSites()
    {
        var controls = new LocalStrategyResult("ALT11", "complete",
            [new("google", true, 10, null), new("gstatic", true, 10, null), new("cloudflare", true, 10, null)]);
        Assert.Equal("ALT", LocalBypass.Recommend([controls, Result("ALT", true, 100)], "ALT11"));
        Assert.Null(LocalBypass.Recommend([controls], "ALT11"));
        var assets = new LocalStrategyResult("ALT11", "complete",
            [new("youtube image", true, 10, null), new("youtube short", true, 10, null), new("discord cdn", true, 10, null)]);
        Assert.Equal("ALT", LocalBypass.Recommend([assets, Result("ALT", true, 100)], "ALT11"));
        Assert.Null(LocalBypass.Recommend([assets], "ALT11"));
    }
    private static LocalStrategyResult Result(string strategy, bool success, long latency) =>
        new(strategy, "complete", [new("youtube", success, latency, success ? null : "timeout")]);

    [Fact] public void NoSuccessHasNoRecommendation() =>
        Assert.Null(LocalBypass.Recommend([Result("ALT11", false, 1)], "ALT11"));

    [Fact] public void EqualResultsPreferCurrent() =>
        Assert.Equal("ALT11", LocalBypass.Recommend([Result("ALT", true, 10), Result("ALT11", true, 10)], "ALT11"));

    [Fact] public void FasterSuccessWins() =>
        Assert.Equal("ALT", LocalBypass.Recommend([Result("ALT", true, 5), Result("ALT11", true, 10)], "ALT11"));

    [Fact] public void PartialResultsCannotBeRecommended() =>
        Assert.Null(LocalBypass.Recommend([Result("ALT11", true, 1) with { State = "cancelled" }], "ALT11"));

    [Theory]
    [InlineData(WindowsPipeCommand.StartLocalBypass)]
    [InlineData(WindowsPipeCommand.ProbeLocalBypass)]
    [InlineData(WindowsPipeCommand.CancelLocalBypass)]
    [InlineData(WindowsPipeCommand.LocalBypassProgress)]
    public void CommandsRoundTrip(WindowsPipeCommand command)
    {
        var request = new WindowsPipeRequest { Command = command, Method = "ALT11" };
        Assert.Equal(command, WindowsPipeProtocol.DeserializeRequest(WindowsPipeProtocol.SerializeRequest(request)).Command);
    }

    [Fact]
    public void ConnectedLocalBypassSnapshotRequiresFreshHealthTimestamp()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var missingHealth = new WindowsTunnelSnapshot("connected", "запрет · без смены ip", LocalBypass.RouteId, now);
        var fresh = new WindowsTunnelSnapshot("connected", "запрет · без смены ip", LocalBypass.RouteId, now, HealthCheckedAt: now);

        Assert.False(WindowsTunnelHealth.IsFreshlyConnected(missingHealth, now));
        Assert.True(WindowsTunnelHealth.IsFreshlyConnected(fresh, now.AddSeconds(45)));
        Assert.False(WindowsTunnelHealth.IsFreshlyConnected(fresh, now.AddSeconds(121)));
    }
}
