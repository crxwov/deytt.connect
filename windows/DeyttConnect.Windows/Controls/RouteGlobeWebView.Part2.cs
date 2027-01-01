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
    public bool DarkTheme
    {
        get => _darkTheme;
        set
        {
            if (_darkTheme == value) return;
            _darkTheme = value;
            QueueStateUpdate();
        }
    }

    public bool MaterialTheme
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            QueueStateUpdate();
        }
    }

    public bool LegacyTheme
    {
        get => _legacyTheme;
        set
        {
            if (_legacyTheme == value) return;
            _legacyTheme = value;
            QueueStateUpdate();
        }
    }

    /// <summary>Serializable display-only state. Never place credentials or tunnel profiles here.</summary>
    public HomePresentationSnapshot? HomePresentation
    {
        get => _homePresentation;
        set
        {
            if (_homePresentation == value)
                return;
            _homePresentation = value;
            QueueStateUpdate();
            if (_atlasFailed)
                ShowAtlasError(_atlasErrorReason ?? "load");
        }
    }

    /// <summary>Selected atlas route: auto, nl, de, fi, ru, it, or ru-de.</summary>
    public string SelectedRoute
    {
        get => _selectedRoute;
        set
        {
            var next = RouteKeyFor(value);
            if (_selectedRoute == next)
                return;
            _selectedRoute = next;
            QueueStateUpdate();
        }
    }

    /// <summary>The atlas supports the same Russian and English labels as Android.</summary>
    public string Language
    {
        get => _language;
        set
        {
            var next = string.Equals(value, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
            if (_language == next)
                return;
            _language = next;
            if (_atlasFailed)
                ShowAtlasError(_atlasErrorReason ?? "load");
            QueueStateUpdate();
        }
    }

    /// <summary>Available exit-node keys. The synthetic user origin is never an exit.</summary>
    public IReadOnlyCollection<string> AvailableLocations
    {
        get => _availableLocations;
        set
        {
            var next = (value ?? Array.Empty<string>())
                .Select(key => key?.Trim().ToLowerInvariant())
                .Where(key => NormalizeCountryCode(key) is not null)
                .Cast<string>()
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (_availableLocations.SequenceEqual(next, StringComparer.Ordinal))
                return;
            _availableLocations = next;
            QueueStateUpdate();
        }
    }

    /// <summary>
    /// Approximate origin is retained and shown only while explicit consent is active.
    /// Turning consent off clears the location from this control.
    /// </summary>
    public bool OriginConsentGranted
    {
        get => _originConsentGranted;
        set
        {
            if (_originConsentGranted == value)
                return;
            _originConsentGranted = value;
            if (!value)
                _originLocation = null;
            QueueStateUpdate();
        }
    }

    /// <summary>Approximate IP-derived city data; ignored unless consent is already granted.</summary>
    public WindowsNetworkLocation? OriginLocation
    {
        get => _originConsentGranted ? _originLocation : null;
        set
        {
            var next = _originConsentGranted && IsValidLocation(value) ? value : null;
            if (_originLocation == next)
                return;
            _originLocation = next;
            QueueStateUpdate();
        }
    }

    /// <summary>Approximate active exit country for an automatic route.</summary>
    public string? EgressCountryCode
    {
        get => _egressCountryCode;
        set
        {
            var next = NormalizeCountryCode(value);
            if (_egressCountryCode == next)
                return;
            _egressCountryCode = next;
            QueueStateUpdate();
        }
    }

    /// <summary>Active automatic route key, including the ru-de double-hop key.</summary>
    public string? ActiveAutoRouteKey
    {
        get => _activeAutoRouteKey;
        set
        {
            var next = value?.Trim().ToLowerInvariant();
            if (next != "ru-de" && NormalizeCountryCode(next) is null)
                next = null;
            if (_activeAutoRouteKey == next)
                return;
            _activeAutoRouteKey = next;
            QueueStateUpdate();
        }
    }

    /// <summary>Enables the atlas traffic animation only while the tunnel is active.</summary>
    public bool TrafficActive
    {
        get => _trafficActive;
        set
        {
            if (_trafficActive == value)
                return;
            _trafficActive = value;
            QueueStateUpdate();
        }
    }

    /// <summary>Pauses rendering while the retained home page is hidden.</summary>
    public bool HostActive
    {
        get => _hostActive;
        set
        {
            if (_hostActive == value)
                return;
            CancelPendingStatePush();
            _hostActive = value;
            if (value) _homeResumeRevision++;
            QueueStateUpdate();
        }
    }

    /// <summary>Resumes the visible Home surface, including a lost backend response.</summary>
    public void ResumeHost()
    {
        CancelPendingStatePush();
        _hostActive = true;
        _homeResumeRevision++;
        QueueStateUpdate();
    }

    /// <summary>Stops atlas traffic motion and camera easing while enabled.</summary>
    public bool ReducedMotion
    {
        get => _reducedMotion;
        set
        {
            if (_reducedMotion == value)
                return;
            _reducedMotion = value;
            QueueStateUpdate();
        }
    }

    public bool ImmersiveMode
    {
        get => _immersiveMode;
        set
        {
            if (_immersiveMode == value)
                return;
            _immersiveMode = value;
            QueueStateUpdate();
        }
    }

    /// <summary>
    /// Translates route identifiers such as NL, IT, RU-DE, or a route id containing those
    /// country tokens to the key understood by the shared atlas.
    /// </summary>
    public static string RouteKeyFor(string? selectedRouteId)
    {
        var value = selectedRouteId?.Trim().ToLowerInvariant();
        if (value is "local:zapret" or "zapret" or "local")
            return "local:zapret";
        if (value is not null && (RouteKeys.Contains(value) || NormalizeCountryCode(value) is not null))
            return value;

        var tokens = (selectedRouteId ?? string.Empty)
            .ToUpperInvariant()
            .Split(new[] { ' ', '-', '_', '/', '.', ':', '+', '\\' }, StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
        if (tokens.Contains("DE") && (tokens.Contains("RU") || tokens.Contains("LTE")))
            return "ru-de";
        if (selectedRouteId is not null && DeyttConnect.Protocol.RouteRegion.TryParseTag(selectedRouteId, out var country, out _))
            return country.ToLowerInvariant();
        if (tokens.Contains("PL"))
            return "pl";
        if (tokens.Contains("NL"))
            return "nl";
        if (tokens.Contains("DE"))
            return "de";
        if (tokens.Contains("FI"))
            return "fi";
        if (tokens.Contains("IT"))
            return "it";
        if (tokens.Contains("US"))
            return "us";
        if (tokens.Contains("CA"))
            return "ca";
        if (tokens.Contains("RU"))
            return "ru";
        return "auto";
    }

    internal static string RouteKeyFor(string? routeId, IReadOnlyList<WindowsRoute> routes)
    {
        var route = routes.FirstOrDefault(item => item.Id == routeId || item.Tag == routeId);
        // AWG ids encode the server id; geography comes from subscription metadata.
        return route?.Protocol == "LTE" ? "ru-de"
             : route?.Protocol == "LOCAL" ? "local:zapret"
             : RouteKeyFor(route?.CountryCode ?? routeId);
    }
    private static string AtlasAssetDirectory => Path.Combine(AppContext.BaseDirectory, "Assets", "route-map");

    private void TryInitializeWebView()
    {
        if (_disableNativeInitialization)
            return;

        if (!Directory.Exists(AtlasAssetDirectory) ||
            RequiredAtlasAssets.Any(name => !File.Exists(Path.Combine(AtlasAssetDirectory, name))))
        {
            ShowAtlasError("assets");
            return;
        }

        try
        {
            _webViewGeneration++;
            var styleParam = MaterialTheme ? "material" : "classic";
            var themeParam = _legacyTheme ? "legacy" : _darkTheme ? "dark" : "light";
            var initialQuery = $"&style={styleParam}&theme={themeParam}";
            if (OperatingSystem.IsLinux())
            {
                var gtk = WebViewAdapterInfo.GetAdapterInfo(WebViewAdapterType.WebKitGtk);
                var wpe = WebViewAdapterInfo.GetAdapterInfo(WebViewAdapterType.WpeWebKit);
                if (!gtk.IsInstalled && !wpe.IsInstalled)
                {
                    ShowAtlasError("runtime");
                    return;
                }

                _linuxAssetHost ??= AtlasLoopbackAssetHost.Start(AtlasAssetDirectory);
                _atlasUri = new Uri(_linuxAssetHost.AtlasUri.AbsoluteUri + initialQuery);
            }
            else if (OperatingSystem.IsWindows())
            {
                _atlasUri = new Uri(WindowsAtlasUri.AbsoluteUri + initialQuery);
            }
            else
            {
                ShowAtlasError("platform");
                return;
            }

            string? webView2UserDataFolder = null;
            if (OperatingSystem.IsWindows())
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(localAppData))
                {
                    ShowAtlasError("runtime");
                    return;
                }

var qaUserDataFolder = Environment.GetEnvironmentVariable("DEYTT_QA_WEBVIEW2_USER_DATA_FOLDER");
                webView2UserDataFolder = string.IsNullOrWhiteSpace(qaUserDataFolder)
                    ? Path.Combine(localAppData, "DEYTT", "Connect", "WebView2")
                    : Path.GetFullPath(qaUserDataFolder);
                Directory.CreateDirectory(webView2UserDataFolder);
            }

            _atlasFailed = false;
            _atlasErrorReason = null;
            var webView = new NativeWebView
            {
                Background = Brushes.Transparent,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            };
            webView.EnvironmentRequested += (_, args) =>
            {
                if (args is GtkWebViewEnvironmentRequestedEventArgs gtk)
                {
                    gtk.ExperimentalOffscreen = false;
                    gtk.EphemeralDataManager = true;
                }
                else if (args is WindowsWebView2EnvironmentRequestedEventArgs webView2)
                {
                    webView2.UserDataFolder = webView2UserDataFolder!;
                    // Keep the standard HWND controller on Windows. The experimental
                    // offscreen adapter crashes during initialization on this supported
                    // Windows 10 and WebView2 combination, taking down the whole client.
                    webView2.ExperimentalOffscreen = false;
                }
            };
            webView.AdapterCreated += OnAdapterCreated;
            webView.AdapterDestroyed += OnAdapterDestroyed;
            webView.NavigationStarted += OnNavigationStarted;
            webView.NavigationCompleted += OnNavigationCompleted;
            webView.NewWindowRequested += OnNewWindowRequested;
            webView.WebMessageReceived += OnWebMessageReceived;
            _webView = webView;
            Content = webView;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceError("Atlas WebView initialization failed: {0}", exception.GetType().Name);
            HandleAtlasFailure("runtime");
        }
    }

    private void OnAdapterCreated(object? sender, WebViewAdapterEventArgs args)
    {
        if (_atlasFailed || !ReferenceEquals(sender, _webView))
            return;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (args.TryGetPlatformHandle() is not IWindowsWebView2PlatformHandle handle ||
                    handle.CoreWebView2 == IntPtr.Zero)
                {
                    HandleAtlasFailure("runtime");
                    return;
                }

                _nativeMapWindowHandle = handle.Handle;
                _appliedMapRegionWidth = 0;
                _appliedMapRegionHeight = 0;
                _appliedMapRegionDpi = 0;
                SetTransparentWebViewBackground(handle.CoreWebView2Controller);
                var coreWebView2 = CoreWebView2.CreateFromComICoreWebView2(handle.CoreWebView2);
                _coreWebView2 = coreWebView2;
                coreWebView2.Settings.AreHostObjectsAllowed = false;
                coreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                coreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
                coreWebView2.Settings.IsStatusBarEnabled = false;
                coreWebView2.Settings.IsZoomControlEnabled = false;
#if !DEBUG
                coreWebView2.Settings.AreDevToolsEnabled = false;
#endif
                coreWebView2.ProcessFailed += (s, e) =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.GpuProcessExited)
                        {
                            ResumeHost();
                        }
                        else
                        {
                            try { _coreWebView2?.Reload(); }
                            catch { RetryAtlasManually(); }
                        }
                    });
                };
                coreWebView2.SetVirtualHostNameToFolderMapping(
                    AssetHost,
                    AtlasAssetDirectory,
                    CoreWebView2HostResourceAccessKind.DenyCors);
            }
            else if (OperatingSystem.IsLinux() &&
                     args.TryGetPlatformHandle() is IGtkWebViewPlatformHandle gtkHandle &&
                     gtkHandle.WebKitWebView != IntPtr.Zero)
            {
                ScheduleLinuxWebKitConfiguration(gtkHandle.WebKitWebView);
            }

            _webView!.Source = _atlasUri;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceError("Atlas adapter failed: {0}", exception.GetType().Name);
            HandleAtlasFailure("runtime");
        }
    }

    private void OnMapSizeChanged(object? sender, SizeChangedEventArgs args) => QueueRoundedMapRegionUpdate();

}
