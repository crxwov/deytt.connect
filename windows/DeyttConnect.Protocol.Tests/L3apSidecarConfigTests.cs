using System.Text.Json.Nodes;
using DeyttConnect.Windows.Service;
using Xunit;

namespace DeyttConnect.Protocol.Tests;

public sealed class L3apSidecarConfigTests
{
    private const string ValidPsk = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void BuildArgumentsNeverContainsSecrets()
    {
        var profile = new L3apProfile(
            ServerAddr: "fl.deytt.space:18443",
            ServerName: "fl.deytt.space",
            PskHex: ValidPsk,
            HopPorts: [18443, 18450, 18451]);

        var args = L3apSidecarController.BuildArguments(profile, 41234);

        Assert.DoesNotContain(args, a => a.Contains(ValidPsk, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("--psk", args);
        Assert.DoesNotContain("--socks-user", args);
        Assert.DoesNotContain("--socks-pass", args);
        Assert.Contains("127.0.0.1:41234", args);
        Assert.Contains("18443,18450,18451", args);
    }

    [Fact]
    public void ValidateProfileRejectsBadPsk()
    {
        var bad = new L3apProfile("fl.deytt.space:18443", "fl.deytt.space", "not-hex");
        Assert.Throws<ArgumentException>(() => L3apSidecarController.ValidateProfile(bad));
    }

    [Fact]
    public void TunnelProfileBuilderInjectsAuthenticatedL3apSocksOutbound()
    {
        const string baseProfile = """
            {
              "inbounds": [{"type":"tun","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"urltest","tag":"автоподбор","outbounds":["route:FI:HYSTERIA2"]},
                {"type":"hysteria2","tag":"route:FI:HYSTERIA2","server":"fl.deytt.space","server_port":8443}
              ],
              "route":{"final":"автоподбор","rules":[]},
              "dns":{"servers":[]}
            }
            """;

        var result = JsonNode.Parse(TunnelProfileBuilder.Build(baseProfile, "route:FI:L3AP",
            l3apSocksPort: 41234, l3apUsername: "u1", l3apPassword: "p1"))!;

        Assert.Contains(result["outbounds"]!.AsArray(), outbound =>
            outbound?["tag"]?.GetValue<string>() == "route:FI:L3AP" &&
            outbound?["type"]?.GetValue<string>() == "socks" &&
            outbound?["server_port"]?.GetValue<int>() == 41234 &&
            outbound?["username"]?.GetValue<string>() == "u1");
        Assert.Contains(result["route"]!["rules"]!.AsArray(), rule =>
            rule?["outbound"]?.GetValue<string>() == "direct" &&
            rule?["process_name"] is JsonArray procs &&
            procs.Any(p => p?.GetValue<string>() == "l3ap.exe"));
    }

    [Fact]
    public void ParseAllReadsValidEntriesAndSkipsInvalidOnes()
    {
        var json = """
        {
          "deytt": {
            "l3ap_routes": {
              "route:FI:L3AP": {
                "server_addr": "fl.deytt.space:18443",
                "server_name": "fl.deytt.space",
                "psk_hex": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                "hop_ports": [18450, 18451]
              },
              "route:DE:L3AP": {
                "server_addr": "de.deytt.space:18443",
                "psk_hex": "too-short"
              }
            }
          }
        }
        """;
        var parsed = L3apRouteProfile.ParseAll(json);
        Assert.Single(parsed);
        Assert.True(parsed.ContainsKey("route:FI:L3AP"));
        Assert.Equal("fl.deytt.space", parsed["route:FI:L3AP"].ServerName);
        Assert.Equal(new[] { 18450, 18451 }, parsed["route:FI:L3AP"].HopPorts);
    }
}
