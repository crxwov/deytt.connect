using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Win32;
using DeyttConnect.Windows.Controls;
using DeyttConnect.Windows.Services;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.UI;

namespace DeyttConnect.Windows.Views;

public partial class MainWindow : Window
{
    private const double WorkAreaWidthInset = 32;
    private const double WorkAreaHeightInset = 48;

    private enum MainTab { Home, Routes, Profile, Settings, Support, Setup }
    private const string RouteOverviewProbe = "*";
    private enum RouteCountryProbeState { Queued, Running, Cancelled, NeedsDisconnect, ServiceUnavailable, Failed }
    private sealed record RouteCountryProbeRequest(string CountryCode, string[] RouteTags);
    private sealed class PageViewCache(Grid view, int stateFingerprint)
    {
        public Grid View { get; } = view;
        public int StateFingerprint { get; set; } = stateFingerprint;
    }

    private readonly ShellViewModel _shellViewModel = new();
    private readonly HomeViewModel _homeViewModel = new();
    private readonly RoutesViewModel _routesViewModel = new();
    private readonly ProfileViewModel _profileViewModel = new();
    private readonly SettingsViewModel _settingsViewModel = new();
    private readonly DispatcherTimer _systemThemeTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _systemThemeWatcherAttached;
    private CancellationTokenSource? _mapLocationCancellation;
    private bool _mapLocationStateInitialized;
    private bool _mapOriginLookupAttempted;
    private bool _mapEgressLookupAttempted;
    private bool _mapLocationRequestIsEgress;
    private readonly TelegramApiClient _telegramApi = new();
    private readonly WindowsTunnelClient _tunnelClient = new();
    private readonly DispatcherTimer _vpnStatusTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private string? _sessionToken;
    private Bitmap? _telegramAvatarBitmap;
    private Image? _profileAvatarImage;
    private string? _telegramAvatarSessionToken;
    private readonly Dictionary<string, Action> _routeOptionRefreshActions = new(StringComparer.Ordinal);
    private readonly LinkedList<RouteCountryProbeRequest> _pendingRouteProbeQueue = new();
    private readonly Dictionary<string, LinkedListNode<RouteCountryProbeRequest>> _pendingRouteProbeNodes =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, RouteCountryProbeState> _routeCountryProbeStates =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _routeOverviewAttemptedTags = new(StringComparer.Ordinal);
    private string? _routeOverviewAttemptedConfiguration;
    private string? _activeRouteProbeCountry;
    private long _routeCountryProbeGeneration;
    private long _activeRouteProbeSequence;
    private MainTab _activeTab = MainTab.Home;
    private readonly Dictionary<MainTab, Vector> _pageScrollOffsets = new();
    private readonly Dictionary<MainTab, PageViewCache> _pageViews = new();
    private bool _vpnCancelRequested;
    private bool _vpnCancelInProgress;
    private Task<WindowsTunnelSnapshot>? _vpnConnectTask;
    private Task<bool>? _activeRefreshTask;
    private long _vpnOperationVersion;
    private readonly string? _initialImportUrl;
    private string? _pendingExternalImportUrl;
    private bool _supportViewActivated;
    private bool _homeMapInitializationAllowed;
    private bool _disableNativeMapInitialization;
    private string? _supportActivatedSessionToken;
    private bool _startupFlowStarted;
    private bool _sessionRestoreComplete;
    private bool _qaFixture;
    private bool _responsiveLayoutInitialized;
    private bool _mapImmersive;
    private Avalonia.Controls.WindowState _windowStateBeforeMapImmersive = Avalonia.Controls.WindowState.Normal;
    private RouteGlobeWebView? _routeGlobe;
    private bool UseNativeDesktopShell => _disableNativeMapInitialization;

    public MainWindow() : this((string?)null)
    {
    }

    public MainWindow(string? initialImportUrl)
    {
        InitializeComponent();
        try
        {
            var iconUri = new Uri("avares://DeyttConnect.Windows/Assets/deyttconnect.ico");
            if (Avalonia.Platform.AssetLoader.Exists(iconUri))
            {
                using var stream = Avalonia.Platform.AssetLoader.Open(iconUri);
                Icon = new WindowIcon(stream);
            }
            else
            {
                var localIco = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "deyttconnect.ico");
                if (System.IO.File.Exists(localIco))
                    Icon = new WindowIcon(localIco);
            }
        }
        catch { }
        WorkspaceHeader.PointerPressed += OnWorkspaceHeaderPointerPressed;
        HeaderContentGrid.PointerPressed += OnWorkspaceHeaderPointerPressed;
        HeaderDragRegion.PointerPressed += OnWorkspaceHeaderPointerPressed;
        WorkspaceBrand.PointerPressed += OnWorkspaceHeaderPointerPressed;
        MinimizeWindowButton.Click += (_, _) => WindowState = Avalonia.Controls.WindowState.Minimized;
        MaximizeWindowButton.Click += (_, _) =>
        {
            WindowState = WindowState == Avalonia.Controls.WindowState.Maximized
                ? Avalonia.Controls.WindowState.Normal
                : Avalonia.Controls.WindowState.Maximized;
        };
        CloseWindowButton.Click += (_, _) => Close();
        _initialImportUrl = initialImportUrl;
        _systemDarkTheme = IsSystemDarkTheme();
        var preferences = WindowsPreferencesStore.Load();
        _language = preferences.Language;
        _selectedRoute = preferences.SelectedRoute;
        _localStrategy = preferences.LocalStrategy;
        _probeMethod = preferences.ProbeMethod;
        _mapRegionConsentGranted = preferences.MapRegionConsentGranted;
        _mapRegionConsentAsked = preferences.MapRegionConsentAsked;
        _mapRegionEnabled = preferences.MapRegionEnabled && _mapRegionConsentGranted;
        _reduceMotion = preferences.ReduceMotion;
        _themePreference = preferences.ThemePreference;
        DeyttTheme.IsMaterial = preferences.InterfaceStyle == "material";
        _windowChromePreference = preferences.WindowChromePreference;
        _customMapPoint = preferences.MapPoint;
        _useSystemWindowChrome = _windowChromePreference == "system";
        WindowDecorations = _useSystemWindowChrome
            ? Avalonia.Controls.WindowDecorations.Full
            : Avalonia.Controls.WindowDecorations.None;
        ApplyVisualPreferences();
        ConfigureNavigation();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == Window.WindowStateProperty)
                UpdateWindowControlState();
        };
        SplashOverlay.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty && !SplashOverlay.IsVisible)
                SyncLinuxWebViewOverlayVisibility();
        };
        UpdateLinuxResizeRim();
        ShowTab(MainTab.Home);
        SplashOverlay.Start(_reduceMotion);
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        PageScroll.SizeChanged += (_, _) =>
        {
            UpdatePageHostWidth();
            UpdateHomeColumns();
        };
        Opened += async (_, _) =>
        {
            ApplyNativeWindowCorners();
            ApplyNativeWindowIcon();
            InitializeTray();
            AttachSystemThemeWatcher();
            FitInitialWindowToWorkArea();
            await RunStartupFlowAsync();
            await CheckForStartupUpdateAsync();
        };
        _vpnStatusTimer.Tick += (_, _) => _ = RefreshVpnStatusAsync();
        Closing += OnTrayWindowClosing;
        Closed += (_, _) =>
        {
            _trayIcon?.Dispose();
            _trayIcon = null;
            DetachSystemThemeWatcher();
            _vpnStatusTimer.Stop();
            _activeSetupView?.Abort();
            _homeProbeCancellation?.Cancel();
            CancelMapLocationLookup();
            _telegramAvatarBitmap?.Dispose();
            _telegramAvatarBitmap = null;
        };
    }

    internal MainWindow(QaHomeFixture fixture) : this((string?)null)
    {
        _qaFixture = true;
        _startupFlowStarted = true;
        _sessionRestoreComplete = true;
        _language = fixture.Language;
        if (fixture.ThemePreference is "system" or "light" or "dark" or "legacy")
            _themePreference = fixture.ThemePreference;
        ApplyVisualPreferences();
        _selectedRoute = fixture.SelectedRoute;
        // A synthetic fixture must not inherit the real user's IP-region privacy choice.
        _mapRegionEnabled = false;
        _mapRegionConsentGranted = false;
        _mapRegionConsentAsked = false;
        _mapOriginLocation = null;
        _customMapPoint = null;
        _mapEgressLocation = null;
        _mapLocationStateInitialized = false;
        _sessionToken = fixture.SignedIn ? "QA synthetic session marker" : null;
        _account = fixture.Account;
        _keysSnapshot = fixture.Subscription;
        _routes = fixture.Routes;
        if (fixture.ProbeResult is { } probeResult)
            _routeProbeResults = new Dictionary<string, WindowsRouteProbeResult>(StringComparer.Ordinal)
            {
                [probeResult.RouteTag] = probeResult,
            };
        _vpnSnapshot = fixture.Tunnel;
        // The fixture models a local synthetic service so each displayed tunnel state
        // can exercise the same action mapping without contacting the real service.
        _vpnServiceAvailable = true;
        _homeMapInitializationAllowed = true;
        _disableNativeMapInitialization = fixture.DisableNativeMapInitialization;
        _manualUpdateLookup = fixture.ManualUpdateLookup;
        _manualUpdateDownload = fixture.ManualUpdateDownload;
        if (_disableNativeMapInitialization)
            PageScroll.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        _routeProbeInProgress = fixture.RouteProbeInProgress;
        _routeProbeCancelRequested = fixture.RouteProbeCancelRequested;
        if (!string.IsNullOrWhiteSpace(fixture.ExpandedRouteCountry))
        {
            _expandedRouteCountries.Add(fixture.ExpandedRouteCountry);
            if (fixture.RouteProbeInProgress)
                _activeRouteProbeCountry = fixture.ExpandedRouteCountry;
        }
        ShowTab(fixture.Tab switch
        {
            "routes" => MainTab.Routes,
            "profile" => MainTab.Profile,
            "settings" => MainTab.Settings,
            _ => MainTab.Home,
        });
    }

    private void FitInitialWindowToWorkArea()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null || screen.Scaling <= 0 ||
            screen.WorkingArea.Width <= 0 || screen.WorkingArea.Height <= 0)
            return;

        var scale = screen.Scaling;
        var availableWidth = screen.WorkingArea.Width / scale;
        var availableHeight = screen.WorkingArea.Height / scale;
        var width = Math.Min(Width, Math.Max(360, availableWidth - WorkAreaWidthInset));
        var height = Math.Min(Height, Math.Max(320, availableHeight - WorkAreaHeightInset));

        MinWidth = Math.Min(MinWidth, width);
        MinHeight = Math.Min(MinHeight, height);
        Width = width;
        Height = height;

        var pixelWidth = (int)Math.Round(width * scale);
        var pixelHeight = (int)Math.Round(height * scale);
        Position = new PixelPoint(
            screen.WorkingArea.X + Math.Max(0, (screen.WorkingArea.Width - pixelWidth) / 2),
            screen.WorkingArea.Y + Math.Max(0, (screen.WorkingArea.Height - pixelHeight) / 2));
    }

    private async Task RunStartupFlowAsync()
    {
        if (_startupFlowStarted)
            return;
        _startupFlowStarted = true;
        // Keep native WebView2 / WebKit unmounted while SplashOverlay is animating so Win32 HWND airspace never cuts off the splash.
        _homeMapInitializationAllowed = false;
        UpdateResponsiveLayout();

        await Task.Delay(200);

        await ShowStartupExternalVpnNoticeAsync();

        using var startupRestoreTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            await RestoreSessionAsync(startupRestoreTimeout.Token);
        }
        finally
        {
            _sessionRestoreComplete = true;
            if (IsVisible)
                ShowTab(_activeTab);
            RefreshTrayMenu();
        }
        if (!IsVisible)
            return;

        var startupImportUrl = _pendingExternalImportUrl ?? _initialImportUrl;
        _pendingExternalImportUrl = null;
        if (startupImportUrl is { Length: > 0 } importUrl)
            await ShowSetupWindowAsync(importUrl);
        else if (string.IsNullOrWhiteSpace(_keysSnapshot?.ProfileJson) || _routes.Count == 0)
            await ShowSetupWindowAsync();
        if (!IsVisible)
            return;

        if (UseNativeDesktopShell)
            await ShowInitialMapConsentIfNeededAsync();
        if (!IsVisible)
            return;

        await RefreshVpnStatusAsync();
        if (IsVisible)
            _vpnStatusTimer.Start();

        SplashOverlay.RequestDismiss();
        await SplashOverlay.WaitForCompletionAsync();
        if (!IsVisible)
            return;

        // Materialize WebView2 only after the splash has finished fading out.
        _homeMapInitializationAllowed = true;
        if (IsVisible && _activeTab == MainTab.Home)
            ShowTab(MainTab.Home);
    }

    private void ConfigureNavigation()
    {
        TopHomeNav.Click += (_, _) => RequestNavigation(MainTab.Home);
        TopRoutesNav.Click += (_, _) => RequestNavigation(MainTab.Routes);
        TopProfileNav.Click += (_, _) => RequestNavigation(MainTab.Profile);
        TopSettingsNav.Click += (_, _) => RequestNavigation(MainTab.Settings);
        ThemeToggleButton.Click += (_, _) => ToggleTheme();
        HomeNav.Click += (_, _) => RequestNavigation(MainTab.Home);
        RoutesNav.Click += (_, _) => RequestNavigation(MainTab.Routes);
        ProfileNav.Click += (_, _) => RequestNavigation(MainTab.Profile);
        SettingsNav.Click += (_, _) => RequestNavigation(MainTab.Settings);
        BottomHomeNav.Click += (_, _) => RequestNavigation(MainTab.Home);
        BottomRoutesNav.Click += (_, _) => RequestNavigation(MainTab.Routes);
        BottomProfileNav.Click += (_, _) => RequestNavigation(MainTab.Profile);
        BottomSettingsNav.Click += (_, _) => RequestNavigation(MainTab.Settings);
    }

    private void UpdateWindowControlState()
    {
        UpdateLinuxResizeRim();
        var maximized = WindowState == Avalonia.Controls.WindowState.Maximized;
        MaximizeWindowButton.Content = new NavigationIcon(
            maximized ? NavigationIconKind.WindowRestore : NavigationIconKind.WindowMaximize, selected: false);
        var label = maximized ? Copy("восстановить", "restore") : Copy("развернуть", "maximize");
        ToolTip.SetTip(MaximizeWindowButton, label);
        AutomationProperties.SetName(MaximizeWindowButton, label);
        if (WindowState == Avalonia.Controls.WindowState.Minimized)
        {
            if (_routeGlobe != null) _routeGlobe.HostActive = false;
        }
        else if (IsVisible && (_activeTab == MainTab.Home || !UseNativeDesktopShell))
        {
            if (_routeGlobe != null) _routeGlobe.ResumeHost();
        }
    }

    private void UpdateLinuxResizeRim()
    {
        if (!OperatingSystem.IsLinux())
            return;

        // Native GTK X11 WebView sits above Avalonia visuals; leave a 4px rim on floating
        // borderless windows so the outer edge resize handles stay interactive.
        var useRim = !UseNativeDesktopShell &&
                     !_disableNativeMapInitialization &&
                     WindowState == Avalonia.Controls.WindowState.Normal;
        PageScroll.Margin = useRim ? new Thickness(4) : new Thickness(0);
    }

    private void SyncLinuxWebViewOverlayVisibility()
    {
        if (!OperatingSystem.IsLinux() || _disableNativeMapInitialization || _routeGlobe is null)
            return;

        var hostedTab = IsHostedInWebViewShell() || _activeTab == MainTab.Home;
        var shouldBeVisible = hostedTab && !SplashOverlay.IsVisible && !ModalOverlayHost.IsVisible;
        if (_routeGlobe.IsVisible != shouldBeVisible)
            _routeGlobe.IsVisible = shouldBeVisible;
        if (shouldBeVisible && IsVisible && WindowState != Avalonia.Controls.WindowState.Minimized)
            _routeGlobe.ResumeHost();
    }

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmWindowCornerRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, uint size);

    private static void SetNativeWindowCornerPreference(IntPtr hwnd, int attribute, int preference)
    {
        _ = DwmSetWindowAttribute(hwnd, attribute, ref preference, (uint)sizeof(int));
    }

    internal static void ApplyWindowCornerPreference(
        IntPtr hwnd,
        bool useSystemWindowChrome,
        bool isWindows11,
        Action<IntPtr, int, int> setWindowAttribute)
    {
        if (hwnd == IntPtr.Zero || useSystemWindowChrome || !isWindows11)
            return;

        setWindowAttribute(hwnd, DwmwaWindowCornerPreference, DwmWindowCornerRound);
    }

    private void ApplyNativeWindowCorners()
    {
        if (!OperatingSystem.IsWindows() ||
            TryGetPlatformHandle()?.Handle is not { } hwnd ||
            hwnd == IntPtr.Zero)
            return;

        ApplyWindowCornerPreference(
            hwnd,
            _useSystemWindowChrome,
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000),
            SetNativeWindowCornerPreference);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractIcon(IntPtr hInst, string lpszExeFileName, int nIconIndex);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    private const int WmSetIcon = 0x0080;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;
    private static readonly IntPtr IconSmall = (IntPtr)0;
    private static readonly IntPtr IconBig = (IntPtr)1;

}

