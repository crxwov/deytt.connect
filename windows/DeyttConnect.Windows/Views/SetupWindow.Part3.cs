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
                _ = RefreshSubscriptionAsync(token);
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
        var expired = _account?.Subscription?.IsExpired == true;
        _body.Children.Add(DeyttTheme.TextBlock(expired
            ? Copy(
                "Срок действия подписки закончился. Продли её в Telegram-боте и нажми «Обновить подписку» или импортируй ссылку.",
                "Your subscription has expired. Renew it in the Telegram bot and click Refresh subscription, or import a link.")
            : Copy(
                "Активная подписка не найдена. Обнови аккаунт или импортируй ссылку подписки, если она у тебя есть.",
                "No active subscription was found. Refresh your account or import a subscription link."),
            13, DeyttTheme.Muted));
        _body.Children.Add(BuildPrimary(Copy("Обновить подписку", "Refresh subscription"), () =>
        {
            if (_sessionToken is { } token)
                _ = RefreshSubscriptionAsync(token);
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
                    _ = RefreshSubscriptionAsync(token);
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

    private Border BuildPrimary(string label, Action action)
    {
        var text = DeyttTheme.TextBlock(label, 15,
            DeyttTheme.IsMaterial ? DeyttTheme.OnPrimary : Colors.White, FontWeight.SemiBold, wrap: false);
        text.HorizontalAlignment = HorizontalAlignment.Stretch;
        text.TextAlignment = TextAlignment.Center;
        var surface = DeyttTheme.DialogPrimaryButton(text, action);
        var button = (Button)surface.Child!;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.MinHeight = DeyttTheme.IsMaterial ? 48 : 52;
        _primaryButton = button;
        _primaryLabel = text;
        surface.MinHeight = button.MinHeight;
        return surface;
    }

    private Button BuildTextButton(string label, Action action)
    {
        var button = DeyttTheme.Action(
            DeyttTheme.TextBlock(label, 13, AccentColor, FontWeight.SemiBold), action);
        DeyttTheme.StyleDialogButton(button);
        if (DeyttTheme.IsMaterial)
        {
            button.Background = DeyttTheme.Brush(Colors.Transparent);
            button.BorderBrush = DeyttTheme.Brush(Colors.Transparent);
            button.BorderThickness = new Thickness(0);
            button.CornerRadius = new CornerRadius(20);
            button.Padding = new Thickness(12, 8);
        }
        button.Foreground = DeyttTheme.Brush(AccentColor);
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
        if (DeyttTheme.IsMaterial)
        {
            input.Background = DeyttTheme.Brush(DeyttTheme.Surface2);
            input.Foreground = DeyttTheme.Brush(DeyttTheme.Text);
            input.BorderBrush = DeyttTheme.Brush(DeyttTheme.Line);
            input.SelectionBrush = DeyttTheme.Brush(DeyttTheme.SelectedLine);
            input.CaretBrush = DeyttTheme.Brush(DeyttTheme.Blue);
            input.GotFocus += (_, _) => input.BorderBrush = DeyttTheme.Brush(DeyttTheme.Blue);
            input.LostFocus += (_, _) => input.BorderBrush = DeyttTheme.Brush(DeyttTheme.Line);
        }
        input.MinHeight = minHeight;
        return input;
    }

    private Control BuildHeader()
    {
        var heading = new StackPanel { Spacing = DeyttTheme.IsMaterial ? 12 : 9 };
        _heading = heading;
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
        _brand = DeyttTheme.TextBlock("deytt./connect", 13, AccentColor,
            FontWeight.SemiBold, wrap: false);
        brandLine.Children.Add(_brand);

        var topLine = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(brandLine, 0);
        topLine.Children.Add(brandLine);
        if (_options.InterfaceStyleChanged is not null)
        {
            var styleChoices = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _materialStyleButton = BuildInterfaceStyleButton(true, Copy("material", "material"));
            _classicStyleButton = BuildInterfaceStyleButton(false, Copy("классика", "classic"));
            styleChoices.Children.Add(_materialStyleButton);
            styleChoices.Children.Add(_classicStyleButton);
            Grid.SetColumn(styleChoices, 1);
            topLine.Children.Add(styleChoices);
        }
        heading.Children.Add(topLine);
        var title = new StackPanel
        {
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _headline, _intro },
        };
        var stateIconTile = new Border
        {
            Width = 48,
            Height = 48,
            Background = DeyttTheme.Brush(DeyttTheme.Background),
            BorderBrush = DeyttTheme.Brush(DeyttTheme.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = DeyttTheme.IsMaterial,
        };
        _stateIconTile = stateIconTile;
        var titleRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = DeyttTheme.IsMaterial ? 16 : 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _titleRow = titleRow;
        Grid.SetColumn(title, 1);
        titleRow.Children.Add(stateIconTile);
        titleRow.Children.Add(title);
        heading.Children.Add(titleRow);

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

    private Button BuildInterfaceStyleButton(bool material, string label)
    {
        var text = DeyttTheme.TextBlock(label, 11, DeyttTheme.Muted, FontWeight.SemiBold, wrap: false);
        var surface = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 5),
            Child = text,
        };
        var button = DeyttTheme.Action(surface, () => SelectInterfaceStyle(material));
        button.Name = material ? "MaterialStyleChoice" : "ClassicStyleChoice";
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        button.MinHeight = 32;
        button.Padding = new Thickness(0);
        StyleInterfaceButton(button, material == _isMaterialStyle);
        return button;
    }

    private Control BuildSteps()
    {
        var progress = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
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
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 8,
            Margin = new Thickness(0, 8, 0, 0),
        };
        var values = new[] { Copy("telegram", "telegram"), Copy("подписка", "subscription") };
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
        if (_stateIconTile is not null)
        {
            var icon = state switch
            {
                ViewState.DeviceConflict => NavigationIconKind.Devices,
                ViewState.RefreshError => NavigationIconKind.Help,
                ViewState.Refreshing or ViewState.ImportingUrl or ViewState.NoSubscription or
                    ViewState.ImportUrl => NavigationIconKind.Routes,
                _ => NavigationIconKind.Profile,
            };
            _stateIconTile.Child = new NavigationIcon(icon, selected: true);
            Avalonia.Automation.AutomationProperties.SetName(_stateIconTile, state switch
            {
                ViewState.DeviceConflict => Copy("устройства", "devices"),
                ViewState.RefreshError => Copy("помощь", "help"),
                ViewState.Refreshing or ViewState.ImportingUrl => Copy("маршруты загружаются", "loading routes"),
                ViewState.NoSubscription or ViewState.ImportUrl => Copy("маршруты", "routes"),
                _ => Copy("telegram", "telegram"),
            });
        }
        (_headline.Text, _intro.Text) = state switch
        {
            ViewState.Username => (_language == "en" ? "Set up ./Connect" : "Подключите ./Connect",
                Copy("Войдите через Telegram, чтобы загрузить подписку.",
                    "Sign in with Telegram to load your subscription.")),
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
            ViewState.NoSubscription => _account?.Subscription?.IsExpired == true
                ? (Copy("Подписка истекла", "Subscription expired"),
                    Copy("Продлите подписку в Telegram-боте или импортируйте ссылку.",
                        "Renew your subscription in the Telegram bot or import a link."))
                : (Copy("Подписка не найдена", "No subscription found"),
                    Copy("Подключите аккаунт с подпиской или импортируйте ссылку.",
                        "Sign in to an account with a subscription or import a link.")),
            ViewState.ImportUrl or ViewState.ImportingUrl => (Copy("Импорт подписки", "Import subscription"),
                Copy("Ссылка загрузит профиль и маршруты подписки.",
                    "The link will load your subscription profile and routes.")),
            _ => (_language == "en" ? "Set up ./Connect" : "Подключите ./Connect",
                Copy("Войдите через Telegram, чтобы загрузить подписку.",
                    "Sign in with Telegram to load your subscription.")),
        };
        _headline.Text = _headline.Text.ToLowerInvariant();
        _intro.Text = _intro.Text.ToLowerInvariant();
    }

}
