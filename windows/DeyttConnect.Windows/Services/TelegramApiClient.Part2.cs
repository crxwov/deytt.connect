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
    public async Task<string> GetPaymentStatusAsync(
        string token,
        string externalId,
        CancellationToken cancellationToken = default)
    {
        if (!Regex.IsMatch(externalId, "^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadRequest);
        using var response = await SendJsonAsync(
            "/api/tg/payment-status?external_id=" + Uri.EscapeDataString(externalId),
            HttpMethod.Get, null, token, cancellationToken);
        return ReadString(response.RootElement, "status") ??
               throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
    }

    public async Task<IReadOnlyList<TelegramAppSession>> GetSessionsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendJsonAsync(
            "/api/tg/sessions", HttpMethod.Get, null, token, cancellationToken);
        if (!response.RootElement.TryGetProperty("sessions", out var values) ||
            values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > 64)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);

        var sessions = new List<TelegramAppSession>();
        foreach (var item in values.EnumerateArray())
        {
            var id = ReadString(item, "id");
            if (item.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(id) ||
                id.Length > 128 || id.Any(char.IsControl))
                continue;
            var client = ReadString(item, "client");
            var label = SafeLabel(ReadString(item, "label"), "deytt.connect");
            if (string.Equals(client, "telegram", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Telegram Mini App", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var deviceOs = ReadString(item, "device_os");
            var deviceModel = ReadString(item, "device_model");
            sessions.Add(new TelegramAppSession(
                id,
                label,
                ReadBoolean(item, "current") ?? false,
                ReadString(item, "created_at"),
                ReadString(item, "expires_at"),
                client,
                deviceOs,
                deviceModel));
        }
        return sessions;
    }

    public async Task RevokeSessionAsync(
        string token,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 128 || sessionId.Any(char.IsControl))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadRequest);
        using var response = await SendJsonAsync(
            "/api/tg/sessions/revoke", HttpMethod.Post, new { session_id = sessionId }, token, cancellationToken);
        if (ReadBoolean(response.RootElement, "ok") is false)
            throw new TelegramApiException("session_revoke_unconfirmed", HttpStatusCode.BadGateway);
    }

    public async Task ResetKeysAsync(
        string token,
        string scope,
        CancellationToken cancellationToken = default)
    {
        if (scope is not ("all" or "awg" or "happ"))
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadRequest);
        using var response = await SendJsonAsync(
            "/api/tg/keys/reset", HttpMethod.Post, new { scope }, token, cancellationToken);
        if (ReadBoolean(response.RootElement, "ok") is false)
            throw new TelegramApiException("key_reset_unconfirmed", HttpStatusCode.BadGateway);
    }

    private static void ValidateCheckoutKind(string kind)
    {
        if (kind is not ("preset" or "custom" or "add_time" or "add_devices"))
            throw new TelegramApiException("invalid_checkout_kind", HttpStatusCode.BadRequest);
    }

    private static bool TryReadInt32(JsonElement element, string propertyName, out int result)
    {
        result = 0;
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(propertyName, out var value) && value.TryGetInt32(out result);
    }

    public async Task SetHappDeviceBlockedAsync(
        string token,
        long deviceId,
        bool blocked,
        CancellationToken cancellationToken = default)
    {
        if (deviceId <= 0)
            throw new TelegramApiException("device_update_unconfirmed", HttpStatusCode.BadRequest);
        var action = blocked ? "revoke" : "restore";
        using var result = await SendJsonAsync(
            $"/api/tg/happ/devices/{action}", HttpMethod.Post,
            new { device_id = deviceId }, token, cancellationToken);
        var root = result.RootElement;
        if (!ReadBoolean(root, "ok") is true || ReadBoolean(root, "blocked") != blocked)
            throw new TelegramApiException("device_update_unconfirmed", HttpStatusCode.BadGateway);
    }

    public async Task LogoutAsync(string token, CancellationToken cancellationToken = default)
    {
        using var response = await SendJsonAsync(
            "/api/tg/logout", HttpMethod.Post, new { }, token, cancellationToken);
    }

    private async Task<JsonDocument> SendJsonAsync(
        string path,
        HttpMethod method,
        object? body,
        string? token,
        CancellationToken cancellationToken)
    {
        if (!path.StartsWith("/api/tg/", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException("Only first-party Telegram API endpoints are allowed.");

        using var request = new HttpRequestMessage(method, new Uri(ApiBase, path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("deytt-connect/windows");
        request.Headers.TryAddWithoutValidation("X-Deytt-Client", "deytt-connect");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };

        if (token is not null)
        {
            if (token.Length is < 32 or > 256)
                throw new TelegramApiException("session_invalid", HttpStatusCode.Unauthorized);
            request.Headers.TryAddWithoutValidation(SessionHeader, token);
        }

        if (body is not null)
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
        if (request.Content is not null)
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(EssentialRequestTimeout);
        try
        {
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, requestTimeout.Token);
            var payload = await ReadBoundedAsync(response.Content, requestTimeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new TelegramApiException(ReadErrorCode(payload), response.StatusCode);
            try
            {
                return JsonDocument.Parse(payload.Length == 0 ? "{}"u8.ToArray().AsMemory() : payload.AsMemory());
            }
            catch (JsonException)
            {
                throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpContent content,
        CancellationToken cancellationToken,
        int maxBytes = MaxResponseBytes)
    {
        if (content.Headers.ContentLength is long length && length > maxBytes)
            throw new TelegramApiException("response_too_large", HttpStatusCode.BadGateway);

        await using var input = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[8 * 1024];
        while (true)
        {
            var count = await input.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (count == 0)
                break;
            if (output.Length + count > maxBytes)
                throw new TelegramApiException("response_too_large", HttpStatusCode.BadGateway);
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }
        return output.ToArray();
    }

    internal async Task<IReadOnlyList<WindowsAwgProfile>> FetchAwgProfilesAsync(
        Uri subscriptionUri,
        string sessionToken,
        CancellationToken cancellationToken = default)
    {
        using var fetchBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        fetchBudget.CancelAfter(OptionalAwgFetchBudget);
        var fetchToken = fetchBudget.Token;

        var cacheKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(subscriptionUri.AbsoluteUri + "\n" + sessionToken)));
        var cached = _lastAwgProfiles;
        var previous = cached?.Key == cacheKey ? cached.Profiles : [];
        var profiles = await Task.WhenAll(
            FetchAwgProfilesForGenerationAsync(subscriptionUri, sessionToken, "15", fetchToken, cancellationToken, new AwgDiagnosticBudget(), previous),
            FetchAwgProfilesForGenerationAsync(subscriptionUri, sessionToken, "31", fetchToken, cancellationToken, new AwgDiagnosticBudget(), previous));
        cancellationToken.ThrowIfCancellationRequested();

        var merged = MergeAwgProfiles(profiles);
        _lastAwgProfiles = new AwgProfileCache(cacheKey, merged);
        return merged;
    }

    private AwgProfileCache? _lastAwgProfiles;
    private sealed record AwgProfileCache(string Key, IReadOnlyList<WindowsAwgProfile> Profiles);

    internal static IReadOnlyList<WindowsAwgProfile> MergeAwgProfiles(
        params IReadOnlyList<WindowsAwgProfile>[] generations)
    {
        if (generations.Length == 0)
            return [];

        var profiles = new List<WindowsAwgProfile>(
            Math.Min(MaxAwgProfileCount, generations.Sum(items => items.Count)));
        var profilesBytes = 0;
        var maxGenerationCount = generations.Max(items => items.Count);
        for (var index = 0; index < maxGenerationCount && profiles.Count < MaxAwgProfileCount; index++)
        {
            foreach (var generation in generations)
            {
                if (index >= generation.Count)
                    continue;
                if (profiles.Count == MaxAwgProfileCount)
                    break;
                var profile = generation[index];
                var bodyBytes = Encoding.UTF8.GetByteCount(profile.Config);
                if (profilesBytes + bodyBytes > MaxAwgProfilesTotalBytes)
                    continue;
                profiles.Add(profile);
                profilesBytes += bodyBytes;
            }
        }
        return profiles;
    }

    private async Task<IReadOnlyList<WindowsAwgProfile>> FetchAwgProfilesForGenerationAsync(
        Uri subscriptionUri,
        string sessionToken,
        string generation,
        CancellationToken fetchToken,
        CancellationToken cancellationToken,
        AwgDiagnosticBudget diagnostics,
        IReadOnlyList<WindowsAwgProfile> previous)
    {
        IReadOnlyList<WindowsAwgProfile> PreviousFamily() => previous.Where(profile => profile.Generation == generation).ToArray();
        AwgDownload? first;
        try
        {
            first = await DownloadAwgProfileAsync(subscriptionUri, null, generation, sessionToken, fetchToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            diagnostics.Report(generation, "base_timeout", null);
            return PreviousFamily();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (TelegramApiException error)
        {
            diagnostics.Report(generation, "base_failed", error.StatusCode);
            return (int)error.StatusCode >= 500 || error.StatusCode == HttpStatusCode.TooManyRequests ? PreviousFamily() : [];
        }
        catch (HttpRequestException)
        {
            diagnostics.Report(generation, "base_failed", null);
            return PreviousFamily();
        }
        catch (Exception error) when (IsNonFatal(error))
        {
            diagnostics.Report(generation, "base_failed", null);
            return [];
        }

        if (first is null)
        {
            diagnostics.Report(generation, "base_missing", HttpStatusCode.NotFound);
            return [];
        }

        IReadOnlyList<AwgServer> servers;
        if (string.IsNullOrWhiteSpace(first.Manifest))
        {
            if (TryValidateAwg(first.Config))
                return [CreateAwgProfile(generation, null, "Основной", "AWG", first.Config!)];
            diagnostics.Report(generation, "base_invalid", null);
            return [];
        }

        try
        {
            if (Encoding.UTF8.GetByteCount(first.Manifest) > MaxAwgManifestBytes)
                return PrimaryProfile();
            using var manifest = JsonDocument.Parse(first.Manifest);
            if (manifest.RootElement.ValueKind != JsonValueKind.Array ||
                manifest.RootElement.GetArrayLength() > 16)
                return PrimaryProfile();
            var parsedServers = new List<AwgServer>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in manifest.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || ReadString(item, "id") is not { Length: > 0 } id ||
                    id.Length > 128 || id.Any(char.IsControl) || !ids.Add(id))
                    return PrimaryProfile();
                parsedServers.Add(new AwgServer(
                    id,
                    SafeLabel(ReadString(item, "label"), id),
                    SafeLabel(ReadString(item, "short_label"), id.ToUpperInvariant())));
            }
            servers = parsedServers;
        }
        catch (JsonException)
        {
            return PrimaryProfile();
        }

        if (servers.Count == 0)
            return TryValidateAwg(first.Config)
                ? [CreateAwgProfile(generation, null, "Основной", "AWG", first.Config!)]
                : [];

        var configs = new string?[servers.Count];
        var retryable = Enumerable.Repeat(true, servers.Count).ToArray();
        if (TryValidateAwg(first.Config))
            configs[0] = first.Config;

        try
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(0, servers.Count),
                new ParallelOptions
                {
                    CancellationToken = fetchToken,
                    MaxDegreeOfParallelism = MaxConcurrentAwgProfileRequests,
                },
                async (index, token) =>
                {
                    if (configs[index] is not null)
                        return;

                    try
                    {
                        var response = await DownloadAwgProfileAsync(
                            subscriptionUri, servers[index].Id, generation, sessionToken, token);
                        retryable[index] = false;
                        if (TryValidateAwg(response?.Config))
                            configs[index] = response!.Config;
                        else
                            diagnostics.Report(generation, response is null ? "edge_missing" : "edge_invalid",
                                response is null ? HttpStatusCode.NotFound : null);
                    }
                    catch (TelegramApiException error)
                    {
                        retryable[index] = (int)error.StatusCode >= 500 || error.StatusCode == HttpStatusCode.TooManyRequests;
                        diagnostics.Report(generation, "edge_failed", error.StatusCode);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !fetchToken.IsCancellationRequested)
                    {
                        // Skip an individually timed-out optional edge while the overall budget remains.
                    }
                    catch (OperationCanceledException)
                    {
                        diagnostics.Report(generation, "edge_timeout", null);
                        throw;
                    }
                    catch (Exception error) when (IsNonFatal(error))
                    {
                        retryable[index] = error is HttpRequestException;
                        diagnostics.Report(generation, "edge_failed", null);
                    }
                });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Return profiles completed before the optional-fetch deadline.
        }

        cancellationToken.ThrowIfCancellationRequested();

        var profiles = new List<WindowsAwgProfile>(servers.Count);
        var profilesBytes = 0;
        for (var index = 0; index < servers.Count; index++)
        {
            var server = servers[index];
            var body = configs[index] ?? (retryable[index]
                ? previous.FirstOrDefault(profile => profile.Generation == generation && profile.ServerId == server.Id)?.Config
                : null);
            if (body is null)
                continue;

            var bodyBytes = Encoding.UTF8.GetByteCount(body);
            if (profilesBytes + bodyBytes <= MaxAwgProfilesTotalBytes)
            {
                profiles.Add(CreateAwgProfile(generation, server.Id, server.Label, server.ShortLabel, body));
                profilesBytes += bodyBytes;
            }
        }
        return profiles;

        IReadOnlyList<WindowsAwgProfile> PrimaryProfile()
        {
            diagnostics.Report(generation, "manifest_invalid", null);
            return TryValidateAwg(first.Config)
                ? [CreateAwgProfile(generation, null, "Основной", "AWG", first.Config!)]
                : [];
        }
    }

    private static bool IsNonFatal(Exception error) =>
        error is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

}
