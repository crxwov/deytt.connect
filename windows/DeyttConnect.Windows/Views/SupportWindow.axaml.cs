using System.Net;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DeyttConnect.Windows.Services;
using DeyttConnect.Windows.UI;

namespace DeyttConnect.Windows.Views;

public partial class SupportView : UserControl, IDisposable
{
    private enum SupportPage { Help, Thread, Terms, Privacy }

    private const int MaximumMessageLength = 4000;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(8);
    private readonly IWindowsSupportClient _client;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = RefreshInterval };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<Task<string?>> _onSignInRequested;
    private readonly Func<string, string, string, Task<bool>> _confirmAsync;
    private CancellationTokenSource? _activationLifetime;
    private CancellationTokenSource? _documentLoad;
    private string? _accessToken;
    private string _language;
    private SupportTicket? _ticket;
    private bool _busy;
    private bool _isActive;
    private bool _disposed;
    private bool _retrySend;
    private bool _retryNeedsConfirmation;
    private long? _accountId;
    private long? _reauthAccountId;
    private string? _reauthDraft;
    private string? _reauthUncertainText;
    private string? _uncertainSendText;
    private int? _uncertainTicketId;
    private int _uncertainBaselineCount;
    private bool _uncertainExistingTicket;
    private IReadOnlyList<SupportMessage> _threadMessages = [];
    private int _activationGeneration;
    private SupportPage _page = SupportPage.Thread;

    public SupportView()
        : this(null,
            static () => Task.FromResult<string?>(null),
            static (_, _, _) => Task.FromResult(false))
    {
    }

    public SupportView(
        string? accessToken,
        Func<Task<string?>> onSignInRequested,
        Func<string, string, string, Task<bool>> confirmAsync,
        string language = "ru",
        IWindowsSupportClient? client = null)
    {
        InitializeComponent();
        _client = client ?? new WindowsSupportClient();
        _accessToken = accessToken;
        _onSignInRequested = onSignInRequested ?? throw new ArgumentNullException(nameof(onSignInRequested));
        _confirmAsync = confirmAsync ?? throw new ArgumentNullException(nameof(confirmAsync));
        _language = language is "en" ? "en" : "ru";
        SetCopy();

        SupportNavButton.Click += (_, _) => ShowThread();
        HelpCenterButton.Click += (_, _) => ShowThread();
        HelpTermsButton.Click += async (_, _) => await ShowDocumentAsync(SupportDocumentKind.Terms);
        HelpPrivacyButton.Click += async (_, _) => await ShowDocumentAsync(SupportDocumentKind.Privacy);
        TermsNavButton.Click += async (_, _) => await ShowDocumentAsync(SupportDocumentKind.Terms);
        PrivacyNavButton.Click += async (_, _) => await ShowDocumentAsync(SupportDocumentKind.Privacy);
        TelegramNavButton.Click += (_, _) => OpenTelegram();
        RefreshButton.Click += async (_, _) => await RefreshCurrentPageAsync();
        RetryButton.Click += async (_, _) =>
        {
            if (_retryNeedsConfirmation)
                await ConfirmAmbiguousRetryAsync();
            else if (_retrySend)
                await SendMessageAsync();
            else
                await RefreshThreadAsync();
        };
        DocumentRetryButton.Click += async (_, _) => await LoadDocumentAsync(CurrentDocumentKind());
        SendButton.Click += async (_, _) => await SendMessageAsync();
        CloseTicketButton.Click += async (_, _) => await ConfirmAndCloseTicketAsync();
        SignInButton.Click += async (_, _) => await SignInAsync();
        BackButton.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        Composer.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
                CharacterCount.Text = $"{Composer.Text?.Length ?? 0} / {MaximumMessageLength}";
        };
        _refreshTimer.Tick += async (_, _) => await RefreshThreadAsync();
        KeyDown += OnKeyDown;
        ShowSignedOutState();
    }

    public event EventHandler? BackRequested;

    private bool IsRussian => _language == "ru";

    private bool IsActive => _isActive && !_disposed &&
        _activationLifetime is { IsCancellationRequested: false };

    private CancellationToken ActiveToken => IsActive
        ? _activationLifetime!.Token
        : new CancellationToken(canceled: true);

    private bool IsCurrentActivation(int generation) =>
        IsActive && _activationGeneration == generation;

    private bool IsCurrentOperation(int generation, string? accessToken) =>
        IsCurrentActivation(generation) &&
        string.Equals(_accessToken, accessToken, StringComparison.Ordinal);

    public void Activate(string? accessToken)
    {
        if (_disposed)
            return;

        if (_isActive && string.Equals(_accessToken, accessToken, StringComparison.Ordinal))
            return;

        if (_isActive)
            Deactivate();

        var accountChanged = !string.Equals(_accessToken, accessToken, StringComparison.Ordinal);
        _accessToken = accessToken;
        if (accountChanged)
            ResetAccountState();

        _activationLifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _activationGeneration++;
        _isActive = true;
        _busy = false;
        SetBusy(false);

        if (_page == SupportPage.Thread)
        {
            if (_accessToken is null)
            {
                ShowSignedOutState();
                SignInButton.Focus();
            }
            else
            {
                MessageScroll.IsVisible = true;
                SignedOutPanel.IsVisible = false;
                ComposerCard.IsVisible = true;
                RetryButton.IsVisible = true;
                _ = LoadAccountIdentityAsync(_accessToken, _activationGeneration);
                _ = RefreshThreadAsync();
                _refreshTimer.Start();
            }
        }
        else if (_page is SupportPage.Terms or SupportPage.Privacy)
        {
            _ = LoadDocumentAsync(CurrentDocumentKind());
        }
        else
            ShowHelpIndex();
    }

    public void Deactivate()
    {
        if (!_isActive)
            return;

        _isActive = false;
        _activationGeneration++;
        _refreshTimer.Stop();
        _documentLoad?.Cancel();
        _documentLoad = null;
        _activationLifetime?.Cancel();
        _activationLifetime?.Dispose();
        _activationLifetime = null;
        _busy = false;
        SetBusy(false);

        if (_page is SupportPage.Terms or SupportPage.Privacy)
        {
            DocumentStatus.Text = T("Загрузка приостановлена до возвращения на экран.", "Loading paused until you return to this screen.");
            DocumentStatus.Foreground = DeyttTheme.Brush(DeyttTheme.Muted);
            DocumentRetryButton.IsVisible = true;
            DocumentRetryButton.IsEnabled = true;
        }
    }

    public async Task<bool> ConfirmDiscardDraftAsync()
    {
        var draft = Composer.Text?.Trim();
        if (string.IsNullOrEmpty(draft))
            return true;

        return await ConfirmAsync(
            T("Закрыть приложение?", "Close the app?"),
            T("Черновик сообщения будет удалён.", "Your unsent message draft will be discarded."),
            T("Закрыть", "Close"));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Deactivate();
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void SetCopy()
    {
        RefreshButton.IsVisible = _page != SupportPage.Help;
        SupportNavButton.Content = NavContent("◉", T("Поддержка", "Support"), _page == SupportPage.Thread);
        TermsNavButton.Content = NavContent("§", T("Условия", "Terms"), _page == SupportPage.Terms);
        PrivacyNavButton.Content = NavContent("◇", T("Приватность", "Privacy"), _page == SupportPage.Privacy);
        TelegramNavButton.Content = NavContent("↗", T("Открыть Telegram", "Open Telegram"), false);
        HeaderKicker.Text = _page switch
        {
            SupportPage.Thread => "SUPPORT",
            SupportPage.Help => "HELP CENTER",
            _ => "DOCUMENTS",
        };
        HeaderTitle.Text = _page switch
        {
            SupportPage.Terms => T("Условия использования", "Terms of use"),
            SupportPage.Privacy => T("Конфиденциальность", "Privacy"),
            SupportPage.Help => T("Помощь и документы", "Help and documents"),
            _ => T("Поддержка", "Support"),
        };
        HelpIntro.Text = T("Выберите раздел. Для документов вход в Telegram не требуется.",
            "Choose a section. Telegram sign-in is not required for documents.");
        HelpCenterTitle.Text = T("Центр помощи", "Help center");
        HelpCenterSubtitle.Text = T("Написать в поддержку и посмотреть обращения",
            "Contact support and view your tickets");
        HelpTermsTitle.Text = T("Условия использования", "Terms of use");
        HelpTermsSubtitle.Text = T("Пользовательское соглашение", "User agreement");
        HelpPrivacyTitle.Text = T("Конфиденциальность", "Privacy");
        HelpPrivacySubtitle.Text = T("Политика обработки данных", "Data policy");
        RefreshButton.Content = T("Обновить", "Refresh");
        BackButton.Content = T("Назад", "Back");
        if (_uncertainSendText is not null)
            SetUncertainRetryAction();
        else
            SetRetryAction(_retrySend);
        DocumentRetryButton.Content = T("Повторить", "Retry");
        ComposerLabel.Text = T("СООБЩЕНИЕ КОМАНДЕ", "MESSAGE THE TEAM");
        Composer.PlaceholderText = T("Опишите вопрос минимум в пяти символах", "Describe the issue in at least five characters");
        CloseTicketButton.Content = T("Закрыть обращение", "Close ticket");
        SendButton.Content = T("Отправить · Ctrl+Enter", "Send · Ctrl+Enter");
        SignInButton.Content = T("Подключить Telegram", "Connect Telegram");
        SignInDescription.Text = T(
            "Подключите Telegram, чтобы написать команде и посмотреть историю обращений.",
            "Connect Telegram to message support and view your ticket history.");
        CharacterCount.Text = $"{Composer.Text?.Length ?? 0} / {MaximumMessageLength}";
    }

    private void ResetAccountState()
    {
        _accountId = null;
        _reauthAccountId = null;
        _reauthDraft = null;
        _reauthUncertainText = null;
        _uncertainSendText = null;
        _retryNeedsConfirmation = false;
        _threadMessages = [];
        _ticket = null;
        MessageStack.Children.Clear();
        CloseTicketButton.IsVisible = false;
        Composer.Text = string.Empty;
        CharacterCount.Text = $"0 / {MaximumMessageLength}";
    }

    private void OpenTelegram()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://t.me/deyttbot") { UseShellExecute = true });
        }
        catch (Exception error)
        {
            SetStatus(ErrorText(error), isError: true);
        }
    }

    private static Control NavContent(string icon, string label, bool selected)
    {
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("30,*") };
        content.Children.Add(new TextBlock
        {
            Text = icon,
            FontFamily = DeyttTheme.JetBrainsMono,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = DeyttTheme.Brush(selected ? DeyttTheme.Sky : DeyttTheme.Muted),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var labelBlock = DeyttTheme.TextBlock(label, 13, selected ? DeyttTheme.Text : DeyttTheme.Muted,
            selected ? FontWeight.SemiBold : FontWeight.Normal);
        content.Children.Add(labelBlock);
        Grid.SetColumn(labelBlock, 1);

        var button = new Border
        {
            Background = DeyttTheme.Brush(selected ? DeyttTheme.Selected : Colors.Transparent),
            BorderBrush = DeyttTheme.Brush(selected ? DeyttTheme.SelectedLine : Colors.Transparent),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(12, 10),
            Child = content,
        };
        return button;
    }

    private async Task RefreshCurrentPageAsync()
    {
        if (_page == SupportPage.Thread)
            await RefreshThreadAsync();
        else
            await LoadDocumentAsync(CurrentDocumentKind());
    }

    private async Task RefreshThreadAsync()
    {
        if (_busy || !IsActive || _accessToken is null || _page != SupportPage.Thread)
            return;
        SetRetryAction(retrySend: false);
        var generation = _activationGeneration;
        var accessToken = _accessToken;
        var cancellationToken = ActiveToken;
        _busy = true;
        SetStatus(T("Загружаем переписку…", "Loading conversation…"));
        SetBusy(true);
        try
        {
            var snapshot = await _client.GetThreadAsync(accessToken, cancellationToken);
            if (!IsCurrentOperation(generation, accessToken))
                return;
            _ticket = snapshot.Ticket;
            _threadMessages = snapshot.Messages;
            RenderMessages(snapshot.Messages);
            CloseTicketButton.IsVisible = _ticket?.IsOpen == true;
            if (_uncertainSendText is not null)
            {
                if (SnapshotConfirmsUncertainSend(snapshot))
                {
                    if (string.Equals(Composer.Text?.Trim(), _uncertainSendText, StringComparison.Ordinal))
                        Composer.Text = string.Empty;
                    _uncertainSendText = null;
                    SetRetryAction(retrySend: false);
                    SetStatus(T("Сообщение отправлено.", "Message sent."));
                }
                else
                {
                    SetUncertainRetryAction();
                    SetStatus(T(
                        "Не удалось подтвердить отправку. Сообщение могло дойти; повтор может создать копию. Проверьте историю и подтвердите повтор отдельно.",
                        "Could not confirm delivery. The message may have arrived; retrying could create a duplicate. Check history and confirm a separate retry."), isError: true);
                }
                return;
            }
            var status = _ticket switch
            {
                null => T("Новое обращение создастся после первого сообщения.", "A new ticket will be created with your first message."),
                { IsOpen: true } => T($"Обращение №{_ticket.Id} · открыто", $"Ticket #{_ticket.Id} · open"),
                _ => T("Обращение закрыто. Новое сообщение откроет новое обращение.", "This ticket is closed. A new message will create a new ticket."),
            };
            SetStatus(status);
        }
        catch (OperationCanceledException) when (!IsCurrentOperation(generation, accessToken))
        {
        }
        catch (Exception error)
        {
            if (!IsCurrentOperation(generation, accessToken))
                return;
            if (!ShowReauthenticationIfNeeded(error))
                SetStatus(ErrorText(error) + " · " + T("нажмите, чтобы повторить", "click to retry"), isError: true);
        }
        finally
        {
            if (IsCurrentActivation(generation))
            {
                _busy = false;
                SetBusy(false);
            }
        }
    }

    private void RenderMessages(IReadOnlyList<SupportMessage> messages)
    {
        MessageStack.Children.Clear();
        if (messages.Count == 0)
        {
            MessageStack.Children.Add(new Border
            {
                Background = DeyttTheme.Brush(DeyttTheme.Surface),
                BorderBrush = DeyttTheme.Brush(DeyttTheme.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(15, 12),
                Child = DeyttTheme.TextBlock(
                    T("История переписки появится здесь.", "Your conversation will appear here."),
                    13, DeyttTheme.Muted),
            });
            return;
        }

        foreach (var message in messages)
        {
            var fromSupport = message.IsFromSupport;
            var bubbleContent = new StackPanel { Spacing = 5 };
            bubbleContent.Children.Add(DeyttTheme.TextBlock(
                fromSupport ? "DEYTT" : T("ВЫ", "YOU"),
                9, DeyttTheme.Muted, FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false));
            bubbleContent.Children.Add(DeyttTheme.TextBlock(message.Text, 13, DeyttTheme.Text));
            var bubble = new Border
            {
                Background = DeyttTheme.Brush(fromSupport ? DeyttTheme.Surface2 : DeyttTheme.Surface),
                BorderBrush = DeyttTheme.Brush(fromSupport ? DeyttTheme.Line : DeyttTheme.SelectedLine),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(13, 10),
                MaxWidth = 760,
                HorizontalAlignment = fromSupport ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                Child = bubbleContent,
            };
            MessageStack.Children.Add(bubble);
        }

        Dispatcher.UIThread.Post(() => MessageScroll.ScrollToEnd());
    }

}
