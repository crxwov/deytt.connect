using DeyttConnect.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeyttConnect.Windows.Services;
using Xunit;

namespace DeyttConnect.Windows.Tests;

public sealed class WindowsRouteCatalogTests
{
    [Fact]
    public void AnyTlsIsListedAndItsSelectionCanBeRestored()
    {
        const string tag = "route:IT:ANYTLS";
        using var profile = JsonDocument.Parse("""
            {"inbounds":[{"type":"tun","address":["172.19.0.1/30"]}],"outbounds":[
                {"type":"urltest","tag":"автоподбор","outbounds":["route:IT:ANYTLS"]},
                {"type":"anytls","tag":"route:IT:ANYTLS"}
            ],"route":{"final":"автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}}
            """);
        var routes = WindowsRouteCatalog.Parse(profile.RootElement);
        var route = Assert.Single(routes, route => route.Tag == tag);

        Assert.Equal("[⚡]  it • anytls (speed)", WindowsRouteCatalog.FormatRouteTitle(route));
        Assert.Equal("direct route", WindowsRouteCatalog.FormatRouteDetail(route, english: true));
        Assert.True(WindowsPreferencesStore.IsKnownRoute(tag));
    }

    [Fact]
    public void ServerDrivenCascadeMarksOnlyCascadedRoutesStableWhileDirectRoutesShowSpeed()
    {
        var deVlessCascade = new WindowsRoute("route:DE:VLESS", "route:DE:VLESS", "DE", "германия", "🇩🇪", "VLESS", "VLESS", Detail: "xhttp", IsCascade: true);
        var deHyDirect = new WindowsRoute("route:DE:HYSTERIA2", "route:DE:HYSTERIA2", "DE", "германия", "🇩🇪", "HYSTERIA2", "hysteria 2", IsCascade: false);
        var deTuicDirect = new WindowsRoute("route:DE:TUIC", "route:DE:TUIC", "DE", "германия", "🇩🇪", "TUIC", "tuic", IsCascade: false);
        var deAnytlsDirect = new WindowsRoute("route:DE:ANYTLS", "route:DE:ANYTLS", "DE", "германия", "🇩🇪", "ANYTLS", "anytls", IsCascade: false);
        var deAwg15Cascade = new WindowsRoute("awg15:de", "awg15:de", "DE", "германия", "🇩🇪", "AWG15", "amneziawg 1.5", "amneziawg", IsCascade: true);
        var nlHyDirect = new WindowsRoute("route:NL:HYSTERIA2", "route:NL:HYSTERIA2", "NL", "нидерланды", "🇳🇱", "HYSTERIA2", "hysteria 2");
        var fiAwg15Direct = new WindowsRoute("awg15:fi", "awg15:fi", "FI", "финляндия", "🇫🇮", "AWG15", "amneziawg 1.5", "amneziawg", IsCascade: false);

        Assert.Equal("[🛰️]  de • xhttp (stable)", WindowsRouteCatalog.FormatRouteTitle(deVlessCascade));
        Assert.Equal("[🛰️]  de • amneziawg 1.5 (stable)", WindowsRouteCatalog.FormatRouteTitle(deAwg15Cascade));
        Assert.All(new[] { deVlessCascade, deAwg15Cascade }, route =>
        {
            Assert.Equal("cascade route", WindowsRouteCatalog.FormatRouteDetail(route, english: true));
            Assert.Equal("каскадный маршрут", WindowsRouteCatalog.FormatRouteDetail(route, english: false));
        });

        Assert.Equal("[⚡]  de • hysteria (speed)", WindowsRouteCatalog.FormatRouteTitle(deHyDirect));
        Assert.Equal("[⚡]  de • tuic (speed)", WindowsRouteCatalog.FormatRouteTitle(deTuicDirect));
        Assert.Equal("[⚡]  de • anytls (speed)", WindowsRouteCatalog.FormatRouteTitle(deAnytlsDirect));
        Assert.Equal("[⚡]  nl • hysteria (speed)", WindowsRouteCatalog.FormatRouteTitle(nlHyDirect));
        Assert.Equal("[⚡]  fi • amneziawg 1.5 (speed)", WindowsRouteCatalog.FormatRouteTitle(fiAwg15Direct));
        Assert.All(new[] { deHyDirect, deTuicDirect, deAnytlsDirect, nlHyDirect, fiAwg15Direct }, route =>
        {
            Assert.Equal("direct route", WindowsRouteCatalog.FormatRouteDetail(route, english: true));
        });
    }

    [Fact]
    public void TrialRoutesAreSeparateSelectableDirectRoutes()
    {
        using var profile = JsonDocument.Parse("""
            {"inbounds":[{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],"outbounds":[
                {"type":"urltest","tag":"автоподбор","outbounds":["route:DE:HYSTERIA2"]},
                {"type":"hysteria2","tag":"route:DE:HYSTERIA2"},
                {"type":"hysteria2","tag":"route:DE:TRIAL_HYSTERIA2"},
                {"type":"trojan","tag":"route:DE:TRIAL_TROJAN"}
            ],"route":{"final":"автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}}
            """);
        var routes = WindowsRouteCatalog.Parse(profile.RootElement);
        var trials = routes.Where(route => route.Id.Contains(":TRIAL_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "TROJAN", "HYSTERIA2" }, trials.Select(route => route.Protocol));
        Assert.All(trials, route =>
        {
            Assert.Equal("DE", route.CountryCode);
            Assert.Contains("de-2 · trial", WindowsRouteCatalog.FormatRouteTitle(route));
            Assert.Equal("direct · trial", WindowsRouteCatalog.FormatRouteDetail(route, english: true));
        });
        Assert.Single(routes, route => route.Id == "route:DE:HYSTERIA2");
    }

    [Fact]
    public void PartialRouteCatalogLoadsLikeAndroid()
    {
        const string source = """
            {
              "inbounds": [{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"urltest","tag":"🇪🇺 автоподбор","outbounds":["route:DE:VLESS"]},
                {"type":"vless","tag":"route:DE:VLESS","tls":{"enabled":true,"reality":{"enabled":true,"public_key":"k"}}},
                {"type":"tuic","tag":"route:DE:TUIC"},
                {"type":"vless","tag":"route:IT:VLESS","tls":{"enabled":true},"transport":{"type":"ws"}},
                {"type":"direct","tag":"direct"}
              ],
              "route": {"final":"🇪🇺 автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;

        using var profile = JsonDocument.Parse(source);
        var routes = WindowsRouteCatalog.Parse(profile.RootElement);

        var expected = OperatingSystem.IsWindows()
            ? new[] { "auto", "local:zapret", "route:DE:VLESS", "route:DE:TUIC", "route:IT:VLESS" }
            : new[] { "auto", "route:DE:VLESS", "route:DE:TUIC", "route:IT:VLESS" };
        Assert.Equal(expected, routes.Select(route => route.Id));
        var deVless = Assert.Single(routes, route => route.Id == "route:DE:VLESS");
        Assert.Equal("reality", deVless.Detail);
        var italy = Assert.Single(routes, route => route.CountryCode == "IT");
        Assert.Equal("италия", italy.CountryName);
        Assert.Equal("🇮🇹", italy.Flag);
        Assert.Equal("websocket + tls", italy.Detail);
        Assert.Equal("TUIC", Assert.Single(routes, route => route.Id == "route:DE:TUIC").ProtocolName);
    }

    [Fact]
    public void SubscriptionCanReplaceCountriesAndTheirAvailableProtocols()
    {
        const string subscription = """
            {
              "inbounds":[{"type":"tun","address":["172.19.0.1/30"]}],
              "outbounds":[
                {"type":"urltest","tag":"автоподбор","outbounds":["route:US:HYSTERIA2"]},
                {"type":"hysteria2","tag":"route:US:HYSTERIA2"}
              ],
              "route":{"final":"route:US:HYSTERIA2","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;
        using var original = JsonDocument.Parse(subscription);
        var us = Assert.Single(WindowsRouteCatalog.Parse(original.RootElement), route => route.CountryCode == "US");
        Assert.Equal("HYSTERIA2", us.Protocol);
        Assert.Equal("\u0441\u0448\u0430", WindowsRouteCatalog.FormatCountryName(us));
        Assert.Equal("USA", WindowsRouteCatalog.FormatCountryName(us, english: true));
        Assert.Contains(" usa ", WindowsRouteCatalog.FormatRouteTitle(us));
        Assert.True(WindowsPreferencesStore.IsKnownRoute(us.Tag));

        using var refreshed = JsonDocument.Parse(subscription.Replace("route:US:HYSTERIA2", "route:JP:TROJAN", StringComparison.Ordinal)
            .Replace("hysteria2", "trojan", StringComparison.Ordinal));
        var routes = WindowsRouteCatalog.Parse(refreshed.RootElement);
        Assert.DoesNotContain(routes, route => route.CountryCode == "US");
        Assert.Equal("TROJAN", Assert.Single(routes, route => route.CountryCode == "JP").Protocol);
    }

    [Fact]
    public void XrayTransportTakesPrecedenceOverRealityInTheRouteTitle()
    {
        const string source = """
            {
              "inbounds":[{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],
              "outbounds":[
                {"type":"urltest","tag":"автоподбор","outbounds":["route:NL:VLESS"]},
                {"type":"vless","tag":"route:NL:VLESS","tls":{"reality":{"enabled":true}}},
                {"type":"vless","tag":"route:IT:VLESS","tls":{"reality":{"enabled":true}}}
              ],
              "route":{"final":"автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]},
              "deytt":{"xray_routes":{"version":1,"routes":{
                "route:NL:VLESS":{
                  "protocol":"vless","transport":"xhttp","host":"tr-nl.deytt.space","port":18443,
                  "sni":"deytt.space","uuid":"12345678-1234-1234-1234-123456789abc",
                  "path":"/stream","mode":"auto","alpn":["h2"],"fingerprint":"firefox"
                }
              }}}
            }
            """;
        using var profile = JsonDocument.Parse(source);
        var routes = WindowsRouteCatalog.Parse(profile.RootElement);
        Assert.Contains("nl • xhttp (stable)", WindowsRouteCatalog.FormatRouteTitle(
            Assert.Single(routes, route => route.Id == "route:NL:VLESS")));
        Assert.Contains("it • reality (stable)", WindowsRouteCatalog.FormatRouteTitle(
            Assert.Single(routes, route => route.Id == "route:IT:VLESS")));
    }

    [Fact]
    public void DefaultRouteMayTargetANetworkEndpoint()
    {
        var outbounds = new JsonArray
        {
            new JsonObject { ["type"] = "urltest", ["tag"] = "🇪🇺 автоподбор" },
            new JsonObject { ["type"] = "selector", ["tag"] = "route:RU-DE:CHAIN" },
        };
        foreach (var country in new[] { "NL", "RU", "DE", "FI", "IT" })
        foreach (var protocol in new[] { "VLESS", "TROJAN", "HYSTERIA2", "TUIC" })
            outbounds.Add(new JsonObject { ["type"] = "selector", ["tag"] = $"route:{country}:{protocol}" });

        var source = new JsonObject
        {
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["address"] = new JsonArray("172.19.0.1/30"),
            }),
            ["outbounds"] = outbounds,
            ["endpoints"] = new JsonArray(new JsonObject { ["type"] = "wireguard", ["tag"] = "exit-endpoint" }),
            ["route"] = new JsonObject
            {
                ["final"] = "exit-endpoint",
                ["rules"] = new JsonArray(new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" }),
            },
        }.ToJsonString();

        using var profile = JsonDocument.Parse(source);
        var routes = WindowsRouteCatalog.Parse(profile.RootElement);

        Assert.Equal(OperatingSystem.IsWindows() ? 22 : 21, routes.Count);
    }

    [Fact]
    public void LteRouteParsedWithCorrectMiddleDotAndFlag()
    {
        const string baseProfile = """
            {
              "inbounds": [{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"urltest","tag":"🇪🇺 автоподбор","outbounds":["route:DE:VLESS"]},
                {"type":"vless","tag":"route:DE:VLESS"}
              ],
              "route": {"final":"🇪🇺 автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;

        const string metadataJson = """
            {
              "version": 1,
              "outbound": {
                "tag": "route:DE:LTE",
                "protocol": "vless",
                "settings": {
                  "vnext": [{
                    "address": "front.deytt.space",
                    "port": 443,
                    "users": [{"id":"00000000-0000-4000-8000-000000000000","encryption":"none"}]
                  }]
                },
                "streamSettings": {
                  "network": "xhttp",
                  "security": "tls",
                  "tlsSettings": {
                    "serverName": "front.deytt.space",
                    "alpn": ["h2", "http/1.1"],
                    "fingerprint": "chrome"
                  },
                  "xhttpSettings": {
                    "path": "/api/v2/cdn-lte-stream/",
                    "mode": "packet-up",
                    "extra": {
                      "uplinkHTTPMethod": "GET",
                      "uplinkDataPlacement": "header",
                      "uplinkDataKey": "data",
                      "noSSEHeader": true,
                      "scMaxEachPostBytes": 4096,
                      "scMinPostsIntervalMs": 30,
                      "serverMaxHeaderBytes": 32768
                    }
                  }
                }
              }
            }
            """;

        var attached = CdnLteProfile.Attach(
            baseProfile,
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(metadataJson)));

        using var profile = JsonDocument.Parse(attached);
        var routes = WindowsRouteCatalog.Parse(profile.RootElement);
        var lte = Assert.Single(routes, r => r.Protocol == "LTE");
        Assert.Equal("lte • белые списки", lte.ProtocolName);
        Assert.Equal("🇪🇺", lte.Flag);
        Assert.Equal("EU", lte.CountryCode);
    }

    [Theory]
    [InlineData("/api/v2/cdn-lte-stream/")]
    [InlineData("/api/v2/lte-9f2c1b7a4e/")]
    public void LteAttachAcceptsRotatedXhttpPathShapes(string path)
    {
        const string baseProfile = """
            {
              "inbounds": [{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"urltest","tag":"🇪🇺 автоподбор","outbounds":["route:DE:VLESS"]},
                {"type":"vless","tag":"route:DE:VLESS"}
              ],
              "route": {"final":"🇪🇺 автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;

        var attached = CdnLteProfile.Attach(
            baseProfile,
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(LteMetadataJson(path))));

        using var profile = JsonDocument.Parse(attached);
        Assert.True(CdnLteProfile.HasValidMetadata(attached));
    }

    [Theory]
    [InlineData("")]
    [InlineData("api/v2/cdn-lte-stream/")]
    public void LteAttachRejectsMalformedXhttpPath(string path)
    {
        const string baseProfile = """
            {
              "inbounds": [{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"urltest","tag":"🇪🇺 автоподбор","outbounds":["route:DE:VLESS"]},
                {"type":"vless","tag":"route:DE:VLESS"}
              ],
              "route": {"final":"🇪🇺 автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;

        Assert.Throws<InvalidDataException>(() => CdnLteProfile.Attach(
            baseProfile,
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(LteMetadataJson(path)))));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void LocalBypassRouteRespectsPlatformFlag(bool includeLocalBypass, bool expectedPresent)
    {
        const string baseProfile = """
            {
              "inbounds": [{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"urltest","tag":"🇪🇺 автоподбор","outbounds":["route:DE:VLESS"]},
                {"type":"vless","tag":"route:DE:VLESS"}
              ],
              "route": {"final":"🇪🇺 автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;

        using var profile = JsonDocument.Parse(baseProfile);
        var routes = WindowsRouteCatalog.Parse(profile.RootElement, includeLocalBypass: includeLocalBypass);
        Assert.Equal(expectedPresent, routes.Any(r => r.Id == LocalBypass.RouteId));
    }

    private static string LteMetadataJson(string path) => $$"""
        {
          "version": 1,
          "outbound": {
            "tag": "route:DE:LTE",
            "protocol": "vless",
            "settings": {
              "vnext": [{
                "address": "front.deytt.space",
                "port": 443,
                "users": [{"id":"00000000-0000-4000-8000-000000000000","encryption":"none"}]
              }]
            },
            "streamSettings": {
              "network": "xhttp",
              "security": "tls",
              "tlsSettings": {
                "serverName": "front.deytt.space",
                "alpn": ["h2", "http/1.1"],
                "fingerprint": "chrome"
              },
              "xhttpSettings": {
                "path": "{{path}}",
                "mode": "packet-up",
                "extra": {
                  "uplinkHTTPMethod": "GET",
                  "uplinkDataPlacement": "header",
                  "uplinkDataKey": "data",
                  "noSSEHeader": true,
                  "scMaxEachPostBytes": 4096,
                  "scMinPostsIntervalMs": 30,
                  "serverMaxHeaderBytes": 32768
                }
              }
            }
          }
        }
        """;


    [Fact]
    public void DuplicateTagsAcrossOutboundsAndEndpointsAreRejected()
    {
        const string source = """
            {
              "inbounds": [{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"urltest","tag":"shared","outbounds":[]},
                {"type":"vless","tag":"network"}
              ],
              "endpoints": [{"type":"wireguard","tag":"shared"}],
              "route": {"final":"shared","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;

        using var profile = JsonDocument.Parse(source);
        var error = Assert.Throws<InvalidDataException>(() => WindowsRouteCatalog.Parse(profile.RootElement));

        Assert.Equal("The subscription has invalid or duplicate profile tags.", error.Message);
    }

    [Fact]
    public void AutomaticRouteRemainsRequiredEvenWhenOtherRoutesExist()
    {
        const string source = """
            {
              "inbounds": [{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"vless","tag":"route:DE:VLESS"},
                {"type":"direct","tag":"direct"}
              ],
              "route": {"final":"direct","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;

        using var profile = JsonDocument.Parse(source);
        var error = Assert.Throws<InvalidDataException>(() => WindowsRouteCatalog.Parse(profile.RootElement));

        Assert.Equal("The subscription is missing the automatic route.", error.Message);
    }

    [Fact]
    public void AwgCatalogShowsBothGenerationsWithStableProtocolLabels()
    {
        const string source = """
            {
              "inbounds": [{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"urltest","tag":"🇪🇺 автоподбор","outbounds":["route:IT:VLESS"]},
                {"type":"vless","tag":"route:IT:VLESS"},
                {"type":"direct","tag":"direct"}
              ],
              "route": {"final":"🇪🇺 автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;
        using var profile = JsonDocument.Parse(source);
        const string config = """
            [Interface]
            PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
            Address = 10.8.0.2/32
            Jc = 4
            Jmin = 40
            Jmax = 70
            S1 = 15
            S2 = 20

            [Peer]
            PublicKey = AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE=
            Endpoint = it.example:51820
            AllowedIPs = 0.0.0.0/0
            """;
        var awgProfiles = new[]
        {
            new WindowsAwgProfile("awg15:aXQ", "it", "италия 1.5", "IT", config, "15"),
            new WindowsAwgProfile("awg31:aXQ", "it", "италия 3.1", "IT", config, "31"),
        };

        var routes = WindowsRouteCatalog.Parse(profile.RootElement, awgProfiles);

        var legacy = Assert.Single(routes, route => route.Id == "awg15:aXQ");
        Assert.Equal("[⚡]  it • amneziawg 1.5 (speed)", WindowsRouteCatalog.FormatRouteTitle(legacy));
        var current = Assert.Single(routes, route => route.Id == "awg31:aXQ");
        Assert.Equal(("AWG31", "amneziawg 3.1", "IT"), (current.Protocol, current.ProtocolName, current.CountryCode));
        Assert.Equal("италия 3.1", current.ProfileName);
        Assert.Equal("[⚡]  it • amneziawg 3.1 (speed)", WindowsRouteCatalog.FormatRouteTitle(current));
    }

    [Fact]
    public void PolandAndCanadaRoutesParseWithLocalizedNamesAndAtlasKeys()
    {
        const string source = """
            {
              "inbounds": [{"type":"tun","address":["172.19.0.1/30"]}],
              "outbounds": [
                {"type":"urltest","tag":"автоподбор","outbounds":["route:PL:VLESS","route:CA:HYSTERIA2"]},
                {"type":"vless","tag":"route:PL:VLESS","tls":{"enabled":true,"reality":{"enabled":true,"public_key":"k"}}},
                {"type":"hysteria2","tag":"route:CA:HYSTERIA2"}
              ],
              "route": {"final":"автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}
            }
            """;

        using var profile = JsonDocument.Parse(source);
        var routes = WindowsRouteCatalog.Parse(profile.RootElement);

        var pl = Assert.Single(routes, route => route.CountryCode == "PL");
        Assert.Equal("Польша", pl.CountryName);
        Assert.Equal("польша", WindowsRouteCatalog.FormatCountryName(pl, english: false));
        Assert.Equal("poland", WindowsRouteCatalog.FormatCountryName(pl, english: true));

        var ca = Assert.Single(routes, route => route.CountryCode == "CA");
        Assert.Equal("Канада", ca.CountryName);
        Assert.Equal("канада", WindowsRouteCatalog.FormatCountryName(ca, english: false));
        Assert.Equal("canada", WindowsRouteCatalog.FormatCountryName(ca, english: true));

        Assert.Equal("pl", DeyttConnect.Windows.Controls.RouteGlobeWebView.RouteKeyFor("route:PL:VLESS"));
        Assert.Equal("pl", DeyttConnect.Windows.Controls.RouteGlobeWebView.RouteKeyFor("awg31:pl"));
        Assert.Equal("ca", DeyttConnect.Windows.Controls.RouteGlobeWebView.RouteKeyFor("route:CA:HYSTERIA2"));
        Assert.Equal("ca", DeyttConnect.Windows.Controls.RouteGlobeWebView.RouteKeyFor("awg31:ca"));
    }
}

