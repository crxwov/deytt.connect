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
    private async Task SendMessageAsync()
    {
        if (_uncertainSendText is not null)
        {
            await ConfirmAmbiguousRetryAsync();
            return;
        }
        var text = Composer.Text?.Trim() ?? string.Empty;
        if (text.Length < 5)
        {
            SetStatus(T("Напишите сообщение минимум из пяти символов.", "Write at least five characters."), isError: true);
            Composer.Focus();
            return;
        }
        if (text.Length > MaximumMessageLength || _busy || !IsActive || _accessToken is null)
            return;

        var generation = _activationGeneration;
        var accessToken = _accessToken;
        var cancellationToken = ActiveToken;
        _busy = true;
        SetBusy(true);
        SetRetryAction(retrySend: false);
        SetStatus(T("Отправляем сообщение…", "Sending message…"));
        var ticket = _ticket;
        var sendsToExistingTicket = ticket?.IsOpen == true;
        var baselineTicketId = ticket?.Id;
        var baselineCount = CountMatchingUserMessages(_threadMessages, text);
        var postStarted = false;
        long? operationAccountId = _accountId;
        try
        {
            if (_accountId is null)
            {
                try { _accountId = await _client.GetAccountIdAsync(accessToken, cancellationToken); }
                catch (Exception identityError) when (identityError is not OperationCanceledException)
                {
                    if (ShowReauthenticationIfNeeded(identityError))
                        return;
                }
            }
            operationAccountId = _accountId;
            if (!IsCurrentOperation(generation, accessToken))
                return;
            postStarted = true;
            if (ticket?.IsOpen == true)
                await _client.SendMessageAsync(accessToken, ticket.Id, text, cancellationToken);
            else
                await _client.CreateTicketAsync(accessToken, text, cancellationToken);
            if (!IsCurrentOperation(generation, accessToken))
            {
                await HandleLatePostOutcomeAsync(operationAccountId, accessToken, text,
                    sendsToExistingTicket, baselineTicketId, baselineCount);
                return;
            }
            Composer.Text = string.Empty;
            await RefreshThreadAsyncWhileBusy(generation, accessToken, cancellationToken);
        }
        catch (OperationCanceledException) when (!IsCurrentOperation(generation, accessToken))
        {
            if (postStarted && IsSameAccountForLateOperation(operationAccountId, accessToken))
            {
                MarkUncertainSend(text, sendsToExistingTicket, baselineTicketId, baselineCount);
                await ReconcileLatePostIfActiveAsync(operationAccountId, accessToken, text,
                    sendsToExistingTicket, baselineTicketId, baselineCount);
            }
        }
        catch (Exception error)
        {
            if (!IsCurrentOperation(generation, accessToken))
                return;
            if (ShowReauthenticationIfNeeded(error))
                return;
            if (postStarted && IsAmbiguousSendOutcome(error))
            {
                MarkUncertainSend(text, sendsToExistingTicket, baselineTicketId, baselineCount);
                await ReconcileAmbiguousSendAsync(generation, accessToken, cancellationToken,
                    text, sendsToExistingTicket, baselineTicketId, baselineCount);
                return;
            }
            SetRetryAction(retrySend: true);
            SetStatus(ErrorText(error) + " · " + T("черновик сохранён — можно отправить ещё раз", "draft kept — you can retry sending"), isError: true);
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

    private async Task RefreshThreadAsyncWhileBusy(
        int generation,
        string accessToken,
        CancellationToken cancellationToken)
    {
        if (!IsCurrentOperation(generation, accessToken) || cancellationToken.IsCancellationRequested)
            return;
        try
        {
            var snapshot = await _client.GetThreadAsync(accessToken, cancellationToken);
            if (!IsCurrentOperation(generation, accessToken))
                return;
            _ticket = snapshot.Ticket;
            _threadMessages = snapshot.Messages;
            RenderMessages(snapshot.Messages);
            CloseTicketButton.IsVisible = _ticket?.IsOpen == true;
            SetStatus(_ticket switch
            {
                null => T("Новое обращение создастся после первого сообщения.", "A new ticket will be created with your first message."),
                { IsOpen: true } => T($"Обращение №{_ticket.Id} · открыто", $"Ticket #{_ticket.Id} · open"),
                _ => T("Обращение закрыто. Новое сообщение откроет новое обращение.", "This ticket is closed. A new message will create a new ticket."),
            });
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (!IsCurrentOperation(generation, accessToken))
                return;
            var reauthenticationRequired = ShowReauthenticationIfNeeded(error);
            if (IsCurrentActivation(generation))
            {
                SetRetryAction(retrySend: false);
                SetStatus(reauthenticationRequired
                    ? T("Сообщение отправлено, но историю не удалось обновить. Подключите Telegram повторно.",
                        "Message sent, but conversation could not be refreshed. Reconnect Telegram to continue.")
                    : T("Сообщение отправлено, историю обновить не удалось. Нажмите «Обновить».",
                        "Message sent, but conversation could not be refreshed. Press Refresh."),
                    isError: true);
            }
        }
    }

    private async Task LoadAccountIdentityAsync(string accessToken, int generation)
    {
        try
        {
            var accountId = await _client.GetAccountIdAsync(accessToken, ActiveToken);
            if (IsCurrentOperation(generation, accessToken))
                _accountId = accountId;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (IsCurrentOperation(generation, accessToken) && ShowReauthenticationIfNeeded(error))
                return;
        }
    }

    private async Task ReconcileAmbiguousSendAsync(
        int generation,
        string accessToken,
        CancellationToken cancellationToken,
        string text,
        bool sendsToExistingTicket,
        int? baselineTicketId,
        int baselineCount)
    {
        try
        {
            var snapshot = await _client.GetThreadAsync(accessToken, cancellationToken);
            if (!IsCurrentOperation(generation, accessToken))
                return;
            var matchingCount = CountMatchingUserMessages(snapshot.Messages, text);
            var confirmed = matchingCount > 0 && (sendsToExistingTicket
                ? snapshot.Ticket?.Id == baselineTicketId && matchingCount > baselineCount
                : snapshot.Ticket?.Id != baselineTicketId);
            _ticket = snapshot.Ticket;
            _threadMessages = snapshot.Messages;
            RenderMessages(snapshot.Messages);
            CloseTicketButton.IsVisible = _ticket?.IsOpen == true;
            if (confirmed)
            {
                if (string.Equals(Composer.Text?.Trim(), text, StringComparison.Ordinal))
                    Composer.Text = string.Empty;
                _uncertainSendText = null;
                _retryNeedsConfirmation = false;
                SetRetryAction(retrySend: false);
                SetStatus(T("Сообщение отправлено.", "Message sent."));
                return;
            }

            SetUncertainRetryAction();
            SetStatus(T(
                "Не удалось подтвердить отправку. Сообщение могло дойти; повтор может создать копию. Проверьте историю и подтвердите повтор отдельно.",
                "Could not confirm delivery. The message may have arrived; retrying could create a duplicate. Check history and confirm a separate retry."), isError: true);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (!IsCurrentOperation(generation, accessToken))
                return;
            if (ShowReauthenticationIfNeeded(error))
                return;
            SetUncertainRetryAction();
            SetStatus(T(
                "Не удалось узнать, отправлено ли сообщение. Оно могло дойти; проверьте подключение и историю перед подтверждённым повтором.",
                "Could not determine whether the message was sent. It may have arrived; check the connection and history before confirming a retry."), isError: true);
        }
    }

    private void MarkUncertainSend(string text, bool existingTicket, int? ticketId, int baselineCount)
    {
        _uncertainSendText = text;
        _uncertainExistingTicket = existingTicket;
        _uncertainTicketId = ticketId;
        _uncertainBaselineCount = baselineCount;
        if (_reauthAccountId.HasValue && _reauthAccountId == _accountId)
        {
            _reauthDraft ??= text;
            _reauthUncertainText = text;
        }
    }

    private bool IsSameAccountForLateOperation(long? operationAccountId, string operationToken) =>
        operationAccountId.HasValue
            ? _accountId == operationAccountId || _reauthAccountId == operationAccountId
            : string.Equals(_accessToken, operationToken, StringComparison.Ordinal);

    private async Task HandleLatePostOutcomeAsync(
        long? operationAccountId,
        string operationToken,
        string text,
        bool existingTicket,
        int? ticketId,
        int baselineCount)
    {
        if (!IsSameAccountForLateOperation(operationAccountId, operationToken))
            return;
        MarkUncertainSend(text, existingTicket, ticketId, baselineCount);
        await ReconcileLatePostIfActiveAsync(operationAccountId, operationToken, text,
            existingTicket, ticketId, baselineCount);
    }

    private async Task ReconcileLatePostIfActiveAsync(
        long? operationAccountId,
        string operationToken,
        string text,
        bool existingTicket,
        int? ticketId,
        int baselineCount)
    {
        if (!IsActive || !IsSameAccountForLateOperation(operationAccountId, operationToken) || _accessToken is null)
            return;
        await ReconcileAmbiguousSendAsync(_activationGeneration, _accessToken, ActiveToken,
            text, existingTicket, ticketId, baselineCount);
    }

    private async Task ConfirmAmbiguousRetryAsync()
    {
        var text = _uncertainSendText;
        if (text is null || _busy || !IsActive || _accessToken is null)
            return;
        var confirmed = await ConfirmAsync(
            T("Повторить отправку?", "Retry sending?"),
            T("Предыдущая попытка могла быть принята. Повтор может создать дубликат.",
                "The previous attempt may have been accepted. Retrying may create a duplicate."),
            T("Всё равно отправить", "Send anyway"));
        if (!confirmed || !IsActive || _accessToken is null || _uncertainSendText != text)
            return;
        Composer.Text = text;
        _uncertainSendText = null;
        _retryNeedsConfirmation = false;
        await SendMessageAsync();
    }

    private void SetUncertainRetryAction()
    {
        _retrySend = false;
        _retryNeedsConfirmation = true;
        RetryButton.Content = T("Подтвердить повтор…", "Confirm retry…");
    }

    private static int CountMatchingUserMessages(IReadOnlyList<SupportMessage> messages, string text) =>
        messages.Count(message => !message.IsFromSupport &&
                                  string.Equals(message.Text.Trim(), text, StringComparison.Ordinal));

    private bool SnapshotConfirmsUncertainSend(SupportThreadSnapshot snapshot)
    {
        if (_uncertainSendText is null)
            return false;
        var count = CountMatchingUserMessages(snapshot.Messages, _uncertainSendText);
        return count > 0 && (_uncertainExistingTicket
            ? snapshot.Ticket?.Id == _uncertainTicketId && count > _uncertainBaselineCount
            : snapshot.Ticket?.Id != _uncertainTicketId);
    }

    private static bool IsAmbiguousSendOutcome(Exception error) =>
        error is not WindowsSupportException supportError ||
        (int)supportError.StatusCode >= 500;

    private async Task ConfirmAndCloseTicketAsync()
    {
        if (_ticket is not { IsOpen: true } ticket || _accessToken is null || _busy || !IsActive)
            return;
        var generation = _activationGeneration;
        var accessToken = _accessToken;
        var confirmed = await ConfirmAsync(
            T("Закрыть обращение?", "Close this ticket?"),
            T("Новые ответы не будут приниматься. При необходимости вы сможете создать новое обращение.",
                "New replies will no longer be accepted. You can create another ticket when needed."),
            T("Закрыть обращение", "Close ticket"));
        if (!confirmed || !IsCurrentOperation(generation, accessToken))
            return;

        var cancellationToken = ActiveToken;
        _busy = true;
        SetBusy(true);
        SetStatus(T("Закрываем обращение…", "Closing ticket…"));
        try
        {
            await _client.CloseTicketAsync(accessToken, ticket.Id, cancellationToken);
            if (!IsCurrentOperation(generation, accessToken))
                return;
            await RefreshThreadAsyncWhileBusy(generation, accessToken, cancellationToken);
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

    private async Task SignInAsync()
    {
        if (_busy || !IsActive)
            return;
        var generation = _activationGeneration;
        _busy = true;
        SetBusy(true);
        try
        {
            var accessToken = await _onSignInRequested();
            if (!IsCurrentActivation(generation))
                return;
            if (accessToken is null)
            {
                SetStatus(T("Подключите Telegram, чтобы открыть поддержку.", "Connect Telegram to use support."));
                return;
            }

            var previousAccountId = _reauthAccountId;
            var draftToRestore = _reauthDraft;
            var uncertainTextToRestore = _reauthUncertainText;
            long? newAccountId = null;
            try { newAccountId = await _client.GetAccountIdAsync(accessToken, ActiveToken); }
            catch (Exception identityError) when (identityError is not OperationCanceledException) { }
            if (!IsCurrentActivation(generation))
                return;
            var sameAccount = previousAccountId.HasValue && newAccountId == previousAccountId;
            if (previousAccountId.HasValue || !string.Equals(_accessToken, accessToken, StringComparison.Ordinal))
                ResetAccountState();
            _accountId = newAccountId;
            _accessToken = accessToken;
            if (sameAccount && draftToRestore is not null)
            {
                Composer.Text = draftToRestore;
                _uncertainSendText = uncertainTextToRestore;
                if (_uncertainSendText is not null)
                    SetUncertainRetryAction();
            }
            _reauthAccountId = null;
            _reauthDraft = null;
            _reauthUncertainText = null;
            _busy = false;
            SetBusy(false);
            ShowThread();
            Composer.Focus();
        }
        catch (Exception error)
        {
            if (IsCurrentActivation(generation))
                SetStatus(ErrorText(error), isError: true);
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

    private void ShowSignedOutState(Exception? sessionError = null)
    {
        _refreshTimer.Stop();
        MessageScroll.IsVisible = false;
        SignedOutPanel.IsVisible = true;
        ComposerCard.IsVisible = false;
        RetryButton.IsVisible = false;
        RefreshButton.IsEnabled = false;
        SignInButton.IsVisible = true;
        var message = sessionError is null
            ? T("Подключите Telegram, чтобы открыть историю обращений.", "Connect Telegram to open your ticket history.")
            : ErrorText(sessionError);
        SignInDescription.Text = message;
        SetStatus(message, isError: sessionError is not null);
    }

}
