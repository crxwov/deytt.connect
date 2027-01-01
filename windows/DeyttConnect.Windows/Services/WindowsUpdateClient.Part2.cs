using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
namespace DeyttConnect.Windows.Services;

public static partial class WindowsUpdateClient
{
    private static bool TryGetLinuxPackageVersion(string name, WindowsUpdatePackageKind kind, out Version version)
    {
        var (prefix, suffix) = kind switch
        {
            WindowsUpdatePackageKind.Deb => ("deytt-connect_", "_amd64.deb"),
            WindowsUpdatePackageKind.Rpm => ("deytt-connect-", "-1.x86_64.rpm"),
            WindowsUpdatePackageKind.Arch => ("deytt-connect-", "-1-x86_64.pkg.tar.zst"),
            _ => ("", ""),
        };
        version = new Version();
        return prefix.Length > 0 && name.Length > prefix.Length + suffix.Length &&
               name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal) &&
               TryParseReleaseVersion(name[prefix.Length..^suffix.Length], out version) && version.Revision < 0;
    }

    internal static Version? GetInstalledVersion() => typeof(WindowsUpdateClient).Assembly.GetName().Version;

    internal static bool TryGetReleaseEffectiveVersion(WindowsUpdateRelease release, out Version version)
    {
        if (!string.IsNullOrWhiteSpace(release.PackageVersion) &&
            TryParseReleaseVersion(release.PackageVersion, out version))
            return true;
        if (release.PackageKind is WindowsUpdatePackageKind.Msi or WindowsUpdatePackageKind.PortableZip &&
            TryGetSupportedWindowsAsset(release.Tag, release.AssetName, out _, out version))
            return true;
        if (release.PackageKind is WindowsUpdatePackageKind.Deb or WindowsUpdatePackageKind.Rpm or WindowsUpdatePackageKind.Arch &&
            TryGetLinuxPackageVersion(release.AssetName, release.PackageKind, out version))
            return true;
        return TryParseReleaseVersion(StripReleasePrefix(release.Tag), out version);
    }

    internal static string GetDisplayVersion(WindowsUpdateRelease release) =>
        TryGetReleaseEffectiveVersion(release, out var version)
            ? FormatVersion(version)
            : StripReleasePrefix(release.Tag);

    internal static bool IsReleaseForInstallation(WindowsUpdateRelease release, WindowsUpdatePackageKind kind)
    {
        if (release.PackageKind != kind || GetInstalledVersion() is not { } installed)
            return false;
        return TryGetReleaseEffectiveVersion(release, out var available) &&
               CompareReleaseVersions(available, installed) > 0;
    }

    public static async Task<VerifiedWindowsUpdatePackage> DownloadAndVerifyAsync(
        WindowsUpdateRelease release,
        Action<long, long>? onProgress,
        CancellationToken cancellationToken)
    {
        if (!release.CanDownloadVerifiedPackage ||
            !Uri.TryCreate(release.AssetUrl, UriKind.Absolute, out var assetUri) ||
            !TryParseSha256Digest(release.AssetDigest, out var expectedDigest) ||
            release.AssetSize is not { } expectedSize)
            throw new InvalidDataException("The release does not include a verifiable Windows package.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DownloadTimeout);

        var updatesDirectory = GetUpdatesDirectory();
        Directory.CreateDirectory(updatesDirectory);
        var safeTag = SanitizeTag(release.Tag);
        var extension = release.PackageKind == WindowsUpdatePackageKind.Msi ? ".msi" : ".zip";
        var packageName = release.PackageKind is WindowsUpdatePackageKind.Msi or WindowsUpdatePackageKind.PortableZip
            ? $"deytt-connect-windows-x64-{safeTag}{extension}"
            : Path.GetFileName(release.AssetName);
        var outputPath = Path.Combine(updatesDirectory, packageName);
        var partialPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".part";

        try
        {
            using var response = await SendAssetRequestAsync(assetUri, release.Tag, release.AssetName, timeout.Token);
            if (response.Content.Headers.ContentLength is { } contentLength && contentLength != expectedSize)
                throw new InvalidDataException("The downloaded ZIP size does not match GitHub metadata.");

            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            long received = 0;
            string actualDigest;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using (var destination = new FileStream(partialPath, FileMode.Create, FileAccess.Write,
                                 FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var buffer = new byte[64 * 1024];
                    while (true)
                    {
                        var count = await source.ReadAsync(buffer, timeout.Token);
                        if (count == 0)
                            break;

                        received += count;
                        if (received > expectedSize || received > MaximumPackageSizeBytes)
                            throw new InvalidDataException("The Windows package exceeded its declared size limit.");

                        hash.AppendData(buffer, 0, count);
                        await destination.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                        onProgress?.Invoke(received, expectedSize);
                    }

                    await destination.FlushAsync(timeout.Token);
                }

                actualDigest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }

            if (received != expectedSize)
                throw new InvalidDataException("The downloaded ZIP size does not match GitHub metadata.");
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualDigest), Convert.FromHexString(expectedDigest)))
                throw new InvalidDataException("The Windows package SHA-256 does not match GitHub metadata.");
            if (release.PackageKind == WindowsUpdatePackageKind.Msi &&
                !VerifyMsiSignature(actualDigest, release.AssetSignature))
                throw new InvalidDataException("The Windows MSI Ed25519 signature is invalid.");

            timeout.Token.ThrowIfCancellationRequested();
            File.Move(partialPath, outputPath, overwrite: true);
            return new VerifiedWindowsUpdatePackage(outputPath, actualDigest, received, release.AssetSignature);
        }
        catch
        {
            TryDelete(partialPath);
            throw;
        }
    }

    public static async Task OpenVerifiedPackageInExplorerAsync(
        VerifiedWindowsUpdatePackage package,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(package.FilePath))
            throw new FileNotFoundException("The verified package is no longer available.", package.FilePath);

        await VerifySavedPackageAsync(package, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (OperatingSystem.IsLinux())
        {
            var directory = Path.GetDirectoryName(package.FilePath) ?? package.FilePath;
            var linuxStart = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            linuxStart.ArgumentList.Add(directory);
            Process.Start(linuxStart);
            return;
        }

        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("File reveal is available only on Windows and Linux.");

        var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var start = new ProcessStartInfo(explorerPath)
        {
            UseShellExecute = true,
        };
        start.ArgumentList.Add("/select,");
        start.ArgumentList.Add(package.FilePath);
        Process.Start(start);
    }

    internal static IReadOnlyList<string>? BuildLinuxInstallCommand(WindowsUpdatePackageKind kind, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;
        return kind switch
        {
            WindowsUpdatePackageKind.Deb => ["apt-get", "install", "-y", filePath],
            WindowsUpdatePackageKind.Rpm when File.Exists("/usr/bin/dnf") => ["dnf", "install", "-y", filePath],
            WindowsUpdatePackageKind.Rpm when File.Exists("/usr/bin/zypper") => ["zypper", "--non-interactive", "install", filePath],
            WindowsUpdatePackageKind.Rpm => ["dnf", "install", "-y", filePath],
            WindowsUpdatePackageKind.Arch => ["pacman", "-U", "--noconfirm", filePath],
            _ => null,
        };
    }

    public static async Task<bool> LaunchVerifiedLinuxPackageInstallerAsync(
        VerifiedWindowsUpdatePackage package,
        WindowsUpdatePackageKind kind,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Linux package installation is available only on Linux.");
        if (!VerifyMsiSignature(package.Sha256, package.Signature))
            return false;
        if (!File.Exists("/usr/bin/pkexec"))
            return false;

        await using var lockedPackage = new FileStream(
            package.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await VerifySavedPackageAsync(package, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var cmd = BuildLinuxInstallCommand(kind, package.FilePath);
        if (cmd is null || cmd.Count == 0)
            return false;

        var start = new ProcessStartInfo("/usr/bin/pkexec") { UseShellExecute = false };
        foreach (var arg in cmd)
            start.ArgumentList.Add(arg);
        _ = Process.Start(start) ?? throw new InvalidOperationException("Linux package installer did not start.");
        return true;
    }

    public static async Task LaunchVerifiedMsiInstallerAsync(
        VerifiedWindowsUpdatePackage package,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows Installer is available only on Windows.");
        if (!string.Equals(Path.GetExtension(package.FilePath), ".msi", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The verified update package is not an MSI.");

        // Hold a shared-read handle across msiexec launch to prevent swapping the verified file pre-elevation.
        await using var lockedPackage = new FileStream(
            package.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await VerifySavedPackageAsync(package, cancellationToken);
        if (!VerifyMsiSignature(package.Sha256, package.Signature))
            throw new InvalidDataException("The Windows MSI Ed25519 signature is invalid.");
        cancellationToken.ThrowIfCancellationRequested();
        var msiexecPath = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        var start = new ProcessStartInfo(msiexecPath)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Normal,
        };
        start.ArgumentList.Add("/i");
        start.ArgumentList.Add(package.FilePath);
        _ = Process.Start(start) ?? throw new InvalidOperationException("Windows Installer did not start.");
    }

    private static async Task VerifySavedPackageAsync(
        VerifiedWindowsUpdatePackage package,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(package.FilePath))
            throw new FileNotFoundException("The verified Windows package is no longer available.", package.FilePath);
        await using var archive = new FileStream(package.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (archive.Length != package.Size)
            throw new InvalidDataException("The verified Windows package changed after download.");
        var actualDigest = await SHA256.HashDataAsync(archive, cancellationToken);
        if (!TryParseSha256Digest($"sha256:{package.Sha256}", out var expectedDigest) ||
            !CryptographicOperations.FixedTimeEquals(actualDigest, Convert.FromHexString(expectedDigest)))
            throw new InvalidDataException("The verified Windows package changed after download.");
    }

    internal static bool TryParseSha256Digest(string? digest, out string normalizedDigest)
    {
        normalizedDigest = "";
        if (digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            return false;

        var hex = digest["sha256:".Length..];
        if (hex.Length != 64 || hex.Any(character => !Uri.IsHexDigit(character)))
            return false;

        normalizedDigest = hex.ToLowerInvariant();
        return true;
    }

    internal static bool TryParseEd25519Signature(string? rawSignature, out byte[] signatureBytes)
    {
        signatureBytes = [];
        if (string.IsNullOrWhiteSpace(rawSignature))
            return false;
        try
        {
            var decoded = Convert.FromBase64String(rawSignature.Trim());
            if (decoded.Length != 64)
                return false;
            signatureBytes = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    internal static byte[] BuildMsiSignaturePayload(string sha256Hex)
    {
        var normalized = sha256Hex.Trim().ToLowerInvariant();
        if (normalized.Length != 64 || normalized.Any(character => !Uri.IsHexDigit(character)))
            throw new ArgumentException("SHA-256 must be a 64-character hex string.", nameof(sha256Hex));
        return System.Text.Encoding.ASCII.GetBytes($"deytt-connect-windows-msi-v1:{normalized}");
    }

    internal static bool VerifyMsiSignature(
        string sha256Hex,
        string? rawSignature,
        byte[]? publicKeyOverride = null)
    {
        if (!TryParseEd25519Signature(rawSignature, out var signatureBytes))
            return false;
        byte[] payload;
        try
        {
            payload = BuildMsiSignaturePayload(sha256Hex);
        }
        catch (ArgumentException)
        {
            return false;
        }
        var publicKey = publicKeyOverride ?? Convert.FromBase64String(OfficialWindowsMsiEd25519PublicKeyBase64);
        return Ed25519Verifier.Verify(payload, signatureBytes, publicKey);
    }

    private static string? TryExtractInlineSignature(string? body, string prefix)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        var match = System.Text.RegularExpressions.Regex.Match(
            body, $@"\b{System.Text.RegularExpressions.Regex.Escape(prefix)}:([A-Za-z0-9+/=]{{86,92}})(?![A-Za-z0-9+/=])",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return match.Success && TryParseEd25519Signature(match.Groups[1].Value, out _)
            ? match.Groups[1].Value
            : null;
    }

    private static bool IsOfficialReleaseUrl(
        string? rawUrl,
        string pathType,
        string? expectedTag,
        string? expectedAssetName = null) =>
        Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) &&
        IsOfficialReleaseUrl(uri, pathType, expectedTag, expectedAssetName);

    internal static bool IsOfficialReleaseUrl(
        Uri uri,
        string pathType,
        string? expectedTag,
        string? expectedAssetName = null)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.Port != 443 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return false;

        var decodedPath = Uri.UnescapeDataString(uri.AbsolutePath);
        if (uri.Host.Equals("deytt.space", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("ru.deytt.space", StringComparison.OrdinalIgnoreCase))
        {
            if (pathType == "tag")
            {
                return decodedPath is "/download/" or "/download" or "/connect/" ||
                       decodedPath.StartsWith("/connect/releases/", StringComparison.Ordinal);
            }
            if (pathType == "download")
            {
                if (string.IsNullOrWhiteSpace(expectedAssetName) ||
                    expectedAssetName.Contains('/') || expectedAssetName.Contains('\\') ||
                    expectedAssetName.Contains("..", StringComparison.Ordinal))
                    return false;
                return decodedPath.Equals($"/connect/releases/{expectedAssetName}", StringComparison.Ordinal);
            }
            return false;
        }

        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return false;

        if (expectedTag is null || pathType == "download" && expectedAssetName is null)
            return false;
        var expectedPath = $"/crxwov/deytt.connect/releases/{pathType}/{expectedTag}";
        if (pathType == "download")
            expectedPath += "/" + expectedAssetName;
        return decodedPath.Equals(expectedPath, StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> SendAssetRequestAsync(
        Uri initialUri,
        string expectedTag,
        string expectedAssetName,
        CancellationToken cancellationToken)
    {
        if (!IsOfficialReleaseUrl(initialUri, "download", expectedTag, expectedAssetName))
            throw new InvalidDataException("The Windows package URL is not an official GitHub release asset.");

        var currentUri = initialUri;
        for (var redirect = 0; redirect <= MaximumRedirects; redirect++)
        {
            if (!IsAllowedAssetUri(currentUri))
                throw new InvalidDataException("GitHub redirected the Windows package to an untrusted host.");

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.UserAgent.ParseAdd(OperatingSystem.IsLinux() ? "deytt-connect/linux" : "deytt-connect/windows");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
                return response;

            if (IsRedirect(response.StatusCode) && redirect < MaximumRedirects &&
                response.Headers.Location is { } location)
            {
                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                response.Dispose();
                if (!IsAllowedAssetUri(nextUri))
                    throw new InvalidDataException("GitHub redirected the Windows package to an untrusted host.");
                currentUri = nextUri;
                continue;
            }

            response.Dispose();
            throw new HttpRequestException("GitHub did not return the Windows package asset.");
        }

        throw new HttpRequestException("The Windows package download used too many redirects.");
    }

    private static bool IsAllowedAssetUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.Port == 443 &&
        (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("deytt.space", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("ru.deytt.space", StringComparison.OrdinalIgnoreCase));

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod or
            HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static string GetUpdatesDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            throw new IOException("The per-user local application data directory is unavailable.");
        return Path.Combine(localAppData, "DEYTT", "Connect", "updates");
    }

    private static async Task<string> ReadBoundedTextAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                break;
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException("The GitHub release response is too large.");
            output.Write(buffer, 0, read);
        }

        return new System.Text.UTF8Encoding(false, true).GetString(output.ToArray());
    }

    private static string? ReadFirstString(JsonElement element, IReadOnlyList<string> keys)
    {
        foreach (var key in keys)
            if (GetJsonString(element, key) is { Length: > 0 } value)
                return value.Trim();
        return null;
    }

    private static long? ReadFirstInt64(JsonElement element, IReadOnlyList<string> keys)
    {
        foreach (var key in keys)
            if (GetJsonInt64(element, key) is { } value)
                return value;
        return null;
    }

    private static string? NormalizeDigest(string? rawDigest)
    {
        if (string.IsNullOrWhiteSpace(rawDigest))
            return null;
        var trimmed = rawDigest.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            return trimmed;
        if (trimmed.Length == 64 && trimmed.All(Uri.IsHexDigit))
            return "sha256:" + trimmed.ToLowerInvariant();
        return trimmed;
    }

    internal static string FormatDisplayNotes(string? rawNotes)
    {
        if (string.IsNullOrWhiteSpace(rawNotes))
            return "";
        var lines = new List<string>();
        foreach (var rawLine in rawNotes.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (trimmed.StartsWith("### ", StringComparison.Ordinal) ||
                trimmed.StartsWith("## ", StringComparison.Ordinal) ||
                trimmed.StartsWith("# ", StringComparison.Ordinal))
                trimmed = trimmed.TrimStart('#', ' ').Trim();
            // Stop before the GitHub download-asset explanation footer if present.
            if (trimmed.StartsWith("файлы", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("ассеты", StringComparison.OrdinalIgnoreCase))
                break;
            if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                trimmed.StartsWith("* ", StringComparison.Ordinal))
                trimmed = "• " + trimmed[2..].Trim();
            trimmed = trimmed.Replace("`", "", StringComparison.Ordinal);
            if (trimmed.Length == 0)
            {
                if (lines.Count > 0 && lines[^1].Length > 0)
                    lines.Add("");
                continue;
            }
            lines.Add(trimmed);
        }
        while (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return string.Join('\n', lines);
    }

    private static string? GetJsonString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? GetJsonInt64(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var result) ? result : null;

    private static bool? GetJsonBoolean(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static string TrimReleaseNotes(string notes)
    {
        var clean = new string(notes.Where(character => !char.IsControl(character) || character is '\n' or '\t')
            .Take(1800).ToArray()).Trim();
        return clean.Length == 0 ? "" : clean;
    }

    private static string SanitizeTag(string tag)
    {
        var safe = new string(tag.Select(character => char.IsAsciiLetterOrDigit(character) ||
            character is '.' or '_' or '-' ? character : '_').Take(80).ToArray()).Trim('_', '.', '-');
        return string.IsNullOrWhiteSpace(safe) ? "release" : safe;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
