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
using Avalonia.Platform;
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
    private async Task PresentCheckoutAsync(TelegramCheckout checkout)
    {
        var hasPendingId = _paymentFlow.PendingPaymentId is not null;
        _profileActionStatus = !hasPendingId
            ? Copy("Счёт создан. Откройте страницу оплаты, чтобы продолжить.",
                "Checkout is ready. Open the payment page to continue.")
            : Copy("Счёт создан. Статус можно проверить в профиле.",
                "Checkout is ready. You can check its status from Profile.");
        ShowTab(MainTab.Profile);

        var isWebCheckout = Uri.TryCreate(checkout.PaymentUrl, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps &&
            !uri.Host.Equals("t.me", StringComparison.OrdinalIgnoreCase) &&
            !uri.Host.EndsWith(".t.me", StringComparison.OrdinalIgnoreCase);

        if (isWebCheckout && OperatingSystem.IsWindows())
        {
            await ShowInAppPaymentAsync(checkout);
            return;
        }

        var nextStep = await ChooseOptionAsync(Copy("Счёт готов", "Checkout is ready"),
            Copy("Откройте защищённую страницу оплаты. Приложение не запрашивает данные карты.",
                "Open the secure payment page. The app never asks for card details."),
            [
                (Copy("Открыть оплату", "Open payment"), Copy("Перейти в браузер", "Continue in your browser"), "open"),
                .. (!hasPendingId
                    ? Array.Empty<(string Title, string Detail, string Value)>()
                    : new[] { (Copy("Проверить статус", "Check status"), Copy("Запросить подтверждение у сервера", "Ask the server for confirmation"), "check") }),
            ]);
        if (nextStep == "open")
            OpenExternal(checkout.PaymentUrl);
        else if (nextStep == "check")
            await CheckPaymentStatusAsync();
    }

    private async Task ShowInAppPaymentAsync(TelegramCheckout checkout)
    {
        var host = ModalOverlayHost;
        var hasPendingId = _paymentFlow.PendingPaymentId is not null;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkRequested = false;

        var wasGlobeVisible = _routeGlobe?.IsVisible ?? false;
        if (_routeGlobe is not null)
        {
            _routeGlobe.HostActive = false;
            _routeGlobe.IsVisible = false;
        }

        var backButton = new Button
        {
            Content = Copy("← назад", "← back"),
            MinHeight = 36,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(18),
        };
        DeyttTheme.StyleDialogButton(backButton);
        AutomationProperties.SetAutomationId(backButton, "InAppPaymentBackButton");

        var title = DeyttTheme.TextBlock(Copy("оплата подписки", "subscription payment"), 15, DeyttTheme.Text, FontWeight.SemiBold, wrap: false);
        title.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12,
            Margin = new Thickness(16, 12),
        };
        header.Children.Add(backButton);
        Grid.SetColumn(title, 1);
        header.Children.Add(title);

        if (hasPendingId)
        {
            var checkButton = new Button
            {
                Content = Copy("проверить оплату", "check status"),
                MinHeight = 36,
                Padding = new Thickness(14, 0),
                CornerRadius = new CornerRadius(18),
            };
            DeyttTheme.StyleDialogButton(checkButton, primary: true);
            AutomationProperties.SetAutomationId(checkButton, "InAppPaymentCheckButton");
            checkButton.Click += (_, _) =>
            {
                checkRequested = true;
                tcs.TrySetResult(true);
            };
            Grid.SetColumn(checkButton, 2);
            header.Children.Add(checkButton);
        }

        var headerBar = new Border
        {
            Background = DeyttTheme.Brush(DeyttTheme.Surface),
            BorderBrush = DeyttTheme.Brush(DeyttTheme.Line),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = header,
        };

        NativeWebView? paymentWebView = null;
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var userDataDir = System.IO.Path.Combine(localAppData, "DEYTT", "Connect", "PaymentWebView2");
            Directory.CreateDirectory(userDataDir);

            paymentWebView = new NativeWebView
            {
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            };
            paymentWebView.EnvironmentRequested += (_, args) =>
            {
                if (args is GtkWebViewEnvironmentRequestedEventArgs gtk)
                {
                    gtk.ExperimentalOffscreen = false;
                    gtk.EphemeralDataManager = true;
                }
                else if (args is WindowsWebView2EnvironmentRequestedEventArgs wv2)
                {
                    wv2.UserDataFolder = userDataDir;
                    wv2.ExperimentalOffscreen = false;
                }
            };
            paymentWebView.AdapterCreated += (_, args) =>
            {
                if (OperatingSystem.IsWindows() &&
                    args.TryGetPlatformHandle() is IWindowsWebView2PlatformHandle handle &&
                    handle.CoreWebView2 != IntPtr.Zero)
                {
                    var core = Microsoft.Web.WebView2.Core.CoreWebView2.CreateFromComICoreWebView2(handle.CoreWebView2);
                    core.Settings.AreHostObjectsAllowed = false;
                    core.Settings.AreDefaultContextMenusEnabled = false;
                    core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                    core.Settings.IsStatusBarEnabled = false;
                }
                if (paymentWebView is not null)
                    paymentWebView.Source = new Uri(checkout.PaymentUrl);
            };

            var overlay = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Background = DeyttTheme.Brush(DeyttTheme.Background),
            };
            overlay.Children.Add(headerBar);
            Grid.SetRow(paymentWebView, 1);
            overlay.Children.Add(paymentWebView);

            backButton.Click += (_, _) => tcs.TrySetResult(false);

            host.Children.Add(overlay);
            host.IsVisible = true;
            await tcs.Task;
            host.Children.Remove(overlay);
        }
        finally
        {
            if (host.Children.Count == 0)
                host.IsVisible = false;
            if (_routeGlobe is not null)
            {
                _routeGlobe.IsVisible = wasGlobeVisible;
                _routeGlobe.HostActive = true;
                _routeGlobe.ResumeHost();
            }
        }

        if (checkRequested)
            await CheckPaymentStatusAsync();
    }

    private async Task CheckPaymentStatusAsync()
    {
        var token = _sessionToken;
        var externalId = _paymentFlow.PendingPaymentId;
        if (token is null || externalId is null)
        {
            ShowInfoDialog(Copy("Нет ожидающего платежа", "No pending payment"),
                Copy("Создайте счёт в разделе тарифов и оплаты.", "Create a checkout from Plans and payment."));
            return;
        }

        _profileActionRetry = null;
        _profileActionStatus = Copy("Проверяем платёж…", "Checking payment…");
        ShowTab(MainTab.Profile);
        try
        {
            var status = await _telegramApi.GetPaymentStatusAsync(token, externalId);
            if (_sessionToken != token)
                return;
            if (status == "paid")
            {
                var refreshed = await RefreshAccountDataAsync(token);
                _paymentFlow.ApplyPaymentStatus(status, externalId, refreshed);
                _profileActionStatus = refreshed
                    ? Copy("Оплата подтверждена", "Payment confirmed")
                    : Copy("Оплата подтверждена, но данные подписки не обновились.",
                        "Payment confirmed, but subscription details could not be refreshed.");
                ShowTab(MainTab.Profile);
                ShowInfoDialog(Copy("Оплата подтверждена", "Payment confirmed"),
                    refreshed
                        ? Copy("Данные подписки обновлены.", "Your subscription details have been refreshed.")
                        : Copy("Оплата прошла. Обновите профиль позже, чтобы загрузить данные подписки.",
                            "Payment succeeded. Refresh Profile later to load subscription details."));
            }
            else
            {
                _profileActionStatus = Copy("Платёж ещё не подтверждён. Проверьте позже.",
                    "Payment is not confirmed yet. Check again later.");
                ShowTab(MainTab.Profile);
            }
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            ClearLocalSession();
            ShowTab(MainTab.Profile);
            ShowInfoDialog(Copy("Сеанс истёк", "Session expired"),
                Copy("Войди через Telegram ещё раз.", "Sign in with Telegram again."));
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or TaskCanceledException or IOException)
        {
            _profileActionStatus = BillingError(error);
            ShowTab(MainTab.Profile);
        }
    }

    private bool _keyResetInFlight;

    private async Task ShowResetChoicesAsync()
    {
        if (_keyResetInFlight)
            return;
        _keyResetInFlight = true;
        try
        {
            await RunResetChoicesAsync();
        }
        finally
        {
            _keyResetInFlight = false;
        }
    }

    private async Task RunResetChoicesAsync()
    {
        var token = _sessionToken;
        if (token is null)
        {
            ShowSignInDialog();
            return;
        }

        var selected = await ChooseOptionAsync(Copy("Что сбросить?", "What should be reset?"),
            Copy("Сброс отзовёт ключи и может отключить активные устройства.",
                "Resetting keys revokes access and may disconnect active devices."),
            [
                (Copy("Все ключи", "All keys"), Copy("Happ и AmneziaWG", "Happ and AmneziaWG"), "all"),
                ("AmneziaWG", Copy("Ключи этого протокола", "Keys for this protocol"), "awg"),
                ("Happ", Copy("Ключи этого приложения", "Keys for this app"), "happ"),
            ]);
        if (selected is null)
            return;
        var scopeLabel = selected == "all" ? Copy("все ключи", "all keys") : selected == "awg" ? "AmneziaWG" : "Happ";
        if (!await ConfirmDialogAsync(Copy($"Сбросить {scopeLabel}?", $"Reset {scopeLabel}?"),
                Copy("Текущие ключи будут отозваны. Это может временно отключить устройства.",
                    "Current keys will be revoked. This can temporarily disconnect devices."),
                Copy("Сбросить", "Reset")))
            return;

        _profileActionStatus = Copy("Сбрасываем ключи…", "Resetting keys…");
        ShowTab(MainTab.Profile);
        try
        {
            await _telegramApi.ResetKeysAsync(token, selected);
            if (_sessionToken != token)
                return;
            _profileActionStatus = Copy("Ключи сброшены. Обновляем аккаунт…", "Keys reset. Refreshing account…");
            await RefreshAccountDataAsync(token);
            ShowTab(MainTab.Profile);
            ShowInfoDialog(Copy("Ключи сброшены", "Keys reset"),
                Copy("Доступ обновлён. При необходимости переподключите устройства.",
                    "Access has been refreshed. Reconnect your devices if needed."));
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            ClearLocalSession();
            ShowTab(MainTab.Profile);
            ShowInfoDialog(Copy("Сеанс истёк", "Session expired"),
                Copy("Войди через Telegram ещё раз.", "Sign in with Telegram again."));
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or TaskCanceledException or IOException)
        {
            _profileActionStatus = null;
            ShowTab(MainTab.Profile);
            ShowInfoDialog(Copy("Не удалось сбросить ключи", "Could not reset keys"),
                Copy("Сервер не подтвердил сброс. Обновите профиль и попробуйте снова.",
                    "The server did not confirm the reset. Refresh your profile and retry."));
        }
    }

    private async Task<string?> ChooseOptionAsync(
        string title,
        string detail,
        IReadOnlyList<(string Title, string Detail, string Value)> options)
    {
        var choices = new StackPanel { Spacing = 7 };
        var optionButtons = new List<(string Value, Button Button)>();
        foreach (var option in options)
        {
            var labels = new StackPanel { Spacing = 3 };
            labels.Children.Add(DeyttTheme.TextBlock(option.Title, 15, DeyttTheme.Text, FontWeight.SemiBold));
            if (!string.IsNullOrWhiteSpace(option.Detail))
                labels.Children.Add(DeyttTheme.TextBlock(option.Detail, 12, DeyttTheme.Muted));
            var button = DeyttTheme.Action(labels, () => { });
            button.Padding = new Thickness(13, 10);
            optionButtons.Add((option.Value, button));
            choices.Children.Add(new Border
            {
                Background = DeyttTheme.Brush(DeyttTheme.Surface),
                BorderBrush = DeyttTheme.Brush(DeyttTheme.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(13),
                Child = button,
            });
        }
        var cancel = DeyttTheme.Action(DeyttTheme.TextBlock(Copy("Отмена", "Cancel"), 13,
            DeyttTheme.Muted, FontWeight.SemiBold), () => { });
        cancel.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        cancel.Margin = new Thickness(0, 3, 0, 0);
        choices.Children.Add(cancel);
        var content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                DeyttTheme.TextBlock(detail, 13, DeyttTheme.Muted),
                choices,
            },
        };
        var result = await ShowContentInShellAsync(title, content, 560, modal =>
        {
            foreach (var (value, button) in optionButtons)
                button.Click += (_, _) => modal.Close(value);
            cancel.Click += (_, _) => modal.Close();
        });
        return result as string;
    }

    private async Task<int?> ShowNumberDialogAsync(string title, string detail, int minimum, int maximum)
    {
        var value = new NumericUpDown
        {
            Minimum = minimum,
            Maximum = maximum,
            Increment = 1,
            Value = minimum,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        var cancel = DeyttTheme.Action(DeyttTheme.TextBlock(Copy("Отмена", "Cancel"), 13,
            DeyttTheme.Muted, FontWeight.SemiBold), () => { });
        cancel.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        var confirm = DeyttTheme.PrimaryButton(Copy("Продолжить", "Continue"), () => { });
        var content = new StackPanel
        {
            Spacing = 13,
            Children =
            {
                DeyttTheme.TextBlock(detail, 13, DeyttTheme.Muted),
                value,
                cancel,
                confirm,
            },
        };
        var result = await ShowContentInShellAsync(title, content, 460, modal =>
        {
            cancel.Click += (_, _) => modal.Close();
            if (confirm.Child is Button confirmButton)
                confirmButton.Click += (_, _) =>
                {
                    if (value.Value is { } number)
                        modal.Close(decimal.ToInt32(number));
                };
        });
        return result is int selected ? selected : null;
    }

    private async Task ToggleHappDeviceAsync(TelegramHappDevice device)
    {
        var token = _sessionToken;
        if (token is null || device.Id <= 0 || _happDeviceChangesInFlight.Contains(device.Id))
            return;
        var nextBlocked = !device.Blocked;
        var title = nextBlocked
            ? Copy("Заблокировать устройство?", "Block this device?")
            : Copy("Вернуть устройство?", "Restore this device?");
        var detail = nextBlocked
            ? Copy("Устройство больше не сможет обновлять подписку. Уже загруженные ключи и активное VPN-подключение продолжат работать. Чтобы отозвать ключи, используйте общий сброс Happ.",
                "This device will no longer be able to refresh its subscription. Downloaded keys and an active VPN connection will keep working. Use the Happ key reset to revoke keys.")
            : Copy("Устройство снова сможет обновлять подписку. Сервер проверит, есть ли свободное место в вашем плане.",
                "This device will be able to refresh its subscription again. The server will check for a free device slot in your plan.");
        if (!await ConfirmDialogAsync(title, detail,
                nextBlocked ? Copy("Заблокировать", "Block") : Copy("Восстановить", "Restore")))
            return;
        if (_sessionToken != token || !_happDeviceChangesInFlight.Add(device.Id))
            return;

        try
        {
            await _telegramApi.SetHappDeviceBlockedAsync(token, device.Id, nextBlocked);
            try
            {
                await RefreshAccountDataAsync(token);
                ShowTab(_activeTab);
            }
            catch (TelegramApiException error) when (error.IsUnauthorized)
            {
                throw;
            }
            catch (Exception error) when (error is TelegramApiException or HttpRequestException or TaskCanceledException or IOException)
            {
                ShowTab(_activeTab);
                ShowInfoDialog(Copy("Изменение подтверждено", "Change confirmed"),
                    Copy("Устройство обновлено, но список не удалось перезагрузить.",
                        "The device was updated, but the list could not be refreshed."));
            }
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            ClearLocalSession();
            ShowTab(_activeTab);
            ShowInfoDialog(Copy("Сеанс истёк", "Session expired"),
                Copy("Войди через Telegram ещё раз.", "Sign in with Telegram again."));
        }
        catch (TelegramApiException error) when (error.Code is
                   "device_limit_reached" or "device_slot_limit_reached" or
                   "device_not_found" or "happ_device_not_found")
        {
            _happDeviceChangesInFlight.Remove(device.Id);
            await ShowHappDeviceActionErrorAsync(error, device, token);
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or TaskCanceledException or IOException)
        {
            ShowInfoDialog(Copy("Не удалось обновить устройство", "Could not update the device"),
                Copy("Сервер не подтвердил изменение. Проверь интернет и обнови список.",
                    "The server did not confirm the change. Check your connection and refresh the list."));
        }
        finally
        {
            _happDeviceChangesInFlight.Remove(device.Id);
        }
    }

    private Task<bool> ConfirmDialogAsync(string title, string message, string confirmLabel,
        string? cancelLabel = null) =>
        ConfirmInShellAsync(title, message, confirmLabel, cancelLabel);

    private bool ClearLocalSession()
    {
        ResetRouteViewState();
        var cleared = true;
        try
        {
            WindowsSessionStore.Clear();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _profileLoadIssue = Copy("Не удалось удалить сохранённый сеанс.",
                "Could not remove the saved session.");
            cleared = false;
        }

        _sessionToken = null;
        _account = null;
        ClearTelegramAvatar();
        _keysSnapshot = null;
        ClearAwgTraffic();
        _routes = [];
        _selectedRoute = "auto";
        _paymentFlow.Reset();
        _profileActionStatus = null;
        _profileActionRetry = null;
        if (cleared)
            _profileLoadIssue = null;
        SavePreferences();
        return cleared;
    }

    private void ResetRouteViewState()
    {
        _expandedRouteCountries.Clear();
        _routeExpansionInitialized = false;
        _pageScrollOffsets.Remove(MainTab.Routes);
    }

    private void SavePreferences()
    {
        if (_qaFixture)
            return;
        try
        {
            WindowsPreferencesStore.Save(new WindowsPreferences(
                _language, _selectedRoute, _probeMethod, _mapRegionEnabled, _reduceMotion,
                _mapRegionConsentGranted, _mapRegionConsentAsked, _themePreference, _windowChromePreference, _customMapPoint, _localStrategy,
                DeyttTheme.IsMaterial ? "material" : "classic"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _preferencesIssue = Copy("Настройки не сохранились на этом устройстве.",
                "Settings could not be saved on this device.");
        }
    }

    private string FormatLastSeen(string? value)
    {
        if (!DateTimeOffset.TryParse(value, out var lastSeen))
            return Copy("дата неизвестна", "date unknown");
        return lastSeen.ToLocalTime().ToString("dd MMM yyyy HH:mm", UiCulture);
    }

}
