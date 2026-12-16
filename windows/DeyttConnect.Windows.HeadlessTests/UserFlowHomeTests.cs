using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.Controls;
using DeyttConnect.Windows.Services;
using DeyttConnect.Windows.Views;
using Xunit;

namespace DeyttConnect.Windows.HeadlessTests;

public sealed class UserFlowHomeTests
{
    [AvaloniaFact]
    public void Connected_map_follows_the_confirmed_route_while_another_route_is_selected()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var routes = new WindowsRoute[]
        {
            new("nl", "active-nl", "NL", "Нидерланды", "", "VLESS", "VLESS"),
            new("de", "selected-de", "DE", "Германия", "", "VLESS", "VLESS"),
        };
        var window = new MainWindow(new QaHomeFixture(true, "ru", "de", "home", null, null, routes,
            new WindowsTunnelSnapshot("connected", "test", "active-nl", HealthCheckedAt: DateTimeOffset.UtcNow,
                ActiveRouteTag: "active-nl"), DisableNativeMapInitialization: true));
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("nl", typeof(MainWindow).GetMethod("ConfirmedHomeRouteKey", flags)!.Invoke(window, null));
            var globe = (RouteGlobeWebView)typeof(MainWindow).GetField("_routeGlobe", flags)!.GetValue(window)!;
            Assert.Equal("nl", globe.ActiveAutoRouteKey);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Shell_navigation_cannot_escape_mandatory_first_run()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var window = new MainWindow(new QaHomeFixture(false, "ru", "auto", "home", null, null, [], new WindowsTunnelSnapshot("disconnected", "test"), DisableNativeMapInitialization: true));
        var setup = new SetupWindow(new SetupWindowOptions { AllowCancel = false, RestoreExistingSession = false });
        var cancelled = false;
        setup.BackRequested += (_, _) => cancelled = true;
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            typeof(MainWindow).GetField("_activeSetupView", flags)!.SetValue(window, setup);
            var showTab = typeof(MainWindow).GetMethod("ShowTab", flags)!;
            var enumType = showTab.GetParameters()[0].ParameterType;
            showTab.Invoke(window, [Enum.Parse(enumType, "Setup"), false]);
            typeof(MainWindow).GetMethod("RequestNavigation", flags)!.Invoke(window, [Enum.Parse(enumType, "Profile")]);
            Assert.False(cancelled);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(null, "", "выход не определён", "")]
    [InlineData("unknown", "", "выход не определён", "")]
    [InlineData("route:FI:VLESS", "FI", "хельсинки · финляндия", "./vless")]
    public void Automatic_connection_uses_confirmed_engine_exit_without_guessing(string? activeTag, string countryCode, string city, string protocol)
    {
        var routes = new WindowsRoute[]
        {
            new("auto", "auto-tag", "AUTO", "Автоподбор", "✦", "AUTO", "Автоподбор"),
            new("route:FI:VLESS", "route:FI:VLESS", "FI", "Финляндия", "🇫🇮", "VLESS", "VLESS"),
        };
        var fixture = new QaHomeFixture(true, "ru", "auto", "home", null, null, routes,
            new WindowsTunnelSnapshot("connected", "test", "auto-tag", ConnectedAt: DateTimeOffset.UtcNow, HealthCheckedAt: DateTimeOffset.UtcNow, ActiveRouteTag: activeTag),
            DisableNativeMapInitialization: true);
        var window = new MainWindow(fixture);
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var presentation = (HomePresentationSnapshot)typeof(MainWindow).GetMethod("BuildHomePresentation", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;
            Assert.Equal("автоподбор", presentation.Country);
            Assert.Equal(countryCode, presentation.CountryCode);
            Assert.Equal(city, presentation.City);
            Assert.Equal(protocol, presentation.Protocol);
            Assert.Equal("подключено", presentation.ActionLabel);
            var key = typeof(MainWindow).GetMethod("ConfirmedHomeRouteKey", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Assert.Equal(countryCode == "FI" ? "fi" : null, key);
            var context = typeof(MainWindow).GetMethod("CurrentHomeProbeContext", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Assert.Equal(activeTag != "unknown", context is not null);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Active_vpn_probe_request_preserves_existing_route_measurements()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var routes = new WindowsRoute[]
        {
            new("route:DE:VLESS", "route:DE:VLESS", "DE", "Германия", "🇩🇪", "VLESS", "VLESS"),
        };
        var existing = new WindowsRouteProbeResult("route:DE:VLESS", 48, 12_500_000, null, "complete");
        var window = new MainWindow(new QaHomeFixture(true, "ru", "auto", "routes", null,
            new TelegramKeysSnapshot(true, false, 0, [], "{}", routes, []), routes,
            new WindowsTunnelSnapshot("connected", "test", "route:DE:VLESS", ConnectedAt: DateTimeOffset.UtcNow,
                HealthCheckedAt: DateTimeOffset.UtcNow),
            ProbeResult: existing, DisableNativeMapInitialization: true));
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            typeof(MainWindow).GetMethod("QueueRouteCountryProbe", flags)!
                .Invoke(window, ["DE", new[] { "route:DE:VLESS" }]);
            Dispatcher.UIThread.RunJobs();

            var results = (IReadOnlyDictionary<string, WindowsRouteProbeResult>)
                typeof(MainWindow).GetProperty("_routeProbeResults", flags)!.GetValue(window)!;
            Assert.True(results.TryGetValue("route:DE:VLESS", out var preserved));
            Assert.Equal(existing, preserved);

            var requestType = typeof(MainWindow).GetNestedType("RouteCountryProbeRequest", BindingFlags.NonPublic)!;
            var request = Activator.CreateInstance(requestType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, ["DE", new[] { "route:DE:VLESS" }], null)!;
            var queue = typeof(MainWindow).GetField("_pendingRouteProbeQueue", flags)!.GetValue(window)!;
            queue.GetType().GetMethod("AddLast", [requestType])!.Invoke(queue, [request]);
            typeof(MainWindow).GetMethod("StartNextCountryProbe", flags)!.Invoke(window, null);
            Dispatcher.UIThread.RunJobs();

            results = (IReadOnlyDictionary<string, WindowsRouteProbeResult>)
                typeof(MainWindow).GetProperty("_routeProbeResults", flags)!.GetValue(window)!;
            Assert.True(results.TryGetValue("route:DE:VLESS", out var preservedAfterStart));
            Assert.Equal(existing, preservedAfterStart);
        }
        finally { window.Close(); }
    }
}
