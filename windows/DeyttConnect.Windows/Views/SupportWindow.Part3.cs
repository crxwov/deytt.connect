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
    private bool ShowReauthenticationIfNeeded(Exception error)
    {
        if (error is not WindowsSupportException supportError ||
            (supportError.StatusCode != HttpStatusCode.Unauthorized &&
             supportError.Code is not ("session_invalid" or "unauthorized" or "invalid_session" or
                 "session_expired" or "auth_required")))
            return false;

        if (_accountId.HasValue && !string.IsNullOrWhiteSpace(Composer.Text))
        {
            _reauthAccountId = _accountId;
            _reauthDraft = Composer.Text;
            _reauthUncertainText = _uncertainSendText;
        }
        else
        {
            _reauthAccountId = null;
            _reauthDraft = null;
            _reauthUncertainText = null;
        }
        Composer.Text = string.Empty;
        _accessToken = null;
        _ticket = null;
        MessageStack.Children.Clear();
        CloseTicketButton.IsVisible = false;
        _refreshTimer.Stop();
        if (_page == SupportPage.Thread)
            ShowSignedOutState(error);
        return true;
    }

    private void ShowThread()
    {
        _documentLoad?.Cancel();
        _page = SupportPage.Thread;
        RefreshButton.IsVisible = true;
        HelpPane.IsVisible = false;
        SupportPane.IsVisible = true;
        DocumentPane.IsVisible = false;
        SetCopy();
        if (_accessToken is null)
            ShowSignedOutState();
        else
        {
            MessageScroll.IsVisible = true;
            SignedOutPanel.IsVisible = false;
            ComposerCard.IsVisible = true;
            RetryButton.IsVisible = true;
            if (IsActive)
            {
                RefreshButton.IsEnabled = true;
                _ = RefreshThreadAsync();
                _refreshTimer.Start();
            }
        }
    }

    private async Task ShowDocumentAsync(SupportDocumentKind kind)
    {
        _page = kind == SupportDocumentKind.Terms ? SupportPage.Terms : SupportPage.Privacy;
        RefreshButton.IsVisible = true;
        HelpPane.IsVisible = false;
        SupportPane.IsVisible = false;
        DocumentPane.IsVisible = true;
        RefreshButton.IsEnabled = true;
        _refreshTimer.Stop();
        SetCopy();
        DocumentTitle.Text = kind == SupportDocumentKind.Terms
            ? T("Условия использования", "Terms of use")
            : T("Конфиденциальность", "Privacy");
        if (IsActive)
            await LoadDocumentAsync(kind);
    }

    public void ShowHelpIndex()
    {
        _documentLoad?.Cancel();
        _refreshTimer.Stop();
        _page = SupportPage.Help;
        HelpPane.IsVisible = true;
        SupportPane.IsVisible = false;
        DocumentPane.IsVisible = false;
        RefreshButton.IsVisible = false;
        SetCopy();
    }

    private async Task LoadDocumentAsync(SupportDocumentKind kind)
    {
        if (!IsActive || _page == SupportPage.Thread)
            return;

        var request = CancellationTokenSource.CreateLinkedTokenSource(ActiveToken);
        _documentLoad?.Cancel();
        _documentLoad = request;
        DocumentStack.Children.Clear();
        DocumentRetryButton.IsEnabled = false;
        DocumentRetryButton.IsVisible = false;
        DocumentStatus.Text = T("Загружаем актуальный документ с deytt.space…", "Loading the current document from deytt.space…");
        DocumentStatus.Foreground = DeyttTheme.Brush(DeyttTheme.Muted);
        try
        {
            var document = await _client.GetDocumentAsync(kind, request.Token);
            if (!IsCurrentDocumentLoad(request, kind))
                return;

            var flowDocument = new FlowDocument
            {
                FontSize = 14,
                FontFamily = DeyttTheme.InterTight,
                Foreground = DeyttTheme.Brush(DeyttTheme.Text),
                Background = DeyttTheme.Brush(DeyttTheme.Surface),
                PagePadding = new Thickness(0),
            };
            foreach (var block in document.Blocks)
            {
                var paragraph = new Paragraph
                {
                    FontSize = block.IsHeading ? 18 : 14,
                    FontWeight = block.IsHeading ? FontWeight.SemiBold : FontWeight.Normal,
                    Foreground = DeyttTheme.Brush(block.IsHeading ? DeyttTheme.Sky : DeyttTheme.Text),
                    Margin = new Thickness(0, 0, 0, 10),
                };
                foreach (var inline in block.Inlines)
                {
                    if (inline.NavigateUri is { } uri)
                    {
                        var hyperlink = new RichHyperlink(new RichRun(inline.Text))
                        {
                            NavigateUri = uri,
                            Foreground = DeyttTheme.Brush(DeyttTheme.Sky),
                        };
                        hyperlink.RequestNavigate += HandleDocumentLinkRequest;
                        paragraph.Inlines.Add(hyperlink);
                    }
                    else
                    {
                        paragraph.Inlines.Add(new RichRun(inline.Text));
                    }
                }
                flowDocument.Blocks.Add(paragraph);
            }
            if (document.Blocks.Count == 0)
                throw new WindowsSupportException("document_empty", HttpStatusCode.BadGateway);
            DocumentStack.Children.Add(new FlowDocumentScrollViewer
            {
                Document = flowDocument,
                Background = DeyttTheme.Brush(DeyttTheme.Surface),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            });
            DocumentStatus.Text = T("Официальный текст · источник: deytt.space/info/", "Official text · source: deytt.space/info/");
            DocumentRetryButton.IsVisible = false;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (!IsCurrentDocumentLoad(request, kind))
                return;
            DocumentStack.Children.Clear();
            DocumentStatus.Text = ErrorText(error) + " · " + T("нажмите, чтобы повторить", "click to retry");
            DocumentStatus.Foreground = DeyttTheme.Brush(DeyttTheme.Coral);
            DocumentRetryButton.IsVisible = true;
        }
        finally
        {
            if (ReferenceEquals(_documentLoad, request))
            {
                _documentLoad = null;
                DocumentRetryButton.IsEnabled = true;
            }
            request.Dispose();
        }
    }

    private void HandleDocumentLinkRequest(object? sender, RequestNavigateEventArgs args)
    {
        args.Handled = true;
        var uri = args.Uri;
        if (uri is null ||
            !uri.IsAbsoluteUri ||
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception)
        {
            DocumentStatus.Text = T("Не удалось открыть ссылку.", "Could not open the link.");
            DocumentStatus.Foreground = DeyttTheme.Brush(DeyttTheme.Coral);
        }
    }

    private bool IsCurrentDocumentLoad(CancellationTokenSource request, SupportDocumentKind kind) =>
        IsActive &&
        ReferenceEquals(_documentLoad, request) &&
        !request.IsCancellationRequested &&
        _page == (kind == SupportDocumentKind.Terms ? SupportPage.Terms : SupportPage.Privacy);

    private SupportDocumentKind CurrentDocumentKind() =>
        _page == SupportPage.Privacy ? SupportDocumentKind.Privacy : SupportDocumentKind.Terms;

    private void SetStatus(string text, bool isError = false)
    {
        StatusText.Text = text;
        StatusText.Foreground = DeyttTheme.Brush(isError ? DeyttTheme.Coral : DeyttTheme.Muted);
        StatusDot.Fill = DeyttTheme.Brush(isError ? DeyttTheme.Coral : _busy ? DeyttTheme.Amber : DeyttTheme.Mint);
    }

    private void SetBusy(bool busy)
    {
        SendButton.IsEnabled = !busy && _accessToken is not null;
        CloseTicketButton.IsEnabled = !busy;
        RetryButton.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy && (_page != SupportPage.Thread || _accessToken is not null);
        SignInButton.IsEnabled = !busy;
        DocumentRetryButton.IsEnabled = !busy;
        Composer.IsEnabled = !busy && _accessToken is not null;
        StatusDot.Fill = DeyttTheme.Brush(busy ? DeyttTheme.Amber : DeyttTheme.Muted);
    }

    private void SetRetryAction(bool retrySend)
    {
        _retrySend = retrySend;
        _retryNeedsConfirmation = false;
        RetryButton.Content = retrySend
            ? T("Отправить ещё раз", "Retry sending")
            : T("Повторить", "Retry");
    }

    private async Task<bool> ConfirmAsync(string title, string message, string confirmLabel)
    {
        return await _confirmAsync(title, message, confirmLabel);
    }

    private void OnKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            BackRequested?.Invoke(this, EventArgs.Empty);
            args.Handled = true;
        }
        else if (args.Key == Key.Enter && args.KeyModifiers.HasFlag(KeyModifiers.Control) &&
                 _page == SupportPage.Thread && _accessToken is not null)
        {
            _ = SendMessageAsync();
            args.Handled = true;
        }
    }

    private string ErrorText(Exception error)
    {
        if (error is WindowsSupportException { StatusCode: HttpStatusCode.Unauthorized })
            return T("Сессия Telegram истекла. Подключите Telegram повторно.",
                "Your Telegram session expired. Connect Telegram again.");

        var code = (error as WindowsSupportException)?.Code;
        return code switch
        {
            "session_invalid" or "unauthorized" or "invalid_session" or "session_expired" or "auth_required" =>
                T("Сессия Telegram истекла. Подключите Telegram повторно.", "Your Telegram session expired. Connect Telegram again."),
            "ticket_not_open" => T("Обращение уже закрыто. Обновите переписку.", "This ticket is closed. Refresh the conversation."),
            "rate_limited" => T("Слишком много запросов. Попробуйте позже.", "Too many requests. Try again later."),
            "message_length_invalid" => T("Сообщение должно содержать от 5 до 4000 символов.", "Messages must contain 5 to 4,000 characters."),
            "document_missing" or "document_empty" or "document_unavailable" or "invalid_document" =>
                T("Не удалось загрузить официальный документ.", "Could not load the official document."),
            _ => T("Не удалось выполнить запрос. Проверьте подключение и повторите попытку.",
                "The request failed. Check your connection and try again."),
        };
    }

    private string T(string russian, string english) => (IsRussian ? russian : english).ToLowerInvariant();
}
