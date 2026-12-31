using System.Text.Json;
using DeyttConnect.Windows.Service;
using DeyttConnect.Windows.Services;
using Xunit;

namespace DeyttConnect.Windows.Tests;

public sealed class WindowsL3apCatalogTests
{
    [Fact]
    public void CatalogParsesL3apRoutesAsDirectSpeedRoutes()
    {
        var json = """
        {
          "inbounds": [{"type": "tun", "tag": "tun-in", "address": ["172.19.0.1/30"]}],
          "outbounds": [
            {"type": "urltest", "tag": "автоподбор", "outbounds": ["route:FI:HYSTERIA2"]},
            {"type": "hysteria2", "tag": "route:FI:HYSTERIA2", "server": "fl.deytt.space", "server_port": 8443},
            {"type": "direct", "tag": "direct"}
          ],
          "route": {
            "final": "автоподбор",
            "rules": [{"protocol": "dns", "action": "hijack-dns"}]
          },
          "deytt": {
            "l3ap_routes": {
              "route:FI:L3AP": {
                "server_addr": "fl.deytt.space:18443",
                "server_name": "fl.deytt.space",
                "psk_hex": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                "tunnel_path": "/api/v1/sync",
                "lane_mode": "auto",
                "frag_enabled": true,
                "hop_ports": [18450, 18451]
              }
            }
          }
        }
        """;

        using var doc = JsonDocument.Parse(json);
        var routes = WindowsRouteCatalog.Parse(doc.RootElement, includeLocalBypass: false);
        var l3ap = Assert.Single(routes, r => r.Protocol == "L3AP");
        Assert.Equal("route:FI:L3AP", l3ap.Tag);
        Assert.Equal("FI", l3ap.CountryCode);
        Assert.Equal(false, l3ap.IsCascade);
        Assert.Contains("fi • l3ap (speed)", WindowsRouteCatalog.FormatRouteTitle(l3ap, english: true));
        Assert.Equal("direct route", WindowsRouteCatalog.FormatRouteDetail(l3ap, english: true));
        Assert.Equal("прямой маршрут", WindowsRouteCatalog.FormatRouteDetail(l3ap, english: false));
    }
}
