using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DeyttConnect.Windows.Services;
using DeyttConnect.Windows.UI;
namespace DeyttConnect.Windows.Views;

public sealed partial class SetupWindow : UserControl
{
    private async Task RefreshSubscriptionAsync(string token, TelegramAccount? verifiedAccount = null)
    {
        SetBusy(true);
        Render(ViewState.Refreshing,
            Copy("Код подтверждён. Загружаю подписку и маршруты…", "Code verified. Loading your subscription and routes…"),
            DeyttTheme.Blue);
        try
        {
            var progress = new Progress<string>(stage =>
            {
                if (_lifetime.IsCancellationRequested || !IsVisible)
                    return;
                var message = stage switch
                {
                    "metadata" => Copy("Получаю данные подписки…", "Fetching subscription details…"),
                    "profile" => Copy("Загружаю маршруты…", "Loading routes…"),
                    "optional" => Copy("Проверяю дополнительные маршруты…", "Checking optional routes…"),
                    "ready" => Copy("Маршруты готовы. Завершаю вход…", "Routes are ready. Finishing sign-in…"),
                    _ => Copy("Загружаю подписку…", "Loading your subscription…"),
                };
                SetStatus(message, DeyttTheme.Blue);
            });
            var accountTask = verifiedAccount is null
                ? _api.GetAccountAsync(token, _lifetime.Token)
                : Task.FromResult(verifiedAccount);
            var subscriptionTask = _api.GetSubscriptionAsync(token, _lifetime.Token, progress);
            try
            {
                await Task.WhenAll(accountTask, subscriptionTask);
            }
            finally
            {
                // Keep the verified account identity even when the separate
                // subscription request fails, so the error state identifies
                // which Telegram account needs attention.
                if (accountTask.IsCompletedSuccessfully)
                    _account = accountTask.Result;
            }
            _subscription = await subscriptionTask;
            if (!_subscription.HappAvailable || _subscription.Routes.Count == 0)
            {
                var expired = _account?.Subscription?.IsExpired == true;
                var message = expired
                    ? (_options.DeferSessionSaveUntilImport
                        ? Copy("Код подтверждён, но подписка истекла. Текущий аккаунт не изменён.",
                            "The code was verified, but your subscription has expired. Your current account is unchanged.")
                        : Copy("Подписка истекла. Продли её в боте и нажми «Обновить подписку» или импортируй ссылку.",
                            "Your subscription has expired. Renew it in the bot and click Refresh subscription, or import a link."))
                    : (_options.DeferSessionSaveUntilImport
                        ? Copy("Код подтверждён, но активная подписка не найдена. Текущий аккаунт не изменён.",
                            "The code was verified, but no active subscription was found. Your current account is unchanged.")
                        : Copy("Аккаунт подключён, но активная подписка не найдена. Можно обновить данные или импортировать ссылку подписки.",
                            "The account is connected, but no active subscription was found. Refresh or import a subscription link."));
                Render(ViewState.NoSubscription, message, DeyttTheme.Amber);
                return;
            }

            _payload = new SetupSubscriptionPayload(token, _account, _subscription);
            _selectedRoute = ChooseInitialRoute(_subscription.Routes);
            await CompleteImportAsync();
        }
        catch (TelegramApiException error) when (IsDeviceSlotConflict(error))
        {
            Render(ViewState.DeviceConflict, Copy(
                "Слот компьютера занят. Отключите прежний компьютер Connect в Telegram-боте и повторите проверку.",
                "The computer slot is in use. Disconnect the previous Connect computer in the Telegram bot and retry the check."),
                DeyttTheme.Amber);
        }
        catch (TelegramApiException error) when (error.Code == "device_blocked")
        {
            Render(ViewState.RefreshError, Copy(
                "Сервер пометил это устройство как заблокированное. Обратись в поддержку DEYTT и попроси проверить доступ.",
                "The server marked this device as blocked. Contact DEYTT support to check its access."),
                DeyttTheme.Amber);
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            _sessionToken = null;
            if (!_options.DeferSessionSaveUntilImport)
            {
                try { WindowsSessionStore.Clear(); }
                catch (Exception clearError) when (clearError is IOException or UnauthorizedAccessException) { }
            }
            Render(ViewState.Username, Copy("Сеанс Telegram истёк. Войди ещё раз, чтобы обновить подписку.",
                "Your Telegram session expired. Sign in again to refresh the subscription."), DeyttTheme.Amber);
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            Render(ViewState.RefreshError, _options.DeferSessionSaveUntilImport
                ? Copy("Обновление заняло слишком много времени. Текущий аккаунт не изменён; повтори попытку.",
                    "The refresh took too long. Your current account is unchanged; please retry.")
                : Copy("Обновление заняло слишком много времени. Сеанс сохранён; попробуй ещё раз позже.",
                    "The refresh took too long. Your session is saved; please retry later."),
                DeyttTheme.Coral);
        }
        catch (TelegramApiException error) when (error.Code is
                   "subscription_invalid_routes_outbounds_empty" or
                   "subscription_invalid_routes_outbounds_no_network")
        {
            var activeSubscription = _account?.Subscription is { Active: true };
            var profileError = activeSubscription
                ? Copy("Подписка активна, но серверный профиль не содержит подключаемых маршрутов.",
                    "The subscription is active, but the server profile has no connectable routes.")
                : Copy("Серверный профиль не содержит подключаемых маршрутов.",
                    "The server profile has no connectable routes.");
            var accountState = _options.DeferSessionSaveUntilImport
                ? Copy("Текущий аккаунт не изменён; проверь выдачу маршрутов.",
                    "Your current account is unchanged; check route provisioning.")
                : Copy("Сеанс сохранён; проверь выдачу маршрутов.",
                    "Your session is saved; check route provisioning.");
            Render(ViewState.RefreshError, $"{profileError} {accountState}", DeyttTheme.Amber);
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or IOException)
        {
            var diagnostic = SubscriptionRefreshDiagnostic(error);
            Trace.TraceError("Telegram subscription refresh failed ({0}).", diagnostic);
            Render(ViewState.RefreshError, _options.DeferSessionSaveUntilImport
                ? Copy($"Не удалось загрузить подписку. Текущий аккаунт не изменён; проверь интернет и повтори. Код: {diagnostic}.",
                    $"Could not load the subscription. Your current account is unchanged; check your connection and retry. Code: {diagnostic}.")
                : Copy($"Не удалось обновить подписку. Проверь интернет и повтори; сохранённый сеанс останется на устройстве. Код: {diagnostic}.",
                    $"Could not refresh the subscription. Check your connection and retry; the saved session will stay on this device. Code: {diagnostic}."),
                DeyttTheme.Coral);
        }
        catch (Exception error) when (_lifetime.IsCancellationRequested && IsNonFatal(error))
        {
            // Ignore failures raised while the host is leaving this view.
        }
        catch (Exception error) when (IsNonFatal(error))
        {
            Render(ViewState.RefreshError, _options.DeferSessionSaveUntilImport
                ? Copy("Не удалось обработать данные подписки. Текущий аккаунт не изменён; повтори попытку.",
                    "Could not process the subscription. Your current account is unchanged; please retry.")
                : Copy("Не удалось обработать данные подписки. Сеанс сохранён; повтори обновление позже.",
                    "Could not process the subscription data. Your session is saved; retry the refresh later."),
                DeyttTheme.Coral);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string SubscriptionRefreshDiagnostic(Exception error) => error switch
    {
        TelegramApiException api => $"API/{(int)api.StatusCode}/{SafeSubscriptionApiCode(api.Code)}",
        HttpRequestException network => $"NET/{network.HttpRequestError}",
        IOException => "IO",
        _ => "UNKNOWN",
    };

    private static string SafeSubscriptionApiCode(string code) => code switch
    {
        "invalid_response" or "subscription_unavailable" or "subscription_invalid" or
            "subscription_invalid_json" or "subscription_invalid_utf8" or "subscription_invalid_normalize" or
            "subscription_invalid_awg" or "subscription_invalid_routes" or
            "subscription_invalid_routes_tun" or "subscription_invalid_routes_outbounds" or
            "subscription_invalid_routes_outbounds_empty" or "subscription_invalid_routes_outbounds_no_network" or
            "subscription_invalid_routes_root" or "subscription_invalid_routes_inbounds" or
            "subscription_invalid_routes_inbounds_empty" or "subscription_invalid_routes_inbounds_proxy" or
            "subscription_invalid_routes_tun_address_missing" or
            "subscription_invalid_routes_tun_address_shape" or
            "subscription_invalid_routes_tags" or "subscription_invalid_routes_automatic" or
            "subscription_invalid_routes_auto_chain" or "subscription_invalid_routes_auto" or
            "subscription_invalid_routes_chain" or
            "subscription_invalid_routes_required" or "subscription_invalid_routes_policy" or
            "response_too_large" or "request_failed" or "session_invalid" => code,
        _ => "server_rejected",
    };

    private async Task ImportUrlAsync(string? candidate)
    {
        if (_busy)
            return;
        if (_options.ImportUrlAsync is null)
        {
            Render(ViewState.ImportUrl, Copy("Импорт ссылки не подключён в этом хосте.",
                "Subscription link import is not connected in this host."), DeyttTheme.Amber);
            return;
        }
        if (!TryGetSubscriptionUrl(candidate, out var url))
        {
            Render(ViewState.ImportUrl, Copy(
                "Поддерживается ссылка вида https://getmy.deytt.space/sub/token/… или ссылка DEYTT из Android.",
                "Use a link like https://getmy.deytt.space/sub/token/… or a DEYTT link from Android."),
                DeyttTheme.Coral);
            return;
        }

        _resolvedImportUrl = url;
        SetBusy(true);
        Render(ViewState.ImportingUrl, Copy("Подготавливаем импорт подписки…", "Preparing the subscription import…"), DeyttTheme.Blue);
        var progress = new Progress<string>(message =>
        {
            if (!_lifetime.IsCancellationRequested && IsVisible)
                SetStatus(LocalizeImportProgress(message), DeyttTheme.Blue);
        });
        try
        {
            _payload = await _options.ImportUrlAsync(url, progress, _lifetime.Token);
            if (!_payload.Subscription.HappAvailable || _payload.Subscription.Routes.Count == 0)
            {
                Render(ViewState.ImportUrl, Copy("По этой ссылке не найдено ни одного маршрута.",
                    "No routes were found at this link."), DeyttTheme.Coral);
                return;
            }
            _sessionToken = _payload.SessionToken;
            _account = _payload.Account;
            _subscription = _payload.Subscription;
            _selectedRoute = ChooseInitialRoute(_subscription.Routes);
            _payload = _payload with { SubscriptionUrl = url };
            await CompleteImportAsync(fromUrlImport: true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or TaskCanceledException or IOException or InvalidDataException)
        {
            Render(ViewState.ImportUrl, Copy("Не удалось импортировать подписку. Проверь ссылку и сеть, затем повтори.",
                "Could not import the subscription. Check the link and your connection, then retry."), DeyttTheme.Coral);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task CompleteImportAsync(bool fromUrlImport = false)
    {
        if (_completed || _payload is null || _selectedRoute is null ||
            !_importCommitGate.TryEnter())
            return;
        var result = new SetupWindowResult(_payload, _selectedRoute);
        Render(ViewState.Refreshing,
            Copy("Сохраняем подписку и открываем главную…", "Saving your subscription and opening Home…"),
            DeyttTheme.Blue);
        SetBusy(true);
        try
        {
            if (_options.CommitImportAsync is not null)
                await _options.CommitImportAsync(result, _lifetime.Token);
            _completed = true;
            Result = result;
            Completed?.Invoke(this, new SetupWindowCompletedEventArgs(result));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsNonFatal(error))
        {
            var diagnostic = $"{error.GetType().Name}/{DiagnosticOrigin(error.InnerException ?? error)}/0x{error.HResult:X8}";
            System.Diagnostics.Trace.TraceError("Subscription import commit failed ({0}).", diagnostic);
            var message = Copy($"Не удалось сохранить подписку в приложении. Диагностика: {diagnostic}. Повтори импорт.",
                $"The app could not save the subscription. Diagnostic: {diagnostic}. Retry the import.");
            Render(fromUrlImport ? ViewState.ImportUrl : ViewState.RefreshError, message, DeyttTheme.Coral);
        }
        finally
        {
            _importCommitGate.Exit();
            SetBusy(false);
        }
    }

    private void Render(
        ViewState state,
        string? status = null,
        Color? statusColor = null,
        bool showBotButton = false)
    {
        _state = state;
        _showBotButton = state == ViewState.Code && showBotButton;
        _busy = state is ViewState.Refreshing or ViewState.ImportingUrl;
        _body.Children.Clear();
        _usernameInput = null;
        _codeInput = null;
        _urlInput = null;
        _primaryButton = null;
        _primaryLabel = null;

        var step = state switch
        {
            ViewState.Username or ViewState.Code or ViewState.DeviceConflict => 0,
            ViewState.Refreshing or ViewState.RefreshError or ViewState.NoSubscription or ViewState.ImportUrl or ViewState.ImportingUrl => 1,
            _ => 0,
        };
        UpdateSteps(step);
        SetHeader(state);
        if (status is not null)
            SetStatus(status, statusColor ?? DeyttTheme.Muted);
        else if (state is not ViewState.Refreshing and not ViewState.ImportingUrl)
            SetStatus("", DeyttTheme.Muted);

        switch (state)
        {
            case ViewState.Username:
                BuildUsernameView();
                break;
            case ViewState.Code:
                BuildCodeView(showBotButton);
                break;
            case ViewState.Refreshing:
            case ViewState.ImportingUrl:
                BuildLoadingView(state == ViewState.ImportingUrl);
                break;
            case ViewState.RefreshError:
                BuildRefreshErrorView();
                break;
            case ViewState.NoSubscription:
                BuildNoSubscriptionView();
                break;
            case ViewState.DeviceConflict:
                BuildDeviceConflictView();
                break;
            case ViewState.ImportUrl:
                BuildImportUrlView();
                break;
        }

        SetBusy(_busy);
    }

    private void BuildUsernameView()
    {
        _body.Children.Add(DeyttTheme.TextBlock(Copy("Telegram username", "Telegram username"), 13,
            DeyttTheme.Text, FontWeight.SemiBold));
        _body.Children.Add(DeyttTheme.TextBlock(Copy(
            "Войди в аккаунт, где оформлена подписка.",
            "Sign in to the account that has your subscription."), 13, DeyttTheme.Muted));

        _usernameInput = CreateInput("@username", 50);
        // Validate the whole pasted value rather than silently truncating it into another account.
        _usernameInput.MaxLength = 256;
        _usernameInput.Name = "TelegramUsernameInput";
        Avalonia.Automation.AutomationProperties.SetName(_usernameInput, Copy("Telegram username", "Telegram username"));
        _usernameInput.Text = _username;
        _usernameInput.LostFocus += (_, _) =>
        {
            if (TelegramApiClient.TryNormalizeUsername(_usernameInput.Text, out var normalized))
                _usernameInput.Text = normalized;
        };
        _usernameInput.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
                _ = StartPairingAsync();
        };
        _body.Children.Add(_usernameInput);

        _body.Children.Add(BuildPrimary(Copy("Получить код", "Get code"), () => _ = StartPairingAsync()));
        _body.Children.Add(DeyttTheme.TextBlock(Copy(
            "Получишь одноразовый код в Telegram. Подключение приложения бесплатно.",
            "You’ll receive a one-time code in Telegram. Linking the app is free."),
            12, DeyttTheme.Muted));
        if (_options.ImportUrlAsync is not null)
            _body.Children.Add(BuildTextButton(Copy("У меня есть ссылка подписки", "I have a subscription link"),
                () => Render(ViewState.ImportUrl)));
    }

    private void BuildCodeView(bool showBotButton)
    {
        var account = DeyttTheme.DialogPanel(
            DeyttTheme.TextBlock($"@{_username.TrimStart('@')}", 14, AccentColor,
                FontWeight.SemiBold, wrap: false),
            12, new Thickness(12, 9));
        account.Background = DeyttTheme.IsMaterial
            ? DeyttTheme.Brush(DeyttTheme.Selected)
            : DeyttTheme.Brush(DeyttTheme.DialogSelected);
        account.BorderBrush = DeyttTheme.Brush(DeyttTheme.IsMaterial
            ? DeyttTheme.SelectedLine
            : DeyttTheme.DialogSelectionLine);
        if (account.Child is TextBlock accountName && DeyttTheme.IsMaterial)
            accountName.Foreground = DeyttTheme.Brush(DeyttTheme.OnSelected);
        account.HorizontalAlignment = HorizontalAlignment.Left;
        _body.Children.Add(account);
        _body.Children.Add(DeyttTheme.TextBlock(Copy("Одноразовый код", "One-time code"), 13,
            DeyttTheme.Text, FontWeight.SemiBold));
        _body.Children.Add(DeyttTheme.TextBlock(Copy(
            "Введи шестизначный код из Telegram. Если чат с ботом ещё не открыт, открой его один раз.",
            "Enter the six-digit code from Telegram. If you have not started the bot chat, open it once."),
            13, DeyttTheme.Muted));

        _codeInput = CreateInput("123456", 56);
        _codeInput.MaxLength = 6;
        _codeInput.FontFamily = DeyttTheme.JetBrainsMono;
        _codeInput.FontSize = 24;
        _codeInput.HorizontalContentAlignment = HorizontalAlignment.Center;
        _codeInput.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
                _ = VerifyPairingAsync();
        };
        _body.Children.Add(_codeInput);
        if (showBotButton)
            _body.Children.Add(BuildTextButton(Copy("Открыть бота в Telegram", "Open the Telegram bot"), OpenBot));

        _body.Children.Add(BuildPrimary(Copy("Подтвердить код", "Verify code"), () => _ = VerifyPairingAsync()));
        _body.Children.Add(BuildTextButton(Copy("Запросить новый код", "Request a new code"), () => _ = StartPairingAsync()));
    }

    private void BuildLoadingView(bool isUrlImport)
    {
        _body.Children.Add(new ProgressBar
        {
            IsIndeterminate = true,
            Height = 4,
            Background = DeyttTheme.DialogSurface,
            Foreground = DeyttTheme.Brush(DeyttTheme.IsMaterial ? DeyttTheme.Blue : DeyttTheme.Mint),
        });
        _body.Children.Add(DeyttTheme.TextBlock(isUrlImport
            ? Copy("Проверяем ссылку и загружаем маршруты…", "Checking the link and loading routes…")
            : Copy("Обновляем аккаунт, профиль и список маршрутов…", "Refreshing your account, profile, and routes…"),
            15, DeyttTheme.Text, FontWeight.SemiBold));
        _body.Children.Add(DeyttTheme.TextBlock(Copy(
            "Загрузка может занять несколько секунд. Не закрывай приложение.",
            "This may take a few seconds. Keep the app open."), 13, DeyttTheme.Muted));
    }

}
