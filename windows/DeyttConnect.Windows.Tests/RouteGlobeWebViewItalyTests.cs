using DeyttConnect.Windows.Controls;
using Xunit;
using DeyttConnect.Windows.Services;

namespace DeyttConnect.Windows.Tests;

public sealed class RouteGlobeWebViewItalyTests
{
    [Theory]
    [InlineData("IT", "it")]
    [InlineData("route:IT:VLESS", "it")]
    [InlineData("awg31:it", "it")]
    [InlineData("awg15:it", "it")]
    public void RouteKeyForMapsItalianRoutesToTheItalianAtlasLocation(string routeId, string expected)
    {
        Assert.Equal(expected, RouteGlobeWebView.RouteKeyFor(routeId));
    }
    [Fact]
    public void LteUsesTheMoscowCascadeEvenWhenTheSubscriptionCountryIsEurope()
    {
        var route = new WindowsRoute("route:DE:LTE", "route:DE:LTE", "EU", "европа", "🇪🇺", "LTE", "xhttp");
        Assert.Equal("ru-de", RouteGlobeWebView.RouteKeyFor(route.Id));
        Assert.Equal("ru-de", RouteGlobeWebView.RouteKeyFor(route.Id, new[] { route }));
        Assert.Equal("de", RouteGlobeWebView.RouteKeyFor("route:DE:VLESS"));
    }

    [Theory]
    [InlineData("awg31:aXQ", "AWG31")]
    [InlineData("awg15:aXQ", "AWG15")]
    public void EncodedAwgIdUsesSubscriptionCountryInsteadOfDecodingGeography(string routeId, string protocol)
    {
        var route = new WindowsRoute(routeId, routeId, "IT", "италия", "🇮🇹", protocol, "amneziawg");
        Assert.Equal("it", RouteGlobeWebView.RouteKeyFor(route.Id, new[] { route }));
    }

    [Fact]
    public void LocalZapretRouteKeyIsPreserved()
    {
        var route = new WindowsRoute("local:zapret", "local:zapret", "LOCAL", "запрет", "", "LOCAL", "запрет");
        Assert.Equal("local:zapret", RouteGlobeWebView.RouteKeyFor(route.Id));
        Assert.Equal("local:zapret", RouteGlobeWebView.RouteKeyFor(route.Id, new[] { route }));
    }

    [Fact]
    public void MapSelectionResolvesLteAndLocalZapretAndProbeExcludesNonTunnelRoutes()
    {
        var routes = new[]
        {
            new WindowsRoute("auto", "автоподбор", "AUTO", "Автоподбор", "✦", "AUTO", "Автоподбор"),
            new WindowsRoute("local:zapret", "local:zapret", "LOCAL", "запрет", "", "LOCAL", "запрет"),
            new WindowsRoute("route:DE:LTE", "route:DE:LTE", "EU", "Европа", "🇪🇺", "LTE", "lte"),
            new WindowsRoute("route:NL:VLESS", "route:NL:VLESS", "NL", "Нидерланды", "🇳🇱", "VLESS", "vless"),
        };
        Assert.Equal("route:DE:LTE", Views.MainWindow.ResolveMapRoute(routes, "ru-de")?.Id);
        Assert.Equal("local:zapret", Views.MainWindow.ResolveMapRoute(routes, "local:zapret")?.Id);
        Assert.Equal(new[] { "route:NL:VLESS" }, Views.MainWindow.FilterProbeableRouteTags(routes,
            new[] { "local:zapret", "route:DE:LTE", "route:NL:VLESS" }));
    }

    [Fact]
    public void EnglishLocalizationCoversCountriesZapretAndDiagnostics()
    {
        var nl = new WindowsRoute("route:NL:VLESS", "route:NL:VLESS", "NL", "Нидерланды", "🇳🇱", "VLESS", "VLESS", Detail: "ws");
        var zapret = new WindowsRoute("local:zapret", "local:zapret", "LOCAL", "запрет", "", "LOCAL", "запрет", Detail: "локальный обход dpi · без смены ip");

        Assert.Equal("netherlands", WindowsRouteCatalog.FormatCountryName(nl, english: true));
        Assert.Equal("zapret", WindowsRouteCatalog.FormatRouteTitle(zapret, english: true));
        Assert.Equal("local dpi bypass · keeps ip", WindowsRouteCatalog.FormatRouteDetail(zapret, english: true));
        const string socks = "Ошибка профиля подписки: Subscription SOCKS outbound must target an approved local port.";
        Assert.Equal("This route uses an unapproved local SOCKS port. Refresh the subscription or select another route.",
            Views.MainWindow.LocalizeDiagnosticText(socks, english: true));
        Assert.DoesNotContain("Subscription", Views.MainWindow.LocalizeDiagnosticText(socks, english: false));
        Assert.Equal("zapret · keeps ip", Views.MainWindow.LocalizeDiagnosticText("запрет · без смены ip", english: true));
        Assert.Equal("external zapret is running. stop it and try again",
            Views.MainWindow.LocalizeDiagnosticText("обнаружен сторонний zapret. остановите его и повторите подключение", english: true));
        Assert.Equal("запрет · без смены ip", Views.MainWindow.LocalizeDiagnosticText("запрет · без смены ip", english: false));
    }
}
