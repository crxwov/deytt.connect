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
    private Control BuildProfilePage()
    {
        var page = NewPage(Copy("ВАШ АККАУНТ", "YOUR ACCOUNT"), Copy("Профиль", "Profile"));
        var signedIn = _sessionToken is not null;
        var account = _account;
        var loading = signedIn && (_profileRefreshInProgress ||
            (_keysSnapshot is null && _profileLoadIssue is null));
        var accountError = signedIn && !loading &&
            (account is null || (_keysSnapshot is null && _profileLoadIssue is not null));
        var wideProfile = DeyttTheme.IsMaterial && !_mediumLayout;
        var columns = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(wideProfile ? "1.25*,*" : "*"),
            RowDefinitions = new RowDefinitions(wideProfile ? "Auto" : "Auto,Auto"),
            ColumnSpacing = wideProfile ? 16 : 0,
        };
        var accountColumn = new StackPanel
        {
            Spacing = 0,
            Margin = new Thickness(0),
        };
        var managementColumn = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(0, wideProfile ? 0 : 16, 0, 0),
        };

        accountColumn.Children.Add(BuildProfileIdentityCard(account, signedIn, loading));
        accountColumn.Children.Add(DeyttTheme.Spacer(14));
        var planPaymentEntry = DeyttTheme.PrimaryButton(Copy("тарифы и оплата", "plans and payment"),
            () => _ = ShowPlanPickerAsync());
        planPaymentEntry.Width = _compactLayout ? double.NaN : 240;
        planPaymentEntry.HorizontalAlignment = _compactLayout
            ? Avalonia.Layout.HorizontalAlignment.Stretch
            : Avalonia.Layout.HorizontalAlignment.Right;
        var subscription = account?.Subscription;
        var subscriptionStatus = !signedIn
            ? Copy("не подключена", "not connected")
            : loading
                ? Copy("загрузка…", "loading…")
                : accountError
                    ? Copy("не удалось обновить", "refresh failed")
                    : subscription is null
                        ? Copy("нет данных", "unavailable")
                        : subscription.Active
                            ? Copy("активна", "active")
                            : Copy("неактивна", "inactive");
        var subscriptionCard = new StackPanel { Spacing = 16 };
        var subscriptionHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        subscriptionHeader.Children.Add(DeyttTheme.TextBlock(Copy("подписка", "subscription"),
            18, DeyttTheme.Text, FontWeight.SemiBold));
        var subscriptionStatusColor = accountError ? DeyttTheme.Coral :
            subscription?.Active == true ? DeyttTheme.Mint : DeyttTheme.Muted;
        var subscriptionStatusText = DeyttTheme.TextBlock(subscriptionStatus, 13,
            subscriptionStatusColor, FontWeight.SemiBold, wrap: false);
        subscriptionStatusText.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        Grid.SetColumn(subscriptionStatusText, 1);
        subscriptionHeader.Children.Add(subscriptionStatusText);
        subscriptionCard.Children.Add(subscriptionHeader);
        if (!string.IsNullOrWhiteSpace(subscription?.TariffName))
            subscriptionCard.Children.Add(DeyttTheme.RawTextBlock(NormalizeTariffDisplayName(subscription.TariffName), 16,
                DeyttTheme.Muted, FontWeight.Medium));
        if (subscription is { Active: true } activeSubscription && !loading && !accountError)
        {
            var metrics = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions(_compactLayout ? "*" : "*,*,*"),
                RowDefinitions = _compactLayout ? new RowDefinitions("Auto,Auto,Auto") : new RowDefinitions("Auto"),
                ColumnSpacing = 16,
                RowSpacing = 14,
            };
            DateTimeOffset? expiryInstant = !activeSubscription.UnlimitedTime &&
                DateTimeOffset.TryParse(activeSubscription.ExpiresAt, out var parsedExpiry)
                    ? parsedExpiry : null;
            var expiryNeedsHighlight = SubscriptionExpiryNeedsHighlight(expiryInstant, DateTimeOffset.Now);
            var expiryValue = activeSubscription.UnlimitedTime
                ? Copy("без ограничения", "unlimited")
                : expiryInstant is DateTimeOffset expiry
                    ? expiry.ToLocalTime().ToString("d MMM yyyy", UiCulture)
                    : "—";
            var deviceLimitReached = SubscriptionDeviceLimitReached(
                activeSubscription.DevicesUsed, activeSubscription.DeviceLimit);
            var deviceValue = activeSubscription.DeviceLimit is int limit
                ? activeSubscription.DevicesUsed is int used
                    ? $"{used.ToString(UiCulture)} {Copy("из", "of")} {limit.ToString(UiCulture)}"
                    : $"— {Copy("из", "of")} {limit.ToString(UiCulture)}"
                : activeSubscription.DevicesUsed is int usedOnly
                    ? usedOnly.ToString(UiCulture)
                    : "—";
            var trafficUsed = Math.Max(0, activeSubscription.TrafficUsedBytes ?? 0);
            var trafficValue = activeSubscription.TrafficLimitBytes is > 0 and long trafficLimit
                ? $"{Copy("использовано", "used")} {FormatBytes(trafficUsed)} {Copy("из", "of")} {FormatBytes(trafficLimit)}"
                : activeSubscription.TrafficUsedBytes is not null
                    ? $"{Copy("использовано", "used")} {FormatBytes(trafficUsed)}"
                    : "—";
            var metricsData = new[]
            {
                (Copy("срок", "term"), expiryValue,
                    activeSubscription.UnlimitedTime ? "" : expiryNeedsHighlight
                        ? Copy("скоро истекает", "expires soon")
                        : expiryInstant is null ? "" : Copy("действует до", "valid until"),
                    expiryNeedsHighlight ? DeyttTheme.Coral : DeyttTheme.Text),
                (Copy("устройства", "devices"), deviceValue,
                    deviceLimitReached
                        ? Copy("лимит устройств достигнут", "device limit reached")
                        : activeSubscription.DeviceLimit is null && activeSubscription.DevicesUsed is not null
                            ? Copy("лимит не указан", "limit not provided") : "",
                    deviceLimitReached ? DeyttTheme.Coral : DeyttTheme.Text),
                (Copy("трафик", "traffic"), trafficValue,
                    activeSubscription.TrafficLimitBytes is > 0
                        ? "" : Copy("без лимита", "no limit"), DeyttTheme.Text),
            };
            for (var index = 0; index < metricsData.Length; index++)
            {
                var (label, value, detail, valueColor) = metricsData[index];
                var metric = new StackPanel { Spacing = 4 };
                metric.Children.Add(DeyttTheme.TextBlock(label, 13, DeyttTheme.Muted));
                metric.Children.Add(DeyttTheme.TextBlock(value, 18, valueColor, FontWeight.SemiBold));
                if (detail.Length > 0)
                    metric.Children.Add(DeyttTheme.TextBlock(detail, 13,
                        valueColor == DeyttTheme.Text ? DeyttTheme.Muted : valueColor,
                        valueColor == DeyttTheme.Text ? null : FontWeight.SemiBold));
                if (_compactLayout)
                    Grid.SetRow(metric, index);
                else
                    Grid.SetColumn(metric, index);
                metrics.Children.Add(metric);
            }
            subscriptionCard.Children.Add(metrics);
        }
        else
        {
            var unavailableDetail = !signedIn
                ? Copy("войдите, чтобы увидеть тариф и срок действия", "sign in to see your plan and expiry")
                : loading
                    ? Copy("проверяем тариф и доступ…", "checking your plan and access…")
                    : _profileLoadIssue ?? Copy("данные подписки недоступны", "subscription details unavailable");
            subscriptionCard.Children.Add(DeyttTheme.TextBlock(unavailableDetail, 13, DeyttTheme.Muted));
        }
        subscriptionCard.Children.Add(DeyttTheme.Spacer(4));
        subscriptionCard.Children.Add(planPaymentEntry);
        if (signedIn && !loading && (accountError || subscription is null))
        {
            var retry = DeyttTheme.Action(
                DeyttTheme.TextBlock(Copy("Повторить загрузку", "Retry loading"), 13,
                    DeyttTheme.Coral, FontWeight.SemiBold),
                () => _ = RefreshSignedInAccountAsync());
            retry.Margin = new Thickness(0, 10, 0, 0);
            retry.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            subscriptionCard.Children.Add(retry);
        }
        else if (signedIn && !loading && _profileLoadIssue is not null)
        {
            subscriptionCard.Children.Add(DeyttTheme.TextBlock(_profileLoadIssue, 12, DeyttTheme.Amber));
        }
        accountColumn.Children.Add(DeyttTheme.Card(subscriptionCard,
            DeyttTheme.Surface, DeyttTheme.Line, 22, new Thickness(18)));
        if (_paymentFlow.PendingPaymentId is not null)
        {
            accountColumn.Children.Add(DeyttTheme.Spacer(6));
            accountColumn.Children.Add(SettingsEntry(NavigationIconKind.Profile, "↻", Copy("Проверить платёж", "Check payment"),
                Copy("Счёт ожидает подтверждения", "Payment is awaiting confirmation"),
                Copy("проверить", "check"), () => _ = CheckPaymentStatusAsync()));
        }
        if (!string.IsNullOrWhiteSpace(_profileActionStatus))
        {
            accountColumn.Children.Add(DeyttTheme.Spacer(8));
            var actionStatus = new StackPanel { Spacing = 8 };
            actionStatus.Children.Add(DeyttTheme.TextBlock(_profileActionStatus, 12, DeyttTheme.Muted));
            if (_profileActionRetry is { } retry)
            {
                var retryButton = DeyttTheme.Action(
                    DeyttTheme.TextBlock(
                        _paymentFlow.RetryUsesConfirmedQuote
                            ? Copy("Повторить создание счёта", "Retry checkout")
                            : Copy("Повторить расчёт", "Retry quote"), 13,
                        DeyttTheme.Sky, FontWeight.SemiBold),
                    () => _ = retry());
                retryButton.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
                actionStatus.Children.Add(retryButton);
            }
            accountColumn.Children.Add(DeyttTheme.Card(actionStatus,
                DeyttTheme.Surface2, DeyttTheme.Line, 14, new Thickness(13, 10)));
        }

        managementColumn.Children.Add(BuildProfileDisclosure(NavigationIconKind.Devices,
            Copy("Устройства и сессии", "Devices and sessions"),
            Copy("Подключения и управление доступом", "Connections and access"),
            _profileDevicesExpanded,
            () => { _profileDevicesExpanded = !_profileDevicesExpanded; RenderActiveTabPreservingScroll(); },
            _profileDevicesExpanded ? BuildProfileDevicesContent(signedIn, loading, accountError) : null));
        managementColumn.Children.Add(BuildProfileDisclosure(NavigationIconKind.Help,
            Copy("Помощь и документы", "Help and documents"),
            Copy("Поддержка, условия и конфиденциальность", "Support, terms and privacy"),
            _profileHelpExpanded,
            () => { _profileHelpExpanded = !_profileHelpExpanded; RenderActiveTabPreservingScroll(); },
            _profileHelpExpanded ? SettingsEntry(NavigationIconKind.Help, "?", Copy("Центр помощи", "Help center"),
                Copy("Поддержка, условия использования и политика конфиденциальности",
                    "Support, terms of use, and privacy policy"), "›",
                () => _ = ShowHelpAndDocumentsAsync()) : null));

        columns.Children.Add(accountColumn);
        if (wideProfile)
            Grid.SetColumn(managementColumn, 1);
        else
            Grid.SetRow(managementColumn, 1);
        columns.Children.Add(managementColumn);
        page.Children.Add(columns);
        return page;
    }

    private Control BuildProfileIdentityCard(TelegramAccount? account, bool signedIn, bool loading)
    {
        var avatar = new Border
        {
            Width = 56,
            Height = 56,
            Background = DeyttTheme.Brush(DeyttTheme.Surface2),
            CornerRadius = new CornerRadius(28),
            ClipToBounds = true,
        };
        if (_telegramAvatarBitmap is { } bitmap)
        {
            var image = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
            _profileAvatarImage = image;
            avatar.Child = image;
        }
        else
        {
            avatar.Child = new Grid
            {
                Children = { new NavigationIcon(NavigationIconKind.Profile, selected: false) },
            };
        }
        var labels = new StackPanel { Spacing = 3, Margin = new Thickness(14, 0, 6, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        labels.Children.Add(DeyttTheme.RawTextBlock(AccountDisplayName(account, signedIn),
            DeyttTheme.IsMaterial ? 21 : 22,
            DeyttTheme.Text, FontWeight.SemiBold));
        var subtitle = !signedIn
            ? Copy("Войти в аккаунт", "Sign in to your account")
            : loading
                ? Copy("Загружаем профиль…", "Loading profile…")
                : account is null
                    ? Copy("Не удалось обновить профиль", "Could not refresh profile")
                    : string.IsNullOrWhiteSpace(account.Username)
                        ? Copy("Telegram подключён", "Telegram connected")
                        : $"@{account.Username}";
        labels.Children.Add(DeyttTheme.RawTextBlock(subtitle,
            DeyttTheme.IsMaterial ? 14 : 16, DeyttTheme.Muted));
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 60 };
        row.Children.Add(avatar);
        Grid.SetColumn(labels, 1);
        row.Children.Add(labels);
        var arrow = DeyttTheme.TextBlock("›", 22, DeyttTheme.Muted, wrap: false);
        arrow.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Grid.SetColumn(arrow, 2);
        row.Children.Add(arrow);
        var content = new StackPanel { Spacing = 7, Children = { row } };
        if (FormatAccountTenure(account) is { } tenure)
            content.Children.Add(DeyttTheme.TextBlock(tenure, 12, DeyttTheme.Muted));
        var action = DeyttTheme.Action(content, () =>
        {
            if (signedIn) ShowTelegramAccountMenu();
            else ShowSignInDialog();
        });
        action.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        action.Padding = new Thickness(16, 14);
        return DeyttTheme.Card(action, DeyttTheme.Surface, DeyttTheme.Line, 20, new Thickness(0));
    }

    private Control BuildProfileDisclosure(NavigationIconKind iconKind, string title, string subtitle, bool expanded,
        Action onToggle, Control? details)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12, MinHeight = 58 };
        var icon = new Border
        {
            Width = 36,
            Height = 36,
            Background = DeyttTheme.Brush(DeyttTheme.Surface2),
            CornerRadius = new CornerRadius(11),
            Child = new NavigationIcon(iconKind, selected: true),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        header.Children.Add(icon);
        var labels = new StackPanel { Spacing = 4,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        labels.Children.Add(DeyttTheme.TextBlock(title, 16, DeyttTheme.Text, FontWeight.SemiBold));
        labels.Children.Add(DeyttTheme.TextBlock(subtitle,
            DeyttTheme.IsMaterial ? 12 : 11, DeyttTheme.Muted));
        Grid.SetColumn(labels, 1);
        header.Children.Add(labels);
        var indicator = DeyttTheme.TextBlock(expanded ? "−" : "+", 20,
            DeyttTheme.Muted, FontWeight.Normal, wrap: false);
        indicator.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Grid.SetColumn(indicator, 2);
        header.Children.Add(indicator);
        var button = DeyttTheme.Action(header, onToggle);
        button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        button.Padding = new Thickness(2, 9);
        var group = new StackPanel { Spacing = 6, Children = { button } };
        if (expanded && details is not null)
            group.Children.Add(details);
        return DeyttTheme.Card(group, DeyttTheme.Surface, DeyttTheme.Line, 17,
            new Thickness(12, 8));
    }

    private Control BuildProfileDevicesContent(bool signedIn, bool loading, bool accountError)
    {
        var content = new StackPanel { Spacing = 6 };
        IReadOnlyList<TelegramHappDevice> devices = signedIn ? _keysSnapshot?.HappDevices ?? [] : [];
        var deviceSummary = !signedIn
            ? Copy("Подключите аккаунт, чтобы увидеть устройства.",
                "Connect your account to see devices.")
            : loading
                ? Copy("Загружаем список…", "Loading devices…")
                : accountError
                    ? Copy("Не удалось загрузить устройства. Повторите загрузку профиля.",
                        "Could not load devices. Retry the profile request.")
                    : $"{devices.Count} {Copy("устройств Happ", "Happ devices")} · " +
                      $"{_keysSnapshot?.AmneziaClients ?? 0} {Copy("клиентов AWG", "AWG clients")}";
        content.Children.Add(DeyttTheme.TextBlock(deviceSummary, 12, DeyttTheme.Muted));
        if (signedIn && !loading && !accountError && devices.Count == 0)
            content.Children.Add(DeyttTheme.TextBlock(Copy("Активных устройств Happ пока нет.",
                "There are no active Happ devices."), 13, DeyttTheme.Muted));
        if (signedIn && !loading && !accountError)
        {
            foreach (var device in devices)
            {
                var deviceOs = !string.IsNullOrWhiteSpace(device.OsVersion) ? device.OsVersion : device.Os;
                var deviceName = string.Join(" · ", new[] { device.Model, deviceOs }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
                if (deviceName.Length == 0)
                    deviceName = Copy("Устройство Happ", "Happ device");
                var state = device.Blocked
                    ? Copy("обновления заблокированы", "updates blocked")
                    : Copy("доступ разрешён", "access allowed");
                content.Children.Add(SettingsEntry(NavigationIconKind.Devices, "H", deviceName,
                    $"{state} · {FormatLastSeen(device.LastSeen)}", Copy("подробнее", "details"),
                    () => ShowHappDeviceDetails(device), preserveCase: true));
            }
        }
        content.Children.Add(SettingsEntry(NavigationIconKind.Devices, "+", Copy("Обновить список", "Refresh list"),
            Copy("Заново загрузить устройства и доступ", "Reload devices and access"), "↻", () =>
            {
                if (signedIn) _ = RefreshSignedInAccountAsync();
                else ShowSignInDialog();
            }));
        content.Children.Add(SettingsEntry(NavigationIconKind.Devices, "↻", Copy("Сбросить ключи", "Reset keys"),
            Copy("Отозвать текущие ключи выбранного типа", "Revoke current keys by type"),
            Copy("управлять", "manage"), () => _ = ShowResetChoicesAsync()));
        return DeyttTheme.Card(content, DeyttTheme.Surface2, DeyttTheme.Line,
            19, new Thickness(15, 13));
    }

}
