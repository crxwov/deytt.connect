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
    private sealed class AwgDiagnosticBudget
    {
        private const int MaxEntries = 8;
        private int _entries;

        public void Report(string generation, string stage, HttpStatusCode? statusCode)
        {
            if (Interlocked.Increment(ref _entries) > MaxEntries)
                return;
            var status = statusCode?.ToString() ?? "transport";
            System.Diagnostics.Trace.TraceWarning(
                "AmneziaWG optional fetch failed at {0}/{1} ({2}).", generation, stage, status);
        }
    }

    private async Task<AwgDownload?> DownloadAwgProfileAsync(
        Uri subscriptionUri,
        string? serverId,
        string generation,
        string sessionToken,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BuildAwgUri(subscriptionUri, serverId, generation));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        request.Headers.UserAgent.ParseAdd("deytt-connect/windows");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        WindowsSubscriptionDeviceIdentity.AddProfileHeaders(request, sessionToken);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var manifest = response.Headers.TryGetValues(AwgServersHeader, out var values)
            ? values.FirstOrDefault()
            : null;
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new TelegramApiException("subscription_unavailable", response.StatusCode);
        if (!response.IsSuccessStatusCode)
            throw new TelegramApiException("subscription_unavailable", response.StatusCode);

        var bytes = await ReadBoundedAsync(response.Content, cancellationToken,
            WindowsAwgProfileParser.MaximumProfileBytes);
        try
        {
            return new AwgDownload(new UTF8Encoding(false, true).GetString(bytes), manifest);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    internal static Uri BuildAwgUri(Uri subscriptionUri, string? serverId, string generation = "31")
    {
        if (generation is not ("15" or "31"))
            throw new ArgumentOutOfRangeException(nameof(generation));
        var builder = new UriBuilder(subscriptionUri);
        var parts = builder.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part =>
            {
                var separator = part.IndexOf('=');
                var key = separator < 0 ? part : part[..separator];
                return !Uri.UnescapeDataString(key).Equals("format", StringComparison.OrdinalIgnoreCase) &&
                       !Uri.UnescapeDataString(key).Equals("version", StringComparison.OrdinalIgnoreCase) &&
                       !Uri.UnescapeDataString(key).Equals("server_id", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();
        parts.Add(generation == "15" ? "format=amneziawg" : "format=amneziawg31");
        if (serverId is not null)
            parts.Add("server_id=" + Uri.EscapeDataString(serverId));
        builder.Query = string.Join('&', parts);
        return builder.Uri;
    }

    private static bool TryValidateAwg(string? config)
    {
        try
        {
            _ = WindowsAwgProfileParser.Parse(config, "deytt-validation");
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
        catch (Exception error) when (IsNonFatal(error))
        {
            return false;
        }
    }

    private static WindowsAwgProfile CreateAwgProfile(
        string generation, string? serverId, string label, string shortLabel, string config)
    {
        var routePrefix = "awg" + generation;
        var routeId = serverId is null ? routePrefix : routePrefix + ":" + Base64Url(Encoding.UTF8.GetBytes(serverId));
        return new WindowsAwgProfile(routeId, serverId, label, shortLabel, config, generation);
    }

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string SafeLabel(string? value, string fallback)
    {
        var normalized = value?.Trim();
        return string.IsNullOrEmpty(normalized) || normalized.Length > 128 || normalized.Any(char.IsControl)
            ? fallback
            : normalized;
    }

    private static string ReadErrorCode(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            return OptionalString(document.RootElement, "error") ?? "request_failed";
        }
        catch (JsonException)
        {
            return "request_failed";
        }
    }

    private static string RequiredString(JsonElement element, string propertyName) =>
        OptionalString(element, propertyName) is { Length: > 0 } value
            ? value
            : throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);

    private static JsonElement RequiredObject(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != JsonValueKind.Object)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        return value;
    }

    private static string? OptionalString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string RequiredBotUrl(JsonElement element, string propertyName)
    {
        var value = RequiredString(element, propertyName);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("t.me", StringComparison.OrdinalIgnoreCase) ||
            uri.Port != 443)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);
        return uri.AbsoluteUri;
    }

    private static bool TryValidateSubscriptionUrl(string? value, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var parsed))
            return false;
        var host = parsed.Host.TrimEnd('.');
        var allowedHost = host.Equals("deytt.space", StringComparison.OrdinalIgnoreCase) ||
                          host.EndsWith(".deytt.space", StringComparison.OrdinalIgnoreCase);
        var pathParts = parsed.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (!parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !allowedHost || parsed.UserInfo.Length != 0 || parsed.Port != 443 ||
            parsed.Fragment.Length != 0 || pathParts.Length != 3 ||
            pathParts[0] != "sub" || pathParts[1] != "token" ||
            !Regex.IsMatch(pathParts[2], "^[A-Za-z0-9_-]{32,128}$", RegexOptions.CultureInvariant))
            return false;
        uri = parsed;
        return true;
    }

    private static IReadOnlyList<TelegramHappDevice> ParseHappDevices(JsonElement happ)
    {
        if (!happ.TryGetProperty("devices", out var array) || array.ValueKind != JsonValueKind.Array)
            return [];
        var devices = new List<TelegramHappDevice>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("id", out var idValue) || !idValue.TryGetInt64(out var id) || id <= 0)
                continue;
            devices.Add(new TelegramHappDevice(
                id,
                ReadBoolean(item, "blocked") == true,
                ReadString(item, "os") ?? "",
                ReadString(item, "model") ?? "",
                ReadString(item, "last_seen"))
            {
                OsVersion = ReadString(item, "os_version"),
                BlockedAt = ReadString(item, "blocked_at"),
            });
        }
        return devices;
    }

    private static int ReadArrayCount(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.GetArrayLength()
            : 0;

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryParseUtc(string value, out string utc)
    {
        utc = "";
        if (!DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
            return false;
        utc = parsed.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    private static bool? ReadBoolean(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
}
