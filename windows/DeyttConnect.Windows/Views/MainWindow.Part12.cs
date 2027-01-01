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
    private async Task RefreshSignedInAccountAsync()
    {
        Services.UiDiagnostics.Log($"subscription refresh requested (inProgress={_profileRefreshInProgress})");
        if (_profileRefreshInProgress)
        {
            if (_activeRefreshTask is not null)
            {
                try
                {
                    var existingSuccess = await _activeRefreshTask;
                    var successMsg = _routes.Count > 0
                        ? Copy($"✓ Маршруты обновлены ({_routes.Count})", $"✓ Routes updated ({_routes.Count})")
                        : Copy("✓ Маршруты обновлены", "✓ Routes updated");
                    _routeGlobe?.SetSubscriptionRefreshState(existingSuccess ? "success" : "error", existingSuccess ? successMsg : _profileLoadIssue);
                }
                catch
                {
                    _routeGlobe?.SetSubscriptionRefreshState("error", Copy("Не удалось обновить профиль", "Could not refresh profile"));
                }
            }
            return;
        }

        var token = _sessionToken;
        if (token is null)
        {
            Services.UiDiagnostics.Log("subscription refresh blocked (no session)");
            _routeGlobe?.SetSubscriptionRefreshState("error", Copy("Войдите в аккаунт", "Sign in first"));
            ShowSignInDialog();
            return;
        }

        _profileRefreshInProgress = true;
        _routeGlobe?.SetSubscriptionRefreshState("refreshing", Copy("Проверяем сессию и ключи…", "Checking session and keys…"));
        if (IsVisible)
            RenderActiveTabPreservingScroll();

        bool success = false;
        string? failureReason = null;
        try
        {
            var progress = new Progress<string>(stage =>
            {
                var msg = stage switch
                {
                    "metadata" => Copy("Проверяем сессию и ключи…", "Checking session and keys…"),
                    "profile" => Copy("Загружаем профиль маршрутов…", "Loading routes profile…"),
                    "optional" => Copy("Обновляем AmneziaWG…", "Updating AmneziaWG…"),
                    _ => Copy("Обновляем подписку и маршруты…", "Refreshing subscription and routes…")
                };
                _routeGlobe?.SetSubscriptionRefreshState("refreshing", msg);
            });
            var task = RefreshAccountDataAsync(token, progress: progress);
            _activeRefreshTask = task;
            success = await task;
            if (!success)
            {
                failureReason = _profileLoadIssue ?? (_account?.Subscription?.IsExpired == true
                    ? Copy("Подписка истекла", "Subscription expired")
                    : Copy("Активная подписка не найдена", "No active subscription found"));
            }
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            ClearLocalSession();
            failureReason = Copy("Сеанс истёк", "Session expired");
            ShowInfoDialog(Copy("Сеанс истёк", "Session expired"),
                Copy("Войди через Telegram ещё раз.", "Sign in with Telegram again."));
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or OperationCanceledException or IOException)
        {
            failureReason = Copy("Не удалось обновить профиль", "Could not refresh profile");
            ShowInfoDialog(Copy("Не удалось обновить профиль", "Could not refresh profile"),
                Copy("Проверь интернет и повтори попытку.", "Check your connection and try again."));
        }
        finally
        {
            _profileRefreshInProgress = false;
            _activeRefreshTask = null;
            UpdateHomeGlobePresentation();
            if (IsVisible)
                RenderActiveTabPreservingScroll();

            if (success)
            {
                var successMsg = _routes.Count > 0
                    ? Copy($"✓ Маршруты обновлены ({_routes.Count})", $"✓ Routes updated ({_routes.Count})")
                    : Copy("✓ Маршруты обновлены", "✓ Routes updated");
                _routeGlobe?.SetSubscriptionRefreshState("success", successMsg);
            }
            else
            {
                _routeGlobe?.SetSubscriptionRefreshState("error", failureReason);
            }
        }
    }

    private async Task ShowPlanPickerAsync()
    {
        var token = _sessionToken;
        if (token is null)
        {
            ShowSignInDialog();
            return;
        }

        if (!_paymentFlow.TryEnterBillingFlow())
            return;

        try
        {
            _profileActionRetry = null;
            _profileActionStatus = Copy("Загружаем планы…", "Loading plans…");
            ShowTab(MainTab.Profile);
            var account = await _telegramApi.GetAccountAsync(token);
            if (_sessionToken != token)
                return;
            _account = account;
            _profileActionStatus = null;
            ShowTab(MainTab.Profile);

            var subscription = account.Subscription;
            if (subscription?.PaidActive == true)
            {
                if (subscription.DeviceLimit is null)
                {
                    await ChooseSubscriptionDurationAsync(token);
                    return;
                }
                var change = await ChooseOptionAsync(
                    Copy("Управление подпиской", "Manage subscription"),
                    Copy("Выберите, что хотите изменить.", "Choose what you want to change."),
                    [
                        (Copy("Продлить срок", "Extend subscription"), Copy("Добавить месяцы к текущему плану", "Add months to your plan"), "add_time"),
                        (Copy("Добавить устройства", "Add devices"), Copy("Увеличить лимит подключений", "Increase your device limit"), "add_devices"),
                    ]);
                if (change == "add_time")
                    await ChooseSubscriptionDurationAsync(token);
                else if (change == "add_devices")
                {
                    var currentLimit = Math.Max(1, subscription.DeviceLimit ?? 1);
                    var maximum = Math.Max(0, 10 - currentLimit);
                    if (maximum == 0)
                    {
                        ShowInfoDialog(Copy("Лимит устройств", "Device limit"),
                            Copy("Для текущего плана уже достигнут доступный лимит.",
                                "Your plan has reached the available device limit."));
                        return;
                    }
                    var extra = await ShowNumberDialogAsync(Copy("Сколько добавить?", "How many to add?"),
                        Copy("Количество дополнительных устройств", "Additional device slots"), 1, maximum);
                    if (extra is not null)
                        await CreateQuoteAndCheckoutAsync(token, "add_devices", null, null, null, extra);
                }
                return;
            }

            var tariffs = await _telegramApi.GetTariffsAsync();
            if (_sessionToken != token)
                return;
            if (tariffs.Count == 0)
            {
                ShowInfoDialog(Copy("Планы временно недоступны", "Plans are unavailable"),
                    Copy("Попробуйте снова позже.",
                        "Try again later."));
                return;
            }

            var choices = tariffs.Select(tariff =>
                ($"{tariff.Name} · {tariff.Devices} {Copy("устр.", "devices")} · {tariff.Months} {Copy("мес.", "months")} · {tariff.Rubles} ₽",
                    Copy("Точную сумму подтвердит сервер", "The server confirms the final total"),
                    tariff.Code)).ToList();
            choices.Add((Copy("Свой план", "Custom plan"),
                Copy("Выберите число устройств и срок", "Choose the number of devices and duration"), "custom"));
            var selectedPlan = await ChooseOptionAsync(Copy("Выберите план", "Choose a plan"),
                Copy("Сначала получите расчёт. Оплата начнётся только после подтверждения суммы.",
                    "Review a server quote first. Payment starts only after you confirm the total."), choices);
            if (selectedPlan is null)
                return;
            if (selectedPlan == "custom")
            {
                var devices = await ShowNumberDialogAsync(Copy("Количество устройств", "Number of devices"),
                    Copy("Можно выбрать от 1 до 10 устройств.", "Choose 1 to 10 devices."), 1, 10);
                if (devices is null)
                    return;
                var months = await ShowNumberDialogAsync(Copy("Срок подписки", "Subscription duration"),
                    Copy("Количество месяцев от 1 до 36.", "Choose from 1 to 36 months."), 1, 36);
                if (months is not null)
                    await CreateQuoteAndCheckoutAsync(token, "custom", null, months, devices, null);
                return;
            }
            var selectedTariff = tariffs.FirstOrDefault(tariff => tariff.Code == selectedPlan);
            await CreateQuoteAndCheckoutAsync(token, "preset", selectedPlan, null, null, null,
                selectedTariff?.Name);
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
            ShowInfoDialog(Copy("Не удалось загрузить планы", "Could not load plans"),
                Copy("Проверьте интернет и повторите попытку. Сервер не подтвердил запрос.",
                    "Check your connection and retry. The server did not confirm the request."));
        }
        finally
        {
            _paymentFlow.ExitBillingFlow();
        }
    }

    private async Task ChooseSubscriptionDurationAsync(string token)
    {
        var choices = new List<(string Title, string Detail, string Value)>
        {
            (Copy("1 месяц", "1 month"), Copy("Добавить к подписке", "Add to your subscription"), "1"),
            (Copy("3 месяца", "3 months"), Copy("Добавить к подписке", "Add to your subscription"), "3"),
            (Copy("6 месяцев", "6 months"), Copy("Добавить к подписке", "Add to your subscription"), "6"),
            (Copy("12 месяцев", "12 months"), Copy("Добавить к подписке", "Add to your subscription"), "12"),
            (Copy("Другой срок", "Custom duration"), Copy("От 1 до 36 месяцев", "From 1 to 36 months"), "custom"),
        };
        var selected = await ChooseOptionAsync(Copy("Срок подписки", "Subscription duration"),
            Copy("Выберите срок, затем проверьте расчёт перед оплатой.",
                "Choose a duration and review the quote before paying."), choices);
        if (selected is null)
            return;
        int? months = selected == "custom"
            ? await ShowNumberDialogAsync(Copy("Количество месяцев", "Number of months"),
                Copy("Можно выбрать от 1 до 36 месяцев.", "Choose from 1 to 36 months."), 1, 36)
            : int.Parse(selected, System.Globalization.CultureInfo.InvariantCulture);
        if (months is not null && _sessionToken == token)
            await CreateQuoteAndCheckoutAsync(token, "add_time", null, months, null, null);
    }

    private async Task CreateQuoteAndCheckoutAsync(
        string token,
        string kind,
        string? plan,
        int? months,
        int? devices,
        int? extra,
        string? selectedPlanLabel = null)
    {
        try
        {
            _profileActionRetry = null;
            _profileActionStatus = Copy("Рассчитываем стоимость…", "Calculating the total…");
            ShowTab(MainTab.Profile);
            var checkout = await _paymentFlow.StartAsync(
                () => _telegramApi.GetQuoteAsync(token, kind, plan, months, devices, extra),
                quote => ChooseOptionAsync(Copy("Подтвердите сумму", "Confirm the total"),
                    BuildQuoteDetail(quote, kind),
                    [
                        (Copy("Оплатить картой", "Pay by card"),
                            Copy($"Защищённая страница · {quote.Rubles} ₽", $"Secure checkout · {quote.Rubles} ₽"), "platega"),
                        (Copy("Telegram Stars", "Telegram Stars"),
                            Copy($"Оплата через Telegram · ⭐ {quote.Stars}", $"Pay through Telegram · ⭐ {quote.Stars}"), "stars"),
                    ]),
                method => _telegramApi.CreateCheckoutAsync(token, kind, method, plan, months, devices, extra));
            if (_sessionToken != token)
                return;
            if (checkout is null)
            {
                _profileActionStatus = null;
                ShowTab(MainTab.Profile);
                return;
            }
            await PresentCheckoutAsync(checkout);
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
            if (_sessionToken != token)
                return;
            if (_paymentFlow.CanRetry)
            {
                var selection = selectedPlanLabel ?? plan ??
                    (months is { } duration
                        ? Copy($"План на {duration} мес.", $"{duration}-month plan")
                        : Copy("Выбранный план", "Selected plan"));
                _profileActionStatus = $"{selection} · {BillingError(error)}";
                _profileActionRetry = () => RetryPaymentFlowAsync(token);
                ShowTab(MainTab.Profile);
                return;
            }
            _profileActionStatus = null;
            ShowTab(MainTab.Profile);
            ShowInfoDialog(Copy("Не удалось подготовить оплату", "Could not prepare payment"),
                BillingError(error));
        }
    }

    private string BuildQuoteDetail(TelegramQuote quote, string kind)
    {
        var duration = kind == "add_devices"
            ? Copy("до конца текущей подписки", "until the current subscription ends")
            : Copy($"{quote.Months} мес.", $"{quote.Months} months");
        return $"{quote.Name}\n{quote.Devices} {Copy("устройств", "devices")} · {duration}\n{quote.Rubles} ₽ · ⭐ {quote.Stars}";
    }

    private async Task RetryPaymentFlowAsync(string token)
    {
        if (_sessionToken != token)
            return;
        if (!_paymentFlow.TryEnterBillingFlow())
            return;
        try
        {
            _profileActionRetry = null;
            _profileActionStatus = Copy("Повторяем подготовку счёта…", "Retrying checkout preparation…");
            ShowTab(MainTab.Profile);
            var checkout = await _paymentFlow.RetryAsync();
            if (_sessionToken != token)
                return;
            if (checkout is null)
            {
                _profileActionStatus = null;
                ShowTab(MainTab.Profile);
                return;
            }
            await PresentCheckoutAsync(checkout);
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
            if (_sessionToken != token)
                return;
            _profileActionStatus = BillingError(error);
            _profileActionRetry = () => RetryPaymentFlowAsync(token);
            ShowTab(MainTab.Profile);
        }
        finally
        {
            _paymentFlow.ExitBillingFlow();
        }
    }

    private async Task FetchAndPushRenewQuoteAsync(RouteGlobeWebView map, string kind, int months, int? devices)
    {
        var token = _sessionToken;
        if (token is null)
        {
            map.SetRenewQuote(new { loading = false, error = Copy("войдите в telegram", "sign in with telegram") });
            return;
        }
        try
        {
            map.SetRenewQuote(new { loading = true });
            var effectiveKind = kind == "custom" && devices is >= 1 and <= 10 ? "custom" : "add_time";
            var quote = await _telegramApi.GetQuoteAsync(
                token,
                effectiveKind,
                plan: null,
                months: months,
                devices: effectiveKind == "custom" ? devices : null,
                extra: null);
            if (_sessionToken != token) return;
            map.SetRenewQuote(new
            {
                loading = false,
                rubles = quote.Rubles,
                stars = quote.Stars,
                name = quote.Name,
                months = quote.Months,
                devices = quote.Devices,
            });
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            ClearLocalSession();
            map.SetRenewQuote(new { loading = false, error = Copy("сеанс истёк", "session expired") });
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or TaskCanceledException or IOException)
        {
            map.SetRenewQuote(new { loading = false, error = BillingError(error) });
        }
    }

    private async Task StartDirectPlategaCheckoutAsync(RouteGlobeWebView map, string kind, int months, int? devices)
    {
        var token = _sessionToken;
        if (token is null)
        {
            ShowSignInDialog();
            return;
        }
        if (!_paymentFlow.TryEnterBillingFlow())
            return;
        try
        {
            map.SetRenewQuote(new { loading = true });
            var effectiveKind = kind == "custom" && devices is >= 1 and <= 10 ? "custom" : "add_time";
            var checkout = await _telegramApi.CreateCheckoutAsync(
                token,
                effectiveKind,
                "platega",
                plan: null,
                months: months,
                devices: effectiveKind == "custom" ? devices : null,
                extra: null);
            if (_sessionToken != token) return;
            map.SetRenewQuote(new { loading = false });
            await PresentCheckoutAsync(checkout);
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            ClearLocalSession();
            ShowInfoDialog(Copy("Сеанс истёк", "Session expired"),
                Copy("Войди через Telegram ещё раз.", "Sign in with Telegram again."));
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or TaskCanceledException or IOException)
        {
            map.SetRenewQuote(new { loading = false, error = BillingError(error) });
        }
        finally
        {
            _paymentFlow.ExitBillingFlow();
        }
    }

}
