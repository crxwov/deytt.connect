using System.Text;
using System.Text.Json;
using System.Threading;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.Services;
using DeyttConnect.Windows.UI;
using Microsoft.Web.WebView2.Core;
namespace DeyttConnect.Windows.Controls;

public sealed partial class RouteGlobeWebView : ContentControl
{
    private void QueueStateUpdate()
    {
        _stateRevision++;
        if (_atlasFailed || !_attachedToVisualTree || !_pageReady || _webView is null || _statePushQueued)
            return;

        var webView = _webView;
        var core = _coreWebView2;
        var generation = _webViewGeneration;
        var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        _statePushCancellation = cancellation;
        _statePushQueued = true;
        bool Current() => ReferenceEquals(_statePushCancellation, cancellation) &&
            ReferenceEquals(_webView, webView) && generation == _webViewGeneration &&
            !_atlasFailed && _attachedToVisualTree && _pageReady;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                while (Current())
                {
                    var revision = _stateRevision;
                    var resumeRevision = _homeResumeRevision;
                    var script = BuildStateScript();
                    // Use the current Windows core directly; a framework bridge
                    // response from a hidden/destroyed adapter must not block Home.
                    Task invocation = StateScriptExecutor is { } executor ? executor(script)
                        : core is not null ? core.ExecuteScriptAsync(script)
                        : webView.InvokeScript(script);
                    // WebKit can acknowledge the first update after a slow software-rendered frame.
                    var timeout = OperatingSystem.IsLinux() ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(2);
                    await invocation.WaitAsync(timeout, token);
                    if (!Current()) return;
                    _automaticRetries = 0;
                    _appliedRevision = revision;
                    _appliedHomeResumeRevision = resumeRevision;
                    if (revision == _stateRevision)
                        break;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception)
            {
                if (Current())
                {
                    Services.UiDiagnostics.Log($"webview state update failed: {exception.GetType().Name}");
                    System.Diagnostics.Trace.TraceError("Atlas state update failed: {0}", exception.GetType().Name);
                    HandleAtlasFailure("load");
                }
            }
            finally
            {
                if (ReferenceEquals(_statePushCancellation, cancellation))
                {
                    _statePushCancellation = null;
                    _statePushQueued = false;
                    if (_attachedToVisualTree && _pageReady && _appliedRevision != _stateRevision)
                        QueueStateUpdate();
                }
                cancellation.Dispose();
            }
        });
    }

    private void CancelPendingStatePush()
    {
        var cancellation = _statePushCancellation;
        _statePushCancellation = null;
        _statePushQueued = false;
        cancellation?.Cancel();
    }

    private void StartAtlasReadyTimeout(NativeWebView webView)
    {
        StopAtlasReadyTimeout();
        var source = new CancellationTokenSource();
        _atlasReadyTimeout = source;
        _ = WaitForAtlasReadyAsync(webView, _webViewGeneration, source.Token);
    }

    private async Task WaitForAtlasReadyAsync(NativeWebView webView, int generation, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(9), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!cancellationToken.IsCancellationRequested && generation == _webViewGeneration &&
                ReferenceEquals(webView, _webView) && !_pageReady && !_atlasFailed)
                HandleAtlasFailure("load");
        });
    }

    private void StopAtlasReadyTimeout()
    {
        _atlasReadyTimeout?.Cancel();
        _atlasReadyTimeout?.Dispose();
        _atlasReadyTimeout = null;
    }

    private async Task RetryAtlasAfterDelayAsync(int generation, int delayMilliseconds)
    {
        await Task.Delay(delayMilliseconds);
        Dispatcher.UIThread.Post(() =>
        {
            _retryPending = false;
            if (!_atlasFailed && generation == _webViewGeneration && _webView is null)
                TryInitializeWebView();
        });
    }

    private void HandleAtlasFailure(string reason)
    {
        if (_atlasFailed)
            return;

        StopAtlasReadyTimeout();
        if (_retryPending)
            return;
        Services.UiDiagnostics.Log($"webview atlas failure: {reason}");
        if (_automaticRetries < MaximumAutomaticRetries)
        {
            _automaticRetries++;
            DetachCurrentWebView();
            var generation = _webViewGeneration;
            var delay = _automaticRetries == 1 ? 280 : 760;
            _retryPending = true;
            _ = RetryAtlasAfterDelayAsync(generation, delay);
            return;
        }

        ShowAtlasError(reason);
    }

    private void RetryAtlasManually()
    {
        _automaticRetries = 0;
        _retryPending = false;
        _atlasFailed = false;
        _atlasErrorReason = null;
        DetachCurrentWebView();
        Content = null;
        TryInitializeWebView();
    }

    private void DetachCurrentWebView()
    {
        CancelPendingStatePush();
        _appliedHomeResumeRevision = -1;
        StopAtlasReadyTimeout();
        if (_webView is not { } webView)
            return;

        webView.AdapterCreated -= OnAdapterCreated;
        webView.AdapterDestroyed -= OnAdapterDestroyed;
        webView.NavigationStarted -= OnNavigationStarted;
        webView.NavigationCompleted -= OnNavigationCompleted;
        webView.NewWindowRequested -= OnNewWindowRequested;
        webView.WebMessageReceived -= OnWebMessageReceived;
        if (ReferenceEquals(Content, webView))
            Content = null;
        _webView = null;
        _coreWebView2 = null;
        SetPageReady(false);
    }

    internal bool IsAtlasReady => _pageReady;

    private void SetPageReady(bool ready)
    {
        if (_pageReady == ready)
            return;
        _pageReady = ready;
    }

    private string BuildStateScript()
    {
        var script = new StringBuilder();
        if (!_hostActive)
            return "window.deyttSetMapHostActive && window.deyttSetMapHostActive(false);";
        if (OperatingSystem.IsWindows())
            script.AppendLine("window.invokeCSharpAction = function(node) { if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(String(node || '')); };");
        script.Append("window.deyttSetMapTheme && window.deyttSetMapTheme(")
            .Append(JsonSerializer.Serialize(_legacyTheme ? "legacy" : _darkTheme ? "dark" : "light"))
            .Append(',').Append(MaterialTheme ? "true" : "false").AppendLine(");");
        script.Append("window.deyttSetMapRoute && window.deyttSetMapRoute(")
            .Append(JsonSerializer.Serialize(_selectedRoute)).AppendLine(");");
        script.Append("window.deyttSetMapLanguage && window.deyttSetMapLanguage(")
            .Append(JsonSerializer.Serialize(_language)).AppendLine(");");
        script.Append("window.deyttSetMapLocations && window.deyttSetMapLocations(")
            .Append(JsonSerializer.Serialize(_availableLocations)).AppendLine(");");
        script.Append("window.deyttSetMapRouteHops && window.deyttSetMapRouteHops(")
            .Append(JsonSerializer.Serialize(_routeHops)).AppendLine(");");

        var customPoint = _customMapPoint;
        script.Append("window.deyttSetCustomMapPoint && window.deyttSetCustomMapPoint(")
            .Append(JsonSerializer.Serialize(customPoint?.City)).AppendLine(");");
        if (customPoint is not null)
        {
            var details = JsonSerializer.Serialize(new { city = customPoint.City, country = customPoint.Country, custom = true });
            script.Append("window.deyttSetMapUserLocation && window.deyttSetMapUserLocation(")
                .Append(JsonSerializer.Serialize(customPoint.Latitude)).Append(',')
                .Append(JsonSerializer.Serialize(customPoint.Longitude)).Append(',')
                .Append(details).AppendLine(");");
        }
        else if (_originConsentGranted && _originLocation is { } location)
        {
            var city = new string(location.City.Where(character => !char.IsControl(character)).Take(80).ToArray()).Trim();
            var country = new string(location.CountryCode.Where(char.IsAsciiLetterOrDigit).Take(3).ToArray())
                .ToUpperInvariant();
            var details = JsonSerializer.Serialize(new { city, country });
            script.Append("window.deyttSetMapUserLocation && window.deyttSetMapUserLocation(")
                .Append(JsonSerializer.Serialize(location.Latitude)).Append(',')
                .Append(JsonSerializer.Serialize(location.Longitude)).Append(',')
                .Append(details).AppendLine(");");
        }
        else
        {
            script.AppendLine("window.deyttClearMapUserLocation && window.deyttClearMapUserLocation();");
        }

        script.Append("window.deyttSetMapEgressCountry && window.deyttSetMapEgressCountry(")
            .Append(JsonSerializer.Serialize(_egressCountryCode)).AppendLine(");");
        script.Append("window.deyttSetMapActiveAutoRoute && window.deyttSetMapActiveAutoRoute(")
            .Append(JsonSerializer.Serialize(_activeAutoRouteKey)).AppendLine(");");
        script.Append("window.deyttSetMapTrafficActive && window.deyttSetMapTrafficActive(")
            .Append(_trafficActive ? "true" : "false").AppendLine(");");
        script.Append("window.deyttSetMapReducedMotion && window.deyttSetMapReducedMotion(")
            .Append(_reducedMotion ? "true" : "false").AppendLine(");");
        script.Append("window.deyttSetMapImmersive && window.deyttSetMapImmersive(")
            .Append(_immersiveMode ? "true" : "false").AppendLine(");");
        script.Append("window.deyttSetHomePresentation && window.deyttSetHomePresentation(")
            .Append(JsonSerializer.Serialize(_homePresentation, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
            .AppendLine(");");
        if (_routesCatalog is { } catalog)
            script.AppendLine(RouteCatalogScript(catalog));
        if (!string.IsNullOrEmpty(_profileDataJson))
            script.AppendLine($"window.deyttSetProfileData && window.deyttSetProfileData({_profileDataJson});");
        if (!string.IsNullOrEmpty(_settingsDataJson))
            script.AppendLine($"window.deyttSetSettingsData && window.deyttSetSettingsData({_settingsDataJson});");
        script.AppendLine("window.deyttSetMapHostActive && window.deyttSetMapHostActive(true);");
        if (_homeResumeRevision != _appliedHomeResumeRevision)
            script.AppendLine("window.deyttResumeMap && window.deyttResumeMap();");
        script.Append("window.deyttSwitchStage && window.deyttSwitchStage(")
            .Append(JsonSerializer.Serialize(_activeTabName)).AppendLine(");");
        if (ShowOnboarding)
            script.AppendLine("window.deyttOnboarding?.();");
        return script.ToString();
    }

    private void ShowAtlasError(string reason)
    {
        _atlasFailed = true;
        _atlasErrorReason = reason;
        DetachCurrentWebView();

        var english = _language == "en";
        var (summary, message) = (reason, english) switch
        {
            ("assets", true) when OperatingSystem.IsLinux() =>
                ("Map files are missing", "Reinstall the deytt-connect package so the route-map assets are present."),
            ("assets", false) when OperatingSystem.IsLinux() =>
                ("Не найдены файлы карты", "Переустановите пакет deytt-connect, чтобы восстановить файлы карты."),
            ("assets", true) => ("Map files are missing", "Re-extract the complete portable folder, including app/"),
            ("assets", false) => ("Не найдены файлы карты", "Распакуйте архив целиком: папка app должна находиться рядом с deyttconnect.exe."),
            ("runtime", true) when OperatingSystem.IsWindows() =>
                ("WebView2 Runtime is required", "Install or repair Microsoft Edge WebView2 Runtime, then retry."),
            ("runtime", false) when OperatingSystem.IsWindows() =>
                ("Не запущен WebView2 Runtime", "Установите или восстановите Microsoft Edge WebView2 Runtime и повторите попытку."),
            ("runtime", true) when OperatingSystem.IsLinux() =>
                ("WebKitGTK is required", "Install WebKitGTK 4.1 or WPE WebKit and retry."),
            ("runtime", false) when OperatingSystem.IsLinux() =>
                ("Не найден WebKitGTK", "Установите WebKitGTK 4.1 или WPE WebKit и повторите попытку."),
            ("platform", true) => ("Embedded map is unavailable", "This platform does not provide a supported WebView."),
            ("platform", false) => ("Карта недоступна на этой системе", "Встроенный браузер не поддерживается этой платформой."),
            (_, true) when OperatingSystem.IsLinux() =>
                ("The DEYTT atlas could not start", "Check WebKitGTK 4.1 and the deytt-connect installation, then retry."),
            (_, false) when OperatingSystem.IsLinux() =>
                ("Не удалось запустить атлас DEYTT", "Проверьте WebKitGTK 4.1 и установку deytt-connect, затем повторите попытку."),
            (_, true) => ("The DEYTT atlas could not start", "Check the complete app folder and WebView2 Runtime, then retry."),
            _ => ("Не удалось запустить атлас DEYTT", "Проверьте папку приложения и WebView2 Runtime, затем повторите попытку."),
        };
        var retry = new Button
        {
            Content = english ? "Retry" : "Повторить",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Padding = new Avalonia.Thickness(13, 7),
            CornerRadius = new Avalonia.CornerRadius(10),
            Foreground = DeyttTheme.Brush(DeyttTheme.Text),
            Background = DeyttTheme.Brush(DeyttTheme.Surface2),
            BorderBrush = DeyttTheme.Brush(DeyttTheme.Line),
            BorderThickness = new Avalonia.Thickness(1),
        };
        retry.Click += (_, _) => RetryAtlasManually();
        var caption = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        caption.Children.Add(new TextBlock
        {
            Text = english ? "deytt. · route globe" : "deytt. · глобус маршрута",
            FontSize = 14,
            FontFamily = DeyttTheme.JetBrainsMono,
            Foreground = DeyttTheme.Brush(DeyttTheme.Muted),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        });
        caption.Children.Add(new TextBlock
        {
            Text = _homePresentation?.Status ?? (english ? "the globe could not be shown" : "не удалось показать глобус"),
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeight.SemiBold,
            Foreground = DeyttTheme.Brush(DeyttTheme.Text),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        });
        caption.Children.Add(new TextBlock
        {
            Text = _homePresentation?.Message ?? summary,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = DeyttTheme.Brush(DeyttTheme.Muted),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        });
        caption.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = Avalonia.Media.TextAlignment.Center,
            Foreground = DeyttTheme.Brush(DeyttTheme.Muted),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        });
        if (_homePresentation is { } home)
        {
            var action = new Button
            {
                Content = home.ActionLabel,
                MinHeight = 48,
                Padding = new Avalonia.Thickness(18, 10),
                CornerRadius = new Avalonia.CornerRadius(12),
                Foreground = Brushes.White,
                Background = DeyttTheme.Brush(home.ActionTone == "error" ? DeyttTheme.Coral : DeyttTheme.BlueDeep),
                BorderThickness = new Avalonia.Thickness(0),
                IsEnabled = home.ActionEnabled,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            };
            Avalonia.Automation.AutomationProperties.SetName(action, home.ActionLabel);
            action.Click += (_, _) => HomeActionRequested?.Invoke(home.Action);
            caption.Children.Add(action);
        }
        caption.Children.Add(retry);
        Content = new Border
        {
            Background = DeyttTheme.Brush(DeyttTheme.Background),
            BorderThickness = new Avalonia.Thickness(0),
            Padding = new Avalonia.Thickness(24),
            Child = caption,
        };
    }

    private void OnProcessExit(object? sender, EventArgs args) => _linuxAssetHost?.Dispose();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int LinuxGSourceFunc(IntPtr data);

    [SupportedOSPlatform("linux")]
    private static readonly LinuxGSourceFunc LinuxConfigureWebKitDelegate = ApplyLinuxWebKitSettingsOnGlibThread;
    [SupportedOSPlatform("linux")]
    private static readonly LinuxGSourceFunc LinuxStartDragDelegate = StartLinuxWindowDragOnGlibThread;
    private static IntPtr _linuxWebKitLib;
    private static IntPtr _linuxGlibLib;
    private static IntPtr _linuxGdkLib;
    private static IntPtr _linuxX11Lib;

    [SupportedOSPlatform("linux")]
    private static void ScheduleLinuxWebKitConfiguration(IntPtr webKitWebView)
    {
        if (webKitWebView == IntPtr.Zero)
            return;

        try
        {
            if (_linuxGlibLib == IntPtr.Zero &&
                !NativeLibrary.TryLoad("libglib-2.0.so.0", out _linuxGlibLib))
            {
                return;
            }

            if (NativeLibrary.TryGetExport(_linuxGlibLib, "g_main_context_invoke", out var invokePtr))
            {
                var invoke = Marshal.GetDelegateForFunctionPointer<GMainContextInvokeFn>(invokePtr);
                invoke(IntPtr.Zero, Marshal.GetFunctionPointerForDelegate(LinuxConfigureWebKitDelegate), webKitWebView);
            }
        }
        catch
        {
            // Optional WebKit tuning must never fail startup.
        }
    }

}
