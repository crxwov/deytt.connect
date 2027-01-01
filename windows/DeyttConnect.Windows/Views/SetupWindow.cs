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

/// <param name="progress">Reports the stage identifiers download, validate, awg, or save.</param>
public delegate Task<SetupSubscriptionPayload> SetupUrlImportHandler(
    string subscriptionUrl,
    IProgress<string> progress,
    CancellationToken cancellationToken);

public delegate Task SetupImportCommitHandler(
    SetupWindowResult result,
    CancellationToken cancellationToken);

public sealed record SetupWindowOptions
{
    public TelegramApiClient? ApiClient { get; init; }
    /// <summary>UI language: "ru" or "en". Missing or unsupported values use Russian.</summary>
    public string Language { get; init; } = "ru";
    public string? InitialImportUrl { get; init; }
    public bool RestoreExistingSession { get; init; } = true;
    /// <summary>Only an existing usable subscription may leave setup without importing.</summary>
    public bool AllowCancel { get; init; } = true;
    /// <summary>Keep the current account intact until a fresh pairing imports usable routes.</summary>
    public bool DeferSessionSaveUntilImport { get; init; }
    public SetupUrlImportHandler? ImportUrlAsync { get; init; }
    public SetupImportCommitHandler? CommitImportAsync { get; init; }
    /// <summary>Host-owned confirmation callback: title, message, and primary-button label.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmAsync { get; init; }
    /// <summary>Notifies the host when the user selects "material" or "classic" interface style.</summary>
    public Action<string>? InterfaceStyleChanged { get; init; }
}

public sealed record SetupSubscriptionPayload(
    string? SessionToken,
    TelegramAccount? Account,
    TelegramKeysSnapshot Subscription,
    string? SubscriptionUrl = null);

public sealed record SetupWindowResult(
    SetupSubscriptionPayload Payload,
    WindowsRoute SelectedRoute);

public sealed class SetupWindowCompletedEventArgs(SetupWindowResult result) : EventArgs
{
    public SetupWindowResult Result { get; } = result;
}

internal sealed class SetupImportCommitGate
{
    private int _inProgress;

    public bool TryEnter() => Interlocked.CompareExchange(ref _inProgress, 1, 0) == 0;

    public void Exit() => Volatile.Write(ref _inProgress, 0);
}

/// <summary>
/// Hostable Telegram sign-in and subscription import flow. The host owns committing
/// the returned profile into its active route/tunnel state through CommitImportAsync.
/// </summary>
public sealed partial class SetupWindow : UserControl
{
    private enum ViewState
    {
        Username,
        Code,
        Refreshing,
        RefreshError,
        NoSubscription,
        DeviceConflict,
        ImportUrl,
        ImportingUrl,
    }

    private static readonly Regex ImportTokenPattern = new("^[A-Za-z0-9_-]{32,128}$", RegexOptions.CultureInvariant);

    private readonly SetupWindowOptions _options;
    private readonly TelegramApiClient _api;
    private readonly WindowsSupportClient _support = new();
    private readonly string _language;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SetupImportCommitGate _importCommitGate = new();
    private Task? _activationTask;
    private readonly StackPanel _body = new() { Spacing = 14 };
    private readonly StackPanel _content;
    private readonly TextBlock _headline;
    private readonly TextBlock _intro;
    private readonly Border _card;
    private StackPanel? _heading;
    private Border? _stateIconTile;
    private Grid? _titleRow;
    private TextBlock? _brand;
    private readonly Border _statusPanel;
    private readonly Border _statusDot;
    private readonly TextBlock _statusText;
    private readonly Border[] _stepBars = new Border[2];
    private readonly TextBlock[] _stepLabels = new TextBlock[2];
    private Button? _materialStyleButton;
    private Button? _classicStyleButton;
    private string _statusMessage = "";
    private Color _statusColor = DeyttTheme.Muted;
    private bool _isMaterialStyle;

    private ViewState _state = ViewState.Username;
    private TextBox? _usernameInput;
    private TextBox? _codeInput;
    private TextBox? _urlInput;
    private Button? _primaryButton;
    private TextBlock? _primaryLabel;
    private string _username = "";
    private string _challenge = "";
    private string _botUrl = "";
    private string? _sessionToken;
    private TelegramAccount? _account;
    private TelegramKeysSnapshot? _subscription;
    private SetupSubscriptionPayload? _payload;
    private WindowsRoute? _selectedRoute;
    private string? _resolvedImportUrl;
    private bool _busy;
    private bool _transferRequestSent;
    private bool _completed;
    private bool _backRequested;
    private bool _showBotButton;

    public SetupWindow(SetupWindowOptions? options = null)
    {
        _options = options ?? new SetupWindowOptions();
        _isMaterialStyle = DeyttTheme.IsMaterial;
        Resources["AppFocusBrush"] = DeyttTheme.Brush(AccentColor);
        _api = _options.ApiClient ?? new TelegramApiClient();
        _language = string.Equals(_options.Language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";

        _headline = DeyttTheme.TextBlock(_language == "en" ? "Set up ./Connect" : "Подключите ./Connect", 26, DeyttTheme.Text, FontWeight.Bold,
            DeyttTheme.Unbounded);
        _intro = DeyttTheme.TextBlock(
            Copy("Войдите через Telegram, чтобы загрузить подписку.",
                "Sign in with Telegram to load your subscription."),
            14, DeyttTheme.Muted);
        _statusText = DeyttTheme.TextBlock("", 13, DeyttTheme.Muted);
        _statusDot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = DeyttTheme.Brush(DeyttTheme.IsMaterial ? DeyttTheme.Blue : DeyttTheme.Mint),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusContent = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 10,
        };
        Grid.SetColumn(_statusText, 1);
        statusContent.Children.Add(_statusDot);
        statusContent.Children.Add(_statusText);
        _statusPanel = DeyttTheme.DialogPanel(statusContent, 14, new Thickness(14, 12));
        _statusPanel.IsVisible = false;

        var header = BuildHeader();
        var steps = BuildSteps();
        _content = new StackPanel
        {
            Spacing = 18,
            MaxWidth = 620,
            Children =
            {
                header,
                steps,
                _statusPanel,
                _body,
            },
        };
        _card = DeyttTheme.DialogCard(_content, DeyttTheme.IsMaterial ? 24 : 25, new Thickness(24));
        _card.MaxWidth = 680;
        _card.HorizontalAlignment = HorizontalAlignment.Stretch;
        _card.VerticalAlignment = VerticalAlignment.Center;
        _card.Margin = new Thickness(22);
        ApplyVisualStyle();

        // MainWindow already scrolls PageHost. A nested scroll viewer here measures the
        // centered card against unbounded height and leaves it below the compact viewport.
        Content = _card;

        KeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape)
                return;
            Cancel();
            args.Handled = true;
        };

        Render(ViewState.Username);
    }

    /// <summary>Raised when the user asks the host to leave the setup flow.</summary>
    public event EventHandler? BackRequested;

    public event EventHandler<SetupWindowCompletedEventArgs>? Completed;

    /// <summary>The result becomes available after the import callback succeeds.</summary>
    public SetupWindowResult? Result { get; private set; }

    private void SelectInterfaceStyle(bool material)
    {
        if (_isMaterialStyle == material)
            return;

        var usernameDraft = _usernameInput?.Text;
        var codeDraft = _codeInput?.Text;
        var urlDraft = _urlInput?.Text;
        var previousPrimary = DeyttTheme.Blue;
        var previousAccent = DeyttTheme.DialogAccent;
        var previousSuccess = DeyttTheme.Mint;
        var previousWarning = DeyttTheme.Amber;
        var previousError = DeyttTheme.Coral;
        var previousMuted = DeyttTheme.Muted;
        _isMaterialStyle = material;
        DeyttTheme.IsMaterial = material;
        _options.InterfaceStyleChanged?.Invoke(material ? "material" : "classic");
        if (_statusColor == previousPrimary || _statusColor == previousAccent)
            _statusColor = AccentColor;
        else if (_statusColor == previousSuccess)
            _statusColor = DeyttTheme.Mint;
        else if (_statusColor == previousWarning)
            _statusColor = DeyttTheme.Amber;
        else if (_statusColor == previousError)
            _statusColor = DeyttTheme.Coral;
        else if (_statusColor == previousMuted)
            _statusColor = DeyttTheme.Muted;

        ApplyVisualStyle();
        Render(_state, _statusMessage, _statusColor, _showBotButton);
        if (usernameDraft is not null && _usernameInput is not null)
            _usernameInput.Text = usernameDraft;
        if (codeDraft is not null && _codeInput is not null)
            _codeInput.Text = codeDraft;
        if (urlDraft is not null && _urlInput is not null)
            _urlInput.Text = urlDraft;
    }

    private void ApplyVisualStyle()
    {
        var material = DeyttTheme.IsMaterial;
        _card.Background = DeyttTheme.Brush(material ? DeyttTheme.Surface : DeyttTheme.Surface2);
        _card.BorderBrush = DeyttTheme.Brush(DeyttTheme.Line);
        _card.BorderThickness = new Thickness(material ? 0 : 1);
        _card.CornerRadius = new CornerRadius(material ? 24 : 25);
        _card.BoxShadow = new BoxShadows(new BoxShadow
        {
            Blur = material ? 28 : 34,
            Spread = material ? 0 : 1,
            OffsetY = material ? 8 : 12,
            Color = Color.Parse(DeyttTheme.IsDark
                ? material ? "#52000000" : "#72000000"
                : material ? "#1A000000" : "#22000000"),
        });
        _content.Spacing = material ? 24 : 18;
        _body.Spacing = material ? 16 : 14;
        _headline.FontSize = material ? 24 : 26;
        _headline.FontFamily = material ? DeyttTheme.InterTight : DeyttTheme.Unbounded;
        _headline.FontWeight = material ? FontWeight.SemiBold : FontWeight.Bold;
        _intro.FontSize = material ? 15 : 14;
        if (_heading is not null)
            _heading.Spacing = material ? 12 : 9;
        if (_titleRow is not null)
            _titleRow.ColumnSpacing = material ? 16 : 0;
        _statusPanel.Background = DeyttTheme.DialogSurface;
        _statusPanel.BorderBrush = DeyttTheme.Brush(DeyttTheme.DialogLine);
        _statusPanel.CornerRadius = new CornerRadius(material ? 16 : 14);
        _statusPanel.Padding = new Thickness(material ? 16 : 14, material ? 14 : 12);
        _statusDot.Background = DeyttTheme.Brush(material ? AccentColor : DeyttTheme.Mint);
        if (_brand is not null)
            _brand.Foreground = DeyttTheme.Brush(AccentColor);
        if (_stateIconTile is not null)
        {
            _stateIconTile.IsVisible = material;
            _stateIconTile.Background = DeyttTheme.Brush(DeyttTheme.Background);
            _stateIconTile.BorderBrush = DeyttTheme.Brush(DeyttTheme.Line);
        }
        Resources["AppFocusBrush"] = DeyttTheme.Brush(AccentColor);
        UpdateStyleChoiceVisuals();
    }

    private void UpdateStyleChoiceVisuals()
    {
        StyleInterfaceButton(_materialStyleButton, _isMaterialStyle);
        StyleInterfaceButton(_classicStyleButton, !_isMaterialStyle);
    }

    private static void StyleInterfaceButton(Button? button, bool selected)
    {
        if (button is null || button.Content is not Border surface || surface.Child is not TextBlock label)
            return;

        var material = DeyttTheme.IsMaterial;
        surface.Background = selected
            ? DeyttTheme.Brush(material ? DeyttTheme.Selected : DeyttTheme.DialogSelected)
            : material ? DeyttTheme.Brush(DeyttTheme.Surface2) : DeyttTheme.DialogSurface;
        surface.BorderBrush = DeyttTheme.Brush(selected
            ? material ? DeyttTheme.SelectedLine : DeyttTheme.DialogSelectionLine
            : material ? DeyttTheme.Line : DeyttTheme.DialogLine);
        label.Foreground = DeyttTheme.Brush(selected
            ? material ? DeyttTheme.OnSelected : DeyttTheme.Text
            : DeyttTheme.Muted);
    }

    /// <summary>
    /// Starts initial-link processing or saved-session restoration once. Call on the UI thread
    /// whenever the host activates this view; repeated calls return the same task.
    /// </summary>
    public Task ActivateAsync()
    {
        if (!Dispatcher.UIThread.CheckAccess())
            throw new InvalidOperationException("SetupWindow must be activated on the UI thread.");
        if (_backRequested)
            throw new InvalidOperationException("A cancelled setup view cannot be activated again.");

        return _activationTask ??= ActivateCoreAsync();
    }

    /// <summary>Cancels in-flight setup work and asks the host to leave this view once.</summary>
    public void Cancel()
    {
        if (!_options.AllowCancel)
            return;
        Abort();
    }

    /// <summary>Stops pending work when the host closes, including mandatory first-run setup.</summary>
    internal void Abort()
    {
        if (_backRequested || _completed)
            return;

        _backRequested = true;
        _lifetime.Cancel();
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Accepts a first-party subscription URL or an Android-compatible
    /// deytt.connect://import?url=... deep link.
    /// </summary>
    public static bool TryGetSubscriptionUrl(string? rawValue, out string subscriptionUrl)
    {
        subscriptionUrl = "";
        if (string.IsNullOrWhiteSpace(rawValue) || rawValue.Length > 4096)
            return false;

        var candidate = rawValue.Trim();
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var deepLink) &&
            deepLink.Scheme.Equals("deytt.connect", StringComparison.OrdinalIgnoreCase))
        {
            if (!deepLink.Host.Equals("import", StringComparison.OrdinalIgnoreCase))
                return false;
            candidate = ReadDeepLinkParameter(deepLink.Query, "url") ??
                       ReadDeepLinkParameter(deepLink.Query, "subscription") ?? "";
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return false;

        var host = uri.Host.TrimEnd('.');
        var allowedHost = host.Equals("deytt.space", StringComparison.OrdinalIgnoreCase) ||
                          host.EndsWith(".deytt.space", StringComparison.OrdinalIgnoreCase);
        var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !allowedHost || uri.UserInfo.Length != 0 || uri.Port != 443 || uri.Fragment.Length != 0 ||
            path.Length != 3 || path[0] != "sub" || path[1] != "token" ||
            !ImportTokenPattern.IsMatch(path[2]))
            return false;

        subscriptionUrl = uri.AbsoluteUri;
        return true;
    }

    private async Task ActivateCoreAsync()
    {
        if (_options.InitialImportUrl is { Length: > 0 } initialUrl)
        {
            if (!TryGetSubscriptionUrl(initialUrl, out var parsedUrl))
            {
                Render(ViewState.ImportUrl, Copy("Ссылка подписки недействительна. Проверь её и попробуй снова.",
                    "The subscription link is invalid. Check it and try again."), DeyttTheme.Coral);
                return;
            }
            _resolvedImportUrl = parsedUrl;
            if (_options.ImportUrlAsync is null)
            {
                Render(ViewState.ImportUrl,
                    Copy("Ссылка распознана. Для импорта хосту нужно передать обработчик ImportUrlAsync.",
                        "Link recognized. The host must provide ImportUrlAsync to import it."), DeyttTheme.Amber);
                _urlInput!.Text = parsedUrl;
                return;
            }
            await ImportUrlAsync(parsedUrl);
            return;
        }

        if (_options.RestoreExistingSession)
            await RestoreSessionAsync();
        else
            FocusLater(_usernameInput);
    }

    private async Task RestoreSessionAsync()
    {
        string? token;
        try
        {
            token = WindowsSessionStore.Load();
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Render(ViewState.Username, Copy("Не удалось прочитать сохранённый сеанс. Войди через Telegram ещё раз.",
                "Could not read the saved session. Sign in with Telegram again."), DeyttTheme.Amber);
            return;
        }

        if (token is null)
            return;

        _sessionToken = token;
        await RefreshSubscriptionAsync(token);
    }

    private async Task StartPairingAsync()
    {
        if (_busy)
            return;
        if (!TelegramApiClient.TryNormalizeUsername(_usernameInput?.Text ?? _username, out var username))
        {
            SetStatus(Copy("Введи @username: от 5 до 32 латинских букв, цифр или знаков подчёркивания.",
                "Enter @username: 5 to 32 Latin letters, digits, or underscores."), DeyttTheme.Amber);
            _usernameInput?.Focus();
            return;
        }
        _username = username;
        if (_usernameInput is not null)
            _usernameInput.Text = username;

        SetBusy(true);
        Render(ViewState.Refreshing, Copy("Создаём защищённый запрос на вход…", "Starting secure sign-in…"), DeyttTheme.Blue);
        try
        {
            var pairing = await _api.StartPairingAsync(_username, _lifetime.Token);
            _challenge = pairing.Challenge;
            _botUrl = pairing.BotUrl;
            var needsBotStart = pairing.Delivery != "sent";
            Render(ViewState.Code,
                pairing.Delivery switch
                {
                    "sent" => Copy("Код отправлен в Telegram. Введи его ниже.", "The code was sent in Telegram. Enter it below."),
                    "delivery_failed" => Copy("Не удалось доставить код. Открой бота и запроси код ещё раз.",
                        "The code could not be delivered. Open the bot and request another code."),
                    _ => Copy("Открой бота, чтобы начать чат, затем введи код из сообщения.",
                        "Open the bot to start a chat, then enter the code from its message."),
                },
                pairing.Delivery == "sent" ? DeyttTheme.Blue : DeyttTheme.Amber,
                showBotButton: needsBotStart);
            FocusLater(_codeInput);
        }
        catch (TelegramApiException error)
        {
            if (IsDeviceSlotConflict(error))
                Render(ViewState.DeviceConflict, Copy(
                    "Слот компьютера занят. Отключите прежний компьютер Connect в Telegram-боте и повторите вход.",
                    "The computer slot is in use. Disconnect the previous Connect computer in the Telegram bot and sign in again."),
                    DeyttTheme.Amber);
            else
                Render(ViewState.Username, PairingError(error), ErrorColor(error));
        }
        catch (HttpRequestException)
        {
            Render(ViewState.Username, Copy("Не удалось связаться с сервером. Проверь интернет и повтори.",
                "Could not reach the server. Check your connection and retry."), DeyttTheme.Coral);
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            Render(ViewState.Username, Copy("Запрос занял слишком много времени. Повтори попытку.",
                "The request timed out. Please try again."), DeyttTheme.Coral);
        }
        catch (Exception error) when (_lifetime.IsCancellationRequested && IsNonFatal(error))
        {
            // The host has left the setup view, so there is no UI left to update.
        }
        catch (Exception error) when (IsNonFatal(error))
        {
            Render(ViewState.Username, Copy("Не удалось обработать ответ сервера. Попробуй ещё раз.",
                "Could not process the server response. Please try again."), DeyttTheme.Coral);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task VerifyPairingAsync()
    {
        if (_busy)
            return;
        var code = _codeInput?.Text?.Trim() ?? "";
        if (code.Length != 6 || code.Any(character => character is < '0' or > '9'))
        {
            SetStatus(Copy("Введи шестизначный код из Telegram.", "Enter the six-digit code from Telegram."), DeyttTheme.Amber);
            _codeInput?.Focus();
            return;
        }

        SetBusy(true);
        Render(ViewState.Refreshing, Copy("Проверяем код…", "Verifying the code…"), DeyttTheme.Blue);
        var pairingStage = "verify";
        try
        {
            var paired = await _api.VerifyPairingAsync(_challenge, code, _lifetime.Token);
            pairingStage = "save_session";
            try
            {
                if (!_options.DeferSessionSaveUntilImport)
                    WindowsSessionStore.Save(paired.Token);
            }
            catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
            {
                Render(ViewState.Code, Copy("Не удалось безопасно сохранить сеанс. Повтори подтверждение.",
                    "Could not securely save the session. Please confirm again."), DeyttTheme.Coral);
                return;
            }

            _sessionToken = paired.Token;
            _account = paired.Account;
            pairingStage = "load_subscription";
            await RefreshSubscriptionAsync(paired.Token, paired.Account);
        }
        catch (TelegramApiException error)
        {
            if (IsDeviceSlotConflict(error))
            {
                Render(ViewState.DeviceConflict, Copy(
                    "Слот компьютера занят. Отключите прежний компьютер Connect в Telegram-боте и повторите вход.",
                    "The computer slot is in use. Disconnect the previous Connect computer in the Telegram bot and sign in again."),
                    DeyttTheme.Amber);
            }
            else
            {
                Render(ViewState.Code, PairingError(error), ErrorColor(error), showBotButton: _botUrl.Length > 0);
            }
        }
        catch (HttpRequestException)
        {
            Render(ViewState.Code, Copy("Не удалось связаться с сервером. Проверь интернет и повтори.",
                "Could not reach the server. Check your connection and retry."), DeyttTheme.Coral,
                showBotButton: _botUrl.Length > 0);
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            Render(ViewState.Code, Copy("Запрос занял слишком много времени. Повтори попытку.",
                "The request timed out. Please try again."), DeyttTheme.Coral,
                showBotButton: _botUrl.Length > 0);
        }
        catch (Exception error) when (_lifetime.IsCancellationRequested && IsNonFatal(error))
        {
            // The host has left the setup view, so there is no UI left to update.
        }
        catch (Exception error) when (IsNonFatal(error))
        {
            var diagnostic = $"{pairingStage}/{error.GetType().Name}/{DiagnosticOrigin(error)}/0x{error.HResult:X8}";
            System.Diagnostics.Trace.TraceError("Telegram pairing flow failed ({0}).", diagnostic);
            Render(ViewState.Code, Copy(
                $"Не удалось завершить вход. Диагностика: {diagnostic}. Это не подтверждает, что код неверный. Запроси новый код.",
                $"Could not finish sign-in. Diagnostic: {diagnostic}. This does not mean the code is wrong. Request a new code."), DeyttTheme.Coral,
                showBotButton: _botUrl.Length > 0);
        }
        finally
        {
            SetBusy(false);
        }
    }

}

