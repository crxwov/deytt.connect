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
    private Control BuildSettingsPage()
    {
        var page = NewPage(Copy("ПОД ВАС", "MAKE IT YOURS"), Copy("Настройки", "Settings"));
        page.Spacing = 12;

        var appearance = new StackPanel { Spacing = 8 };
        appearance.Children.Add(DeyttTheme.RawTextBlock(Copy("тема", "theme"), 14,
            DeyttTheme.Muted, FontWeight.SemiBold));
        appearance.Children.Add(BuildThemeSelector());
        appearance.Children.Add(SettingsEntry("Aa", Copy("Язык", "Language"),
            _language == "ru" ? "Русский" : "English", "›", () => _ = ShowLanguagePickerAsync()));
        var chromeRestart = _windowChromePreference != (_useSystemWindowChrome ? "system" : "deytt");
        appearance.Children.Add(ToggleEntry(Copy("Системные кнопки окна", "System window buttons"),
            chromeRestart ? Copy("Применится после перезапуска", "Applies after restart") :
                Copy("Использовать системную рамку окна", "Use the native window frame"),
            _windowChromePreference == "system", value =>
            {
                _windowChromePreference = value ? "system" : "deytt";
                return Task.CompletedTask;
            }));
        appearance.Children.Add(ToggleEntry(Copy("Уменьшить движение", "Reduce motion"),
            Copy("Отключить перспективу и движение карты", "Turn off perspective and map motion"),
            _reduceMotion, value =>
            {
                _reduceMotion = value;
                DeyttTheme.ReduceMotion = value;
                return Task.CompletedTask;
            }));

        var connection = new StackPanel { Spacing = 4 };
        var splitStoreConfig = WindowsSplitTunnelStore.Load();
        var customCount = (splitStoreConfig.CustomDomains?.Count ?? 0) + (splitStoreConfig.CustomProcesses?.Count ?? 0);
        var activePreset = splitStoreConfig.Presets?.FirstOrDefault(p => string.Equals(p.Id, splitStoreConfig.ActivePresetId, StringComparison.OrdinalIgnoreCase));
        var presetPrefix = activePreset is not null ? $"{activePreset.Name} · " : string.Empty;
        string splitSubtitle;
        if (splitStoreConfig.IsVpnOnly)
        {
            splitSubtitle = customCount > 0
                ? Copy($"{presetPrefix}VPN только для списка · {customCount} правил", $"{presetPrefix}VPN only for list · {customCount} rules")
                : Copy($"{presetPrefix}VPN только для списка · список пуст", $"{presetPrefix}VPN only for list · empty list");
        }
        else
        {
            splitSubtitle = customCount > 0
                ? Copy($"{presetPrefix}Обход VPN для списка · {customCount} правил", $"{presetPrefix}Bypass VPN for list · {customCount} rules")
                : Copy($"{presetPrefix}Обход VPN для списка · базовые правила", $"{presetPrefix}Bypass VPN for list · base rules");
        }
        connection.Children.Add(SettingsEntry("↗", Copy("Раздельное туннелирование", "Split tunneling"),
            splitSubtitle, "›",
            ShowSplitTunnelingInfo));
        connection.Children.Add(SettingsEntry("↻", Copy("Проверка маршрута", "Route check"),
            $"HTTP {_probeMethod} · {Copy("быстрая проверка, загрузка 1 с", "fast check, 1 s download")}", "›",
            () => _ = ShowProbeMethodPickerAsync()));
        connection.Children.Add(SettingsEntry("↗", Copy("Служба VPN", "VPN service"),
            _vpnServiceAvailable
                ? Copy("Служба установлена · нажмите для проверки", "Service installed · click to repair")
                : Copy("Требуются права администратора", "Administrator approval required"), "›",
            () => _ = InstallVpnServiceAsync()));

        var privacy = new StackPanel { Spacing = 4 };
        privacy.Children.Add(ToggleEntry(Copy("Показывать мой регион", "Show my region"),
            Copy("примерное местоположение по IP · не GPS", "Approximate location by IP · not GPS"),
            _mapRegionEnabled, UpdateMapRegionEnabledAsync));

        var subscription = new StackPanel { Spacing = 4 };
        var accountDetail = _sessionToken is null
            ? Copy("Подписка и устройства", "Subscription and devices")
            : string.IsNullOrWhiteSpace(_account?.Username)
                ? Copy("Аккаунт подключён", "Account connected")
                : $"@{_account!.Username}";
        subscription.Children.Add(SettingsEntry("✓", _sessionToken is null
                ? Copy("Войти через Telegram", "Sign in through Telegram")
                : Copy("Telegram подключён", "Telegram connected"), accountDetail, "›", () =>
            {
                if (_sessionToken is null)
                    ShowSignInDialog();
                else
                    ShowTab(MainTab.Profile);
            }, preserveCase: true));
        subscription.Children.Add(SettingsEntry("↓", Copy("Импорт подписки", "Import subscription"),
            Copy("Вставить ссылку или подключить аккаунт", "Paste a link or connect an account"), "›",
            () => _ = ShowSetupWindowAsync()));
        subscription.Children.Add(SettingsEntry("↗", Copy("Ссылки подписки", "Subscription links"),
            WindowsImportLinkProtocol.IsRegistered()
                ? Copy("Открывать ссылки deytt в приложении", "Open deytt links in this app")
                : Copy("Назначить приложению ссылки deytt", "Use this app for deytt links"),
            WindowsImportLinkProtocol.IsRegistered() ? Copy("включено", "enabled") : Copy("включить", "enable"),
            ToggleImportLinkProtocol));
        subscription.Children.Add(SettingsEntry("↗", Copy("Бот deytt", "deytt bot"),
            Copy("Другие действия в Telegram", "More actions in Telegram"), "›", () => OpenExternal("https://t.me/deyttbot")));

        page.Children.Add(SettingsAccordion(Copy("оформление", "appearance"), appearance,
            _settingsAppearanceExpanded, () => _settingsAppearanceExpanded = !_settingsAppearanceExpanded));
        page.Children.Add(SettingsAccordion(Copy("подключение", "connection"), connection,
            _settingsConnectionExpanded, () => _settingsConnectionExpanded = !_settingsConnectionExpanded));
        page.Children.Add(SettingsAccordion(Copy("приватность", "privacy"), privacy,
            _settingsPrivacyExpanded, () => _settingsPrivacyExpanded = !_settingsPrivacyExpanded));
        page.Children.Add(SettingsAccordion(Copy("подписка", "subscription"), subscription,
            _settingsSubscriptionExpanded, () => _settingsSubscriptionExpanded = !_settingsSubscriptionExpanded));
        page.Children.Add(SettingsEntry("↻", Copy("Проверить обновления", "Check for updates"),
            Copy("Текущая версия приложения", "Current app version"), "›", () => _ = ShowUpdateDialogAsync()));
        if (_preferencesIssue is not null)
            page.Children.Add(DeyttTheme.TextBlock(_preferencesIssue, 12, DeyttTheme.Coral));
        return page;
    }

    private Control BuildThemeSelector()
    {
        var options = new (string Value, string Label)[]
        {
            ("light", Copy("светлая", "light")), ("dark", Copy("тёмная", "dark")),
            ("system", Copy("система", "system")),
        };
        var selector = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 6 };
        for (var index = 0; index < options.Length; index++)
        {
            var option = options[index];
            var selected = _themePreference == option.Value;
            var label = DeyttTheme.TextBlock(option.Label, 14,
                selected ? DeyttTheme.Text : DeyttTheme.Muted,
                selected ? FontWeight.SemiBold : FontWeight.Medium, wrap: false);
            var iconKind = option.Value switch
            {
                "light" => NavigationIconKind.ThemeLight,
                "dark" => NavigationIconKind.ThemeDark,
                _ => NavigationIconKind.ThemeSystem,
            };
            var content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 7,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Children = { new NavigationIcon(iconKind, selected), label },
            };
            AutomationProperties.SetName(content, option.Label);
            var button = DeyttTheme.Action(content, () =>
            {
                _themePreference = option.Value;
                ApplyVisualPreferences();
                SavePreferences();
                RenderActiveTabPreservingScroll();
            });
            AutomationProperties.SetName(button, option.Label);
            button.MinHeight = 48;
            button.CornerRadius = new CornerRadius(10);
            var surface = new Border
            {
                Background = DeyttTheme.Brush(selected ? DeyttTheme.Selected : DeyttTheme.Surface2),
                BorderBrush = DeyttTheme.Brush(selected ? DeyttTheme.SelectedLine : DeyttTheme.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Child = button,
            };
            Grid.SetColumn(surface, index);
            selector.Children.Add(surface);
        }
        return selector;
    }

    private Control SettingsAccordion(string title, Control body, bool expanded, Action toggle)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 58 };
        header.Children.Add(DeyttTheme.TextBlock(title, 18, DeyttTheme.Text, FontWeight.SemiBold));
        var arrow = DeyttTheme.TextBlock(expanded ? "⌄" : "›", 20, DeyttTheme.Muted,
            FontWeight.SemiBold, wrap: false);
        Grid.SetColumn(arrow, 1);
        header.Children.Add(arrow);
        var button = DeyttTheme.Action(header, () => { toggle(); RenderActiveTabPreservingScroll(); });
        button.Padding = new Thickness(12, 4);
        button.CornerRadius = new CornerRadius(12);
        button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        var stack = new StackPanel { Spacing = expanded ? 8 : 0 };
        stack.Children.Add(button);
        if (expanded)
            stack.Children.Add(body);
        return new Border
        {
            Background = DeyttTheme.Brush(DeyttTheme.Surface),
            BorderBrush = DeyttTheme.Brush(DeyttTheme.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 8),
            Child = stack,
        };
    }

    private Control SettingsEntry(string glyph, string title, string subtitle, string trailing,
        Action onClick, bool emphasis = false, bool preserveCase = false)
    {
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 72 };
        var icon = DeyttTheme.TextBlock(glyph, 20, emphasis ? DeyttTheme.Blue : DeyttTheme.Muted,
            FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false);
        icon.Width = 32;
        icon.TextAlignment = TextAlignment.Center;
        content.Children.Add(icon);
        var labels = new StackPanel { Spacing = 3, Margin = new Thickness(16, 0, 8, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var titleText = preserveCase ? DeyttTheme.RawTextBlock(title, 17, DeyttTheme.Text, FontWeight.SemiBold)
            : DeyttTheme.TextBlock(title, 17, DeyttTheme.Text, FontWeight.SemiBold);
        var subtitleText = preserveCase ? DeyttTheme.RawTextBlock(subtitle, 13, DeyttTheme.Muted)
            : DeyttTheme.TextBlock(subtitle, 13, DeyttTheme.Muted);
        labels.Children.Add(titleText);
        labels.Children.Add(subtitleText);
        Grid.SetColumn(labels, 1);
        content.Children.Add(labels);
        var arrow = DeyttTheme.TextBlock(trailing, 13, emphasis ? DeyttTheme.Sky : DeyttTheme.Muted,
            FontWeight.SemiBold, wrap: false);
        arrow.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Grid.SetColumn(arrow, 2);
        content.Children.Add(arrow);
        var button = DeyttTheme.Action(content, onClick);
        button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        button.Padding = new Thickness(5, 5);
        button.CornerRadius = new CornerRadius(12);
        var row = new Border
        {
            Background = DeyttTheme.Brush(Colors.Transparent),
            BorderBrush = DeyttTheme.Brush(DeyttTheme.Line),
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(0),
            Child = button,
        };
        button.PointerEntered += (_, _) => row.Background = DeyttTheme.Brush(DeyttTheme.Surface2);
        button.PointerExited += (_, _) => row.Background = DeyttTheme.Brush(Colors.Transparent);
        button.GotFocus += (_, _) => row.BringIntoView();
        return row;
    }

    private Control ToggleEntry(string title, string subtitle, bool value, Func<bool, Task> update)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 60 };
        var labels = new StackPanel { Spacing = 3, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        labels.Children.Add(DeyttTheme.TextBlock(title, 16, DeyttTheme.Text, FontWeight.SemiBold));
        labels.Children.Add(DeyttTheme.TextBlock(subtitle, 11, DeyttTheme.Muted));
        grid.Children.Add(labels);
        var knob = new Grid
        {
            Width = 52,
            Height = 28,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        knob.Children.Add(new Ellipse
        {
            Width = 22,
            Height = 22,
            Fill = DeyttTheme.Brush(value ? DeyttTheme.Mint : DeyttTheme.Text),
            HorizontalAlignment = value ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(3),
        });
        var toggle = new Border
        {
            Child = knob,
            Width = 52,
            Height = 28,
            Background = DeyttTheme.Brush(value ? DeyttTheme.MintSurface : DeyttTheme.Surface2),
            BorderBrush = DeyttTheme.Brush(value ? DeyttTheme.Mint : DeyttTheme.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            ClipToBounds = true,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 4, 0),
        };
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        var button = DeyttTheme.Action(grid, () => _ = ApplyToggleAsync(!value, update));
        button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        button.Padding = new Thickness(5, 6);
        AutomationProperties.SetName(button, $"{title}: {(value ? Copy("включено", "on") : Copy("выключено", "off"))}");
        return new Border
        {
            BorderBrush = DeyttTheme.Brush(DeyttTheme.Line),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = button,
        };
    }

    private async Task ApplyToggleAsync(bool value, Func<bool, Task> update)
    {
        await update(value);
        ApplyVisualPreferences();
        SavePreferences();
        ShowTab(MainTab.Settings);
    }

    private async Task UpdateMapRegionEnabledAsync(bool enabled)
    {
        if (enabled && !_mapRegionConsentGranted)
        {
            var accepted = await ConfirmMapRegionConsentAsync();
            _mapRegionConsentAsked = true;
            if (!accepted)
            {
                SavePreferences();
                UpdateHomeGlobePresentation();
                return;
            }
            _mapRegionConsentGranted = true;
        }

        _mapRegionEnabled = enabled;
        _mapLocationIssue = null;
        SavePreferences();
        if (!enabled)
        {
            CancelMapLocationLookup();
            _mapOriginLocation = null;
            _mapEgressLocation = null;
            _mapOriginLookupAttempted = false;
            _mapEgressLookupAttempted = false;
            _mapLocationStateInitialized = false;
            UpdateHomeGlobePresentation();
            return;
        }

        _mapOriginLookupAttempted = false;
        _mapEgressLookupAttempted = false;
        _mapLocationStateInitialized = true;
        StartMapLocationLookup(IsVpnDisplayConnected());
        UpdateHomeGlobePresentation();
    }

    private async Task ShowInitialMapConsentIfNeededAsync()
    {
        if (_mapRegionConsentAsked)
            return;

        var accepted = await ConfirmMapRegionConsentAsync();
        _mapRegionConsentAsked = true;
        _mapRegionConsentGranted = accepted;
        _mapRegionEnabled = accepted;
        _mapLocationStateInitialized = false;
        SavePreferences();
        ShowTab(_activeTab);
        if (accepted)
            _ = RefreshVpnStatusAsync();
    }

    private Task<bool> ConfirmMapRegionConsentAsync() => ConfirmDialogAsync(
        Copy("Показывать ваш примерный регион?", "Show your approximate region?"),
        Copy("Точка определяется по публичному IP через ipinfo.io — это не GPS и на выбор маршрута не влияет. Запрос видит внешний сервис; приложение не сохраняет адрес или координаты, а держит точку только в памяти до закрытия.",
            "The point is estimated from your public IP through ipinfo.io — this is not GPS and does not affect route selection. An external service receives the request; the app does not save your address or coordinates and keeps the point only in memory until you close it."),
        Copy("Показывать на карте", "Show on map"),
        Copy("не сейчас", "not now"));

    private StackPanel NewPage(string kicker, string title)
    {
        var page = new StackPanel { Spacing = 0 };
        page.Children.Add(DeyttTheme.TextBlock(title, _compactLayout ? 32 : _mediumLayout ? 44 : 56,
            DeyttTheme.Text, FontWeight.Bold, DeyttTheme.Unbounded));
        page.Children.Add(DeyttTheme.Spacer(_compactLayout ? 18 : 28));
        return page;
    }

    private void AddSection(StackPanel page, string title)
    {
        page.Children.Add(DeyttTheme.Spacer(_compactLayout ? 17 : 24));
        page.Children.Add(DeyttTheme.SectionLabel(title));
        page.Children.Add(DeyttTheme.Spacer(_compactLayout ? 8 : 10));
    }

    private string RouteTitle() => _routes.FirstOrDefault(route => route.Id == _selectedRoute) is { } route
        ? route.CountryCode == "AUTO"
            ? Copy("Автоподбор", "Auto-select")
            : $"{route.Flag} {RouteCountryName(route)} · {route.ProfileName ?? route.ProtocolName}"
        : Copy("Автоподбор", "Auto-select");

    private string RouteTitleForTag(string? tag) =>
        _routes.FirstOrDefault(route => route.Tag == tag) is { } route
            ? route.CountryCode == "AUTO"
                ? Copy("Автоподбор", "Auto-select")
                : $"{route.Flag} {RouteCountryName(route)} · {route.ProfileName ?? route.ProtocolName}"
            : RouteTitle();

    private string? GetAwgConfig(WindowsRoute route) =>
        IsAwgProtocol(route.Protocol) && route.ProfileId is { } profileId
            ? _keysSnapshot?.AwgProfiles.FirstOrDefault(profile => profile.RouteId == profileId)?.Config
            : null;

    private static bool IsAwgProtocol(string? protocol) => protocol is "AWG15" or "AWG31";

    private static string AwgProtocolTitle(string? protocol) => protocol switch
    {
        "AWG15" => "amneziawg 1.5",
        "AWG31" => "amneziawg 3.1",
        _ => "amneziawg",
    };

    private string RouteCountryName(WindowsRoute route) => route.CountryCode switch
    {
        "PL" => Copy("Польша", "Poland"),
        "NL" => Copy("Нидерланды", "Netherlands"),
        "RU" => Copy("Россия", "Russia"),
        "DE" => Copy("Германия", "Germany"),
        "FI" => Copy("Финляндия", "Finland"),
        "IT" => Copy("италия", "italy"),
        "US" => Copy("США", "USA"),
        "CA" => Copy("Канада", "Canada"),
        "EU" => Copy("Европа", "Europe"),
        "AWG_UNKNOWN" => Copy("Другие регионы", "Other regions"),
        "RU-DE" => Copy("lte белые списки", "lte allowlist"),
        _ => WindowsRouteCatalog.FormatCountryName(route, english: _language == "en"),
    };

}
