using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

[assembly: InternalsVisibleTo("DeyttConnect.Protocol.Tests")]

namespace DeyttConnect.Protocol;

internal static class NativeCore
{
    private const string LibraryName = "deytt_core";

    static NativeCore()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeCore).Assembly, static (name, assembly, path) =>
        {
            if (name != LibraryName)
                return IntPtr.Zero;
            var rid = OperatingSystem.IsWindows() ? "win-x64"
                : OperatingSystem.IsMacOS() ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64")
                : "linux-x64";
            foreach (var candidate in GetNativeLibraryCandidates(AppContext.BaseDirectory, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), rid))
            {
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                    return handle;
            }
            return IntPtr.Zero;
        });
    }

    internal static IReadOnlyList<string> GetNativeLibraryCandidates(
        string baseDir, bool isWindows, bool isMacOs, string? rid = null)
    {
        var fileName = isWindows ? "deytt_core.dll"
            : isMacOs ? "libdeytt_core.dylib"
            : "libdeytt_core.so";
        rid ??= isWindows ? "win-x64" : isMacOs ? "osx-arm64" : "linux-x64";
        return
        [
            Path.Combine(baseDir, fileName),
            Path.Combine(baseDir, "native", rid, fileName),
            Path.Combine(baseDir, "runtimes", rid, "native", fileName),
        ];
    }

    public sealed record ParsedRouteTagDto(string Country, string Protocol);

    public sealed record PreparedRuntimeDto(
        string Profile,
        string Xray,
        List<int> Ports,
        Dictionary<string, int> LocalPorts);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public static bool IsCountryCode(string? code) =>
        code is not null && Call<bool>(() => deytt_route_is_country_code(ToUtf8(code)));

    public static ParsedRouteTagDto? ParseTag(string tag) =>
        Call<ParsedRouteTagDto?>(() => deytt_route_parse_tag(ToUtf8(tag)));

    public static string Flag(string code) =>
        Call<string>(() => deytt_route_flag(ToUtf8(code)));

    public static string? RecommendLocalStrategy(IEnumerable<LocalStrategyResult> results, string current)
    {
        var payload = JsonSerializer.Serialize(results, JsonOptions);
        return Call<string?>(() => deytt_local_bypass_recommend(ToUtf8(payload), ToUtf8(current)));
    }

    public static string AttachCdnLte(string profile, string? encodedMetadata) =>
        Call<string>(() => deytt_cdn_lte_attach(ToUtf8(profile), ToOptionalUtf8(encodedMetadata)));

    public static bool HasValidCdnLteMetadata(string profile) =>
        Call<bool>(() => deytt_cdn_lte_has_valid_metadata(ToUtf8(profile)));

    public static string BuildCdnLteXrayConfig(string profile, int socksPort, string? resolvedIp)
    {
        if (socksPort is < 1 or > 65535)
            throw new InvalidDataException("CDN LTE SOCKS port is invalid.");
        return Call<string>(() => deytt_cdn_lte_build_xray_config(
            ToUtf8(profile), (ushort)socksPort, ToOptionalUtf8(resolvedIp)));
    }

    public static string UseCdnLteSocksPort(string profile, int socksPort, IReadOnlyList<string> resolvedIps)
    {
        if (socksPort is < 1 or > 65535)
            throw new InvalidDataException("CDN LTE SOCKS port is invalid.");
        var ipsJson = JsonSerializer.Serialize(resolvedIps, JsonOptions);
        return Call<string>(() => deytt_cdn_lte_use_socks_port(
            ToUtf8(profile), (ushort)socksPort, ToUtf8(ipsJson)));
    }

    public static void ValidateXrayRoutes(string profile) =>
        Call<bool>(() => deytt_xray_validate(ToUtf8(profile)));

    public static Dictionary<string, string> DescribeXrayTransports(string profile) =>
        Call<Dictionary<string, string>>(() => deytt_xray_describe_transports(ToUtf8(profile)));

    public static List<string> GetXrayUniqueHosts(string profile, string? selectedRouteTag) =>
        Call<List<string>>(() => deytt_xray_unique_hosts(ToUtf8(profile), ToOptionalUtf8(selectedRouteTag)));

    public static PreparedRuntimeDto? PrepareXrayRuntime(
        string profile,
        string? selectedRouteTag,
        IReadOnlyDictionary<string, string> resolvedIps,
        IReadOnlyDictionary<string, int> localPorts)
    {
        var ipsJson = JsonSerializer.Serialize(resolvedIps, JsonOptions);
        var portsJson = JsonSerializer.Serialize(localPorts, JsonOptions);
        return Call<PreparedRuntimeDto?>(() => deytt_xray_prepare_runtime(
            ToUtf8(profile), ToOptionalUtf8(selectedRouteTag), ToUtf8(ipsJson), ToUtf8(portsJson)));
    }

    private static T Call<T>(Func<IntPtr> invoke)
    {
        var ptr = invoke();
        if (ptr == IntPtr.Zero)
            throw new InvalidDataException("Native core returned a null pointer.");
        string json;
        try
        {
            json = Marshal.PtrToStringUTF8(ptr)
                ?? throw new InvalidDataException("Native core returned invalid UTF-8.");
        }
        finally
        {
            deytt_core_free_string(ptr);
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("err", out var err))
            throw new InvalidDataException(err.GetString() ?? "Native core error.");
        if (!root.TryGetProperty("ok", out var ok))
            throw new InvalidDataException("Native core returned an unexpected envelope.");
        if (ok.ValueKind == JsonValueKind.Null)
            return default!;
        return ok.Deserialize<T>(JsonOptions)!;
    }

    private static byte[] ToUtf8(string value)
    {
        var len = Encoding.UTF8.GetByteCount(value);
        var buf = new byte[len + 1];
        Encoding.UTF8.GetBytes(value, buf);
        return buf;
    }

    private static byte[]? ToOptionalUtf8(string? value) =>
        value is null ? null : ToUtf8(value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void deytt_core_free_string(IntPtr ptr);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_route_is_country_code(byte[] code);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_route_parse_tag(byte[] tag);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_route_flag(byte[] code);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_local_bypass_recommend(byte[] resultsJson, byte[] current);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_cdn_lte_attach(byte[] profileJson, byte[]? encodedMetadata);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_cdn_lte_has_valid_metadata(byte[] profileJson);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_cdn_lte_build_xray_config(
        byte[] profileJson, ushort socksPort, byte[]? resolvedIp);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_cdn_lte_use_socks_port(
        byte[] profileJson, ushort socksPort, byte[] resolvedIpsJson);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_xray_validate(byte[] profileJson);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_xray_describe_transports(byte[] profileJson);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_xray_unique_hosts(byte[] profileJson, byte[]? selectedRouteTag);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr deytt_xray_prepare_runtime(
        byte[] profileJson, byte[]? selectedRouteTag, byte[] resolvedIpsJson, byte[] localPortsJson);
}
