using System.Globalization;
using System.Net;
using System.Text.Json;

namespace DeyttConnect.Windows.Services;

public sealed record PairingStart(string Challenge, string BotUrl, string Delivery);
public sealed record VerifiedPairing(string Token, TelegramAccount Account);
public sealed record TelegramTariff(string Code, string Name, int Devices, int Months, int Rubles);
public sealed record TelegramQuote(string Name, int Devices, int Months, int Rubles, int Stars);
public sealed record TelegramCheckout(string PaymentUrl, string? ExternalId);
public sealed record TelegramAppSession(string Id, string Label, bool Current, string? CreatedAt, string? ExpiresAt, string? Client = null, string? DeviceOs = null, string? DeviceModel = null);
public sealed record TelegramHappDevice(long Id, bool Blocked, string Os, string Model, string? LastSeen)
{
    public string? OsVersion { get; init; }
    public string? BlockedAt { get; init; }
}
public sealed record TelegramKeysSnapshot(
    bool HappAvailable,
    bool AmneziaActive,
    int AmneziaClients,
    IReadOnlyList<TelegramHappDevice> HappDevices,
    string? ProfileJson,
    IReadOnlyList<WindowsRoute> Routes,
    IReadOnlyList<WindowsAwgProfile> AwgProfiles);
public sealed record TelegramAwgTraffic(long QuotaBytes, long UsedBytes, string? ExpiresAt, int? DaysLeft);
public sealed record WindowsAwgProfile(
    string RouteId, string? ServerId, string Label, string ShortLabel, string Config, string Generation = "31");
internal sealed record AwgServer(string Id, string Label, string ShortLabel);
internal sealed record AwgDownload(string Config, string? Manifest);
public sealed record TelegramAccount(
    string Username,
    string FirstName,
    bool Blocked,
    TelegramSubscription? Subscription)
{
    public string LastName { get; init; } = "";
    public string? RegisteredAt { get; init; }
    public long? ServiceDays { get; init; }

    public static TelegramAccount ParseProfile(JsonElement profile)
    {
        if (profile.ValueKind != JsonValueKind.Object)
            throw new TelegramApiException("invalid_response", HttpStatusCode.BadGateway);

        var username = ReadString(profile, "username") ?? "";
        var firstName = ReadString(profile, "first_name") ?? "";
        var blocked = ReadBoolean(profile, "blocked") ?? false;
        TelegramSubscription? subscription = null;
        if (profile.TryGetProperty("subscription", out var value) && value.ValueKind == JsonValueKind.Object)
        {
            var trafficLimit = ReadInt64(value, "traffic_limit_bytes");
            subscription = new TelegramSubscription(
                ReadBoolean(value, "active") ?? false,
                ReadBoolean(value, "paid_active") ?? false,
                ReadString(value, "access_type") ?? "none",
                ReadString(value, "tariff_name") ?? ReadString(value, "tariff_code"),
                ReadString(value, "expires_at"),
                ReadBoolean(value, "unlimited_time") ?? false,
                ReadInt32(value, "device_limit"),
                ReadInt32(value, "devices_used"),
                trafficLimit,
                ReadInt64(value, "traffic_used_bytes"))
            {
                TrafficTotalBytes = ReadInt64(value, "traffic_total_bytes"),
                UnlimitedTraffic = value.TryGetProperty("traffic_limit_bytes", out var limitValue) &&
                    (limitValue.ValueKind == JsonValueKind.Null ||
                     limitValue.ValueKind == JsonValueKind.Number && limitValue.TryGetInt64(out var limit) && limit <= 0),
            };
        }
        return new TelegramAccount(username, firstName, blocked, subscription)
        {
            LastName = ReadString(profile, "last_name") ?? "",
            RegisteredAt = ReadString(profile, "registered_at"),
            ServiceDays = ReadInt64(profile, "service_days"),
        };
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool? ReadBoolean(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static int? ReadInt32(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var result) ? result : null;

    private static long? ReadInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var result) ? result : null;
}

public sealed record TelegramSubscription(
    bool Active,
    bool PaidActive,
    string AccessType,
    string? TariffName,
    string? ExpiresAt,
    bool UnlimitedTime,
    int? DeviceLimit,
    int? DevicesUsed,
    long? TrafficLimitBytes,
    long? TrafficUsedBytes)
{
    public long? TrafficTotalBytes { get; init; }
    public bool UnlimitedTraffic { get; init; }
    public bool IsExpired =>
        !Active && !UnlimitedTime &&
        !string.IsNullOrWhiteSpace(ExpiresAt) &&
        DateTimeOffset.TryParse(ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var exp) &&
        exp <= DateTimeOffset.UtcNow;
}

public sealed class TelegramApiException(string code, HttpStatusCode statusCode) : Exception(code)
{
    public string Code { get; } = code;
    public HttpStatusCode StatusCode { get; } = statusCode;
    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized || Code is "session_invalid" or "session_expired";
}
