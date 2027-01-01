using System.Text.Json.Nodes;
using DeyttConnect.Windows.Service;
using Xunit;

namespace DeyttConnect.Protocol.Tests;

public sealed class TunnelProfileBuilderSocksTests
{
    private const string HysteriaProfile = """
        {
          "inbounds": [{"type":"tun","address":["172.19.0.1/30"]}],
          "outbounds": [
            {"type":"urltest","tag":"автоподбор","outbounds":["route:DE:HYSTERIA2"]},
            {"type":"hysteria2","tag":"route:DE:HYSTERIA2","server":"vpn.example","server_port":443},
            {"type":"socks","tag":"route:DE:VLESS","server":"127.0.0.1","server_port":41001}
          ],
          "route":{"final":"автоподбор","rules":[]},
          "dns":{"servers":[]}
        }
        """;

    [Fact]
    public void HysteriaRouteDropsUnreferencedSubscriptionSocksBeforeValidation()
    {
        var result = JsonNode.Parse(TunnelProfileBuilder.Build(HysteriaProfile, "route:DE:HYSTERIA2"))!;

        Assert.DoesNotContain(result["outbounds"]!.AsArray(), outbound =>
            outbound?["tag"]?.GetValue<string>() == "route:DE:VLESS");
    }

    [Fact]
    public void HysteriaRouteStillRejectsReachableSocksOnUnapprovedPort()
    {
        var profile = JsonNode.Parse(HysteriaProfile)!;
        profile["outbounds"]![1]!["detour"] = "route:DE:VLESS";

        var error = Assert.Throws<InvalidDataException>(() =>
            TunnelProfileBuilder.Build(profile.ToJsonString(), "route:DE:HYSTERIA2"));

        Assert.Equal("Subscription SOCKS outbound must target an approved local port.", error.Message);
    }

    [Fact]
    public void FullUnprunedProfileStillRejectsUnapprovedSocks()
    {
        Assert.Throws<InvalidDataException>(() => TunnelProfileBuilder.Build(HysteriaProfile,
            "route:DE:HYSTERIA2", pruneUnusedDependencies: false));
    }

    [Fact]
    public void HysteriaRouteAcceptsReachableServiceSocksOnlyOnItsAllocatedPort()
    {
        var profile = JsonNode.Parse(HysteriaProfile)!;
        profile["outbounds"]![1]!["detour"] = "route:DE:VLESS";

        var result = JsonNode.Parse(TunnelProfileBuilder.Build(profile.ToJsonString(), "route:DE:HYSTERIA2",
            localPorts: new Dictionary<string, int>(StringComparer.Ordinal) { ["route:DE:VLESS"] = 41001 }))!;

        Assert.Contains(result["outbounds"]!.AsArray(), outbound =>
            outbound?["tag"]?.GetValue<string>() == "route:DE:VLESS");
    }

    [Fact]
    public void ApprovedPortDoesNotAllowSocksToRemoteHost()
    {
        var profile = JsonNode.Parse(HysteriaProfile)!;
        profile["outbounds"]![1]!["detour"] = "route:DE:VLESS";
        profile["outbounds"]![2]!["server"] = "192.0.2.10";

        Assert.Throws<InvalidDataException>(() => TunnelProfileBuilder.Build(profile.ToJsonString(),
            "route:DE:HYSTERIA2",
            localPorts: new Dictionary<string, int>(StringComparer.Ordinal) { ["route:DE:VLESS"] = 41001 }));
    }
}
