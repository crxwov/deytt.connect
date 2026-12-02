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
    private string _localStrategy = LocalBypass.DefaultStrategy;
    private CancellationTokenSource? _localMeasurement;
    private Task? _localMeasurementTask;
    private string[] _localStrategyIds = [];
    private IReadOnlyList<LocalStrategyResult> _lastLocalResults = [];
    private string? _localModalSelectedStrategy;
    private string? _localRecommendedStrategy;
    private bool _localMeasurementCompleted;
    private bool _localModalMeasuring;
    private string? _localModalMessage;
    private string? _localModalMessageTone;

    private async Task CancelLocalMeasurementAsync()
    {
        if (_localMeasurement is null) return;
        _localMeasurement.Cancel();
        try { await _tunnelClient.LocalBypassAsync(WindowsPipeCommand.CancelLocalBypass); }
        catch (Exception error) when (IsTunnelTransportError(error)) { }
        if (_localMeasurementTask is { } task)
        {
            try { await task; }
            catch (OperationCanceledException) { }
        }
    }

    private bool HasExternalZapretProcess()
    {
        if (!OperatingSystem.IsWindows()) return false;
        // The service stops its own engine before checking for competing processes again.
        if (_vpnSnapshot.RouteTag == LocalBypass.RouteId && WindowsTunnelHealth.IsTunnelActive(_vpnSnapshot.State)) return false;
        foreach (var name in new[] { "winws", "winws2" })
        {
            var processes = Process.GetProcessesByName(name);
            try { if (processes.Length > 0) return true; }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return false;
    }

    private string[] LoadLocalStrategyIds()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "local-bypass", "strategies.json");
        if (!File.Exists(path)) return [];
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement.EnumerateArray()
            .Select(item => item.GetProperty("Id").GetString()!)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToArray();
    }

    private object BuildLocalStrategiesModalState()
    {
        var ids = _localStrategyIds.Length > 0 ? _localStrategyIds : LoadLocalStrategyIds();
        _localStrategyIds = ids;
        var selected = _localModalSelectedStrategy is { Length: > 0 } s && ids.Contains(s, StringComparer.Ordinal)
            ? s
            : ids.Contains(_localStrategy, StringComparer.Ordinal)
                ? _localStrategy
                : ids.FirstOrDefault() ?? _localStrategy;
        _localModalSelectedStrategy = selected;

        var resultsById = _lastLocalResults.ToDictionary(item => item.Strategy, StringComparer.Ordinal);
        var checkedCount = _lastLocalResults.Count(item => item.State == "complete");
        var totalResources = LocalBypass.Resources.Length;
        var externalZapret = HasExternalZapretProcess();

        var orderedIds = _localMeasurementCompleted && _lastLocalResults.Count > 0
            ? ids.OrderByDescending(id => string.Equals(id, _localRecommendedStrategy, StringComparison.Ordinal))
                .ThenByDescending(id => resultsById.GetValueOrDefault(id)?.Successes ?? 0)
                .ThenBy(id => resultsById.GetValueOrDefault(id) is { Successes: > 0 } hit ? hit.ResponseTime : long.MaxValue)
                .ThenBy(id => Array.IndexOf(ids, id))
                .ToArray()
            : ids;

        var strategyItems = orderedIds.Select(id =>
        {
            var result = resultsById.GetValueOrDefault(id);
            var resources = result?.Resources.Select(resource => new
            {
                name = resource.Name,
                available = resource.Available,
                ms = resource.Milliseconds,
                httpStatus = resource.HttpStatus,
                http = resource.Http,
                tls12 = resource.Tls12,
                tls13 = resource.Tls13,
                error = resource.Error is null ? null : LocalizeDiagnosticText(resource.Error, _language == "en"),
            }).ToArray() ?? [];
            return new
            {
                id,
                state = result?.State ?? "pending",
                successes = result?.Successes ?? 0,
                httpResponses = result?.HttpResponses ?? 0,
                totalResources,
                averageMs = result is { Successes: > 0 } ? result.ResponseTime : (long?)null,
                recommended = _localMeasurementCompleted && string.Equals(id, _localRecommendedStrategy, StringComparison.Ordinal),
                active = string.Equals(id, _localStrategy, StringComparison.Ordinal),
                selected = string.Equals(id, selected, StringComparison.Ordinal),
                resources,
            };
        }).ToArray();

        var defaultMessage = externalZapret
            ? Copy("обнаружен сторонний zapret (winws) — остановите его перед замером", "external zapret (winws) is running — stop it before measuring")
            : Copy("запустите подбор, чтобы сравнить стратегии для вашей сети", "start the finder to compare strategies for your network");

        return new
        {
            language = _language,
            activeStrategy = _localStrategy,
            selectedStrategy = selected,
            recommendedStrategy = _localMeasurementCompleted ? _localRecommendedStrategy : null,
            measuring = _localModalMeasuring,
            completed = _localMeasurementCompleted,
            hasExternalZapret = externalZapret,
            canApply = !_localModalMeasuring && ids.Length > 0,
            checkedCount,
            totalCount = ids.Length,
            totalResources,
            message = _localModalMessage ?? defaultMessage,
            messageTone = _localModalMessageTone ?? (externalZapret ? "error" : "normal"),
            note = Copy("сравнивает доступность ресурсов по http; видео и голос проверьте отдельно", "http · tls 1.2 · tls 1.3 · ping. ok means the server responded"),
            strategies = strategyItems,
        };
    }

    private void PushLocalStrategiesWebState()
    {
        if (_routeGlobe is { IsAtlasReady: true } map)
            map.PushLocalStrategiesState(BuildLocalStrategiesModalState());
    }

    private void SelectLocalStrategyFromModal(string id)
    {
        if (_localStrategyIds.Length == 0) _localStrategyIds = LoadLocalStrategyIds();
        if (!_localStrategyIds.Contains(id, StringComparer.Ordinal)) return;
        _localModalSelectedStrategy = id;
        PushLocalStrategiesWebState();
    }

    private async Task ApplyLocalStrategyFromModalAsync(string? id)
    {
        var chosen = !string.IsNullOrWhiteSpace(id) ? id : _localModalSelectedStrategy;
        if (string.IsNullOrWhiteSpace(chosen)) return;
        if (_localStrategyIds.Length == 0) _localStrategyIds = LoadLocalStrategyIds();
        if (!_localStrategyIds.Contains(chosen, StringComparer.Ordinal)) return;
        _localModalSelectedStrategy = chosen;
        _localStrategy = chosen;
        if (_localModalMeasuring)
        {
            _localModalMessage = Copy($"выбрана {chosen} · останавливаем замер…", $"{chosen} selected · stopping check…");
            _localModalMessageTone = "normal";
        }
        SavePreferences();
        PushLocalStrategiesWebState();
        if (_localModalMeasuring) await CancelWebLocalMeasurementAsync();
        if (!string.Equals(_localModalSelectedStrategy, chosen, StringComparison.Ordinal)) return;

        if (_selectedRoute != LocalBypass.RouteId && _routes.Any(r => r.Id == LocalBypass.RouteId))
            SelectRoute(LocalBypass.RouteId);
        UpdateHomeGlobePresentation();
        RenderActiveTabPreservingScroll();

        if (_vpnSnapshot.RouteTag == LocalBypass.RouteId && WindowsTunnelHealth.IsTunnelActive(_vpnSnapshot.State))
            _ = ToggleVpnAsync(disconnectOnly: true);
    }

    private void OnLocalStrategiesModalClosed()
    {
        if (_localMeasurement is not null)
            _ = CancelWebLocalMeasurementAsync();
    }

    private async Task CancelWebLocalMeasurementAsync()
    {
        _localModalMeasuring = false;
        _localModalMessage = Copy("замер остановлен", "measurement stopped");
        _localModalMessageTone = "normal";
        await CancelLocalMeasurementAsync();
        if (_localMeasurement is { } current)
        {
            _localMeasurement = null;
            current.Dispose();
        }
        _localMeasurementTask = null;
        PushLocalStrategiesWebState();
        RenderActiveTabPreservingScroll();
    }

    private async Task StartWebLocalMeasurementAsync()
    {
        if (_localModalMeasuring || _localMeasurement is not null) return;
        var ids = _localStrategyIds.Length > 0 ? _localStrategyIds : LoadLocalStrategyIds();
        _localStrategyIds = ids;
        if (ids.Length == 0)
        {
            _localModalMessage = Copy("комплект стратегий отсутствует. переустановите приложение", "strategy bundle is missing. reinstall the app");
            _localModalMessageTone = "error";
            PushLocalStrategiesWebState();
            return;
        }
        if (HasExternalZapretProcess())
        {
            _localModalMessage = Copy("обнаружен сторонний zapret (winws). остановите его и повторите замер", "external zapret (winws) is running. stop it and retry");
            _localModalMessageTone = "error";
            PushLocalStrategiesWebState();
            return;
        }
        var hasActiveSubscription = _account?.Subscription?.Active == true ||
            (_account is null && _keysSnapshot?.HappAvailable == true);
        if (!hasActiveSubscription)
        {
            _localModalMessage = Copy("нужна действующая подписка", "active subscription required");
            _localModalMessageTone = "error";
            PushLocalStrategiesWebState();
            return;
        }
        if (!_vpnServiceAvailable)
        {
            _localModalMessage = Copy("служба connect недоступна — проверьте службу в настройках", "connect service is unavailable — check service in settings");
            _localModalMessageTone = "error";
            PushLocalStrategiesWebState();
            return;
        }

        var cancellation = new CancellationTokenSource();
        _localMeasurement = cancellation;
        _localModalMeasuring = true;
        _localMeasurementCompleted = false;
        _localRecommendedStrategy = null;
        _lastLocalResults = [];
        _localModalMessage = Copy($"подготовка замера ({ids.Length} стратегий)…", $"preparing measurement ({ids.Length} strategies)…");
        _localModalMessageTone = "normal";
        PushLocalStrategiesWebState();

        _localMeasurementTask = RunWebLocalMeasurementAsync(ids, cancellation);
        await _localMeasurementTask;
    }

    private async Task RunWebLocalMeasurementAsync(string[] ids, CancellationTokenSource cancellation)
    {
        try
        {
            SuspendRouteCountryProbes();
            if (WindowsTunnelHealth.IsTunnelActive(_vpnSnapshot.State))
            {
                _vpnSnapshot = await _tunnelClient.DisconnectAsync();
                RenderActiveTabPreservingScroll();
            }
            cancellation.Token.ThrowIfCancellationRequested();
            await _tunnelClient.LocalBypassAsync(WindowsPipeCommand.ProbeLocalBypass);

            while (true)
            {
                await Task.Delay(300, cancellation.Token);
                var progress = await _tunnelClient.LocalBypassAsync(WindowsPipeCommand.LocalBypassProgress);
                _lastLocalResults = progress.LocalResults ?? [];
                var done = _lastLocalResults.Count(item => item.State == "complete");
                var running = _lastLocalResults.LastOrDefault(item => item.State == "running")?.Strategy;

                if (progress.State is "probing" or "starting")
                {
                    _localModalMessage = running is null
                        ? Copy($"проверено {done} из {ids.Length}", $"checked {done} of {ids.Length}")
                        : Copy($"проверяем {running} · {done} из {ids.Length}", $"testing {running} · {done} of {ids.Length}");
                    _localModalMessageTone = "normal";
                    PushLocalStrategiesWebState();
                    continue;
                }

                _vpnSnapshot = progress;
                if (progress.State != "disconnected")
                {
                    _localModalMessage = string.IsNullOrWhiteSpace(progress.Detail)
                        ? Copy("ошибка замера стратегий", "strategy measurement failed")
                        : LocalizeDiagnosticText(progress.Detail, _language == "en");
                    _localModalMessageTone = "error";
                    _localMeasurementCompleted = false;
                    break;
                }

                _localMeasurementCompleted = progress.State == "disconnected" && _lastLocalResults.Count == ids.Length &&
                    _lastLocalResults.All(item => item.State == "complete");
                _localRecommendedStrategy = _localMeasurementCompleted
                    ? LocalBypass.Recommend(_lastLocalResults, _localStrategy)
                    : null;

                if (_localRecommendedStrategy is not null)
                {
                    var recResult = _lastLocalResults.First(item => item.Strategy == _localRecommendedStrategy);
                    _localModalSelectedStrategy = _localRecommendedStrategy;
                    _localModalMessage = Copy(
                        $"лучшая стратегия: {_localRecommendedStrategy} ({recResult.Successes}/{LocalBypass.Resources.Length} · ср. {recResult.ResponseTime} мс)",
                        $"best match: {_localRecommendedStrategy} ({recResult.Successes}/{LocalBypass.Resources.Length} · avg {recResult.ResponseTime} ms)");
                    _localModalMessageTone = "good";
                }
                else
                {
                    _localModalMessage = Copy(
                        $"проверено {done} из {ids.Length} · ни одна стратегия не прошла http-проверку",
                        $"checked {done} of {ids.Length} · no strategy passed http check");
                    _localModalMessageTone = "warn";
                }
                break;
            }
        }
        catch (OperationCanceledException)
        {
            _lastLocalResults = _lastLocalResults.Where(item => item.State != "running").ToArray();
            var checkedCount = _lastLocalResults.Count(item => item.State == "complete");
            _localModalMessage = Copy(
                $"замер остановлен · проверено {checkedCount} из {ids.Length}",
                $"measurement stopped · {checkedCount} of {ids.Length} checked");
            _localModalMessageTone = "normal";
        }
        catch (Exception error) when (IsTunnelTransportError(error))
        {
            _vpnServiceAvailable = false;
            _localModalMessage = Copy("служба connect недоступна", "connect service unavailable");
            _localModalMessageTone = "error";
        }
        catch (Exception error)
        {
            _localModalMessage = LocalizeDiagnosticText(error.Message, _language == "en");
            _localModalMessageTone = "error";
        }
        finally
        {
            _localModalMeasuring = false;
            if (ReferenceEquals(_localMeasurement, cancellation)) _localMeasurement = null;
            _localMeasurementTask = null;
            cancellation.Dispose();
            PushLocalStrategiesWebState();
            RenderActiveTabPreservingScroll();
        }
    }

    private async Task ShowLocalStrategiesAsync()
    {
        var ids = LoadLocalStrategyIds();
        if (ids.Length == 0)
        {
            ShowInfoDialog(Copy("запрет", "zapret"), Copy("комплект стратегий отсутствует. переустановите приложение", "strategy bundle is missing. reinstall the app"));
            return;
        }
        _localStrategyIds = ids;

        if (!UseNativeDesktopShell && _routeGlobe is { IsAtlasReady: true } map)
        {
            if (!_localModalMeasuring)
            {
                _localModalSelectedStrategy ??= _localStrategy;
                if (!_localMeasurementCompleted && _lastLocalResults.Count == 0)
                {
                    _localModalMessage = null;
                    _localModalMessageTone = null;
                }
            }
            map.OpenLocalStrategiesModal(BuildLocalStrategiesModalState());
            return;
        }

        await ShowLocalStrategiesFallbackAsync(ids);
    }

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
