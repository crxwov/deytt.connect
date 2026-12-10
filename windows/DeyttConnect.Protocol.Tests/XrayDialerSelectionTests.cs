using System.Net;
using DeyttConnect.Windows.Service;
using Xunit;

namespace DeyttConnect.Protocol.Tests;

public sealed class XrayDialerSelectionTests
{
    [Fact]
    public void SelectXrayDnsEndpoint_SkipsSiteLocalLinkLocalAndPrefersIpv4()
    {
        var addresses = new[]
        {
            IPAddress.Parse("fec0:0:0:ffff::1%1"),
            IPAddress.Parse("fe80::1%23"),
            IPAddress.Loopback,
            IPAddress.Parse("2001:4860:4860::8888"),
            IPAddress.Parse("1.1.1.1"),
        };

        Assert.Equal("1.1.1.1:53", EngineController.SelectXrayDnsEndpoint(addresses));
    }

    [Fact]
    public void SelectXrayDnsEndpoint_StripsScopeIdForGlobalIpv6Fallback()
    {
        var address = IPAddress.Parse("2001:4860:4860::8888");
        address.ScopeId = 12;

        Assert.Equal("[2001:4860:4860::8888]:53", EngineController.SelectXrayDnsEndpoint([address]));
    }

    [Fact]
    public void SelectXrayDialer_SkipsVirtualAdapterWithoutUsableDnsAndPicksIpv4Uplink()
    {
        var candidates = new[]
        {
            new EngineController.XrayDialerCandidate(
                "vEthernet (Default Switch)",
                HasGateway: true,
                HasIpv4Gateway: false,
                [IPAddress.Parse("fec0:0:0:ffff::1%1")]),
            new EngineController.XrayDialerCandidate(
                "Ethernet",
                HasGateway: true,
                HasIpv4Gateway: true,
                [IPAddress.Parse("fec0:0:0:ffff::1%1"), IPAddress.Parse("81.30.199.5")]),
        };

        var dialer = EngineController.SelectXrayDialer(candidates, preferredInterface: null, isLinux: false);

        Assert.Equal("Ethernet", dialer.InterfaceName);
        Assert.Equal("81.30.199.5:53", dialer.DnsEndpoint);
    }

    [Fact]
    public void SelectXrayDialer_ThrowsWhenGatewayInterfacesHaveNoUsableDns()
    {
        var candidates = new[]
        {
            new EngineController.XrayDialerCandidate(
                "Ethernet",
                HasGateway: true,
                HasIpv4Gateway: true,
                [IPAddress.Parse("fec0:0:0:ffff::1%1"), IPAddress.Loopback]),
        };

        var error = Assert.Throws<InvalidOperationException>(() =>
            EngineController.SelectXrayDialer(candidates, preferredInterface: null, isLinux: false));

        Assert.Equal("У сети LTE Xray не найден DNS-сервер.", error.Message);
    }
}
