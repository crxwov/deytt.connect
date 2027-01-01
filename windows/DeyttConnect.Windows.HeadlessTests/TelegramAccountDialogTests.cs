using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.Views;
using Xunit;

namespace DeyttConnect.Windows.HeadlessTests;

public sealed class TelegramAccountDialogTests
{
    [AvaloniaFact]
    public async Task Web_profile_click_opens_the_linked_account_sheet_without_loading_placeholders()
    {
        var window = new MainWindow(new QaHomeFixture(
            true,
            "ru",
            "auto",
            "home",
            null,
            null,
            [],
            new WindowsTunnelSnapshot("disconnected", "synthetic fixture"),
            DisableNativeMapInitialization: true))
        {
            Width = 900,
            Height = 700,
        };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            typeof(MainWindow).GetMethod("HandleProfileAccountEntryRequested", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);

            var activeDialogField = typeof(MainWindow).GetField("_activeShellContentDialog",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            object? dialog = null;
            for (var attempt = 0; attempt < 50 && dialog is null; attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                dialog = activeDialogField.GetValue(window);
                if (dialog is null)
                    await Task.Delay(10);
            }

            Assert.NotNull(dialog);
            Assert.Null(typeof(MainWindow).GetField("_activeSetupView",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window));

            var modalHost = window.FindControl<Grid>("ModalOverlayHost")!;
            var text = modalHost.GetVisualDescendants().OfType<TextBlock>()
                .Select(block => block.Text ?? string.Empty)
                .ToArray();
            Assert.Contains("./c · telegram", text);
            Assert.Contains("аккаунт подключён", text);
            Assert.Contains(text, value => value.Contains("профиль и сессия связаны с telegram", StringComparison.Ordinal));
            Assert.DoesNotContain(text, value => value.Contains("загружа", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(text, value => value.Contains("loading", StringComparison.OrdinalIgnoreCase));

            var actions = modalHost.GetVisualDescendants().OfType<Button>().ToArray();
            var reconnect = Assert.Single(actions, button =>
                AutomationProperties.GetAutomationId(button) == "TelegramAccountReconnectButton");
            var disconnect = Assert.Single(actions, button =>
                AutomationProperties.GetAutomationId(button) == "TelegramAccountDisconnectButton");
            Assert.Equal(48, reconnect.MinHeight);
            Assert.Equal(48, disconnect.MinHeight);
        }
        finally
        {
            window.Close();
        }
    }
}
