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
    private void BuildRefreshErrorView()
    {
        _body.Children.Add(DeyttTheme.TextBlock(_options.DeferSessionSaveUntilImport
            ? Copy("Текущий аккаунт пока не изменён.", "Your current account is unchanged.")
            : Copy("Сеанс сохранён на этом устройстве.", "Your session is saved on this device."), 15,
            DeyttTheme.Text, FontWeight.SemiBold));
        var accountUsername = _account?.Username;
        if (!string.IsNullOrWhiteSpace(accountUsername))
        {
            var username = accountUsername.Trim().TrimStart('@');
            if (username.Length > 0)
                _body.Children.Add(DeyttTheme.TextBlock($"Telegram: @{username}", 13, DeyttTheme.Muted));
        }
        _body.Children.Add(DeyttTheme.TextBlock(Copy(
            "Проверь соединение и доступность профиля. Повторный запрос не удалит сохранённый сеанс.",
            "Check your connection and profile availability. Retrying will keep the saved session."),
            13, DeyttTheme.Muted));
        _body.Children.Add(BuildPrimary(Copy("Повторить", "Retry"), () =>
        {
            if (_sessionToken is { } token)
                _ = RefreshSubscriptionAsync(token, completeAfterVerification: _completeAfterPairing);
        }));
        _body.Children.Add(BuildTextButton(Copy("Войти в другой аккаунт", "Sign in to another account"), () =>
        {
            _sessionToken = null;
            Render(ViewState.Username);
        }));
    }

    private void BuildNoSubscriptionView()
    {
        var accountName = _account?.FirstName is { Length: > 0 } name ? name : _account?.Username;
        _body.Children.Add(DeyttTheme.TextBlock(_options.DeferSessionSaveUntilImport
            ? Copy("Код подтверждён. Текущий аккаунт пока не изменён.",
                "The code is verified. Your current account is unchanged.")
            : Copy(accountName is { Length: > 0 } ? $"Аккаунт {accountName} подключён." : "Аккаунт подключён.",
                accountName is { Length: > 0 } ? $"Account {accountName} is connected." : "Account is connected."),
            15, DeyttTheme.Text, FontWeight.SemiBold));
        _body.Children.Add(DeyttTheme.TextBlock(Copy(
            "Активная подписка не найдена. Обнови аккаунт или импортируй ссылку подписки, если она у тебя есть.",
            "No active subscription was found. Refresh your account or import a subscription link."),
            13, DeyttTheme.Muted));
        _body.Children.Add(BuildPrimary(Copy("Обновить подписку", "Refresh subscription"), () =>
        {
            if (_sessionToken is { } token)
                _ = RefreshSubscriptionAsync(token, completeAfterVerification: _completeAfterPairing);
        }));
        if (_options.ImportUrlAsync is not null)
            _body.Children.Add(BuildTextButton(Copy("Импортировать ссылку", "Import a link"), () => Render(ViewState.ImportUrl)));
        _body.Children.Add(BuildTextButton(Copy("Сменить Telegram-аккаунт", "Switch Telegram account"), () =>
        {
            _sessionToken = null;
            Render(ViewState.Username);
        }));
    }

    private void BuildDeviceConflictView()
    {
        _body.Children.Add(DeyttTheme.TextBlock(Copy("Слот компьютера занят.",
            "The computer slot is in use."), 15,
            DeyttTheme.Text, FontWeight.SemiBold));
        _body.Children.Add(DeyttTheme.TextBlock(Copy(
            "Удаление или переустановка приложения не отключает прежний сеанс на сервере. Откройте бота → Устройства → предыдущий компьютер ./Connect → Отключить и подтвердите действие. Слот телефона и устройства Happ отдельные.",
            "Uninstalling or reinstalling the app does not disconnect the previous server session. Open the bot → Devices → previous ./Connect computer → Disconnect, then confirm. The phone slot and Happ devices are separate."),
            13, DeyttTheme.Muted));
        _body.Children.Add(BuildTextButton(Copy("Открыть Telegram-бота", "Open the Telegram bot"), OpenBot));
        if (_sessionToken is { Length: > 0 })
        {
            _body.Children.Add(DeyttTheme.TextBlock(Copy(
                "После отключения прежнего компьютера повторите проверку. Если управлять устройствами не удаётся, обратитесь в поддержку.",
                "After disconnecting the previous computer, retry the check. Contact support if you cannot manage your devices."),
                13, DeyttTheme.Muted));
            _body.Children.Add(BuildPrimary(Copy("Повторить проверку", "Retry the check"), () =>
            {
                if (_sessionToken is { } token)
                    _ = RefreshSubscriptionAsync(token, completeAfterVerification: _completeAfterPairing);
            }));
            _body.Children.Add(BuildTextButton(
                _transferRequestSent
                    ? Copy("Обращение отправлено", "Support request sent")
                    : Copy("Обратиться в поддержку", "Contact support"),
                () =>
                {
                    if (!_transferRequestSent)
                        _ = RequestDeviceTransferAsync();
                }));
        }
        else
        {
            _body.Children.Add(DeyttTheme.TextBlock(Copy(
                "После отключения прежнего компьютера повторите вход с вашим Telegram username.",
                "After disconnecting the previous computer, sign in again with your Telegram username."),
                13, DeyttTheme.Muted));
            _body.Children.Add(BuildPrimary(Copy("Попробовать снова", "Try again"), () => Render(ViewState.Username)));
        }
        if (_challenge.Length > 0)
            _body.Children.Add(BuildTextButton(Copy("Назад к коду", "Back to code"), () =>
            {
                if (!_busy)
                    Render(ViewState.Code);
            }));
    }

    private async Task RequestDeviceTransferAsync()
    {
        if (_busy)
            return;

        var token = _sessionToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            Render(ViewState.Username, Copy(
                "Подключи аккаунт Telegram, чтобы отправить обращение в поддержку.",
                "Sign in to Telegram before sending a support request."), DeyttTheme.Amber);
            return;
        }

        if (!await ConfirmDeviceTransferAsync() || _sessionToken != token || _state != ViewState.DeviceConflict)
            return;

        SetBusy(true);
        SetStatus(Copy("Отправляем запрос в поддержку…", "Sending the support request…"), DeyttTheme.Blue);
        const string message = "здравствуйте! на новом компьютере deytt./connect отвечает http 409 app_device_limit_reached (download/http_409). не получается освободить слот прежнего компьютера самостоятельно. прошу проверить и освободить только компьютерный слот; слот телефона и happ менять не нужно.";
        try
        {
            var thread = await _support.GetThreadAsync(token, _lifetime.Token);
            if (_sessionToken != token || _state != ViewState.DeviceConflict)
                return;

            if (thread.Ticket is { IsOpen: true } ticket)
                await _support.SendMessageAsync(token, ticket.Id, message, _lifetime.Token);
            else
                await _support.CreateTicketAsync(token, message, _lifetime.Token);

            _transferRequestSent = true;
            if (_state == ViewState.DeviceConflict)
                Render(ViewState.DeviceConflict, Copy(
                    "Запрос отправлен. После освобождения слота нажми «Повторить проверку».",
                    "Request sent. After the slot is freed, select “Retry the check”."), DeyttTheme.Mint);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is WindowsSupportException or HttpRequestException or TaskCanceledException or IOException)
        {
            if (_state == ViewState.DeviceConflict)
                Render(ViewState.DeviceConflict, Copy(
                    "Не удалось отправить обращение. Проверь интернет и повтори попытку.",
                    "Could not send the request. Check your connection and try again."), DeyttTheme.Coral);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task<bool> ConfirmDeviceTransferAsync()
    {
        var title = Copy("Запрос в поддержку", "Contact support");
        var confirm = _options.ConfirmAsync;
        if (confirm is null)
        {
            SetStatus(Copy("Подтверждение недоступно. Вернись и попробуй ещё раз позже.",
                "Confirmation is unavailable. Return and try again later."), DeyttTheme.Amber);
            return false;
        }

        try
        {
            return await confirm(
                title,
                Copy("Отправить обращение, чтобы освободить занятый слот компьютера? Слот телефона и Happ не изменится.",
                    "Send a request to free the occupied computer slot? Phone and Happ slots will not change."),
                Copy("Отправить обращение", "Send request"));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error) when (IsNonFatal(error))
        {
            SetStatus(Copy("Не удалось открыть подтверждение. Попробуй ещё раз.",
                "Could not open the confirmation. Please try again."), DeyttTheme.Coral);
            return false;
        }
    }

    private void BuildImportUrlView()
    {
        _body.Children.Add(DeyttTheme.TextBlock(Copy("Ссылка подписки", "Subscription link"), 13,
            DeyttTheme.Text, FontWeight.SemiBold));
        _body.Children.Add(DeyttTheme.TextBlock(Copy(
            "Вставь ссылку DEYTT. Она должна начинаться с https://getmy.deytt.space/sub/token/ или https://deytt.space/sub/token/.",
            "Paste a DEYTT link. It must start with https://getmy.deytt.space/sub/token/ or https://deytt.space/sub/token/."),
            14, DeyttTheme.Text));
        _urlInput = CreateInput("https://getmy.deytt.space/sub/token/…", 50);
        _urlInput.MaxLength = 4096;
        _urlInput.Text = _resolvedImportUrl;
        _urlInput.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
                _ = ImportUrlAsync(_urlInput.Text);
        };
        _body.Children.Add(_urlInput);
        _body.Children.Add(BuildPrimary(Copy("Загрузить маршруты", "Load routes"), () => _ = ImportUrlAsync(_urlInput.Text)));
        _body.Children.Add(BuildTextButton(Copy("Вернуться ко входу через Telegram", "Back to Telegram sign-in"),
            () => Render(ViewState.Username)));
    }

    private void BuildSuccessView()
    {
        if (_payload is null || _subscription is null || _selectedRoute is null)
            return;

        var accountName = _payload.Account?.FirstName is { Length: > 0 } name
            ? name
            : _payload.Account?.Username;
        var readiness = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        readiness.Children.Add(DeyttTheme.TextBlock(Copy(
            accountName is { Length: > 0 } ? $"Готово, {accountName}." : "Подписка готова.",
            accountName is { Length: > 0 } ? $"You're all set, {accountName}." : "Your subscription is ready."),
            15, DeyttTheme.Text, FontWeight.SemiBold));
        readiness.Children.Add(DeyttTheme.TextBlock(Copy(
            "Выбери первый маршрут. Его и профиль подписки приложение получит при продолжении.",
            "Choose your first route. The app will import it and your subscription profile when you continue."),
            12, DeyttTheme.Muted));
        _body.Children.Add(DeyttTheme.DialogPanel(readiness, 16, new Thickness(16, 14)));

        var routeList = new StackPanel { Spacing = 8 };
        foreach (var route in _subscription.Routes)
            routeList.Children.Add(BuildRouteChoice(route));
        _body.Children.Add(new ScrollViewer
        {
            MaxHeight = 265,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = routeList,
        });
        _body.Children.Add(BuildPrimary(Copy("Импортировать подписку", "Import subscription"), () => _ = CompleteImportAsync()));
        _body.Children.Add(DeyttTheme.TextBlock(Copy(
            "Выбранный маршрут можно изменить позже в разделе маршрутов.",
            "You can change the selected route later in Routes."),
            11, DeyttTheme.Muted));
    }

    private Button BuildRouteChoice(WindowsRoute route)
    {
        var isSelected = _selectedRoute?.Id == route.Id;
        var details = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(DeyttTheme.TextBlock(GetRouteTitle(route), 14,
            DeyttTheme.Text, FontWeight.SemiBold));
        details.Children.Add(DeyttTheme.TextBlock(
            route.Protocol == "AUTO" ? GetRouteProtocol(route) : $"{GetRouteProtocol(route)}  ·  {route.CountryCode}",
            11, DeyttTheme.Muted));

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
        row.Children.Add(RouteFlagVisual.Create(route.CountryCode, 34, 24));
        Grid.SetColumn(details, 1);
        row.Children.Add(details);
        return DeyttTheme.DialogChoice(row, isSelected, () =>
        {
            _selectedRoute = route;
            Render(ViewState.Success, Copy($"Выбран маршрут «{GetRouteTitle(route)} · {GetRouteProtocol(route)}».",
                $"Selected route: {GetRouteTitle(route)} · {GetRouteProtocol(route)}."), DeyttTheme.Mint);
        });
    }

    private Border BuildPrimary(string label, Action action)
    {
        var text = DeyttTheme.TextBlock(label, 15, Colors.White, FontWeight.SemiBold, wrap: false);
        text.HorizontalAlignment = HorizontalAlignment.Stretch;
        text.TextAlignment = TextAlignment.Center;
        var surface = DeyttTheme.DialogPrimaryButton(text, action);
        var button = (Button)surface.Child!;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.MinHeight = 52;
        _primaryButton = button;
        _primaryLabel = text;
        surface.MinHeight = 52;
        return surface;
    }

    private Button BuildTextButton(string label, Action action)
    {
        var button = DeyttTheme.Action(
            DeyttTheme.TextBlock(label, 13, DeyttTheme.DialogAccent, FontWeight.SemiBold), action);
        DeyttTheme.StyleDialogButton(button);
        button.Foreground = DeyttTheme.Brush(DeyttTheme.DialogAccent);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.MinHeight = 36;
        return button;
    }

    private static TextBox CreateInput(string placeholder, double minHeight)
    {
        var input = new TextBox
        {
            PlaceholderText = placeholder,
            MinHeight = minHeight,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        DeyttTheme.StyleDialogInput(input);
        input.MinHeight = minHeight;
        return input;
    }

    private Control BuildHeader()
    {
        var heading = new StackPanel { Spacing = 9 };
        var brandLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        using (var icon = AssetLoader.Open(new Uri("avares://DeyttConnect.Windows/Assets/deyttconnect.ico")))
            brandLine.Children.Add(new Image
            {
                Source = new Bitmap(icon),
                Width = 34,
                Height = 34,
                Stretch = Stretch.Uniform,
            });
        brandLine.Children.Add(DeyttTheme.TextBlock("deytt./connect", 13, DeyttTheme.DialogAccent,
            FontWeight.SemiBold, wrap: false));
        heading.Children.Add(brandLine);
        heading.Children.Add(_headline);
        heading.Children.Add(_intro);

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 14,
        };
        Grid.SetColumn(heading, 0);
        header.Children.Add(heading);

        if (_options.AllowCancel)
        {
            var backButton = BuildTextButton(Copy("← Назад", "← Back"), Cancel);
            backButton.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(backButton, 1);
            header.Children.Add(backButton);
        }
        return header;
    }

    private Control BuildSteps()
    {
        var progress = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            ColumnSpacing = 8,
        };
        for (var index = 0; index < _stepBars.Length; index++)
        {
            var segment = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = DeyttTheme.Brush(DeyttTheme.Line),
            };
            _stepBars[index] = segment;
            Grid.SetColumn(segment, index);
            progress.Children.Add(segment);
        }

        var labels = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            ColumnSpacing = 8,
            Margin = new Thickness(0, 8, 0, 0),
        };
        var values = new[] { Copy("telegram", "telegram"), Copy("подписка", "subscription"), Copy("маршрут", "route") };
        for (var index = 0; index < values.Length; index++)
        {
            var label = DeyttTheme.TextBlock(values[index], 12, DeyttTheme.Muted,
                FontWeight.Medium, wrap: false);
            _stepLabels[index] = label;
            Grid.SetColumn(label, index);
            labels.Children.Add(label);
        }
        return new StackPanel { Spacing = 0, Children = { progress, labels } };
    }

    private void SetHeader(ViewState state)
    {
        (_headline.Text, _intro.Text) = state switch
        {
            ViewState.Username => (_language == "en" ? "Set up ./Connect" : "Подключите ./Connect",
                Copy("Войдите через Telegram, чтобы загрузить подписку и выбрать первый маршрут.",
                    "Sign in with Telegram to load your subscription and choose the first route.")),
            ViewState.Code => (Copy("Подтвердите вход", "Confirm sign-in"),
                Copy("Одноразовый код связывает приложение с вашим Telegram-аккаунтом.",
                    "A one-time code links this app to your Telegram account.")),
            ViewState.DeviceConflict => (Copy("Нужен свободный слот компьютера", "A computer slot is needed"),
                Copy("Управляйте своими устройствами Connect в Telegram-боте.",
                    "Manage your Connect devices in the Telegram bot.")),
            ViewState.Refreshing => (Copy("Загружаем данные", "Loading your data"),
                Copy("Сверяем аккаунт и получаем готовые маршруты подписки.",
                    "Checking your account and loading subscription routes.")),
            ViewState.RefreshError => (Copy("Не удалось обновить", "Could not refresh"),
                Copy("Сохранённый сеанс можно использовать для следующей попытки.",
                    "Your saved session is ready for another attempt.")),
            ViewState.NoSubscription => (Copy("Подписка не найдена", "No subscription found"),
                Copy("Подключите аккаунт с подпиской или импортируйте ссылку.",
                    "Sign in to an account with a subscription or import a link.")),
            ViewState.ImportUrl or ViewState.ImportingUrl => (Copy("Импорт подписки", "Import subscription"),
                Copy("Ссылка подготовит профиль для первого маршрута.",
                    "The link will load a profile for your first route.")),
            ViewState.Success => (Copy("Маршруты готовы", "Routes are ready"),
                Copy("Выберите маршрут, чтобы завершить настройку подписки.",
                    "Choose a route to finish setting up your subscription.")),
            _ => (_language == "en" ? "Set up ./Connect" : "Подключите ./Connect",
                Copy("Войдите через Telegram, чтобы загрузить подписку и выбрать первый маршрут.",
                    "Sign in with Telegram to load your subscription and choose the first route.")),
        };
        _headline.Text = _headline.Text.ToLowerInvariant();
        _intro.Text = _intro.Text.ToLowerInvariant();
    }

}
