using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Win32;
using DeyttConnect.Windows.Controls;
using DeyttConnect.Windows.Services;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.UI;
namespace DeyttConnect.Windows.Views;

public partial class MainWindow : Window
{
    private void UpdateMapLocationForVpnState(string previousState, string currentState)
    {
        if (!_mapRegionEnabled || !_mapRegionConsentGranted ||
            currentState is "starting" or "checking" or "health_checking" or "degraded" or "unknown")
            return;

        var previousConnected = IsVpnTunnelActive(previousState);
        var currentConnected = IsVpnTunnelActive(currentState);
        if (!_mapLocationStateInitialized)
        {
            _mapLocationStateInitialized = true;
            StartMapLocationLookup(currentConnected);
            return;
        }
        if (previousConnected == currentConnected)
            return;

        CancelMapLocationLookup();
        _mapLocationIssue = null;
        _mapEgressLocation = null;
        _mapEgressLookupAttempted = false;
        if (currentConnected)
        {
            StartMapLocationLookup(useTunnel: true);
            return;
        }
        if (_mapOriginLocation is null)
        {
            _mapOriginLookupAttempted = false;
            StartMapLocationLookup(useTunnel: false);
        }
    }

    private void UpdateMapLocationAfterVpnAction(bool wasConnected)
    {
        if (!_mapRegionEnabled || !_mapRegionConsentGranted ||
            (!_vpnServiceAvailable && _vpnSnapshot.State == "error") ||
            _vpnSnapshot.State is "starting" or "checking" or "health_checking" or "degraded" or "unknown")
            return;
        var isConnected = IsVpnTunnelActive(_vpnSnapshot.State);
        if (wasConnected && isConnected)
        {
            CancelMapLocationLookup();
            _mapEgressLocation = null;
            _mapEgressLookupAttempted = false;
            _mapLocationIssue = null;
            _mapLocationStateInitialized = true;
            StartMapLocationLookup(useTunnel: true);
            return;
        }
        UpdateMapLocationForVpnState(wasConnected ? "connected" : "disconnected",
            isConnected ? "connected" : "disconnected");
    }

    private void StartMapLocationLookup(bool useTunnel)
    {
        if (!_mapRegionEnabled || !_mapRegionConsentGranted || _mapLocationCancellation is not null)
            return;
        if (useTunnel ? _mapEgressLookupAttempted : _mapOriginLookupAttempted)
            return;

        if (useTunnel)
            _mapEgressLookupAttempted = true;
        else
            _mapOriginLookupAttempted = true;
        _mapLocationRequestIsEgress = useTunnel;
        _mapLocationIssue = null;
        var cancellation = new CancellationTokenSource();
        _mapLocationCancellation = cancellation;
        _ = LoadMapLocationAsync(useTunnel, cancellation);
        RenderActiveTabPreservingScroll();
    }

    private async Task LoadMapLocationAsync(bool useTunnel, CancellationTokenSource cancellation)
    {
        try
        {
            var location = await IpNetworkLocationClient.FetchAsync(cancellation.Token);
            if (!cancellation.IsCancellationRequested && _mapRegionEnabled && _mapRegionConsentGranted &&
                (useTunnel == IsVpnDisplayConnected()))
            {
                if (useTunnel)
                    _mapEgressLocation = location;
                else
                    _mapOriginLocation = location;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            if (!cancellation.IsCancellationRequested)
                _mapLocationIssue = Copy("Не удалось определить регион по IP.", "Could not resolve the IP region.");
        }
        finally
        {
            if (ReferenceEquals(_mapLocationCancellation, cancellation))
            {
                _mapLocationCancellation = null;
                _mapLocationRequestIsEgress = false;
                RenderActiveTabPreservingScroll();
            }
            cancellation.Dispose();
        }
    }

    private void CancelMapLocationLookup()
    {
        var cancellation = _mapLocationCancellation;
        _mapLocationCancellation = null;
        _mapLocationRequestIsEgress = false;
        cancellation?.Cancel();
    }

    private bool _vpnStatusRefreshRunning;

    private async Task InstallVpnServiceAsync()
    {
        if (_vpnActionInProgress)
            return;
        if (OperatingSystem.IsLinux())
        {
            await RefreshVpnStatusAsync();
            var message = _vpnServiceAvailable
                ? Copy("служба отвечает. можно подключиться с главного экрана.",
                    "the service is running. you can connect from the home screen.")
                : Copy("дайте своему аккаунту доступ к vpn один раз:\nsudo usermod -aG deytt-connect \"$USER\"\nзатем выйдите из сеанса linux и войдите снова. если служба выключена, запустите её:\nsudo systemctl enable --now deytt-connect.socket",
                    "grant your account vpn access once:\nsudo usermod -aG deytt-connect \"$USER\"\nthen sign out of linux and back in. if the service is disabled, start it with:\nsudo systemctl enable --now deytt-connect.socket");
            ShowInfoDialog(Copy("служба vpn", "vpn service"), message);
            return;
        }
        if (!OperatingSystem.IsWindows())
            return;

        var installerPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Install-VpnService.ps1");
        if (!File.Exists(installerPath))
        {
            ShowInfoDialog(Copy("Установка недоступна", "Setup unavailable"),
                Copy("Установите приложение из полного Windows-пакета.",
                    "Install the app from the complete Windows package."));
            return;
        }

        _vpnActionInProgress = true;
        RenderActiveTabPreservingScroll();
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value;
            if (string.IsNullOrWhiteSpace(sid))
                throw new InvalidOperationException("The current Windows user SID is unavailable.");

            var powerShellPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            var bundleRoot = WindowsPortableLayout.ResolveBundleRoot(AppContext.BaseDirectory);
            var start = new ProcessStartInfo
            {
                FileName = powerShellPath,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList =
                {
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-File",
                    installerPath,
                    "-AllowedUserSid",
                    sid,
                    "-BundleRoot",
                    bundleRoot,
                },
            };
            using var installer = Process.Start(start)
                                  ?? throw new InvalidOperationException("The VPN installer did not start.");
            await installer.WaitForExitAsync();
            if (installer.ExitCode != 0)
            {
                ShowInfoDialog(Copy("Служба VPN не установлена", "VPN service was not installed"),
                    Copy("Закройте сообщение установщика и попробуйте ещё раз.",
                        "Close the installer message and try again."));
                return;
            }

            _vpnSnapshot = await _tunnelClient.GetStatusAsync();
            _vpnServiceAvailable = true;
            ShowInfoDialog(Copy("Служба VPN готова", "VPN service is ready"),
                Copy("Теперь можно подключиться с главного экрана.",
                    "You can connect from the Home screen now."));
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            // The user canceled the Windows elevation prompt.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                      InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowInfoDialog(Copy("Не удалось настроить службу VPN", "Could not configure the VPN service"),
                Copy("Запустите установку ещё раз и подтвердите запрос Windows.",
                    "Run setup again and approve the Windows prompt."));
        }
        finally
        {
            _vpnActionInProgress = false;
            RenderActiveTabPreservingScroll();
        }
    }

    private static bool IsTunnelTransportError(Exception error) =>
        error is IOException or UnauthorizedAccessException or TimeoutException or
            OperationCanceledException or System.ComponentModel.Win32Exception or
            System.Text.Json.JsonException;

    private void RenderActiveTabPreservingScroll(bool reuseCachedPage = false)
    {
        if (_activeTab == MainTab.Home && _activeShellContentDialog is not null)
        {
            UpdateHomeGlobePresentation();
            return;
        }
        if (IsHostedInWebViewShell())
        {
            UpdateShellStatus();
            return;
        }
        var offset = PageScroll.Offset;
        ShowTab(_activeTab, reuseCachedPage);
        PageScroll.Offset = offset;
    }

    private void ShowSignInDialog() => _ = ShowSetupWindowAsync();

    private async Task RestoreSessionAsync(CancellationToken cancellationToken = default)
    {
        string? token;
        try
        {
            token = WindowsSessionStore.Load();
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (token is null)
        {
            RestoreImportedSubscription();
            return;
        }

        _sessionToken = token;
        // A saved session can show the shared desktop shell while the API loads.
        // Keep first-run pairing and explicit imports outside WebKit startup.
        if (OperatingSystem.IsLinux() && IsVisible && _activeTab == MainTab.Home &&
            _initialImportUrl is null && _pendingExternalImportUrl is null)
        {
            _homeMapInitializationAllowed = true;
            ShowTab(MainTab.Home);
        }
        var subscriptionSnapshotLoaded = false;
        try
        {
            await RefreshAccountDataAsync(token, cancellationToken);
            // A successful API response, including an explicit no-subscription
            // result, is authoritative. Do not replace it with the older offline cache.
            subscriptionSnapshotLoaded = _keysSnapshot is not null;
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            ClearLocalSession();
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or OperationCanceledException or IOException)
        {
            _account = null;
            _keysSnapshot = null;
            _routes = [];
            ClearAwgTraffic("error");
            _profileLoadIssue = Copy("Не удалось загрузить данные аккаунта.", "Could not load account data.");
        }

        if (!subscriptionSnapshotLoaded)
            RestoreImportedSubscription();

        if (IsVisible)
            ShowTab(_activeTab);
    }

    private async Task<bool> RefreshAccountDataAsync(
        string token,
        CancellationToken cancellationToken = default,
        TelegramAccount? verifiedAccount = null,
        IProgress<string>? progress = null)
    {
        Services.UiDiagnostics.Log("RefreshAccountDataAsync started");
        if (_sessionToken == token)
        {
            ClearAwgTraffic("loading");
            if (IsVisible)
                RenderActiveTabPreservingScroll();
        }
        var accountTask = verifiedAccount is null
            ? _telegramApi.GetAccountAsync(token, cancellationToken)
            : Task.FromResult(verifiedAccount);
        var subscriptionTask = _telegramApi.GetSubscriptionAsync(token, cancellationToken, progress);
        var awgTrafficTask = LoadAwgTrafficForRefreshAsync(token, cancellationToken);
        var proxyTrafficTask = LoadProxyTrafficForRefreshAsync(token, cancellationToken);
        var avatarTask = RefreshTelegramAvatarAsync(token, cancellationToken);
        if (verifiedAccount is not null)
        {
            _account = verifiedAccount;
            if (_sessionToken == token && IsVisible)
                RenderActiveTabPreservingScroll();
        }

        try
        {
            await Task.WhenAll(accountTask, subscriptionTask, awgTrafficTask, proxyTrafficTask, avatarTask);
            if (_sessionToken != token)
                return false;
            _account = await accountTask;
            _keysSnapshot = await subscriptionTask;
            var awgTraffic = await awgTrafficTask;
            _awgTraffic = awgTraffic.Traffic;
            _awgTrafficState = awgTraffic.State;
            var proxyTraffic = await proxyTrafficTask;
            _proxyTraffic = proxyTraffic.Traffic;
            _proxyTrafficState = proxyTraffic.State;
            _routes = _keysSnapshot.Routes;
            _profileLoadIssue = _keysSnapshot.HappAvailable
                ? null
                : Copy("Активная подписка не найдена", "No active subscription found");
            if (!_routes.Any(route => route.Id == _selectedRoute))
            {
                _selectedRoute = "auto";
                SavePreferences();
            }
            Services.UiDiagnostics.Log($"RefreshAccountDataAsync success (happAvailable={_keysSnapshot.HappAvailable}, routes={_routes.Count})");
            return _keysSnapshot.HappAvailable;
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            if (_sessionToken != token)
                return false;
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (_sessionToken != token)
                return false;
            if (_sessionToken == token)
                ClearAwgTraffic("error");
            throw;
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or OperationCanceledException or IOException)
        {
            if (_sessionToken != token)
                return false;
            if (_sessionToken == token && awgTrafficTask.IsCompletedSuccessfully)
            {
                var awgTraffic = awgTrafficTask.Result;
                _awgTraffic = awgTraffic.Traffic;
                _awgTrafficState = awgTraffic.State;
            }
            if (accountTask.IsCompletedSuccessfully)
                _account = accountTask.Result;
            // A failed refresh is not an authoritative empty subscription.
            // Logout and successful responses still replace the session catalog.
            _profileLoadIssue = error is TelegramApiException { Code: "subscription_invalid_routes_outbounds_empty" or
                "subscription_invalid_routes_outbounds_no_network" }
                ? Copy("Подписка не содержит доступных маршрутов. Проверь её и повтори обновление позже.",
                    "The subscription has no available routes. Check it and refresh again later.")
                : Copy("Не удалось загрузить маршруты. Повтори обновление позже.",
                    "Could not load routes. Try refreshing again later.");
            return false;
        }
    }

    private async Task<(string State, TelegramAwgTraffic? Traffic)> LoadProxyTrafficForRefreshAsync(
        string token,
        CancellationToken cancellationToken)
    {
        try
        {
            var traffic = await _telegramApi.GetProxyTrafficAsync(token, cancellationToken);
            return (traffic is null ? "absent" : "ready", traffic);
        }
        catch (TelegramApiException error) when (error.IsUnauthorized)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception error) when (error is TelegramApiException or HttpRequestException or OperationCanceledException or IOException)
        {
            return ("error", null);
        }
    }

}
