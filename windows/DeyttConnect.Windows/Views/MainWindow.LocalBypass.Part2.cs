using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.Services;
using DeyttConnect.Windows.UI;
using System.Text.Json;
namespace DeyttConnect.Windows.Views;

public partial class MainWindow
{
    private async Task ShowLocalStrategiesFallbackAsync(string[] ids)
    {
        if (_localMeasurement is not null) return;
        if (WindowsTunnelHealth.IsTunnelActive(_vpnSnapshot.State))
        {
            if (!await ConfirmDialogAsync(
                Copy("отключить соединение?", "disconnect vpn?"),
                Copy("замер завершится в отключённом состоянии", "measurement will end in disconnected state"),
                Copy("отключить", "disconnect"),
                Copy("отмена", "cancel")))
                return;
            _vpnSnapshot = await _tunnelClient.DisconnectAsync();
            RenderActiveTabPreservingScroll();
        }
        var externalZapretWarning = HasExternalZapretProcess()
            ? Copy("обнаружен сторонний zapret (winws) — остановите его перед замером", "external zapret (winws) is running — stop it before measuring")
            : null;
        var status = DeyttTheme.TextBlock(
            externalZapretWarning ?? Copy("http-проверки не подтверждают работу видео и голоса", "http checks do not prove video or voice"),
            13, externalZapretWarning is null ? DeyttTheme.Muted : DeyttTheme.Coral);
        var rows = new StackPanel { Spacing = 8 };
        var progressBar = new ProgressBar { Minimum = 0, Maximum = ids.Length, Value = 0, Height = 6 };
        var selection = new ComboBox { ItemsSource = ids, SelectedItem = _localStrategy };
        var start = DeyttTheme.PrimaryButton(Copy("начать замер", "start measurement"), () => { });
        var startButton = (Button)start.Child!;
        var apply = DeyttTheme.Action(DeyttTheme.TextBlock(Copy("применить", "apply"), 14, DeyttTheme.Text), () => { });
        apply.IsEnabled = false;
        var close = DeyttTheme.Action(DeyttTheme.TextBlock(Copy("закрыть", "close"), 14, DeyttTheme.Muted), () => { });
        IReadOnlyList<LocalStrategyResult> results = [];
        bool completed = false;
        bool confirmDisconnectPending = false;
        string? recommendedId = null;

        void Render()
        {
            rows.Children.Clear();
            foreach (var id in ids)
            {
                var result = results.FirstOrDefault(item => item.Strategy == id);
                var isRec = completed && id == recommendedId;
                var summary = result is null ? Copy("ожидание", "pending")
                    : result.State == "running" ? Copy("проверка…", "checking…")
                    : result.State == "cancelled" ? Copy("отменено", "cancelled")
                    : $"{result.Successes}/{LocalBypass.Resources.Length} · {(result.Successes > 0 ? $"{result.ResponseTime} {Copy("мс", "ms")}" : Copy("ошибка", "failed"))}";
                var badgeText = isRec ? Copy($"{id} · рекомендуем ({summary})", $"{id} · recommended ({summary})") : $"{id} — {summary}";
                var rowColor = isRec ? DeyttTheme.Mint : result is { Successes: > 0 } ? DeyttTheme.Text : result is { State: "complete" } ? DeyttTheme.Coral : DeyttTheme.Muted;
                var row = DeyttTheme.Action(DeyttTheme.TextBlock(badgeText, 13, rowColor), () => selection.SelectedItem = id);
                rows.Children.Add(row);
            }
        }
        Render();
        var cancellation = new CancellationTokenSource();
        _localMeasurement = cancellation;
        try
        {
            await ShowContentInShellAsync(Copy("подобрать стратегии", "select strategy"), new StackPanel
            {
                Spacing = 12,
                Children = { status, progressBar, selection, start, new ScrollViewer { MaxHeight = 350, Content = rows }, apply },
            }, 850, modal =>
            {
                close.Click += (_, _) => modal.Close();
                apply.Click += (_, _) =>
                {
                    if (!completed || cancellation.IsCancellationRequested || selection.SelectedItem is not string id) return;
                    _localStrategy = id;
                    SavePreferences();
                    modal.Close();
                };
                startButton.Click += async (_, _) =>
                {
                    if (!startButton.IsEnabled || cancellation.IsCancellationRequested) return;
                    startButton.IsEnabled = false;
                    try
                    {
                        var hasActiveSubscription = _account?.Subscription?.Active == true ||
                            (_account is null && _keysSnapshot?.HappAvailable == true);
                        if (!hasActiveSubscription) { status.Text = Copy("нужна действующая подписка", "active subscription required"); return; }
                        var actual = await _tunnelClient.GetStatusAsync();
                        if (WindowsTunnelHealth.IsTunnelActive(actual.State) && !confirmDisconnectPending)
                        {
                            confirmDisconnectPending = true;
                            status.Text = Copy("подключён vpn — нажмите «начать замер» ещё раз для отключения", "vpn is connected — click start again to disconnect");
                            return;
                        }
                        confirmDisconnectPending = false;
                        if (cancellation.IsCancellationRequested) return;
                        startButton.IsEnabled = false;
                        apply.IsEnabled = false;
                        _localMeasurementTask = MeasureAsync();
                        await _localMeasurementTask;
                    }
                    catch (Exception error) when (IsTunnelTransportError(error)) { status.Text = Copy("служба connect недоступна", "connect service unavailable"); }
                    finally { if (!cancellation.IsCancellationRequested) startButton.IsEnabled = true; }
                };
                async Task MeasureAsync()
                {
                    try
                    {
                        SuspendRouteCountryProbes();
                        _vpnSnapshot = await _tunnelClient.DisconnectAsync();
                        cancellation.Token.ThrowIfCancellationRequested();
                        await _tunnelClient.LocalBypassAsync(WindowsPipeCommand.ProbeLocalBypass);
                        do
                        {
                            await Task.Delay(250, cancellation.Token);
                            var progress = await _tunnelClient.LocalBypassAsync(WindowsPipeCommand.LocalBypassProgress);
                            results = progress.LocalResults ?? [];
                            progressBar.Value = results.Count(item => item.State == "complete");
                            if (progress.State is "probing" or "starting")
                            {
                                Render();
                                status.Text = Copy($"проверено {progressBar.Value} из {ids.Length}",
                                    $"checked {progressBar.Value} of {ids.Length}");
                                continue;
                            }
                            _vpnSnapshot = progress;
                            if (progress.State != "disconnected")
                            {
                                status.Text = string.IsNullOrWhiteSpace(progress.Detail)
                                    ? Copy("ошибка замера стратегий", "strategy measurement failed")
                                    : LocalizeDiagnosticText(progress.Detail, _language == "en");
                                apply.IsEnabled = false;
                                Render();
                                break;
                            }
                            completed = progress.State == "disconnected" && results.Count == ids.Length &&
                                results.All(item => item.State == "complete");
                            recommendedId = completed ? LocalBypass.Recommend(results, _localStrategy) : null;
                            Render();
                            status.Text = Copy($"проверено {progressBar.Value} из {ids.Length}",
                                $"checked {progressBar.Value} of {ids.Length}") + (recommendedId is null
                                ? Copy(" · рекомендации нет", " · no recommendation")
                                : Copy($" · рекомендация: {recommendedId}", $" · recommended: {recommendedId}")) +
                                Copy(" · http не подтверждает видео и голос", " · http does not prove video or voice");
                            if (recommendedId is not null) selection.SelectedItem = recommendedId;
                            apply.IsEnabled = completed && results.Any(item => item.Successes > 0);
                            break;
                        } while (true);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { status.Text = LocalizeDiagnosticText(error.Message, _language == "en"); }
                    finally { startButton.IsEnabled = !cancellation.IsCancellationRequested; RenderActiveTabPreservingScroll(); }
                }
            }, close);
        }
        finally
        {
            await CancelLocalMeasurementAsync();
            if (ReferenceEquals(_localMeasurement, cancellation)) _localMeasurement = null;
            _localMeasurementTask = null;
            cancellation.Dispose();
        }
    }
}
