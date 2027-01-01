using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("DeyttConnect.Windows.Tests")]

namespace DeyttConnect.Windows.Services;

public sealed record WindowsUpdateRelease(
    string Tag,
    string Name,
    string Notes,
    string AssetName,
    string? AssetUrl,
    long? AssetSize,
    string? AssetDigest,
    WindowsUpdatePackageKind PackageKind,
    string? PackageVersion = null,
    string? AssetSignature = null)
{
    public bool CanDownloadVerifiedPackage =>
        AssetSize is > 0 and <= WindowsUpdateClient.MaximumPackageSizeBytes &&
        WindowsUpdateClient.TryParseSha256Digest(AssetDigest, out _) &&
        (PackageKind != WindowsUpdatePackageKind.Msi ||
         WindowsUpdateClient.TryParseEd25519Signature(AssetSignature, out _)) &&
        Uri.TryCreate(AssetUrl, UriKind.Absolute, out var uri) &&
        WindowsUpdateClient.IsOfficialReleaseUrl(uri, "download", Tag, AssetName);
}
public enum WindowsUpdatePackageKind
{
    PortableZip,
    Msi,
    Deb,
    Rpm,
    Arch,
}

public sealed record VerifiedWindowsUpdatePackage(
    string FilePath,
    string Sha256,
    long Size,
    string? Signature = null);

public static partial class WindowsUpdateClient
{
    public const long MaximumPackageSizeBytes = 512L * 1024 * 1024;
    internal const string OfficialWindowsMsiEd25519PublicKeyBase64 = "2NoDce0Mtu1CLGk/TfvDQesfAn1WT3VIsWbwQuXJYuU=";
    private const string LegacyWindowsAssetName = "deytt-connect-windows-x64.zip";
    private const string ServerUpdateManifestUrl = "https://deytt.space/connect/releases/update.json";
    private const string GitHubReleasesUrl = "https://api.github.com/repos/crxwov/deytt.connect/releases?per_page=30";

    private const int MaximumReleaseResponseBytes = 2 * 1024 * 1024;
    private const int MaximumRedirects = 5;
    private static readonly TimeSpan ServerCheckTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ReleaseCheckTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        UseCookies = false,
        SslOptions = new System.Net.Security.SslClientAuthenticationOptions
        {
            CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
        },
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public static async Task<WindowsUpdateRelease?> FindLatestWindowsReleaseAsync(
        CancellationToken cancellationToken,
        WindowsUpdatePackageKind? preferredKind = null)
    {
        // Prefer the fast first-party mirror (no DPI/rate-limits), then consult GitHub
        // for fallback assets, newer releases, or release notes missing from update.json.
        WindowsUpdateRelease? serverRelease = null;
        Exception? serverError = null;
        try
        {
            serverRelease = await FetchServerManifestReleaseAsync(cancellationToken, preferredKind);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            serverError = error;
        }

        WindowsUpdateRelease? githubRelease = null;
        Exception? githubError = null;
        var needGitHub = serverRelease is null || string.IsNullOrWhiteSpace(serverRelease.Notes);
        if (needGitHub || serverRelease is not null)
        {
            try
            {
                githubRelease = await FetchGitHubReleaseAsync(cancellationToken, preferredKind);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                githubError = error;
            }
        }

        if (serverRelease is null && githubRelease is null)
        {
            if (githubError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(githubError).Throw();
            if (serverError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(serverError).Throw();
            return null;
        }

        return MergeServerAndGitHubRelease(serverRelease, githubRelease);
    }

    private static async Task<WindowsUpdateRelease?> FetchServerManifestReleaseAsync(
        CancellationToken cancellationToken,
        WindowsUpdatePackageKind? preferredKind)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ServerCheckTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, ServerUpdateManifestUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd(OperatingSystem.IsLinux() ? "deytt-connect/linux" : "deytt-connect/windows");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();

        var json = await ReadBoundedTextAsync(response.Content, MaximumReleaseResponseBytes, timeout.Token);
        return ParseServerManifestResponse(json, preferredKind);
    }

    private static async Task<WindowsUpdateRelease?> FetchGitHubReleaseAsync(
        CancellationToken cancellationToken,
        WindowsUpdatePackageKind? preferredKind)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReleaseCheckTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, GitHubReleasesUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd(OperatingSystem.IsLinux() ? "deytt-connect/linux" : "deytt-connect/windows");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();

        var json = await ReadBoundedTextAsync(response.Content, MaximumReleaseResponseBytes, timeout.Token);
        return ParseLatestWindowsReleaseResponse(json, preferredKind);
    }

    internal static WindowsUpdateRelease? MergeServerAndGitHubRelease(
        WindowsUpdateRelease? serverRelease,
        WindowsUpdateRelease? githubRelease)
    {
        if (serverRelease is null)
            return githubRelease;
        if (githubRelease is null)
            return serverRelease;

        if (!TryGetReleaseEffectiveVersion(serverRelease, out var serverVersion))
            return githubRelease;
        if (!TryGetReleaseEffectiveVersion(githubRelease, out var githubVersion))
            return serverRelease;

        var cmp = CompareReleaseVersions(serverVersion, githubVersion);
        if (cmp < 0)
            return githubRelease;

        // Same or newer version on server mirror: prefer server URL, enriching notes/signature from GitHub if needed.
        var merged = serverRelease;
        if (string.IsNullOrWhiteSpace(merged.Notes) && !string.IsNullOrWhiteSpace(githubRelease.Notes))
            merged = merged with { Notes = githubRelease.Notes };
        if (merged.AssetSignature is null && githubRelease.AssetSignature is not null && cmp == 0 &&
            string.Equals(merged.AssetDigest, githubRelease.AssetDigest, StringComparison.OrdinalIgnoreCase))
            merged = merged with { AssetSignature = githubRelease.AssetSignature };
        return merged;
    }

    internal static WindowsUpdateRelease? ParseServerManifestResponse(
        string json,
        WindowsUpdatePackageKind? preferredKind = null)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        var rawTag = GetJsonString(root, "tag") ?? GetJsonString(root, "version");
        var rawVersion = StripReleasePrefix(GetJsonString(root, "version") ?? rawTag);
        if (!TryParseReleaseVersion(rawVersion, out var manifestVersion))
            return null;

        var tag = string.IsNullOrWhiteSpace(rawTag) ? $"connect./{rawVersion}" : rawTag.Trim();
        var name = GetJsonString(root, "name")?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = tag;
        var rawNotes = GetJsonString(root, "notes") ?? GetJsonString(root, "changelog") ?? GetJsonString(root, "body") ?? "";
        var notes = TrimReleaseNotes(rawNotes);

        var targetKind = preferredKind ?? (OperatingSystem.IsLinux()
            ? WindowsUpdatePackageKind.Deb
            : WindowsUpdatePackageKind.Msi);
        var (urlKeys, sizeKeys, digestKeys) = targetKind switch
        {
            WindowsUpdatePackageKind.Msi => (
                new[] { "windows_msi_url", "msi_url", "windows_url" },
                new[] { "windows_msi_size", "msi_size", "windows_size" },
                new[] { "windows_msi_sha256", "windows_msi_digest", "msi_sha256", "msi_digest", "windows_sha256" }),
            WindowsUpdatePackageKind.PortableZip => (
                new[] { "windows_zip_url", "portable_url", "zip_url" },
                new[] { "windows_zip_size", "portable_size", "zip_size" },
                new[] { "windows_zip_sha256", "windows_zip_digest", "portable_sha256", "zip_sha256" }),
            WindowsUpdatePackageKind.Deb => (new[] { "deb_url" }, new[] { "deb_size" }, new[] { "deb_sha256" }),
            WindowsUpdatePackageKind.Rpm => (new[] { "rpm_url" }, new[] { "rpm_size" }, new[] { "rpm_sha256" }),
            WindowsUpdatePackageKind.Arch => (new[] { "arch_url" }, new[] { "arch_size" }, new[] { "arch_sha256" }),
            _ => (Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()),
        };

        var assetUrl = ReadFirstString(root, urlKeys);
        var assetSize = ReadFirstInt64(root, sizeKeys);
        var assetDigest = NormalizeDigest(ReadFirstString(root, digestKeys));
        var assetSignature = targetKind switch
        {
            WindowsUpdatePackageKind.Msi => ReadFirstString(root, new[] { "windows_msi_signature", "msi_signature", "windows_msi_ed25519_sig" }),
            WindowsUpdatePackageKind.Deb => ReadFirstString(root, new[] { "deb_signature", "linux_deb_signature" }),
            WindowsUpdatePackageKind.Rpm => ReadFirstString(root, new[] { "rpm_signature", "linux_rpm_signature" }),
            WindowsUpdatePackageKind.Arch => ReadFirstString(root, new[] { "arch_signature", "linux_arch_signature" }),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(assetUrl) || !Uri.TryCreate(assetUrl, UriKind.Absolute, out var uri))
            return null;

        var assetName = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        if (string.IsNullOrWhiteSpace(assetName) || !IsOfficialReleaseUrl(uri, "download", tag, assetName))
            return null;

        var effectiveVersion = manifestVersion;
        if (targetKind is WindowsUpdatePackageKind.Msi or WindowsUpdatePackageKind.PortableZip)
        {
            if (TryGetSupportedWindowsAsset(tag, assetName, out var parsedKind, out var parsedVersion))
            {
                if (parsedKind != targetKind)
                    return null;
                effectiveVersion = parsedVersion;
            }
            else
            {
                return null;
            }
        }
        else if (!TryGetLinuxPackageVersion(assetName, targetKind, out effectiveVersion))
        {
            return null;
        }

        var candidate = new WindowsUpdateRelease(
            tag,
            name!,
            notes,
            assetName,
            assetUrl,
            assetSize,
            assetDigest,
            targetKind,
            FormatVersion(effectiveVersion),
            assetSignature);
        return candidate.CanDownloadVerifiedPackage ? candidate : null;
    }

    internal static WindowsUpdateRelease? ParseLatestWindowsReleaseResponse(
        string json,
        WindowsUpdatePackageKind? preferredKind = null)
    {
        using var releases = JsonDocument.Parse(json);
        if (releases.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("The GitHub release response was not a list.");

        WindowsUpdateRelease? latestCandidate = null;
        Version? latestVersion = null;
        var linux = preferredKind is WindowsUpdatePackageKind.Deb or WindowsUpdatePackageKind.Rpm or WindowsUpdatePackageKind.Arch;
        foreach (var release in releases.RootElement.EnumerateArray())
        {
            // Stable-channel selection fails closed when GitHub omits or malforms channel metadata.
            if (GetJsonBoolean(release, "draft") != false || GetJsonBoolean(release, "prerelease") != false)
                continue;

            var tag = GetJsonString(release, "tag_name");
            if (tag is null || !IsOfficialReleaseUrl(GetJsonString(release, "html_url"), "tag", tag))
                continue;
            var versionTag = StripReleasePrefix(tag);
            if (!TryParseReleaseVersion(versionTag, out var releaseVersion))
                continue;
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var asset in assets.EnumerateArray())
            {
                var name = GetJsonString(asset, "name");
                if (name is null)
                    continue;
                var packageKind = preferredKind.GetValueOrDefault();
                var candidateVersion = releaseVersion;
                if (linux
                    ? !TryGetLinuxPackageVersion(name, packageKind, out candidateVersion)
                    : !TryGetSupportedWindowsAsset(tag, name, out packageKind, out candidateVersion))
                    continue;

                var rawUrl = GetJsonString(asset, "browser_download_url");
                var size = GetJsonInt64(asset, "size");
                var rawBody = GetJsonString(release, "body");
                var signature = packageKind switch
                {
                    WindowsUpdatePackageKind.Msi => TryExtractInlineSignature(rawBody, "msi-sig"),
                    WindowsUpdatePackageKind.Deb => TryExtractInlineSignature(rawBody, "deb-sig"),
                    WindowsUpdatePackageKind.Rpm => TryExtractInlineSignature(rawBody, "rpm-sig"),
                    WindowsUpdatePackageKind.Arch => TryExtractInlineSignature(rawBody, "arch-sig"),
                    _ => null,
                };
                var candidate = new WindowsUpdateRelease(
                    tag,
                    GetJsonString(release, "name") ?? tag,
                    rawBody is { } body ? TrimReleaseNotes(body) : "",
                    name,
                    IsOfficialReleaseUrl(rawUrl, "download", tag, name) ? rawUrl : null,
                    size,
                    GetJsonString(asset, "digest"),
                    packageKind,
                    FormatVersion(candidateVersion),
                    signature);
                if (preferredKind is not null && packageKind != preferredKind)
                    continue;

                if (linux && !candidate.CanDownloadVerifiedPackage)
                    continue;
                if (latestVersion is null || CompareReleaseVersions(candidateVersion, latestVersion) > 0)
                {
                    latestVersion = candidateVersion;
                    latestCandidate = candidate;
                }
            }
        }

        return latestCandidate;
    }

    internal static bool TryParseReleaseVersion(string? value, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var normalized = value.Trim();
        if (normalized.StartsWith('v') || normalized.StartsWith('V'))
            normalized = normalized[1..];
        if (normalized.Contains('-') || normalized.Contains('+'))
            return false;

        var components = normalized.Split('.');
        if (components.Length is < 3 or > 4)
            return false;
        var parts = new int[components.Length];
        for (var index = 0; index < components.Length; index++)
        {
            var component = components[index];
            if (component.Length == 0 || component.Any(character => !char.IsAsciiDigit(character)) ||
                !int.TryParse(component, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out parts[index]))
                return false;
        }
        version = parts.Length == 3
            ? new Version(parts[0], parts[1], parts[2])
            : new Version(parts[0], parts[1], parts[2], parts[3]);
        return true;
    }

    internal static string StripReleasePrefix(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        var trimmed = value.Trim();
        if (trimmed.StartsWith("connect./", StringComparison.OrdinalIgnoreCase))
            return trimmed["connect./".Length..];
        if (trimmed.StartsWith("connect/", StringComparison.OrdinalIgnoreCase))
            return trimmed["connect/".Length..];
        return trimmed;
    }

    internal static bool IsNewerThan(string? releaseTag, Version? installedVersion) =>
        installedVersion is not null && TryParseReleaseVersion(StripReleasePrefix(releaseTag), out var releaseVersion) &&
        CompareReleaseVersions(releaseVersion, installedVersion) > 0;

    private static int CompareReleaseVersions(Version left, Version right)
    {
        var leftParts = new[] { left.Major, left.Minor, Math.Max(left.Build, 0), Math.Max(left.Revision, 0) };
        var rightParts = new[] { right.Major, right.Minor, Math.Max(right.Build, 0), Math.Max(right.Revision, 0) };
        for (var index = 0; index < leftParts.Length; index++)
        {
            var comparison = leftParts[index].CompareTo(rightParts[index]);
            if (comparison != 0)
                return comparison;
        }
        return 0;
    }

    private static string FormatVersion(Version version) => version.Revision >= 0
        ? $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}"
        : $"{version.Major}.{version.Minor}.{version.Build}";

    private static bool TryGetSupportedWindowsAsset(
        string tag,
        string name,
        out WindowsUpdatePackageKind packageKind,
        out Version assetVersion)
    {
        packageKind = WindowsUpdatePackageKind.PortableZip;
        assetVersion = new Version(0, 0, 0);
        if (!TryParseReleaseVersion(StripReleasePrefix(tag), out var tagVersion))
            return false;

        if (string.Equals(name, LegacyWindowsAssetName, StringComparison.Ordinal))
        {
            assetVersion = tagVersion;
            return true;
        }

        if (name.StartsWith("DEYTTConnect-Windows-", StringComparison.Ordinal))
        {
            if (name.EndsWith("-portable.zip", StringComparison.Ordinal) &&
                TryParseReleaseVersion(name["DEYTTConnect-Windows-".Length..^"-portable.zip".Length], out assetVersion))
                return true;
            if (name.EndsWith(".msi", StringComparison.Ordinal) &&
                TryParseReleaseVersion(name["DEYTTConnect-Windows-".Length..^".msi".Length], out assetVersion))
            {
                packageKind = WindowsUpdatePackageKind.Msi;
                return true;
            }
        }

        if (name.StartsWith("deytt-connect-", StringComparison.Ordinal))
        {
            if (name.EndsWith("-portable.zip", StringComparison.Ordinal) &&
                TryParseReleaseVersion(name["deytt-connect-".Length..^"-portable.zip".Length], out assetVersion))
                return true;
            if (name.EndsWith(".msi", StringComparison.Ordinal) &&
                TryParseReleaseVersion(name["deytt-connect-".Length..^".msi".Length], out assetVersion))
            {
                packageKind = WindowsUpdatePackageKind.Msi;
                return true;
            }
        }

        if (name.StartsWith("connect-windows-", StringComparison.Ordinal))
        {
            if (name.EndsWith("-portable.zip", StringComparison.Ordinal) &&
                TryParseReleaseVersion(name["connect-windows-".Length..^"-portable.zip".Length], out assetVersion))
                return true;
            if (name.EndsWith(".msi", StringComparison.Ordinal) &&
                TryParseReleaseVersion(name["connect-windows-".Length..^".msi".Length], out assetVersion))
            {
                packageKind = WindowsUpdatePackageKind.Msi;
                return true;
            }
        }

        return false;
    }

    internal static WindowsUpdatePackageKind GetCurrentInstallationKind(string appBaseDirectory)
    {
        if (OperatingSystem.IsLinux())
            return DetectLinuxPackageKind(File.Exists("/etc/os-release") ? File.ReadAllLines("/etc/os-release") : []);

        return WindowsPortableLayout.FindPortableRoot(appBaseDirectory) is null
            ? WindowsUpdatePackageKind.Msi
            : WindowsUpdatePackageKind.PortableZip;
    }

    internal static WindowsUpdatePackageKind DetectLinuxPackageKind(IEnumerable<string> osReleaseLines)
    {
        var distribution = osReleaseLines
            .Where(line => line.StartsWith("ID=", StringComparison.Ordinal) ||
                           line.StartsWith("ID_LIKE=", StringComparison.Ordinal))
            .SelectMany(line => line[(line.IndexOf('=') + 1)..].Trim('"', '\'').Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToArray();
        if (distribution.Contains("arch", StringComparer.OrdinalIgnoreCase))
            return WindowsUpdatePackageKind.Arch;
        if (distribution.Any(id => id.Equals("fedora", StringComparison.OrdinalIgnoreCase) ||
                                   id.Equals("rhel", StringComparison.OrdinalIgnoreCase) ||
                                   id.Equals("centos", StringComparison.OrdinalIgnoreCase) ||
                                   id.Equals("rocky", StringComparison.OrdinalIgnoreCase) ||
                                   id.Equals("almalinux", StringComparison.OrdinalIgnoreCase) ||
                                   id.Contains("suse", StringComparison.OrdinalIgnoreCase)))
            return WindowsUpdatePackageKind.Rpm;
        return WindowsUpdatePackageKind.Deb;
    }

}
