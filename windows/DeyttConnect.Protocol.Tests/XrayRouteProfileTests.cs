using System.Net;
using System.Text.Json.Nodes;
using DeyttConnect.Protocol;
using Xunit;
using DeyttConnect.Windows.Service;

namespace DeyttConnect.Protocol.Tests;

public sealed class XrayRouteProfileTests
{
    private const string Profile = """
        {
          "outbounds": [
            {"tag":"автоподбор","type":"urltest","outbounds":["route:DE:VLESS"]},
            {"tag":"route:DE:VLESS","type":"vless"},
            {"tag":"route:RU:VLESS","type":"vless"},
            {"tag":"route:IT:VLESS","type":"vless"}
          ],
          "deytt":{"xray_routes":{"version":1,"routes":{
             "route:DE:VLESS":{"protocol":"vless","transport":"xhttp","host":"ru.deytt.space",
                "port":18465,"sni":"de.deytt.space","uuid":"12345678-1234-1234-1234-123456789abc",
                "path":"/stream","mode":"auto","alpn":["h2"],"fingerprint":"firefox"},
             "route:RU:VLESS":{"protocol":"vless","transport":"ws","host":"ru.deytt.space",
                "port":443,"sni":"auto.deytt.space","uuid":"12345678-1234-1234-1234-123456789abc",
                "path":"/stream","alpn":["http/1.1"],"fingerprint":"firefox"}
          }}}
        }
        """;

    [Theory]
    [InlineData("route:DE:VLESS")]
    [InlineData("route:AUTO:VLESS")]
    public async Task AutoAcceptsOnlyMatchingServiceCreatedXrayEndpoints(string tag)
    {
        var input = JsonNode.Parse(Profile.Replace("route:DE:VLESS", tag))!.AsObject();
        input["inbounds"] = JsonNode.Parse("""[{"type":"tun","address":["172.19.0.1/30"]}]""");
        input["route"] = JsonNode.Parse("""{"final":"автоподбор","rules":[]}""");
        input["dns"] = JsonNode.Parse("""{"servers":[]}""");
        var runtime = await XrayRouteProfile.PrepareAsync(input.ToJsonString(),
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.2") }), CancellationToken.None);
        Assert.NotNull(runtime);
        string Build(string json) => TunnelProfileBuilder.Build(json, "автоподбор", localPorts: runtime.LocalPorts);
        var result = JsonNode.Parse(Build(runtime.Profile))!["outbounds"]!.AsArray();
        Assert.Equal(tag, Assert.Single(result[0]!["outbounds"]!.AsArray())!.GetValue<string>());
        Assert.Throws<InvalidDataException>(() => TunnelProfileBuilder.Build(runtime.Profile, "автоподбор"));
        var changed = JsonNode.Parse(runtime.Profile)!;
        changed["outbounds"]![1]!["server_port"] = runtime.LocalPorts[tag] + 1;
        Assert.Throws<InvalidDataException>(() => Build(changed.ToJsonString()));
        Assert.Throws<InvalidDataException>(() => Build(runtime.Profile.Replace("127.0.0.1", "192.0.2.1")));
    }

    [Fact]
    public async Task KeepsRouteTagsWhenTheSubscriptionChangesTransport()
    {
        var runtime = await XrayRouteProfile.PrepareAsync(Profile,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.2") }), CancellationToken.None);
        Assert.NotNull(runtime);

        var profile = JsonNode.Parse(runtime.Profile)!["outbounds"]!.AsArray();
        Assert.Equal("route:DE:VLESS", Assert.Single(profile[0]!["outbounds"]!.AsArray())!.GetValue<string>());
        Assert.Equal("socks", profile[1]!["type"]!.GetValue<string>());
        Assert.Equal("vless", profile[3]!["type"]!.GetValue<string>());
        Assert.NotEqual(runtime.Ports[0], runtime.Ports[1]);

        var xray = JsonNode.Parse(runtime.Xray)!;
        Assert.Equal("xhttp", xray["outbounds"]![0]!["streamSettings"]!["network"]!.GetValue<string>());
        Assert.Equal("ws", xray["outbounds"]![1]!["streamSettings"]!["network"]!.GetValue<string>());
        Assert.Equal(2, xray["routing"]!["rules"]!.AsArray().Count);
        Assert.DoesNotContain("allowInsecure", runtime.Xray);
    }

    [Fact]
    public async Task RejectsThirdPartySniAndAcceptsLegacyProfiles()
    {
        Assert.Throws<InvalidDataException>(() =>
            XrayRouteProfile.Validate(Profile.Replace("de.deytt.space", "untrusted.example")));
        var runtime = await XrayRouteProfile.PrepareAsync("{}",
            (_, _) => throw new InvalidOperationException("Legacy profiles must not start Xray."),
            CancellationToken.None);
        Assert.Null(runtime);
    }

    [Fact]
    public async Task SkipsXrayForNonXrayRouteAndFiltersSingleXrayRoute()
    {
        var nonXray = await XrayRouteProfile.PrepareAsync(Profile,
            (_, _) => throw new InvalidOperationException("Non-Xray route must not resolve Xray hosts."),
            CancellationToken.None, "route:IT:VLESS");
        Assert.Null(nonXray);

        var singleXray = await XrayRouteProfile.PrepareAsync(Profile,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.2") }),
            CancellationToken.None, "route:DE:VLESS");
        Assert.NotNull(singleXray);
        Assert.Single(singleXray.Ports);
    }
}

