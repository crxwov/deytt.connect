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
        Assert.Contains("adaptive", args);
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
              "dns":{"servers":[{"type":"local","tag":"local-dns"},{"type":"https","tag":"remote-dns"}],"rules":[]}
            }
            """;

        var result = JsonNode.Parse(TunnelProfileBuilder.Build(baseProfile, "route:FI:L3AP",
            l3apSocksPort: 41234, l3apUsername: "u1", l3apPassword: "p1", l3apServerIp: "198.51.100.10"))!;

        Assert.Contains(result["outbounds"]!.AsArray(), outbound =>
            outbound?["tag"]?.GetValue<string>() == "route:FI:L3AP" &&
            outbound?["type"]?.GetValue<string>() == "socks" &&
            outbound?["server_port"]?.GetValue<int>() == 41234 &&
            outbound?["username"]?.GetValue<string>() == "u1");
        var rules = result["route"]!["rules"]!.AsArray();
        var l3apIpIndex = -1;
        var l3apDirectIndex = -1;
        var deyttSpaceIndex = -1;
        for (var i = 0; i < rules.Count; i++)
        {
            if (rules[i] is not JsonObject rule) continue;
            if (l3apIpIndex < 0 &&
                rule["outbound"]?.GetValue<string>() == "direct" &&
                rule["ip_cidr"] is JsonArray cidrs &&
                cidrs.Any(c => c?.GetValue<string>() == "198.51.100.10/32"))
                l3apIpIndex = i;
            if (l3apDirectIndex < 0 &&
                rule["outbound"]?.GetValue<string>() == "direct" &&
                rule["process_name"] is JsonArray procs &&
                procs.Any(p => p?.GetValue<string>() == "l3ap.exe"))
                l3apDirectIndex = i;
            if (deyttSpaceIndex < 0 &&
                rule["outbound"]?.GetValue<string>() == "route:FI:L3AP" &&
                rule["domain_suffix"] is JsonArray suffixes &&
                suffixes.Any(s => s?.GetValue<string>() == "deytt.space"))
                deyttSpaceIndex = i;
        }
        Assert.True(l3apIpIndex >= 0, "Expected l3ap server IP direct rule.");
        Assert.True(l3apDirectIndex >= 0, "Expected l3ap.exe direct rule.");
        Assert.True(deyttSpaceIndex >= 0, "Expected deytt.space route rule.");
        Assert.True(l3apIpIndex < deyttSpaceIndex, "l3ap server IP direct rule must precede deytt.space routing rule.");
        Assert.True(l3apDirectIndex < deyttSpaceIndex, "l3ap.exe direct rule must precede deytt.space routing rule.");
        var dnsRule0 = result["dns"]!["rules"]![0]!.AsObject();
        Assert.Equal("local-dns", dnsRule0["server"]?.GetValue<string>());
        Assert.Contains(dnsRule0["process_name"]!.AsArray(), p => p?.GetValue<string>() == "l3ap.exe");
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

    [Fact]
    public void ParseAllPreservesTuningJson()
    {
        var json = """
        {
          "deytt": {
            "l3ap_routes": {
              "route:DE:L3AP": {
                "server_addr": "de.deytt.space:18443",
                "server_name": "de.deytt.space",
                "psk_hex": "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                "tuning": {
                  "h2_max_frame_kb": 64,
                  "preferred_profile": "h3-udp"
                }
              }
            }
          }
        }
        """;
        var parsed = L3apRouteProfile.ParseAll(json);
        Assert.Single(parsed);
        var tuning = JsonNode.Parse(parsed["route:DE:L3AP"].TuningJson!)!.AsObject();
        Assert.Equal(64, tuning["h2_max_frame_kb"]!.GetValue<int>());
        Assert.Equal("h3-udp", tuning["preferred_profile"]!.GetValue<string>());
    }
}
