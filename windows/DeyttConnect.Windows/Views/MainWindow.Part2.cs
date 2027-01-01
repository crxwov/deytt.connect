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
    private void ApplyNativeWindowIcon()
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero)
            return;
        try
        {
            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "deyttconnect.ico");
            if (File.Exists(iconPath))
            {
                var bigIcon = LoadImage(IntPtr.Zero, iconPath, ImageIcon, 32, 32, LrLoadFromFile);
                var smallIcon = LoadImage(IntPtr.Zero, iconPath, ImageIcon, 16, 16, LrLoadFromFile);
                if (bigIcon != IntPtr.Zero) SendMessage(hwnd, WmSetIcon, IconBig, bigIcon);
                if (smallIcon != IntPtr.Zero) SendMessage(hwnd, WmSetIcon, IconSmall, smallIcon);
                if (bigIcon != IntPtr.Zero || smallIcon != IntPtr.Zero)
                    return;
            }

            var exePath = Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                var hIcon = ExtractIcon(IntPtr.Zero, exePath, 0);
                if (hIcon != IntPtr.Zero)
                {
                    SendMessage(hwnd, WmSetIcon, IconBig, hIcon);
                    SendMessage(hwnd, WmSetIcon, IconSmall, hIcon);
                }
            }
        }
        catch { }
    }

    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x0002;

    private void OnWorkspaceHeaderPointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (e.Source is Avalonia.Controls.Button ||
            (e.Source as Avalonia.Visual)?.FindAncestorOfType<Avalonia.Controls.Button>() != null)
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == Avalonia.Controls.WindowState.Maximized
                ? Avalonia.Controls.WindowState.Normal
                : Avalonia.Controls.WindowState.Maximized;
            e.Handled = true;
            return;
        }

        e.Handled = true;
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
        {
            ReleaseCapture();
            SendMessage(hwnd, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
        }
        else
        {
            BeginMoveDrag(e);
        }
    }

    private void RequestNavigation(MainTab destination)
    {
        if (_activeTab == destination)
        {
            if (destination == MainTab.Home)
                RenderActiveTabPreservingScroll();
            return;
        }
        if (_activeTab == MainTab.Setup)
        {
            _activeSetupView?.Cancel();
            return;
        }

        ShowTab(destination, reuseCachedPage: true);
    }

    private void ShowTab(MainTab tab, bool reuseCachedPage = false)
    {
        if (_mapImmersive && tab != MainTab.Home)
            SetMapImmersive(false);
        var previousTab = _activeTab;
        var previousScroll = PageScroll.Offset;
        if (previousTab != tab)
            _pageScrollOffsets[previousTab] = previousScroll;
        if (previousTab == MainTab.Routes && tab != MainTab.Routes)
            SuspendRouteCountryProbes();
        if (previousTab == MainTab.Support && tab != MainTab.Support)
        {
            _supportView?.Deactivate();
            _supportViewActivated = false;
        }

        _activeTab = tab;
        _shellViewModel.ActivePage = tab.ToString();
        if (previousTab != tab && tab == MainTab.Routes)
        {
            _routeOverviewAttemptedTags.Clear();
            _routeOverviewAttemptedConfiguration = RouteMetricConfiguration();
        }
        var webTab = OperatingSystem.IsLinux() && !UseNativeDesktopShell &&
            _routeGlobe is not null && _pageViews.ContainsKey(MainTab.Home) &&
            tab is MainTab.Routes or MainTab.Profile or MainTab.Settings;
        var pageFingerprint = webTab ? default : GetPageStateFingerprint(tab);
        Control page;
        if (webTab)
        {
            // The desktop HTML owns these tabs. Do not construct hidden native pages.
            page = _pageViews[MainTab.Home].View;
        }
        else if (IsPersistentPage(tab) && _pageViews.TryGetValue(tab, out var cachedPage))
        {
            page = cachedPage.View;
            if (tab == MainTab.Home && _homeMapInitializationAllowed && _routeGlobe is null)
            {
                // The page may have been created as a native startup placeholder.
                // Materialize the atlas once it is allowed to initialize.
                cachedPage.View.Children.Clear();
                cachedPage.View.Children.Add(BuildPage(tab));
            }
            else if (tab == MainTab.Home)
                RefreshHomePageInPlace();
            else if (!reuseCachedPage || cachedPage.StateFingerprint != pageFingerprint)
            {
                if (tab == MainTab.Profile)
                    _profileAvatarImage = null;
                cachedPage.View.Children.Clear();
                cachedPage.View.Children.Add(BuildPage(tab));
            }
            cachedPage.StateFingerprint = GetPageStateFingerprint(tab);
        }
        else
        {
            if (tab == MainTab.Profile)
                _profileAvatarImage = null;
            var pageContent = BuildPage(tab);
            if (IsPersistentPage(tab))
            {
                var persistentPage = new Grid { DataContext = GetPageViewModel(tab) };
                persistentPage.Children.Add(pageContent);
                page = persistentPage;
                _pageViews[tab] = new PageViewCache(persistentPage, GetPageStateFingerprint(tab));
            }
            else
            {
                page = pageContent;
                _pageViews.Remove(tab);
            }
        }

        ShowPageInHost(tab, page);
        if (_sessionRestoreComplete && !_qaFixture && previousTab != tab && tab == MainTab.Routes &&
            _sessionToken is not null && _routes.Count == 0 && !_profileRefreshInProgress)
            _ = RefreshSignedInAccountAsync();
        if (previousTab != tab)
            _pageEntranceCancellation?.Cancel();
        if (!webTab && previousTab != tab && tab != MainTab.Home)
            _ = PlayEntranceAsync(page);
        SetNavigation(HomeNav, NavigationIconKind.Home, Copy("Главная", "Home"), tab == MainTab.Home);
        SetNavigation(RoutesNav, NavigationIconKind.Routes, Copy("Маршруты", "Routes"), tab == MainTab.Routes);
        SetNavigation(ProfileNav, NavigationIconKind.Profile, Copy("Профиль", "Profile"), tab is MainTab.Profile or MainTab.Support);
        SetNavigation(SettingsNav, NavigationIconKind.Settings, Copy("Настройки", "Settings"), tab == MainTab.Settings);
        UpdateTopNavigation();
        UpdateBottomNavigation();
        UpdateShellStatus();
        if (tab == MainTab.Support && _supportView is not null &&
            (!_supportViewActivated || !string.Equals(_supportActivatedSessionToken, _sessionToken,
                StringComparison.Ordinal)))
        {
            _supportView?.Activate(_sessionToken);
            _supportViewActivated = true;
            _supportActivatedSessionToken = _sessionToken;
        }
        UpdateResponsiveLayout();
        PageScroll.Offset = previousTab == tab
            ? previousScroll
            : _pageScrollOffsets.GetValueOrDefault(tab, new Vector(0, 0));
        if (previousTab != tab && tab == MainTab.Routes)
            StartRouteDiagnostics();
    }

    private Control BuildPage(MainTab tab) => tab switch
    {
        MainTab.Home => BuildHomePage(),
        MainTab.Routes => BuildRoutesPage(),
        MainTab.Profile => BuildProfilePage(),
        MainTab.Settings => BuildSettingsPage(),
        MainTab.Support => BuildSupportPage(),
        MainTab.Setup => BuildSetupPage(),
        _ => BuildHomePage(),
    };

    private static bool IsPersistentPage(MainTab tab) => tab is
        MainTab.Home or MainTab.Routes or MainTab.Profile or MainTab.Settings;

    private void ShowPageInHost(MainTab tab, Control page)
    {
        if (!UseNativeDesktopShell && _routeGlobe is not null)
        {
            if (tab is MainTab.Home or MainTab.Routes or MainTab.Profile or MainTab.Settings)
            {
                _routeGlobe.HostActive = true;
                var stageName = tab switch
                {
                    MainTab.Routes => "routes",
                    MainTab.Profile => "profile",
                    MainTab.Settings => "settings",
                    _ => "home"
                };
                _routeGlobe.SetActiveTab(stageName);

                var homeView = _pageViews.TryGetValue(MainTab.Home, out var cachedH) ? cachedH.View : null;
                if (homeView is not null)
                {
                    if (homeView.Parent is Panel oldP && !ReferenceEquals(oldP, PageHost))
                        oldP.Children.Remove(homeView);
                    if (!PageHost.Children.Contains(homeView))
                        PageHost.Children.Add(homeView);
                    homeView.IsVisible = true;
                    homeView.IsHitTestVisible = true;
                }

                SyncLinuxWebViewOverlayVisibility();

                foreach (var child in PageHost.Children.OfType<Control>().ToArray())
                {
                    if (!ReferenceEquals(child, homeView))
                        PageHost.Children.Remove(child);
                }
                return;
            }
        }

        var homePage = _pageViews.TryGetValue(MainTab.Home, out var cachedHome)
            ? cachedHome.View
            : null;

        if (tab == MainTab.Home)
        {
            foreach (var child in PageHost.Children.OfType<Control>().ToArray())
            {
                if (!ReferenceEquals(child, page))
                    PageHost.Children.Remove(child);
            }
            if (page.Parent is Panel oldParent && !ReferenceEquals(oldParent, PageHost))
                oldParent.Children.Remove(page);
            if (!PageHost.Children.Contains(page))
                PageHost.Children.Add(page);
            page.IsVisible = true;
            page.IsHitTestVisible = true;
            _routeGlobe?.ResumeHost();
            return;
        }

        if (_routeGlobe is not null)
        {
            _routeGlobe.HostActive = false;
            SyncLinuxWebViewOverlayVisibility();
        }
        if (homePage is not null)
        {
            if (homePage.Parent is Panel oldParent && !ReferenceEquals(oldParent, PageHost))
                oldParent.Children.Remove(homePage);
            if (!PageHost.Children.Contains(homePage))
                PageHost.Children.Insert(0, homePage);
            homePage.IsVisible = false;
            homePage.IsHitTestVisible = false;
        }

        foreach (var child in PageHost.Children.OfType<Control>().ToArray())
        {
            if (!ReferenceEquals(child, homePage) && !ReferenceEquals(child, page))
                PageHost.Children.Remove(child);
        }
        if (page.Parent is Panel pageParent && !ReferenceEquals(pageParent, PageHost))
            pageParent.Children.Remove(page);
        if (!PageHost.Children.Contains(page))
            PageHost.Children.Add(page);
        page.IsVisible = true;
        page.IsHitTestVisible = true;
    }

    private object GetPageViewModel(MainTab tab) => tab switch
    {
        MainTab.Home => _homeViewModel,
        MainTab.Routes => _routesViewModel,
        MainTab.Profile => _profileViewModel,
        MainTab.Settings => _settingsViewModel,
        _ => _shellViewModel,
    };

    private int GetPageStateFingerprint(MainTab tab)
    {
        // The regular pages stay mounted across user navigation. Rebuild only when
        // their presentation inputs changed, so cached pages cannot show stale data.
        var state = new HashCode();
        state.Add(_language, StringComparer.Ordinal);
        state.Add(DeyttTheme.IsDark);
        state.Add(DeyttTheme.IsMaterial);
        state.Add(_compactLayout);
        state.Add(_mediumLayout);
        state.Add(_shortCompactLayout);

        switch (tab)
        {
            case MainTab.Home:
                // The map receives changing tunnel and route data through its bridge.
                // Only initialization capabilities affect the constructed visual tree.
                state.Add(_homeMapInitializationAllowed);
                state.Add(_disableNativeMapInitialization);
                state.Add(_routeGlobe is not null);
                break;
            case MainTab.Routes:
                state.Add(_selectedRoute, StringComparer.Ordinal);
                state.Add(_routeProbeInProgress);
                state.Add(_routeProbeCancelRequested);
                state.Add(_vpnActionInProgress);
                state.Add(_vpnServiceAvailable);
                state.Add(_vpnSnapshot.State, StringComparer.Ordinal);
                state.Add(_vpnSnapshot.Detail, StringComparer.Ordinal);
                foreach (var route in _routes)
                {
                    state.Add(route.Id, StringComparer.Ordinal);
                    state.Add(route.Tag, StringComparer.Ordinal);
                    state.Add(route.CountryCode, StringComparer.Ordinal);
                    state.Add(route.CountryName, StringComparer.Ordinal);
                    state.Add(route.Protocol, StringComparer.Ordinal);
                    state.Add(route.ProtocolName, StringComparer.Ordinal);
                    state.Add(route.ProfileId, StringComparer.Ordinal);
                    state.Add(route.ProfileName, StringComparer.Ordinal);
                }
                foreach (var result in _routeProbeResults.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                {
                    state.Add(result.Key, StringComparer.Ordinal);
                    state.Add(result.Value.LatencyMilliseconds);
                    state.Add(result.Value.BytesPerSecond);
                    state.Add(result.Value.Error, StringComparer.Ordinal);
                    state.Add(result.Value.Stage, StringComparer.Ordinal);
                    state.Add(result.Value.Attempt);
                    state.Add(result.Value.BytesReceived);
                    state.Add(result.Value.TotalBytes);
                }
                foreach (var country in _expandedRouteCountries.OrderBy(value => value, StringComparer.Ordinal))
                    state.Add(country, StringComparer.Ordinal);
                foreach (var country in _routeCountryProbeStates.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                {
                    state.Add(country.Key, StringComparer.Ordinal);
                    state.Add(country.Value);
                }
                break;
            case MainTab.Profile:
                state.Add(_account?.Username, StringComparer.Ordinal);
                state.Add(_account?.FirstName, StringComparer.Ordinal);
                state.Add(_account?.LastName, StringComparer.Ordinal);
                state.Add(_account?.Blocked);
                state.Add(_account?.Subscription?.GetHashCode());
                state.Add(_keysSnapshot?.HappAvailable);
                state.Add(_keysSnapshot?.AmneziaActive);
                state.Add(_keysSnapshot?.AmneziaClients);
                foreach (var device in _keysSnapshot?.HappDevices ?? [])
                {
                    state.Add(device.Id);
                    state.Add(device.Blocked);
                    state.Add(device.Os, StringComparer.Ordinal);
                    state.Add(device.Model, StringComparer.Ordinal);
                    state.Add(device.LastSeen, StringComparer.Ordinal);
                    state.Add(device.OsVersion, StringComparer.Ordinal);
                }
                state.Add(_profileLoadIssue, StringComparer.Ordinal);
                state.Add(_profileRefreshInProgress);
                state.Add(_profileActionStatus, StringComparer.Ordinal);
                state.Add(_profileActionRetry is not null);
                state.Add(_profileDevicesExpanded);
                state.Add(_profileHelpExpanded);
                state.Add(_paymentFlow.PendingPaymentId?.GetHashCode(StringComparison.Ordinal));
                state.Add(_paymentFlow.CanRetry);
                state.Add(_paymentFlow.RetryUsesConfirmedQuote);
                break;
            case MainTab.Settings:
                state.Add(_themePreference, StringComparer.Ordinal);
                state.Add(_windowChromePreference, StringComparer.Ordinal);
                state.Add(_useSystemWindowChrome);
                state.Add(_reduceMotion);
                state.Add(_probeMethod, StringComparer.Ordinal);
                state.Add(_mapRegionEnabled);
                state.Add(_mapRegionConsentGranted);
                state.Add(_preferencesIssue, StringComparer.Ordinal);
                state.Add(_settingsAppearanceExpanded);
                state.Add(_settingsConnectionExpanded);
                state.Add(_settingsPrivacyExpanded);
                state.Add(_settingsSubscriptionExpanded);
                break;
        }

        return state.ToHashCode();
    }

}
