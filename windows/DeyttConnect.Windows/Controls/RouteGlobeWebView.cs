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

public sealed record HomePresentationSnapshot(
    string Status,
    string StatusTone,
    string? Message,
    string Country,
    string City,
    string Protocol,
    string CountryCode,
    string ActionLabel,
    string Action,
    bool ActionEnabled,
    string ActionTone,
    string? Latency,
    string? LatencyTone,
    string? Speed,
    string? SpeedTone,
    string? MeasurementLabel,
    bool MeasurementEnabled = true,
    string? MeasurementActionLabel = null,
    long? ConnectedAtUnixMs = null,
    string? LatencyError = null,
    string? SpeedError = null);

/// <summary>
/// Hosts the same bundled offline network atlas as Android in a native WebView.
/// </summary>
public sealed partial class RouteGlobeWebView : ContentControl
{
    private const string AssetHost = "deytt-atlas.example";
    private static readonly Uri AtlasUri = new($"https://{AssetHost}/index.html");
    private static readonly Uri WindowsAtlasUri = new($"https://{AssetHost}/index.html?profile=windows&v={typeof(RouteGlobeWebView).Assembly.GetName().Version}");
    private const int MaximumAutomaticRetries = 2;
    private readonly bool _disableNativeInitialization;
    private static readonly string[] RequiredAtlasAssets =
        ["index.html", "material.css", "material-home.css", "material-pages.css", "material-menus.css", "material-icons.js", "network-atlas.css", "network-atlas.js", "atlas-init.js", "dock-optics.js", "world-land.json"];
    private static readonly HashSet<string> RouteKeys = new(StringComparer.Ordinal)
    {
        "auto", "nl", "de", "fi", "ru", "it", "ru-de", "local:zapret",
    };

    private NativeWebView? _webView;
    private AtlasLoopbackAssetHost? _linuxAssetHost;
    private Uri _atlasUri = AtlasUri;
    private string _selectedRoute = "auto";
    private string _language = "ru";
    private IReadOnlyCollection<string> _availableLocations = [];
    private IReadOnlyList<string> _routeHops = [];
    private bool _originConsentGranted;
    private WindowsNetworkLocation? _originLocation;
    private string? _egressCountryCode;
    private string? _activeAutoRouteKey;
    private string? _lastProbeHint;
    private bool _trafficActive;
    private bool _hostActive = true;
    private bool _reducedMotion;
    private bool _immersiveMode;
    private bool _darkTheme = true;
    private bool _legacyTheme;
    private HomePresentationSnapshot? _homePresentation;
    private IReadOnlyList<WindowsRoute>? _routesCatalog;
    private IReadOnlyDictionary<string, WindowsRouteProbeResult>? _probesCatalog;
    private bool _atlasFailed;
    private string? _atlasErrorReason;
    private bool _attachedToVisualTree;
    private bool _pageReady;
    private bool _statePushQueued;
    private bool _mapRegionUpdateQueued;
    private IntPtr _nativeMapWindowHandle;
    private CoreWebView2? _coreWebView2;
    private int _appliedMapRegionWidth;
    private int _appliedMapRegionHeight;
    private uint _appliedMapRegionDpi;
    private int _stateRevision;
    private int _appliedRevision;
    private int _automaticRetries;
    private int _webViewGeneration;
    private bool _retryPending;
    private CancellationTokenSource? _atlasReadyTimeout;
    private CancellationTokenSource? _statePushCancellation;
    private int _homeResumeRevision;
    private int _appliedHomeResumeRevision = -1;

    // Allows lifecycle tests to defer a backend response without blocking Chromium.
    internal Func<string, Task>? StateScriptExecutor { get; set; }

    public RouteGlobeWebView() : this(false)
    {
    }

    internal RouteGlobeWebView(bool disableNativeInitialization)
    {
        _disableNativeInitialization = disableNativeInitialization;
        MinHeight = 230;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        AttachedToVisualTree += (_, _) =>
        {
            _attachedToVisualTree = true;
            if (!_disableNativeInitialization && !_atlasFailed && !_retryPending)
            {
                if (_webView is null)
                    TryInitializeWebView();
                else if (!_pageReady)
                    StartAtlasReadyTimeout(_webView);
            }
            QueueStateUpdate();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attachedToVisualTree = false;
            CancelPendingStatePush();
            _homeResumeRevision++;
            StopAtlasReadyTimeout();
        };
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        if (!_disableNativeInitialization)
            TryInitializeWebView();
    }

    /// <summary>Raised when the atlas reports a selectable node code.</summary>
    public event Action<string>? NodeTapped;

    /// <summary>Raised for a small allow-listed set of home-screen actions.</summary>
    public event Action<string>? HomeActionRequested;

    /// <summary>Raised when the atlas asks the host to enter or leave immersive map mode.</summary>
    public event Action<bool>? ImmersiveModeRequested;

    /// <summary>Raised when the user switches tabs inside the web presentation.</summary>
    public event Action<string>? TabChanged;

    /// <summary>Raised when the user selects a route inside the web presentation.</summary>
    public event Action<string>? RouteSelected;

    /// <summary>Raised when the user requests a route probe for a country.</summary>
        /// <summary>Raised when the user requests a route probe for a country.</summary>
    public event Action<string>? CountryProbeRequested;

    public event Action<long>? HappDeviceManagementRequested;
    private CustomMapPoint? _customMapPoint;
    public event Action<CustomMapPoint?>? CustomMapPointChanged;
    public CustomMapPoint? CustomMapPoint
    {
        get => _customMapPoint;
        set
        {
            if (_customMapPoint == value) return;
            _customMapPoint = value;
            QueueStateUpdate();
        }
    }

    public event Action<string>? ThemeChanged;
    public event Action<string>? InterfaceStyleChanged;
    public event Action? SubscriptionKeyCopyRequested;
    public event Action? SubscriptionRefreshRequested;
    public event Action? LocalStrategiesRequested;
    public event Action? LocalStrategiesStartRequested;
    public event Action? LocalStrategiesCancelRequested;
    public event Action<string>? LocalStrategiesSelectRequested;
    public event Action<string>? LocalStrategiesApplyRequested;
    public event Action? LocalStrategiesCloseRequested;
    public event Action? ExitRequested;

    /// <summary>Raised when the user toggles a client setting in the web presentation.</summary>
    public event Action<string, bool>? SettingToggled;

    /// <summary>Raised when the user clicks check for updates in the web presentation.</summary>
    public event Action? CheckUpdatesRequested;

    public event Action? SignInRequested;
    public event Action? RenewRequested;
    public event Action<string, int, int?>? RenewQuoteRequested;
    public event Action<string, int, int?>? RenewCheckoutRequested;
    public event Action? SupportRequested;
    public event Action? ImportRequested;
    public bool ShowOnboarding { get; set; }
    public event Action? OnboardingRequested;
    public event Action? LanguagePickerRequested;
    public event Action? SplitTunnelRequested;
    public event Action? ProbeMethodRequested;
    public event Action? ServiceCheckRequested;
    public event Action? BotRequested;
    public event Action<string>? LanguageChanged;
    public event Action<string>? ProbeMethodChanged;
    public event Action<string>? SplitTunnelModeChanged;
    public event Action<string>? SplitTunnelConfigSaved;
    public event Action? SplitTunnelRunningAppsRequested;
    public event Action? SplitTunnelBrowseExeRequested;
    public event Action? SplitTunnelApplyRequested;

    internal bool IsNativeInitializationDisabled => _disableNativeInitialization;

    private string _activeTabName = "home";

    public void SetActiveTab(string tab)
    {
        if (string.IsNullOrWhiteSpace(tab)) return;
        _activeTabName = tab.ToLowerInvariant();
        _ = ExecuteScriptAsync($"window.deyttSwitchStage && window.deyttSwitchStage({JsonSerializer.Serialize(_activeTabName)});");
    }

    private string? _catalogSelection;

    private static double? SpeedMbps(long? bytes) =>
        bytes is > 0 ? Math.Round(bytes.Value * 8d / 1_000_000, 1) : null;

    public void SetRouteHops(IReadOnlyList<string>? hops)
    {
        var next = (hops ?? [])
            .Select(item => item?.Trim().ToLowerInvariant() ?? string.Empty)
            .Where(item => !string.IsNullOrEmpty(item))
            .ToArray();
        if (_routeHops.SequenceEqual(next, StringComparer.Ordinal))
            return;
        _routeHops = next;
        QueueStateUpdate();
    }

    public static IReadOnlyList<string> ParseRouteHops(string? profileJson, string? routeId)
    {
        if (string.IsNullOrWhiteSpace(profileJson) || string.IsNullOrWhiteSpace(routeId))
            return [];
        try
        {
            using var doc = JsonDocument.Parse(profileJson);
            if (!doc.RootElement.TryGetProperty("deytt", out var deytt) || deytt.ValueKind != JsonValueKind.Object)
                return [];
            if (!deytt.TryGetProperty("route_hops", out var hopsMap) || hopsMap.ValueKind != JsonValueKind.Object)
                return [];
            if (!hopsMap.TryGetProperty(routeId, out var arr) || arr.ValueKind != JsonValueKind.Array)
                return [];
            var list = new List<string>();
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var value = item.GetString()?.Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(value)) list.Add(value);
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    public void UpdateRoutesAndProbes(IReadOnlyList<WindowsRoute>? routes, IReadOnlyDictionary<string, WindowsRouteProbeResult>? probes, string? selectedRouteId)
    {
        _catalogSelection = selectedRouteId;
        _routesCatalog = routes;
        _probesCatalog = probes;
        if (!string.IsNullOrEmpty(selectedRouteId))
            _selectedRoute = RouteKeyFor(selectedRouteId);
        if (_atlasFailed || !_attachedToVisualTree || !_pageReady || _webView is null || routes is null) return;
        _ = ExecuteScriptAsync(RouteCatalogScript(routes));
    }

    private string RouteCatalogScript(IReadOnlyList<WindowsRoute> routes)
    {
        var probes = _probesCatalog;
        var selectedRouteId = _catalogSelection;
        var items = routes.Select(r => new
        {
            id = r.Id,
            tag = r.Tag,
            countryCode = r.CountryCode,
            countryName = WindowsRouteCatalog.FormatCountryName(r, _language == "en"),
            protocol = r.Protocol,
            protocolName = r.ProtocolName,
            formattedTitle = WindowsRouteCatalog.FormatRouteTitle(r, _language == "en"),
            detailText = WindowsRouteCatalog.FormatRouteDetail(r, _language == "en"),
            detail = r.Detail,
            latency = probes != null && probes.TryGetValue(r.Tag, out var p) ? p.LatencyMilliseconds : null,
            speed = probes != null && probes.TryGetValue(r.Tag, out var p2) ? SpeedMbps(p2.BytesPerSecond) : null,
            stage = probes != null && probes.TryGetValue(r.Tag, out var p3) ? p3.Stage : null,
            error = probes != null && probes.TryGetValue(r.Tag, out var p4) ? p4.Error : null,
            isSelected = string.Equals(r.Id, selectedRouteId, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(r.Tag, selectedRouteId, StringComparison.OrdinalIgnoreCase)
        });
        return $"window.deyttSetRoutesData && window.deyttSetRoutesData({JsonSerializer.Serialize(items)});";
    }

    public void SetRenewQuote(object payload)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _ = ExecuteScriptAsync($"window.deyttSetRenewQuote && window.deyttSetRenewQuote({json});");
    }

    public void SetSubscriptionRefreshState(string state, string? message = null)
    {
        var script = $"window.deyttSetSubscriptionRefreshState && window.deyttSetSubscriptionRefreshState({JsonSerializer.Serialize(state)}, {JsonSerializer.Serialize(message)});";
        _ = ExecuteScriptAsync(script);
    }

    private string? _profileDataJson;
    private string? _settingsDataJson;
    private string? _profileAvatarDataUrl;

    public void UpdateProfileAvatar(string? dataUrl)
    {
        if (string.Equals(_profileAvatarDataUrl, dataUrl, StringComparison.Ordinal))
            return;
        _profileAvatarDataUrl = dataUrl;
        PushProfileAvatar();
    }

    private void PushProfileAvatar()
    {
        if (_atlasFailed || !_attachedToVisualTree || !_pageReady || _webView is null)
            return;
        _ = ExecuteScriptAsync($"window.deyttSetProfileAvatar && window.deyttSetProfileAvatar({JsonSerializer.Serialize(_profileAvatarDataUrl)});");
    }

    public void UpdateProfileData(
        bool isSignedIn,
        string? username,
        string? displayName,
        long? telegramId,
        bool subscriptionActive,
        string? tariffName,
        string? expiresFormatted,
        int? daysRemaining,
        int? deviceLimit,
        string? subscriptionKey,
        IReadOnlyList<object>? devices,
        object mainQuota,
        object awgQuota,
        object proxyQuota)
    {
        var payload = new
        {
            isSignedIn,
            username,
            displayName,
            telegramId,
            subscriptionActive,
            tariffName,
            expiresFormatted,
            daysRemaining,
            deviceLimit,
            subscriptionKey,
            devices,
            mainQuota,
            awgQuota,
            proxyQuota
        };
        _profileDataJson = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _ = ExecuteScriptAsync($"window.deyttSetProfileData && window.deyttSetProfileData({_profileDataJson});");
    }

    public void UpdateSettingsData(
        string language,
        string? accountUsername,
        string splitTunnelSummary,
        string probeMethod,
        bool vpnServiceAvailable,
        bool mapRegionEnabled,
        bool reduceMotion,
        string appVersion,
        object? splitTunnel = null)
    {
        var payload = new
        {
            language,
            accountUsername,
            splitTunnelSummary,
            probeMethod,
            vpnServiceAvailable,
            mapRegionEnabled,
            reduceMotion,
            appVersion,
            splitTunnel
        };
        _settingsDataJson = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _ = ExecuteScriptAsync($"window.deyttSetSettingsData && window.deyttSetSettingsData({_settingsDataJson});");
    }

    public void PushSplitTunnelRunningApps(IReadOnlyList<object> apps)
    {
        if (_atlasFailed || !_attachedToVisualTree || !_pageReady || _webView is null)
            return;
        var json = JsonSerializer.Serialize(apps, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _ = ExecuteScriptAsync($"window.deyttSetRunningApps && window.deyttSetRunningApps({json});");
    }

    public void OpenLocalStrategiesModal(object state)
    {
        if (_atlasFailed || !_attachedToVisualTree || !_pageReady || _webView is null)
            return;
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _ = ExecuteScriptAsync($"window.deyttOpenLocalStrategiesModal && window.deyttOpenLocalStrategiesModal({json});");
    }

    public void PushLocalStrategiesState(object state)
    {
        if (_atlasFailed || !_attachedToVisualTree || !_pageReady || _webView is null)
            return;
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _ = ExecuteScriptAsync($"window.deyttSetLocalStrategiesState && window.deyttSetLocalStrategiesState({json});");
    }

    public void NotifySplitTunnelExePicked(string? exeName)
    {
        if (_atlasFailed || !_attachedToVisualTree || !_pageReady || _webView is null || string.IsNullOrWhiteSpace(exeName))
            return;
        var json = JsonSerializer.Serialize(exeName);
        _ = ExecuteScriptAsync($"window.deyttOnSplitTunnelExePicked && window.deyttOnSplitTunnelExePicked({json});");
    }

    public void PushRouteProbeProgress(WindowsRouteProbeResult probe, IReadOnlyDictionary<string, WindowsRouteProbeResult> results)
    {
        _probesCatalog = results;
        if (_atlasFailed || !_attachedToVisualTree || !_pageReady || _webView is null) return;
        var speedMbps = SpeedMbps(probe.BytesPerSecond);
        var script = $"window.deyttUpdateRouteProbe && window.deyttUpdateRouteProbe({JsonSerializer.Serialize(probe.RouteTag)}, {JsonSerializer.Serialize(probe.LatencyMilliseconds)}, {JsonSerializer.Serialize(speedMbps)}, {JsonSerializer.Serialize(probe.Stage)}, {JsonSerializer.Serialize(probe.Error)});";
        _ = ExecuteScriptAsync(script);
    }

    /// <summary>Shows or hides the truthful reason why country measurements are not running.</summary>
    public void PushProbeHint(string? text)
    {
        if (_atlasFailed || !_attachedToVisualTree || !_pageReady || _webView is null) return;
        if (string.Equals(_lastProbeHint, text, StringComparison.Ordinal)) return;
        _lastProbeHint = text;
        Services.UiDiagnostics.Log($"push hint: {text ?? "(clear)"} ready={_pageReady} atlasFailed={_atlasFailed}");
        _ = ExecuteScriptAsync($"window.deyttSetProbeHint && window.deyttSetProbeHint({JsonSerializer.Serialize(text)});");
    }

    public async Task ExecuteScriptAsync(string script)
    {
        if (_webView is null) return;
        try
        {
            if (_coreWebView2 is not null)
                await _coreWebView2.ExecuteScriptAsync(script);
            else
                await _webView.InvokeScript(script);
        }
        catch
        {
            // ignored
        }
    }

    public async Task<Bitmap?> CapturePreviewAsync()
    {
        if (!OperatingSystem.IsWindows() || !_pageReady || _coreWebView2 is null)
            return null;
        try
        {
            using var stream = new MemoryStream();
            await _coreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            stream.Position = 0;
            return new Bitmap(stream);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or COMException)
        {
            System.Diagnostics.Trace.TraceError("Home WebView preview failed: {0}", error.GetType().Name);
            return null;
        }
    }

}
