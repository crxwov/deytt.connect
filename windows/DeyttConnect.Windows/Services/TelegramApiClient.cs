using DeyttConnect.Protocol;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeyttConnect.Shared;

namespace DeyttConnect.Windows.Services;

public sealed partial class TelegramApiClient
{
    private static readonly Uri ApiBase = new("https://deytt.space");
    private static readonly Regex UsernamePattern = new("\\A[A-Za-z0-9_]{5,32}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex CodePattern = new("^[0-9]{6}$", RegexOptions.CultureInvariant);
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        SslOptions = new System.Net.Security.SslClientAuthenticationOptions
        {
            CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
        },
    })
    {
        Timeout = TimeSpan.FromSeconds(45),
    };

    // AmneziaWG is optional during setup; never let its edge list hold the
    // required subscription profile behind one HTTP timeout per edge.
    private static readonly TimeSpan OptionalAwgFetchBudget = TimeSpan.FromSeconds(30);
    private const int MaxConcurrentAwgProfileRequests = 4;
    private static readonly TimeSpan EssentialRequestTimeout = TimeSpan.FromSeconds(30);
    // Bound required metadata and profile work; optional AWG has its own deadline.
    private static readonly TimeSpan SubscriptionFetchBudget = TimeSpan.FromSeconds(35);

    private const string SessionHeader = "X-TG-App-Token";
    private const string AwgServersHeader = "X-Deytt-Awg-Servers";
    private const int MaxResponseBytes = 512 * 1024;
    private const int MaxAvatarBytes = 512 * 1024;
    private const int MaxProfileBytes = 2 * 1024 * 1024;
    private const int MaxAwgManifestBytes = 32 * 1024;
    private const int MaxAwgProfileCount = 32;
    private const int MaxAwgProfilesTotalBytes = 4 * 1024 * 1024;

    private readonly HttpClient _http;

    public TelegramApiClient() : this(SharedHttp) { }

    internal TelegramApiClient(HttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

    /// <summary>Returns the display form with one @; API requests omit that prefix.</summary>
    public static bool TryNormalizeUsername(string? username, out string normalized)
    {
        normalized = "";
        var candidate = username?.Trim() ?? "";
        if (candidate.StartsWith('@'))
            candidate = candidate[1..];
        if (!UsernamePattern.IsMatch(candidate))
            return false;
        normalized = $"@{candidate}";
        return true;
    }

    public async Task<PairingStart> StartPairingAsync(string username, CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeUsername(username, out var normalized))
            throw new TelegramApiException("invalid_username", HttpStatusCode.UnprocessableEntity);

        using var response = await SendJsonAsync(
            "/api/tg/mobile/pair/start", HttpMethod.Post,
            new { username = normalized[1..] }, null, cancellationToken);

        var root = response.RootElement;
        return new PairingStart(
            RequiredString(root, "challenge"),
            RequiredBotUrl(root, "bot_url"),
            OptionalString(root, "delivery") ?? "start_required");
    }

    public async Task<VerifiedPairing> VerifyPairingAsync(
        string challenge,
        string code,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(challenge) || challenge.Length > 128 || !CodePattern.IsMatch(code))
            throw new TelegramApiException("pair_code_invalid", HttpStatusCode.BadRequest);

        using var response = await SendJsonAsync(
            "/api/tg/mobile/pair/verify", HttpMethod.Post,
            new { challenge, code }, null, cancellationToken);

        var root = response.RootElement;
        var token = RequiredString(root, "token");
        if (token.Length is < 32 or > 256)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);

        var profile = RequiredObject(root, "profile");
        return new VerifiedPairing(token, TelegramAccount.ParseProfile(profile));
    }

    public async Task<TelegramAccount> GetAccountAsync(string token, CancellationToken cancellationToken = default)
    {
        using var response = await SendJsonAsync(
            "/api/tg/me", HttpMethod.Get, null, token, cancellationToken);
        return TelegramAccount.ParseProfile(RequiredObject(response.RootElement, "profile"));
    }

    public async Task<TelegramAwgTraffic?> GetAwgTrafficAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendJsonAsync(
            "/api/tg/traffic", HttpMethod.Get, null, token, cancellationToken);
        var root = response.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("awg", out var awg))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        if (awg.ValueKind == JsonValueKind.Null)
            return null;
        if (awg.ValueKind != JsonValueKind.Object ||
            !awg.TryGetProperty("quota_bytes", out var quota) || quota.ValueKind != JsonValueKind.Number ||
            !quota.TryGetInt64(out var quotaBytes) || quotaBytes < 0 ||
            !awg.TryGetProperty("used_bytes", out var used) || used.ValueKind != JsonValueKind.Number ||
            !used.TryGetInt64(out var usedBytes) || usedBytes < 0)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);

        if (!awg.TryGetProperty("expires_at", out var expiry) ||
            expiry.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        var expiresAt = expiry.ValueKind == JsonValueKind.String ? expiry.GetString() : null;
        if (expiresAt is not null && !TryParseUtc(expiresAt, out expiresAt))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        var daysLeft = awg.TryGetProperty("days_left", out var days) && days.ValueKind == JsonValueKind.Number &&
                       days.TryGetInt32(out var value)
            ? value
            : (int?)null;
        return new TelegramAwgTraffic(quotaBytes, usedBytes, expiresAt, daysLeft);
    }

    /// <summary>Traffic of the proxy plan that carries the CDN LTE whitelist key.</summary>
    public async Task<TelegramAwgTraffic?> GetProxyTrafficAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendJsonAsync(
            "/api/tg/traffic", HttpMethod.Get, null, token, cancellationToken);
        var root = response.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("proxy", out var proxy))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        if (proxy.ValueKind == JsonValueKind.Null)
            return null;
        if (proxy.ValueKind != JsonValueKind.Object ||
            !proxy.TryGetProperty("quota_bytes", out var quota) || quota.ValueKind != JsonValueKind.Number ||
            !quota.TryGetInt64(out var quotaBytes) || quotaBytes < 0 ||
            !proxy.TryGetProperty("used_bytes", out var used) || used.ValueKind != JsonValueKind.Number ||
            !used.TryGetInt64(out var usedBytes) || usedBytes < 0)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);

        if (!proxy.TryGetProperty("expires_at", out var expiry) ||
            expiry.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        var expiresAt = expiry.ValueKind == JsonValueKind.String ? expiry.GetString() : null;
        if (expiresAt is not null && !TryParseUtc(expiresAt, out expiresAt))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        var daysLeft = proxy.TryGetProperty("days_left", out var days) && days.ValueKind == JsonValueKind.Number &&
                       days.TryGetInt32(out var value)
            ? value
            : (int?)null;
        return new TelegramAwgTraffic(quotaBytes, usedBytes, expiresAt, daysLeft);
    }

    public async Task<byte[]?> GetAvatarAsync(string token, CancellationToken cancellationToken = default)
    {
        if (token.Length is < 32 or > 256)
            throw new TelegramApiException("session_invalid", HttpStatusCode.Unauthorized);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ApiBase, "/api/tg/me/avatar"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
        request.Headers.UserAgent.ParseAdd("deytt-connect/windows");
        request.Headers.TryAddWithoutValidation("X-Deytt-Client", "deytt-connect");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        request.Headers.TryAddWithoutValidation(SessionHeader, token);

        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(EssentialRequestTimeout);
        try
        {
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, requestTimeout.Token);
            if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
                return null;
            if (!response.IsSuccessStatusCode)
                throw new TelegramApiException(
                    response.StatusCode == HttpStatusCode.Unauthorized ? "session_invalid" : "avatar_unavailable",
                    response.StatusCode);

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is null || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                return null;
            var bytes = await ReadBoundedAsync(response.Content, requestTimeout.Token, MaxAvatarBytes);
            return bytes.Length > 0 ? bytes : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The avatar is optional; an internal response timeout must not fail account refresh.
            return null;
        }
    }

    public async Task<TelegramKeysSnapshot> GetSubscriptionAsync(
        string token,
        CancellationToken cancellationToken = default,
        IProgress<string>? progress = null)
    {
        using var subscriptionTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        subscriptionTimeout.CancelAfter(SubscriptionFetchBudget);
        var subscriptionToken = subscriptionTimeout.Token;

        progress?.Report("metadata");
        using var keys = await SendJsonAsync("/api/tg/keys", HttpMethod.Get, null, token, subscriptionToken);
        var root = keys.RootElement;
        var happ = RequiredObject(root, "happ");
        if (!happ.TryGetProperty("available", out var availableValue) ||
            availableValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);

        var devices = ParseHappDevices(happ);
        var awg = root.TryGetProperty("amneziawg", out var awgElement) &&
                  awgElement.ValueKind == JsonValueKind.Object;
        var awgActive = awg && ReadBoolean(awgElement, "active") == true;
        var awgClients = awg ? ReadArrayCount(awgElement, "clients") : 0;
        if (!availableValue.GetBoolean())
        {
            progress?.Report("ready");
            return new TelegramKeysSnapshot(false, awgActive, awgClients, devices, null, [], []);
        }

        var rawUrl = ReadString(happ, "sub_url");
        if (!TryValidateSubscriptionUrl(rawUrl, out var subscriptionUri))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);

        var profileUri = new UriBuilder(subscriptionUri!)
        {
            Query = string.IsNullOrEmpty(subscriptionUri!.Query)
                ? "format=singbox&route_engines=xray-v1"
                : $"{subscriptionUri.Query.TrimStart('?')}&format=singbox&route_engines=xray-v1",
        }.Uri;
        using var request = new HttpRequestMessage(HttpMethod.Get, profileUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("deytt-connect/windows");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        WindowsSubscriptionDeviceIdentity.AddProfileHeaders(request, token);

        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(subscriptionToken);
        requestTimeout.CancelAfter(EssentialRequestTimeout);
        byte[] payload;
        string? cdnLteMetadata = null;
        progress?.Report("profile");
        try
        {
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, requestTimeout.Token);
            payload = await ReadBoundedAsync(response.Content, requestTimeout.Token, MaxProfileBytes);
            if (response.Headers.TryGetValues("X-Deytt-Device-Blocked", out var blockedValues) &&
                blockedValues.Any(value => string.Equals(value.Trim(), "1", StringComparison.Ordinal)))
                throw new TelegramApiException("device_blocked", HttpStatusCode.Forbidden);
            if (!response.IsSuccessStatusCode)
                throw new TelegramApiException(ReadErrorCode(payload), response.StatusCode);
            if (response.Headers.TryGetValues("X-Deytt-Cdn-Lte", out var lteValues))
                cdnLteMetadata = lteValues.SingleOrDefault();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        var profileStage = "json";
        try
        {
            using var profile = JsonDocument.Parse(payload.AsMemory());
            profileStage = "utf8";
            var profileJson = new UTF8Encoding(false, true).GetString(payload);
            profileStage = "normalize";
            profileJson = WindowsSubscriptionProfileNormalizer.AddTunForEmptyInbounds(profileJson);
            profileJson = CdnLteProfile.Attach(profileJson, cdnLteMetadata);
            XrayRouteProfile.Validate(profileJson);
            using var normalizedProfile = JsonDocument.Parse(profileJson);
            progress?.Report("optional");
            profileStage = "awg";
            var awgProfiles = await FetchAwgProfilesAsync(subscriptionUri!, token, cancellationToken);
            if (awgProfiles.Count == 0 && (awgActive || awgClients > 0))
                System.Diagnostics.Trace.TraceWarning(
                    "AmneziaWG is advertised for this account ({0} active key(s)), but no usable route profile was returned.",
                    awgClients);
            profileStage = "routes";
            var routes = WindowsRouteCatalog.Parse(normalizedProfile.RootElement, awgProfiles);
            progress?.Report("ready");
            return new TelegramKeysSnapshot(true, awgActive, awgClients, devices, profileJson, routes, awgProfiles);
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException or InvalidDataException or
                                      InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            var diagnosticCode = SubscriptionProfileErrorCode(profileStage, error);
            System.Diagnostics.Trace.TraceError("Telegram subscription profile rejected at {0} ({1}).",
                profileStage, error.GetType().Name);
            throw new TelegramApiException(diagnosticCode, HttpStatusCode.BadGateway);
        }
    }

    private static string SubscriptionProfileErrorCode(string stage, Exception error)
    {
        if (stage != "routes" || error is not InvalidDataException invalid)
            return $"subscription_invalid_{stage}";

        return invalid.Message switch
        {
            "The subscription root is not an object." => "subscription_invalid_routes_root",
            "The subscription has no inbound list." => "subscription_invalid_routes_inbounds",
            "The subscription has no TUN inbound." => "subscription_invalid_routes_tun",
            "The subscription has an empty inbound list." => "subscription_invalid_routes_inbounds_empty",
            "The subscription has only proxy inbounds." => "subscription_invalid_routes_inbounds_proxy",
            "The subscription TUN inbound has no address." => "subscription_invalid_routes_tun_address_missing",
            "The subscription TUN address is not an array." => "subscription_invalid_routes_tun_address_shape",
            "The subscription has no outbounds." => "subscription_invalid_routes_outbounds",
            "The subscription has an empty outbound list." => "subscription_invalid_routes_outbounds_empty",
            "The subscription has no network outbounds or endpoints." => "subscription_invalid_routes_outbounds_no_network",
            "The subscription has invalid or duplicate profile tags." => "subscription_invalid_routes_tags",
            "The subscription is missing the automatic or RU-DE route." => "subscription_invalid_routes_automatic",
            "The subscription is missing both automatic and RU-DE routes." => "subscription_invalid_routes_auto_chain",
            "The subscription is missing the automatic route." => "subscription_invalid_routes_auto",
            "The subscription is missing the RU-DE route." => "subscription_invalid_routes_chain",
            "The subscription is missing a required route." => "subscription_invalid_routes_required",
            "The subscription has an unsupported route or DNS policy." => "subscription_invalid_routes_policy",
            _ => "subscription_invalid_routes",
        };
    }

    public async Task<IReadOnlyList<TelegramTariff>> GetTariffsAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await SendJsonAsync("/api/tg/tariffs", HttpMethod.Get, null, null, cancellationToken);
        if (!response.RootElement.TryGetProperty("tariffs", out var values) ||
            values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > 64)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);

        var tariffs = new List<TelegramTariff>();
        foreach (var item in values.EnumerateArray())
        {
            var code = ReadString(item, "code");
            var name = ReadString(item, "name");
            if (item.ValueKind != JsonValueKind.Object ||
                string.IsNullOrWhiteSpace(code) || code.Length > 80 || code.Any(char.IsControl) ||
                !TryReadInt32(item, "devices", out var devices) || devices is < 1 or > 10 ||
                !TryReadInt32(item, "months", out var months) || months is < 1 or > 36 ||
                !TryReadInt32(item, "rubles", out var rubles) || rubles < 0)
                continue;
            tariffs.Add(new TelegramTariff(code, SafeLabel(name, code), devices, months, rubles));
        }
        return tariffs;
    }

    public async Task<TelegramQuote> GetQuoteAsync(
        string token,
        string kind,
        string? plan = null,
        int? months = null,
        int? devices = null,
        int? extra = null,
        CancellationToken cancellationToken = default)
    {
        ValidateCheckoutKind(kind);
        var parts = new List<string> { "kind=" + Uri.EscapeDataString(kind) };
        if (!string.IsNullOrWhiteSpace(plan))
        {
            if (plan.Length > 80 || plan.Any(char.IsControl))
                throw new TelegramApiException("invalid_response", HttpStatusCode.BadRequest);
            parts.Add("plan=" + Uri.EscapeDataString(plan));
        }
        if (months is not null)
            parts.Add("months=" + months.Value);
        if (devices is not null)
            parts.Add("devices=" + devices.Value);
        if (extra is not null)
            parts.Add("extra=" + extra.Value);
        if (months is < 1 or > 36 || devices is < 1 or > 10 || extra is < 1 or > 10)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadRequest);

        using var response = await SendJsonAsync(
            "/api/tg/quote?" + string.Join('&', parts), HttpMethod.Get, null, token, cancellationToken);
        var root = response.RootElement;
        if (!TryReadInt32(root, "devices", out var quotedDevices) || quotedDevices is < 1 or > 10 ||
            (!TryReadInt32(root, "months", out var quotedMonths) && kind != "add_devices") ||
            quotedMonths is < 0 or > 36 || quotedMonths == 0 && kind != "add_devices" ||
            !TryReadInt32(root, "rubles", out var rubles) || rubles < 0 ||
            !TryReadInt32(root, "stars", out var stars) || stars < 0)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        return new TelegramQuote(ReadString(root, "name") ?? plan ?? "Подписка",
            quotedDevices, quotedMonths, rubles, stars);
    }

    public async Task<TelegramCheckout> CreateCheckoutAsync(
        string token,
        string kind,
        string method,
        string? plan = null,
        int? months = null,
        int? devices = null,
        int? extra = null,
        CancellationToken cancellationToken = default)
    {
        ValidateCheckoutKind(kind);
        if (method is not ("stars" or "platega"))
            throw new TelegramApiException("invalid_payment_method", HttpStatusCode.BadRequest);
        if (months is < 1 or > 36 || devices is < 1 or > 10 || extra is < 1 or > 10)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadRequest);

        var body = new Dictionary<string, object?>
        {
            ["kind"] = kind,
            ["method"] = method,
        };
        if (plan is not null) body["plan"] = plan;
        if (months is not null) body["months"] = months.Value;
        if (devices is not null) body["devices"] = devices.Value;
        if (extra is not null) body["extra"] = extra.Value;

        using var response = await SendJsonAsync("/api/tg/checkout", HttpMethod.Post, body, token, cancellationToken);
        var root = response.RootElement;
        var urlProperty = method == "stars" ? "invoice_url" : "pay_url";
        var paymentUrl = ReadString(root, urlProperty);
        if (!Uri.TryCreate(paymentUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || uri.UserInfo.Length != 0)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        var externalId = ReadString(root, "external_id");
        if (externalId is not null && !Regex.IsMatch(externalId, "^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        return new TelegramCheckout(uri.AbsoluteUri, externalId);
    }

}

