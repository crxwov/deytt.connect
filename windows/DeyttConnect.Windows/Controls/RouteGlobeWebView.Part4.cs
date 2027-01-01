using System.Text;
using System.Text.Json;
using System.Threading;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.Services;
using DeyttConnect.Windows.UI;
using Microsoft.Web.WebView2.Core;
namespace DeyttConnect.Windows.Controls;

public sealed partial class RouteGlobeWebView : ContentControl
{
    private void OnWebMessageReceived(object? sender, WebMessageReceivedEventArgs args)
    {
        var body = args.Body;
        if (_atlasFailed || !ReferenceEquals(sender, _webView) || body is null || body.Length > 65536)
            return;

        var node = body.Trim();
        if (node.StartsWith('"'))
        {
            try
            {
                node = JsonSerializer.Deserialize<string>(node) ?? string.Empty;
            }
            catch (JsonException)
            {
                return;
            }
        }

        var originalNode = node.Trim();
        node = originalNode.ToLowerInvariant();
        if (node == "atlas-ready")
        {
            Services.UiDiagnostics.Log("webview atlas-ready");
            Dispatcher.UIThread.Post(() =>
            {
                if (_atlasFailed || !ReferenceEquals(sender, _webView))
                    return;
                StopAtlasReadyTimeout();
                SetPageReady(true);
                QueueStateUpdate();
                PushProfileAvatar();
            });
            return;
        }
        if (node == "atlas-error")
        {
            Dispatcher.UIThread.Post(() => HandleAtlasFailure("load"));
            return;
        }
        if (node is "deytt:immersive:enter" or "deytt:immersive:exit")
        {
            var enabled = node.EndsWith(":enter", StringComparison.Ordinal);
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    ImmersiveModeRequested?.Invoke(enabled);
            });
            return;
        }
        if (node is "home-connect" or "home-disconnect" or "home-cancel" or "home-routes" or "home-profile" or "home-settings" or "home-measure")
        {
            Services.UiDiagnostics.Log($"webview action: {node}");
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    HomeActionRequested?.Invoke(node);
            });
            return;
        }
        if (node == "window:drag")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (TopLevel.GetTopLevel(this) is Window window)
                {
                    if (OperatingSystem.IsWindows() && window.TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
                    {
                        ReleaseCapture();
                        SendMessage(hwnd, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
                    }
                    else if (OperatingSystem.IsLinux() && window.TryGetPlatformHandle()?.Handle is { } xid && xid != IntPtr.Zero)
                    {
                        StartLinuxWindowDrag(xid);
                    }
                }
            });
            return;
        }
        if (node == "window:minimize")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (TopLevel.GetTopLevel(this) is Window window)
                    window.WindowState = WindowState.Minimized;
            });
            return;
        }
        if (node == "window:maximize")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (TopLevel.GetTopLevel(this) is Window window)
                    window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            });
            return;
        }
        if (node == "window:close")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_atlasFailed || !ReferenceEquals(sender, _webView))
                    return;
                if (TopLevel.GetTopLevel(this) is Window window)
                {
                    if (ExitRequested is { } exitRequested)
                        exitRequested();
                    else
                        window.Close();
                }
            });
            return;
        }
        if (node.StartsWith("tab:", StringComparison.Ordinal))
        {
            var tabName = node["tab:".Length..];
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    TabChanged?.Invoke(tabName);
            });
            return;
        }
        if (node.StartsWith("route:select:", StringComparison.Ordinal))
        {
            var routeKey = node["route:select:".Length..];
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    RouteSelected?.Invoke(routeKey);
            });
            return;
        }
        if (node.StartsWith("route:probe:country:", StringComparison.Ordinal))
        {
            var countryCode = node["route:probe:country:".Length..];
            Services.UiDiagnostics.Log($"webview probe request: {countryCode}");
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    CountryProbeRequested?.Invoke(countryCode);
            });
            return;
        }
                if (node == "profile:signin" || node == "settings:signin")
        {
            Dispatcher.UIThread.Post(() => SignInRequested?.Invoke());
            return;
        }
        if (node.StartsWith("profile:quote:", StringComparison.Ordinal))
        {
            var parts = node["profile:quote:".Length..].Split(':');
            if (parts.Length >= 2 && int.TryParse(parts[1], out var months) && months is >= 1 and <= 36)
            {
                var kind = parts[0];
                int? devices = parts.Length >= 3 && int.TryParse(parts[2], out var d) && d is >= 1 and <= 10 ? d : null;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_atlasFailed && ReferenceEquals(sender, _webView))
                        RenewQuoteRequested?.Invoke(kind, months, devices);
                });
            }
            return;
        }
        if (node.StartsWith("profile:checkout:platega:", StringComparison.Ordinal))
        {
            var parts = node["profile:checkout:platega:".Length..].Split(':');
            if (parts.Length >= 2 && int.TryParse(parts[1], out var months) && months is >= 1 and <= 36)
            {
                var kind = parts[0];
                int? devices = parts.Length >= 3 && int.TryParse(parts[2], out var d) && d is >= 1 and <= 10 ? d : null;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_atlasFailed && ReferenceEquals(sender, _webView))
                        RenewCheckoutRequested?.Invoke(kind, months, devices);
                });
            }
            return;
        }
        if (node == "profile:support")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    SupportRequested?.Invoke();
            });
            return;
        }
        if (node == "local:strategies")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    LocalStrategiesRequested?.Invoke();
            });
            return;
        }
        if (node == "local:strategies:start")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    LocalStrategiesStartRequested?.Invoke();
            });
            return;
        }
        if (node == "local:strategies:cancel")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    LocalStrategiesCancelRequested?.Invoke();
            });
            return;
        }
        if (node == "local:strategies:close")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    LocalStrategiesCloseRequested?.Invoke();
            });
            return;
        }
        const string selectLocalPrefix = "local:strategies:select:";
        if (node.StartsWith(selectLocalPrefix, StringComparison.Ordinal))
        {
            var id = originalNode[selectLocalPrefix.Length..];
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    LocalStrategiesSelectRequested?.Invoke(id);
            });
            return;
        }
        const string applyLocalPrefix = "local:strategies:apply:";
        if (node.StartsWith(applyLocalPrefix, StringComparison.Ordinal))
        {
            var id = originalNode[applyLocalPrefix.Length..];
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    LocalStrategiesApplyRequested?.Invoke(id);
            });
            return;
        }
        if (node is "routes:refresh:subscription" or "subscription:refresh" or "routes-refresh-subscription")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    SubscriptionRefreshRequested?.Invoke();
            });
            return;
        }
        if (node == "profile:renew")
        {
            Dispatcher.UIThread.Post(() => RenewRequested?.Invoke());
            return;
        }
        if (node == "profile:copy_key")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    SubscriptionKeyCopyRequested?.Invoke();
            });
            return;
        }
        const string deviceManagementPrefix = "profile:device:manage:";
        if (node.StartsWith(deviceManagementPrefix, StringComparison.Ordinal) &&
            long.TryParse(node.AsSpan(deviceManagementPrefix.Length), out var deviceId) && deviceId > 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    HappDeviceManagementRequested?.Invoke(deviceId);
            });
            return;
        }
        if (node == "settings:onboarding-seen")
        {
            Dispatcher.UIThread.Post(() => OnboardingRequested?.Invoke());
            return;
        }
        if (node == "profile:import" || node == "settings:import")
        {
            Dispatcher.UIThread.Post(() => ImportRequested?.Invoke());
            return;
        }
        const string mapPointPrefix = "settings:map_point:";
        if (node.StartsWith(mapPointPrefix, StringComparison.Ordinal))
        {
            var payload = node[mapPointPrefix.Length..];
            CustomMapPoint? point = null;
            if (payload != "null")
            {
                if (payload.Length > 1024) return;
                try
                {
                    point = JsonSerializer.Deserialize<CustomMapPoint>(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                }
                catch (JsonException)
                {
                    return;
                }
                if (point?.IsValid() != true) return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    CustomMapPointChanged?.Invoke(point);
            });
            return;
        }
        if (node is "settings:style:classic" or "settings:style:material")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    InterfaceStyleChanged?.Invoke(node["settings:style:".Length..]);
            });
            return;
        }
        const string themePrefix = "settings:theme:";
        if (node.StartsWith(themePrefix, StringComparison.Ordinal))
        {
            var theme = node[themePrefix.Length..];
            if (theme is "dark" or "legacy" or "light")
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_atlasFailed && ReferenceEquals(sender, _webView))
                        ThemeChanged?.Invoke(theme);
                });
            }
            return;
        }
        if (node.StartsWith("settings:set_language:", StringComparison.Ordinal))
        {
            var lang = node["settings:set_language:".Length..];
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    LanguageChanged?.Invoke(lang);
            });
            return;
        }
        if (node.StartsWith("settings:set_probemethod:", StringComparison.Ordinal))
        {
            var method = node["settings:set_probemethod:".Length..];
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    ProbeMethodChanged?.Invoke(method);
            });
            return;
        }
        if (node.StartsWith("settings:set_splittunnel:", StringComparison.Ordinal))
        {
            var mode = node["settings:set_splittunnel:".Length..];
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    SplitTunnelModeChanged?.Invoke(mode);
            });
            return;
        }
        const string saveSplitPrefix = "settings:save_splittunnel:";
        if (node.StartsWith(saveSplitPrefix, StringComparison.Ordinal))
        {
            var json = originalNode[saveSplitPrefix.Length..];
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    SplitTunnelConfigSaved?.Invoke(json);
            });
            return;
        }
        if (node == "settings:splittunnel_running")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    SplitTunnelRunningAppsRequested?.Invoke();
            });
            return;
        }
        if (node == "settings:splittunnel_browse_exe")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    SplitTunnelBrowseExeRequested?.Invoke();
            });
            return;
        }
        if (node == "settings:apply_splittunnel")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    SplitTunnelApplyRequested?.Invoke();
            });
            return;
        }
        if (node == "settings:language")
        {
            Dispatcher.UIThread.Post(() => LanguagePickerRequested?.Invoke());
            return;
        }
        if (node == "settings:splittunnel")
        {
            Dispatcher.UIThread.Post(() => SplitTunnelRequested?.Invoke());
            return;
        }
        if (node == "settings:probemethod")
        {
            Dispatcher.UIThread.Post(() => ProbeMethodRequested?.Invoke());
            return;
        }
        if (node == "settings:service")
        {
            Dispatcher.UIThread.Post(() => ServiceCheckRequested?.Invoke());
            return;
        }
        if (node == "settings:bot")
        {
            Dispatcher.UIThread.Post(() => BotRequested?.Invoke());
            return;
        }
        if (node == "settings:check_updates")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_atlasFailed && ReferenceEquals(sender, _webView))
                    CheckUpdatesRequested?.Invoke();
            });
            return;
        }
        if (node.StartsWith("settings:set:", StringComparison.Ordinal))
        {
            var payload = node["settings:set:".Length..];
            var colon = payload.IndexOf(':');
            if (colon > 0)
            {
                var key = payload[..colon];
                var val = bool.TryParse(payload[(colon + 1)..], out var b) && b;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_atlasFailed && ReferenceEquals(sender, _webView))
                        SettingToggled?.Invoke(key, val);
                });
            }
            return;
        }
        if (node != "user" && NormalizeCountryCode(node) is null)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!_atlasFailed && ReferenceEquals(sender, _webView))
                NodeTapped?.Invoke(node);
        });
    }

}
