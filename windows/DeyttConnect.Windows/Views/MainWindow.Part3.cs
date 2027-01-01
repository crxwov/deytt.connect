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
    private void SetNavigation(Button button, NavigationIconKind icon, string label, bool selected)
    {
        ToolTip.SetTip(button, label);
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(_compactLayout ? "*" : "Auto,*"),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        var glyph = new NavigationIcon(icon, selected);
        glyph.HorizontalAlignment = _compactLayout
            ? Avalonia.Layout.HorizontalAlignment.Center
            : Avalonia.Layout.HorizontalAlignment.Left;
        glyph.Margin = new Thickness(0, 0, _compactLayout ? 0 : 8, 0);
        content.Children.Add(glyph);
        if (!_compactLayout)
        {
            var title = DeyttTheme.TextBlock(label.ToLowerInvariant(), 13.5,
                selected ? DeyttTheme.OnSelected : DeyttTheme.Muted,
                selected ? FontWeight.SemiBold : FontWeight.Medium, wrap: false);
            title.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            Grid.SetColumn(title, 1);
            content.Children.Add(title);
        }

        button.MinWidth = _compactLayout ? 40 : 0;
        button.MinHeight = 36;
        button.CornerRadius = new CornerRadius(14);
        var navigationSurface = new Border
        {
            Background = selected
                ? DeyttTheme.Brush(DeyttTheme.Selected)
                : Brushes.Transparent,
            BorderBrush = selected
                ? DeyttTheme.Brush(DeyttTheme.SelectedLine)
                : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = _compactLayout ? new Thickness(8, 6) : new Thickness(16, 7),
            BoxShadow = selected ? new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 2, Blur = 8, Color = Color.FromArgb(40, 0, 0, 0) }) : default,
            Child = content,
        };
        navigationSurface.Classes.Add("nav-surface");
        button.Content = navigationSurface;
    }

    private void UpdateBottomNavigation()
    {
        SetBottomNavigation(BottomHomeNav, NavigationIconKind.Home, Copy("Главная", "Home"), _activeTab == MainTab.Home);
        SetBottomNavigation(BottomRoutesNav, NavigationIconKind.Routes, Copy("Маршруты", "Routes"), _activeTab == MainTab.Routes);
        SetBottomNavigation(BottomProfileNav, NavigationIconKind.Profile, Copy("Профиль", "Profile"),
            _activeTab is MainTab.Profile or MainTab.Support);
        SetBottomNavigation(BottomSettingsNav, NavigationIconKind.Settings, Copy("Настройки", "Settings"),
            _activeTab == MainTab.Settings);
    }

    private static void SetBottomNavigation(Button button, NavigationIconKind icon, string label, bool selected)
    {
        button.CornerRadius = new CornerRadius(15);
        ToolTip.SetTip(button, label);
        var content = new StackPanel
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 2,
        };
        var glyph = new NavigationIcon(icon, selected);
        content.Children.Add(glyph);
        var title = DeyttTheme.TextBlock(label, 11,
            selected ? DeyttTheme.Text : DeyttTheme.Muted,
            selected ? FontWeight.SemiBold : FontWeight.Medium, wrap: false);
        title.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        content.Children.Add(title);
        button.MinHeight = 58;
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        var navigationSurface = new Border
        {
            Background = DeyttTheme.Brush(selected ? DeyttTheme.Selected : Colors.Transparent),
            BorderBrush = DeyttTheme.Brush(selected ? DeyttTheme.SelectedLine : Colors.Transparent),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(8, 4),
            Child = content,
        };
        navigationSurface.Classes.Add("nav-surface");
        button.Content = navigationSurface;
    }

    private void UpdateShellStatus()
    {
        var connected = IsVpnDisplayConnected();
        var starting = _vpnSnapshot.State is "starting" or "checking" or "degraded" ||
                       (IsVpnTunnelActive(_vpnSnapshot.State) && !connected) || _vpnActionInProgress;
        var failed = _vpnSnapshot.State == "error";
        var tint = connected ? DeyttTheme.Mint : starting ? DeyttTheme.Amber :
            failed ? DeyttTheme.Coral : DeyttTheme.Muted;
        var state = connected
            ? Copy("VPN подключён", "VPN connected")
            : starting
                ? IsVpnTunnelActive(_vpnSnapshot.State)
                    ? Copy("Проверяем VPN-трафик…", "Checking VPN traffic…")
                    : Copy("Подключаемся…", "Connecting…")
                : failed
                    ? Copy("Ошибка VPN", "VPN error")
                    : Copy("Не подключено", "Not connected");
        HeaderStatusText.Text = state;
        HeaderStatusText.Foreground = DeyttTheme.Brush(tint);
        HeaderStatusDot.Fill = DeyttTheme.Brush(tint);
        SidebarVpnText.Text = state;
        SidebarStatusDot.Fill = DeyttTheme.Brush(tint);
        SidebarAccountText.Text = _sessionToken is null
            ? Copy("Telegram не подключён", "Telegram not connected")
            : string.IsNullOrWhiteSpace(_account?.Username)
                ? Copy("Аккаунт подключён", "Account connected")
                : $"@{_account.Username}";
        WorkspaceTitle.Text = _activeTab switch
        {
            MainTab.Home => Copy("Ваше подключение", "Your connection"),
            MainTab.Routes => Copy("Выбор маршрута", "Route selection"),
            MainTab.Profile => Copy("Аккаунт и подписка", "Account and subscription"),
            MainTab.Settings => Copy("Параметры клиента", "Client settings"),
            MainTab.Support => Copy("Помощь и поддержка", "Help and support"),
            MainTab.Setup => Copy("Настройка подключения", "Connection setup"),
            _ => Copy("Ваше подключение", "Your connection"),
        };
        WorkspaceHeader.IsVisible = UseNativeDesktopShell && !_mapImmersive;
        NavSectionTitle.Text = Copy("РАЗДЕЛЫ", "WORKSPACE");
        UpdateHomeGlobePresentation();
    }

    private bool IsVpnDisplayConnected() =>
        WindowsTunnelHealth.IsFreshlyConnected(_vpnSnapshot, DateTimeOffset.UtcNow);

    internal static bool CanRunRouteDiagnostics(bool supportsConnectedProbing, WindowsTunnelSnapshot snapshot,
        bool vpnActionInProgress, DateTimeOffset now) =>
        !vpnActionInProgress &&
        (snapshot.State is "disconnected" or "idle" ||
         supportsConnectedProbing && WindowsTunnelHealth.IsFreshlyConnected(snapshot, now));

    private bool CanRunRouteDiagnostics() =>
        CanRunRouteDiagnostics(OperatingSystem.IsWindows() || OperatingSystem.IsLinux(),
            _vpnSnapshot, _vpnActionInProgress, DateTimeOffset.UtcNow);

    private static bool IsRouteProbeTransitioning(string state) =>
        state is "starting" or "checking" or "stopping" or "health_checking" or "degraded" or "unknown";

    private bool NeedsRouteProbeDisconnect() =>
        !OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && _vpnSnapshot.State == "connected";

    private void StartRouteDiagnostics()
    {
        if (_qaFixture || _activeTab != MainTab.Routes)
            return;
        if ((OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && IsVpnDisplayConnected())
            RefreshHomeConnectionMeasurement();
        if (_homeProbeCancellation is not null)
            return;
        if (_pendingRouteProbeQueue.Count > 0)
            StartNextCountryProbe();
    }

    private static bool IsVpnTunnelActive(string state) =>
        state is "connected" or "health_checking" or "degraded" or "unknown";

    private void UpdateResponsiveLayout()
    {
        var compact = Bounds.Width < 900;
        var medium = Bounds.Width < 1180;
        var shortCompact = compact && Bounds.Height < 700;
        PageScroll.VerticalScrollBarVisibility = UseNativeDesktopShell || _activeTab is MainTab.Setup or MainTab.Support
            ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        if (_responsiveLayoutInitialized && _compactLayout == compact && _mediumLayout == medium &&
            _shortCompactLayout == shortCompact)
        {
            WorkspaceHeader.IsVisible = UseNativeDesktopShell && !_mapImmersive;
            WorkspaceHeader.Height = UseNativeDesktopShell ? 68 : 0;
            if (WorkspaceColumn.RowDefinitions.Count > 0) WorkspaceColumn.RowDefinitions[0].Height = UseNativeDesktopShell ? (_mapImmersive ? new GridLength(0) : GridLength.Auto) : new GridLength(0);
            UpdatePageHostWidth();
            UpdateHomeColumns();
            return;
        }

        var switchedLayout = _responsiveLayoutInitialized;
        var compactHeightChanged = _responsiveLayoutInitialized && _shortCompactLayout != shortCompact;
        _responsiveLayoutInitialized = true;
        _compactLayout = compact;
        _mediumLayout = medium;
        _shortCompactLayout = shortCompact;
        SidebarPanel.IsVisible = false;
        BottomNavigationPanel.IsVisible = false;
        SidebarPanel.Padding = compact
            ? new Thickness(11, 14, 11, 12)
            : new Thickness(20, 23, 18, 18);
        SidebarBrandCopy.IsVisible = !compact;
        SidebarBrandMark.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        NavSectionHeader.IsVisible = !compact;
        SidebarNavPanel.Spacing = compact ? 7 : 5;
        SidebarStatusCard.IsVisible = !compact;
        WorkspaceHeader.Padding = compact ? new Thickness(16, 0) : medium
            ? new Thickness(24, 0) : new Thickness(36, 0);
        WorkspaceHeader.Height = UseNativeDesktopShell ? 68 : 0;
        if (WorkspaceColumn.RowDefinitions.Count > 0)
            WorkspaceColumn.RowDefinitions[0].Height = UseNativeDesktopShell ? (_mapImmersive ? new GridLength(0) : GridLength.Auto) : new GridLength(0);
        HeaderContentGrid.ColumnSpacing = compact ? 8 : medium ? 16 : 24;
        WindowChromeActions.Spacing = 8;
        HeaderNavigation.Spacing = 4;
        WorkspaceBrand.FontSize = 23;
        WorkspaceEyebrow.IsVisible = false;
        MinimizeWindowButton.IsVisible = !_useSystemWindowChrome;
        MaximizeWindowButton.IsVisible = !_useSystemWindowChrome;
        CloseWindowButton.IsVisible = !_useSystemWindowChrome;
        PageHost.Margin = !UseNativeDesktopShell || _mapImmersive || _activeTab == MainTab.Home ? new Thickness(0) : compact
            ? new Thickness(20, 24)
            : medium ? new Thickness(32, 28) : new Thickness(64, 32);
        WorkspaceHeader.IsVisible = UseNativeDesktopShell && !_mapImmersive;

        PageScroll.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;

        UpdateTopNavigation();
        UpdateWindowControlState();
        UpdatePageHostWidth();
        UpdateHomeColumns();
        if (switchedLayout && _activeTab is (MainTab.Routes or MainTab.Profile or MainTab.Settings))
            RenderActiveTabPreservingScroll();
        else if (compactHeightChanged && _activeTab == MainTab.Home)
            RenderActiveTabPreservingScroll();
    }

    private void SetMapImmersive(bool enabled)
    {
        if (enabled && _activeTab != MainTab.Home)
            enabled = false;
        if (_mapImmersive == enabled)
            return;

        if (enabled)
        {
            _windowStateBeforeMapImmersive = WindowState == Avalonia.Controls.WindowState.Maximized
                ? Avalonia.Controls.WindowState.Maximized
                : Avalonia.Controls.WindowState.Normal;
        }

        _mapImmersive = enabled;
        if (_routeGlobe is not null)
            _routeGlobe.ImmersiveMode = enabled;

        if (enabled)
            WindowState = Avalonia.Controls.WindowState.FullScreen;
        else if (WindowState == Avalonia.Controls.WindowState.FullScreen)
            WindowState = _windowStateBeforeMapImmersive;

        WorkspaceHeader.IsVisible = UseNativeDesktopShell && !enabled;
        if (WorkspaceColumn.RowDefinitions.Count > 0) WorkspaceColumn.RowDefinitions[0].Height = UseNativeDesktopShell ? (enabled ? new GridLength(0) : GridLength.Auto) : new GridLength(0);
        UpdateResponsiveLayout();
        UpdatePageHostWidth();
        UpdateHomeColumns();
    }

    private void UpdatePageHostWidth()
    {
        if (!_disableNativeMapInitialization)
        {
            PageHost.MaxWidth = double.PositiveInfinity;
            PageHost.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            PageHost.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
            PageHost.Margin = new Thickness(0);
            PageHost.Width = double.NaN;
            return;
        }

        if (_mapImmersive)
        {
            PageHost.MaxWidth = double.PositiveInfinity;
            PageHost.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            PageHost.Margin = new Thickness(0);
            var immersiveWidth = PageScroll.Bounds.Width;
            if (double.IsFinite(immersiveWidth) && immersiveWidth > 0)
                PageHost.Width = immersiveWidth;
            return;
        }

        PageHost.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        PageHost.MaxWidth = _activeTab == MainTab.Home ? 1920 : 1360;
        if (_activeTab == MainTab.Home)
            PageHost.Margin = new Thickness(0);
        else
            PageHost.Margin = _compactLayout
                ? new Thickness(20, 24)
                : _mediumLayout ? new Thickness(32, 28) : new Thickness(64, 32);
        var availableWidth = PageScroll.Bounds.Width - PageHost.Margin.Left - PageHost.Margin.Right;
        if (!double.IsFinite(availableWidth) || availableWidth <= 0)
            return;

        if (double.IsNaN(PageHost.Width) || Math.Abs(PageHost.Width - availableWidth) > 1)
            PageHost.Width = availableWidth;
    }

    private void ChangeInterfaceStyle(string style)
    {
        DeyttTheme.IsMaterial = style == "material";
        if (DeyttTheme.IsMaterial && _themePreference == "legacy")
            _themePreference = "dark";
        ApplyVisualPreferences();
        SavePreferences();
        if (_activeSetupView is null)
            RenderActiveTabPreservingScroll();
    }

    private void ApplyVisualPreferences()
    {
        var dark = _themePreference switch
        {
            "light" => false,
            "dark" or "legacy" => true,
            _ => _systemDarkTheme,
        };
        DeyttTheme.SetDark(dark, _themePreference == "legacy");
        DeyttTheme.ReduceMotion = _reduceMotion;
        RequestedThemeVariant = dark
            ? Avalonia.Styling.ThemeVariant.Dark
            : Avalonia.Styling.ThemeVariant.Light;
        if (Application.Current is { } application)
        {
            application.Resources["AppBrandBrush"] = DeyttTheme.Brush(DeyttTheme.DialogAccent);
            application.Resources["AppTextBrush"] = DeyttTheme.Brush(DeyttTheme.Text);
            application.Resources["AppFocusBrush"] = DeyttTheme.Brush(DeyttTheme.Blue);
        }
        Background = DeyttTheme.Brush(DeyttTheme.Background);
        ShellGrid.Background = DeyttTheme.Brush(DeyttTheme.Background);
        WorkspaceHeader.IsVisible = UseNativeDesktopShell;
        WorkspaceHeader.Background = DeyttTheme.Brush(DeyttTheme.Header);
        WorkspaceHeader.BorderBrush = Brushes.Transparent;
        WorkspaceHeader.BorderThickness = new Thickness(0);
        WorkspaceBrand.Foreground = DeyttTheme.Brush(DeyttTheme.Text);
        NavDockBorder.Background = DeyttTheme.Brush(DeyttTheme.Surface);
        NavDockBorder.BorderBrush = DeyttTheme.Brush(DeyttTheme.Line);
        if (_routeGlobe is { } globe)
            globe.MaterialTheme = DeyttTheme.IsMaterial;

        ThemeToggleButton.Content = new NavigationIcon(
            dark ? NavigationIconKind.ThemeLight : NavigationIconKind.ThemeDark, selected: false);
        MinimizeWindowButton.Content = new NavigationIcon(NavigationIconKind.WindowMinimize, selected: false);
        CloseWindowButton.Content = new NavigationIcon(NavigationIconKind.WindowClose, selected: false);
        ThemeToggleButton.IsVisible = false;
        foreach (var control in new[] { MinimizeWindowButton, MaximizeWindowButton, CloseWindowButton })
        {
            control.Background = DeyttTheme.Brush(DeyttTheme.IsMaterial
                ? DeyttTheme.Surface2
                : Color.FromArgb(18, 255, 255, 255));
            control.BorderBrush = DeyttTheme.Brush(DeyttTheme.IsMaterial
                ? DeyttTheme.Line
                : Color.FromArgb(36, 255, 255, 255));
            control.BorderThickness = new Thickness(1);
            control.CornerRadius = new CornerRadius(12);
            control.Foreground = DeyttTheme.Brush(DeyttTheme.Text);
        }
        CloseWindowButton.Foreground = DeyttTheme.Brush(DeyttTheme.Muted);
        TopHomeNav.InvalidateVisual();
        TopRoutesNav.InvalidateVisual();
        TopProfileNav.InvalidateVisual();
        TopSettingsNav.InvalidateVisual();
    }

    private static bool IsSystemDarkTheme()
    {
        if (!OperatingSystem.IsWindows())
            return Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant != Avalonia.Platform.PlatformThemeVariant.Light;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("AppsUseLightTheme", 0) ?? 0) == 0;
        }
        catch (Exception error) when (error is System.Security.SecurityException or IOException)
        {
            return true;
        }
    }

    private void AttachSystemThemeWatcher()
    {
        if (_systemThemeWatcherAttached)
            return;

        _systemDarkTheme = IsSystemDarkTheme();
        _systemThemeTimer.Tick += OnSystemThemeTimerTick;
        _systemThemeTimer.Start();
        _systemThemeWatcherAttached = true;
    }

    private void DetachSystemThemeWatcher()
    {
        if (!_systemThemeWatcherAttached)
            return;

        _systemThemeTimer.Stop();
        _systemThemeTimer.Tick -= OnSystemThemeTimerTick;
        _systemThemeWatcherAttached = false;
    }

    private void OnSystemThemeTimerTick(object? sender, EventArgs e)
    {
        var dark = IsSystemDarkTheme();
        if (_systemDarkTheme == dark)
            return;

        _systemDarkTheme = dark;
        if (_themePreference != "system")
            return;

        ApplyVisualPreferences();
        RenderActiveTabPreservingScroll();
    }

    private void ToggleTheme()
    {
        _themePreference = DeyttTheme.IsDark ? "light" : "dark";
        ApplyVisualPreferences();
        SavePreferences();
        RenderActiveTabPreservingScroll();
    }

    private void UpdateTopNavigation()
    {
        SetNavigation(TopHomeNav, NavigationIconKind.Home, Copy("главная", "home"), _activeTab == MainTab.Home);
        SetNavigation(TopRoutesNav, NavigationIconKind.Routes, Copy("маршруты", "routes"), _activeTab == MainTab.Routes);
        SetNavigation(TopProfileNav, NavigationIconKind.Profile, Copy("профиль", "profile"), _activeTab is MainTab.Profile or MainTab.Support);
        SetNavigation(TopSettingsNav, NavigationIconKind.Settings, Copy("настройки", "settings"), _activeTab == MainTab.Settings);
    }

}
