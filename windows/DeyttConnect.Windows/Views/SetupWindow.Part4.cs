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
    private void UpdateSteps(int activeStep)
    {
        for (var index = 0; index < _stepBars.Length; index++)
        {
            var complete = index < activeStep;
            var current = index == activeStep;
            _stepBars[index].Background = DeyttTheme.Brush(complete || current
                ? DeyttTheme.Mint
                : DeyttTheme.Line);
            _stepLabels[index].Foreground = DeyttTheme.Brush(current
                ? DeyttTheme.Text
                : complete ? DeyttTheme.Mint : DeyttTheme.Muted);
            _stepLabels[index].FontWeight = current ? FontWeight.SemiBold : FontWeight.Medium;
        }
    }

    private void SetStatus(string message, Color color)
    {
        _statusText.Text = message;
        _statusText.Foreground = DeyttTheme.Brush(color);
        _statusPanel.IsVisible = !string.IsNullOrWhiteSpace(message);
        _statusPanel.BorderBrush = DeyttTheme.Brush(color == DeyttTheme.Coral
            ? DeyttTheme.Coral
            : color == DeyttTheme.Mint ? DeyttTheme.DialogSelectionLine : DeyttTheme.Line);
        _statusDot.Background = DeyttTheme.Brush(color);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (_primaryButton is not null)
        {
            _primaryButton.IsEnabled = !busy;
            _primaryButton.Opacity = busy ? 0.65 : 1;
        }
        if (_usernameInput is not null) _usernameInput.IsEnabled = !busy;
        if (_codeInput is not null) _codeInput.IsEnabled = !busy;
        if (_urlInput is not null) _urlInput.IsEnabled = !busy;
    }

    private static bool IsNonFatal(Exception error) =>
        error is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    private static string DiagnosticOrigin(Exception error)
    {
        var methods = new StackTrace(error, false).GetFrames()?
            .Select(frame => frame.GetMethod())
            .OfType<System.Reflection.MethodBase>()
            .Where(candidate => candidate.Name != "MoveNext")
            .ToArray();
        if (methods is null)
            return "unknown";

        var appMethods = methods
            .Where(candidate => candidate.DeclaringType?.Namespace?.StartsWith("DeyttConnect.", StringComparison.Ordinal) == true)
            .Select(FormatDiagnosticMethod)
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .ToArray();
        if (appMethods.Length > 0)
            return string.Join(">", appMethods);

        var frameworkMethod = methods.FirstOrDefault(candidate =>
            candidate.DeclaringType?.Namespace?.StartsWith("System.Text.Json", StringComparison.Ordinal) == true ||
            candidate.DeclaringType?.Namespace?.StartsWith("System.Net.Http", StringComparison.Ordinal) == true);
        return frameworkMethod is null ? "unknown" : FormatDiagnosticMethod(frameworkMethod);
    }

    private static string FormatDiagnosticMethod(System.Reflection.MethodBase method)
    {
        var name = $"{method.DeclaringType?.Name}.{method.Name}";
        return new string(name.Where(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '+')
            .Take(64)
            .ToArray());
    }

    private void OpenBot()
    {
        var botUrl = _botUrl.Length > 0 ? _botUrl : "https://t.me/deyttbot";
        if (!Uri.TryCreate(botUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("t.me", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus(Copy("Ссылка Telegram недоступна. Повтори запрос кода.",
                "The Telegram link is unavailable. Request a new code."), DeyttTheme.Coral);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            SetStatus(Copy("Не удалось открыть Telegram. Открой бота вручную и вернись в приложение.",
                "Could not open Telegram. Open the bot manually, then return to the app."), DeyttTheme.Amber);
        }
    }

    private string PairingError(TelegramApiException error) => error.Code switch
    {
        "invalid_username" => Copy("Проверь username: от 5 до 32 латинских букв, цифр или символов _.",
            "Check the username: use 5–32 Latin letters, digits, or underscores."),
        "rate_limited" or "pairing_rate_limited" => Copy("Слишком много попыток. Подожди немного и повтори.",
            "Too many attempts. Wait a little and try again."),
        "pair_code_invalid" => Copy("Код неверный или истёк. Проверь сообщение или запроси новый код.",
            "The code is invalid or expired. Check the Telegram message or request a new code."),
        "pair_code_locked" => Copy("Попытки исчерпаны. Запроси новый код.",
            "Too many code attempts. Request a new code."),
        "account_blocked" => Copy("Этот Telegram-аккаунт заблокирован.", "This Telegram account is blocked."),
        "not_registered" => Copy("Сначала открой бота DEYTT в Telegram и создай аккаунт.",
            "Start the DEYTT bot in Telegram and create an account first."),
        "pairing_unavailable" => Copy("Вход через Telegram сейчас недоступен.",
            "Telegram sign-in is currently unavailable."),
        "session_expired" or "session_invalid" => Copy("Сеанс истёк. Войди через Telegram ещё раз.",
            "Your session expired. Sign in with Telegram again."),
        "app_device_limit_reached" or "device_limit_reached" => Copy(
            "Слот компьютера уже занят другим компьютером. На аккаунт доступно по одному телефону и одному компьютеру; слот телефона и квота Happ отдельные. Если нужно заменить компьютер, обратись в поддержку.",
            "The computer slot is already used by another computer. Each account has one phone slot and one computer slot; the phone slot and Happ allowance are separate. Contact support if you need to replace the computer."),
        _ => Copy("Сервер не подтвердил вход. Повтори попытку позже.",
            "The server could not confirm sign-in. Please try again later."),
    };

    private static bool IsDeviceSlotConflict(TelegramApiException error) =>
        error.Code is "app_device_limit_reached" or "device_limit_reached" ||
        error.StatusCode == HttpStatusCode.Conflict && error.Code.Contains("device", StringComparison.OrdinalIgnoreCase);

    private static Color ErrorColor(TelegramApiException error) =>
        error.Code is "rate_limited" or "pairing_rate_limited" ? DeyttTheme.Amber : DeyttTheme.Coral;

    private string Copy(string russian, string english) => (_language == "en" ? english : russian).ToLowerInvariant();

    private string LocalizeImportProgress(string stage) => stage.Trim().ToLowerInvariant() switch
    {
        "download" => Copy("Получаем маршруты…", "Downloading routes…"),
        "validate" => Copy("Проверяем подписку…", "Validating the subscription…"),
        "awg" => Copy("Загружаем дополнительные маршруты…", "Loading additional routes…"),
        "save" => Copy("Сохраняем подписку…", "Saving the subscription…"),
        _ => Copy("Получаем маршруты…", "Loading routes…"),
    };

    private string GetRouteTitle(WindowsRoute route)
    {
        if (_language != "en")
            return route.CountryName;

        return route.CountryCode switch
        {
            "AUTO" => "Automatic selection",
            "RU-DE" => "LTE + allowlists",
            "PL" => "Poland",
            "NL" => "Netherlands",
            "RU" => "Russia",
            "DE" => "Germany",
            "FI" => "Finland",
            "IT" => "Italy",
            "US" => "USA",
            "CA" => "Canada",
            "AWG_UNKNOWN" => "Region not specified",
            _ => route.CountryName,
        };
    }

    private string GetRouteProtocol(WindowsRoute route) =>
        route.Protocol == "AUTO" ? Copy("Автоподбор", "Automatic") : route.ProtocolName;

    private static WindowsRoute? ChooseInitialRoute(IReadOnlyList<WindowsRoute> routes) =>
        routes.FirstOrDefault(route => route.Id == "auto") ?? routes.FirstOrDefault();

    private static string? ReadDeepLinkParameter(string query, string parameter)
    {
        foreach (var item in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = item.IndexOf('=');
            if (separator < 0)
                continue;
            var name = Uri.UnescapeDataString(item[..separator].Replace('+', ' '));
            if (name.Equals(parameter, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(item[(separator + 1)..].Replace('+', ' '));
        }
        return null;
    }

    private static void FocusLater(Control? control)
    {
        if (control is null)
            return;
        Dispatcher.UIThread.Post(() => control.Focus(), DispatcherPriority.Input);
    }
}
