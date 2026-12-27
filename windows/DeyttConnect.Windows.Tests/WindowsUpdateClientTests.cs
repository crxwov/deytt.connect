using DeyttConnect.Windows.Services;
using Xunit;

namespace DeyttConnect.Windows.Tests;

public sealed class WindowsUpdateClientTests
{
    private static readonly string TestMsiSignature = Convert.ToBase64String(Enumerable.Repeat((byte)0x42, 64).ToArray());
    [Fact]
    public void ParseLatestWindowsReleaseResponse_SkipsPrereleaseAndSelectsNextStable()
    {
        const string json = """
            [
              {
                "draft": false,
                "prerelease": true,
                "tag_name": "v2.0.0-beta.1",
                "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v2.0.0-beta.1",
                "assets": [{
                  "name": "deytt-connect-windows-x64.zip",
                  "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v2.0.0-beta.1/deytt-connect-windows-x64.zip",
                  "size": 1234
                }]
              },
              {
                "draft": false,
                "prerelease": false,
                "tag_name": "v1.9.0",
                "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v1.9.0",
                "assets": [{
                  "name": "deytt-connect-windows-x64.zip",
                  "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64.zip",
                  "size": 2345
                }]
              }
            ]
            """;

        var release = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json);

        Assert.NotNull(release);
        Assert.Equal("v1.9.0", release.Tag);
        Assert.Equal("deytt-connect-windows-x64.zip", release.AssetName);
        Assert.Equal(2345, release.AssetSize);
    }

    [Fact]
    public void ParseLatestWindowsReleaseResponse_ReturnsNullWhenAllReleasesArePrereleases()
    {
        const string json = """
            [{
              "draft": false,
              "prerelease": true,
              "tag_name": "v2.0.0-beta.1",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v2.0.0-beta.1",
              "assets": [{
                "name": "deytt-connect-windows-x64.zip",
                "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v2.0.0-beta.1/deytt-connect-windows-x64.zip",
                "size": 1234
              }]
            }]
            """;

        Assert.Null(WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json));
    }

    [Fact]
    public void ParseLatestWindowsReleaseResponse_UsesVersionedPortableAssetForMatchingTag()
    {
        const string json = """
            [{
              "draft": false,
              "prerelease": false,
              "tag_name": "v0.8.31",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v0.8.31",
              "assets": [
                {
                  "name": "deytt-connect-0.8.30-portable.zip",
                  "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v0.8.31/deytt-connect-0.8.30-portable.zip",
                  "size": 1000
                },
                {
                  "name": "deytt-connect-0.8.31-portable.zip",
                  "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v0.8.31/deytt-connect-0.8.31-portable.zip",
                  "size": 1400,
                  "digest": "sha256:0000000000000000000000000000000000000000000000000000000000000000"
                }
              ]
            }]
            """;

        var release = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json);

        Assert.NotNull(release);
        Assert.Equal("v0.8.31", release.Tag);
        Assert.Equal("deytt-connect-0.8.31-portable.zip", release.AssetName);
        Assert.Equal(1400, release.AssetSize);
        Assert.Equal(
            "https://github.com/crxwov/deytt.connect/releases/download/v0.8.31/deytt-connect-0.8.31-portable.zip",
            release.AssetUrl);
    }

    [Fact]
    public void ParseLatestWindowsReleaseResponse_FailsClosedForMissingOrMalformedPrereleaseFlag()
    {
        const string releaseWithoutFlag = """
            {
              "draft": false,
              "tag_name": "v1.9.0",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v1.9.0",
              "assets": [{
                "name": "deytt-connect-windows-x64.zip",
                "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64.zip",
                "size": 2345
              }]
            }
            """;
        const string releaseWithMalformedFlag = """
            {
              "draft": false,
              "prerelease": "false",
              "tag_name": "v1.9.0",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v1.9.0",
              "assets": [{
                "name": "deytt-connect-windows-x64.zip",
                "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64.zip",
                "size": 2345
              }]
            }
            """;

        Assert.Null(WindowsUpdateClient.ParseLatestWindowsReleaseResponse($"[{releaseWithoutFlag}]"));
        Assert.Null(WindowsUpdateClient.ParseLatestWindowsReleaseResponse($"[{releaseWithMalformedFlag}]"));
    }

    [Fact]
    public void ParseLatestWindowsReleaseResponse_FailsClosedForMissingOrMalformedDraftFlag()
    {
        const string releaseWithoutFlag = """
            {
              "prerelease": false,
              "tag_name": "v1.9.0",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v1.9.0",
              "assets": [{
                "name": "deytt-connect-windows-x64.zip",
                "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64.zip",
                "size": 2345
              }]
            }
            """;
        const string releaseWithMalformedFlag = """
            {
              "draft": "false",
              "prerelease": false,
              "tag_name": "v1.9.0",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v1.9.0",
              "assets": [{
                "name": "deytt-connect-windows-x64.zip",
                "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64.zip",
                "size": 2345
              }]
            }
            """;

        Assert.Null(WindowsUpdateClient.ParseLatestWindowsReleaseResponse($"[{releaseWithoutFlag}]"));
        Assert.Null(WindowsUpdateClient.ParseLatestWindowsReleaseResponse($"[{releaseWithMalformedFlag}]"));
    }

    [Fact]
    public void ParseLatestWindowsReleaseResponse_SkipsDraftAndRequiresCanonicalWindowsZipName()
    {
        const string json = """
            [
              {
                "draft": true,
                "prerelease": false,
                "tag_name": "v2.0.0",
                "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v2.0.0",
                "assets": [{
                  "name": "deytt-connect-windows-x64.zip",
                  "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v2.0.0/deytt-connect-windows-x64.zip",
                  "size": 1000
                }]
              },
              {
                "draft": false,
                "prerelease": false,
                "tag_name": "v1.9.0",
                "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v1.9.0",
                "assets": [
                  {
                    "name": "deytt-connect-windows-x86.zip",
                    "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x86.zip",
                    "size": 1100
                  },
                  {
                    "name": "deytt-connect-windows-x64.exe",
                    "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64.exe",
                    "size": 1200
                  },
                  {
                    "name": "deytt-connect-windows-x64-preview.zip",
                    "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64-preview.zip",
                    "size": 1300
                  },
                  {
                    "name": "deytt-connect-windows-x64.zip",
                    "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64.zip",
                    "size": 1400
                  }
                ]
              }
            ]
            """;

        var release = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json);

        Assert.NotNull(release);
        Assert.Equal("v1.9.0", release.Tag);
        Assert.Equal("deytt-connect-windows-x64.zip", release.AssetName);
        Assert.Equal(1400, release.AssetSize);
        Assert.Equal(
            "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64.zip",
            release.AssetUrl);
    }

    [Fact]
    public void ParseLatestWindowsReleaseResponse_RejectsNonCanonicalWindowsZipNames()
    {
        const string json = """
            [{
              "draft": false,
              "prerelease": false,
              "tag_name": "v1.9.0",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v1.9.0",
              "assets": [{
                "name": "deytt-connect-windows-x64-preview.zip",
                "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v1.9.0/deytt-connect-windows-x64-preview.zip",
                "size": 1234,
                "digest": "sha256:0000000000000000000000000000000000000000000000000000000000000000"
              }]
            }]
            """;

        Assert.Null(WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json));
    }

    [Fact]
    public void ParseLatestWindowsReleaseResponse_SelectsTheRequestedInstallerKind()
    {
        var json = $$"""
            [{
              "draft": false,
              "prerelease": false,
              "tag_name": "v0.8.51",
              "body": "msi-sig:{{TestMsiSignature}}",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/v0.8.51",
              "assets": [
                {
                  "name": "deytt-connect-0.8.51-portable.zip",
                  "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v0.8.51/deytt-connect-0.8.51-portable.zip",
                  "size": 1000,
                  "digest": "sha256:0000000000000000000000000000000000000000000000000000000000000000"
                },
                {
                  "name": "deytt-connect-0.8.51.msi",
                  "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/v0.8.51/deytt-connect-0.8.51.msi",
                  "size": 2000,
                  "digest": "sha256:0000000000000000000000000000000000000000000000000000000000000000"
                }
              ]
            }]
            """;

        var release = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json, WindowsUpdatePackageKind.Msi);

        Assert.NotNull(release);
        Assert.Equal(WindowsUpdatePackageKind.Msi, release.PackageKind);
        Assert.Equal("deytt-connect-0.8.51.msi", release.AssetName);
        Assert.True(release.CanDownloadVerifiedPackage);

        var portableRelease = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(
            json, WindowsUpdatePackageKind.PortableZip);
        Assert.NotNull(portableRelease);
        Assert.Equal(WindowsUpdatePackageKind.PortableZip, portableRelease.PackageKind);
        Assert.Equal("deytt-connect-0.8.51-portable.zip", portableRelease.AssetName);
    }

    [Fact]
    public void ParseLatestWindowsReleaseResponse_SelectsHighestVersionRegardlessOfPublicationOrder()
    {
        var json = $$"""
            [
              {"draft":false,"prerelease":false,"tag_name":"v0.8.51","body":"msi-sig:{{TestMsiSignature}}","html_url":"https://github.com/crxwov/deytt.connect/releases/tag/v0.8.51","assets":[
                {"name":"deytt-connect-0.8.51-portable.zip","browser_download_url":"https://github.com/crxwov/deytt.connect/releases/download/v0.8.51/deytt-connect-0.8.51-portable.zip","size":1000,"digest":"sha256:0000000000000000000000000000000000000000000000000000000000000000"},
                {"name":"deytt-connect-0.8.51.msi","browser_download_url":"https://github.com/crxwov/deytt.connect/releases/download/v0.8.51/deytt-connect-0.8.51.msi","size":2000,"digest":"sha256:0000000000000000000000000000000000000000000000000000000000000000"}]},
              {"draft":false,"prerelease":false,"tag_name":"v0.8.52","body":"msi-sig:{{TestMsiSignature}}","html_url":"https://github.com/crxwov/deytt.connect/releases/tag/v0.8.52","assets":[
                {"name":"deytt-connect-0.8.52.msi","browser_download_url":"https://github.com/crxwov/deytt.connect/releases/download/v0.8.52/deytt-connect-0.8.52.msi","size":2000,"digest":"sha256:0000000000000000000000000000000000000000000000000000000000000000"}]},
              {"draft":false,"prerelease":false,"tag_name":"v0.8.50","body":"msi-sig:{{TestMsiSignature}}","html_url":"https://github.com/crxwov/deytt.connect/releases/tag/v0.8.50","assets":[
                {"name":"deytt-connect-0.8.50-portable.zip","browser_download_url":"https://github.com/crxwov/deytt.connect/releases/download/v0.8.50/deytt-connect-0.8.50-portable.zip","size":1000,"digest":"sha256:0000000000000000000000000000000000000000000000000000000000000000"},
                {"name":"deytt-connect-0.8.50.msi","browser_download_url":"https://github.com/crxwov/deytt.connect/releases/download/v0.8.50/deytt-connect-0.8.50.msi","size":2000,"digest":"sha256:0000000000000000000000000000000000000000000000000000000000000000"}]}
            ]
            """;

        var msi = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json, WindowsUpdatePackageKind.Msi);
        var portable = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json, WindowsUpdatePackageKind.PortableZip);
        var any = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json);

        Assert.Equal("v0.8.52", msi?.Tag);
        Assert.Equal("deytt-connect-0.8.52.msi", msi?.AssetName);
        Assert.Equal("v0.8.51", portable?.Tag);
        Assert.Equal("deytt-connect-0.8.51-portable.zip", portable?.AssetName);
        Assert.Equal("v0.8.52", any?.Tag);
        Assert.True(msi!.CanDownloadVerifiedPackage);
        Assert.True(portable!.CanDownloadVerifiedPackage);
    }

    [Theory]
    [InlineData("v0.8.50", "0.8.50", false)]
    [InlineData("V0.08.050", "0.8.50.0", false)]
    [InlineData("v0.8.51", "0.8.50", true)]
    [InlineData("v0.8.49", "0.8.50", false)]
    [InlineData("v1.0.0", "0.99.99", true)]
    [InlineData("v0.9.0", "0.8.99", true)]
    [InlineData("v0.7.99", "0.8.0", false)]
    [InlineData("v0.8.50.1", "0.8.50.0", true)]
    public void IsNewerThan_NeverOffersSameOrOlderVersion(
        string releaseTag,
        string installed,
        bool expected)
    {
        Assert.True(Version.TryParse(installed, out var installedVersion));

        Assert.Equal(expected, WindowsUpdateClient.IsNewerThan(releaseTag, installedVersion));
    }

    [Fact]
    public void GetCurrentInstallationKind_UsesPortableBundleMarkers()
    {
        var root = Path.Combine(Path.GetTempPath(), "deytt-update-test-" + Guid.NewGuid().ToString("N"));
        var app = Path.Combine(root, "app");
        try
        {
            Directory.CreateDirectory(app);
            Directory.CreateDirectory(Path.Combine(root, "service"));
            Directory.CreateDirectory(Path.Combine(root, "vpn"));
            File.WriteAllBytes(Path.Combine(root, "deyttconnect.exe"), []);
            File.WriteAllBytes(Path.Combine(root, "service", "DeyttConnect.Windows.Service.exe"), []);
            File.WriteAllBytes(Path.Combine(root, "vpn", "DeyttVpnEngine.exe"), []);

            Assert.Equal(WindowsUpdatePackageKind.PortableZip,
                WindowsUpdateClient.GetCurrentInstallationKind(app));
            Assert.Equal(WindowsUpdatePackageKind.Msi,
                WindowsUpdateClient.GetCurrentInstallationKind(
                    Path.Combine(root, "Program Files", "DEYTT", "Connect")));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ParseLatestWindowsReleaseResponse_SupportsConnectSlashTagsAndCanonicalMsiAssets()
    {
        var json = $$"""
            [{
              "draft": false,
              "prerelease": false,
              "tag_name": "connect./0.11.128",
              "name": "connect./0.11.128",
              "body": "### что изменилось:\n- улучшен интерфейс\n\n### файлы:\n- `DEYTTConnect-Windows-0.11.143.msi` — для windows\nmsi-sig:{{TestMsiSignature}}",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/connect./0.11.128",
              "assets": [{
                "name": "DEYTTConnect-Windows-0.11.143.msi",
                "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/connect./0.11.128/DEYTTConnect-Windows-0.11.143.msi",
                "size": 105431792,
                "digest": "sha256:7ed03c499de619ec45f7e959403da374d9d2e627c1a17d1ba4d4fccaa89fdae8"
              }]
            }]
            """;

        var release = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json, WindowsUpdatePackageKind.Msi);

        Assert.NotNull(release);
        Assert.Equal("connect./0.11.128", release.Tag);
        Assert.Equal("DEYTTConnect-Windows-0.11.143.msi", release.AssetName);
        Assert.Equal("0.11.143", WindowsUpdateClient.GetDisplayVersion(release));
        Assert.True(release.CanDownloadVerifiedPackage);
        Assert.True(WindowsUpdateClient.IsNewerThan("connect./0.11.162", new Version(0, 11, 161)));
        Assert.Equal("что изменилось:\n• улучшен интерфейс", WindowsUpdateClient.FormatDisplayNotes(release.Notes));
    }

    [Fact]
    public void ParseServerManifestResponse_SelectsVerifiedDeyttSpaceMirrorMsiAndMergesGitHubNotes()
    {
        var sha = new string('b', 64);
        var manifest = $$"""
            {
              "version": "0.11.162",
              "tag": "connect./0.11.162",
              "page_url": "https://deytt.space/download/",
              "windows_msi_url": "https://deytt.space/connect/releases/DEYTTConnect-Windows-0.11.162.msi",
              "windows_msi_size": 98765432,
              "windows_msi_sha256": "{{sha}}",
              "windows_msi_signature": "{{TestMsiSignature}}"
            }
            """;

        var serverRelease = WindowsUpdateClient.ParseServerManifestResponse(manifest, WindowsUpdatePackageKind.Msi);

        Assert.NotNull(serverRelease);
        Assert.True(serverRelease.CanDownloadVerifiedPackage);
        Assert.Equal("0.11.162", WindowsUpdateClient.GetDisplayVersion(serverRelease));
        Assert.Equal("https://deytt.space/connect/releases/DEYTTConnect-Windows-0.11.162.msi", serverRelease.AssetUrl);

        var githubRelease = new WindowsUpdateRelease(
            "connect./0.11.162",
            "connect./0.11.162",
            "### что изменилось:\n- починен зум глобуса",
            "DEYTTConnect-Windows-0.11.162.msi",
            "https://github.com/crxwov/deytt.connect/releases/download/connect./0.11.162/DEYTTConnect-Windows-0.11.162.msi",
            98765432,
            "sha256:" + sha,
            WindowsUpdatePackageKind.Msi,
            "0.11.162");
        var merged = WindowsUpdateClient.MergeServerAndGitHubRelease(serverRelease, githubRelease);
        Assert.NotNull(merged);
        Assert.Equal(serverRelease.AssetUrl, merged.AssetUrl);
        Assert.Contains("починен зум глобуса", merged.Notes);
    }

    [Fact]
    public void SupportsConnectWindowsMsiNamingInGitHubAndServerManifest()
    {
        var sha = new string('b', 64);
        var githubJson = $$"""
            [{
              "draft": false,
              "prerelease": false,
              "tag_name": "connect./0.11.212",
              "body": "msi-sig:{{TestMsiSignature}}",
              "html_url": "https://github.com/crxwov/deytt.connect/releases/tag/connect./0.11.212",
              "assets": [
                {
                  "name": "connect-windows-0.11.212.msi",
                  "browser_download_url": "https://github.com/crxwov/deytt.connect/releases/download/connect./0.11.212/connect-windows-0.11.212.msi",
                  "size": 91477366,
                  "digest": "sha256:{{sha}}"
                }
              ]
            }]
            """;
        var githubRelease = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(githubJson, WindowsUpdatePackageKind.Msi);
        Assert.NotNull(githubRelease);
        Assert.Equal("connect-windows-0.11.212.msi", githubRelease.AssetName);
        Assert.Equal("0.11.212", githubRelease.PackageVersion);
        Assert.True(githubRelease.CanDownloadVerifiedPackage);

        var serverJson = $$"""
            {
              "version": "0.11.212",
              "tag": "connect./0.11.212",
              "page_url": "https://deytt.space/download/",
              "windows_msi_url": "https://deytt.space/connect/releases/connect-windows-0.11.212.msi",
              "windows_msi_size": 91477366,
              "windows_msi_sha256": "{{sha}}",
              "windows_msi_signature": "{{TestMsiSignature}}"
            }
            """;
        var serverRelease = WindowsUpdateClient.ParseServerManifestResponse(serverJson, WindowsUpdatePackageKind.Msi);
        Assert.NotNull(serverRelease);
        Assert.Equal("connect-windows-0.11.212.msi", serverRelease.AssetName);
        Assert.True(serverRelease.CanDownloadVerifiedPackage);
    }

    [Theory]
    [InlineData(
        "",
        "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a",
        "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b")]
    [InlineData(
        "72",
        "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c",
        "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00")]
    [InlineData(
        "af82",
        "fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025",
        "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a")]
    public void Ed25519Verifier_MatchesRfc8032VectorsAndRejectsBitFlip(string msgHex, string pubHex, string sigHex)
    {
        var msg = Convert.FromHexString(msgHex);
        var pub = Convert.FromHexString(pubHex);
        var sig = Convert.FromHexString(sigHex);

        Assert.True(Ed25519Verifier.Verify(msg, sig, pub));

        var tampered = (byte[])sig.Clone();
        tampered[0] ^= 0x01;
        Assert.False(Ed25519Verifier.Verify(msg, tampered, pub));
    }

    [Fact]
    public void VerifyMsiSignature_AcceptsOfflineKeySignatureAndRejectsTamperedOrCorrupt()
    {
        const string sha256 = "ef697de2b2594e9bcec927d3b7e10a448a4f52af4efb16731fc2a3e61ccbc938";
        const string validSig = "qgA+SwQdwfvTBXmM5w/J4Ip7akDcVnOO4YBrMYmtiZa60Lj6AD2IrmXP9rA/ThrPBllm4CTxfnMpJdlSHhWrBw==";

        Assert.True(WindowsUpdateClient.VerifyMsiSignature(sha256, validSig));

        var tamperedBytes = Convert.FromBase64String(validSig);
        tamperedBytes[^1] ^= 0x80;
        Assert.False(WindowsUpdateClient.VerifyMsiSignature(sha256, Convert.ToBase64String(tamperedBytes)));

        // Valid signature for digest A must fail for digest B.
        Assert.False(WindowsUpdateClient.VerifyMsiSignature(new string('c', 64), validSig));

        // Valid signature verified under a different Ed25519 public key must fail.
        var otherKey = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        Assert.False(WindowsUpdateClient.VerifyMsiSignature(sha256, validSig, otherKey));

        // Corrupt / missing / wrong-length signatures must fail closed.
        Assert.False(WindowsUpdateClient.VerifyMsiSignature(sha256, null));
        Assert.False(WindowsUpdateClient.VerifyMsiSignature(sha256, ""));
        Assert.False(WindowsUpdateClient.VerifyMsiSignature(sha256, "not-valid-base64!!!"));
        Assert.False(WindowsUpdateClient.VerifyMsiSignature(sha256, Convert.ToBase64String(new byte[63])));
        Assert.False(WindowsUpdateClient.VerifyMsiSignature(sha256, Convert.ToBase64String(new byte[65])));
        Assert.False(WindowsUpdateClient.TryParseEd25519Signature(Convert.ToBase64String(new byte[63]), out _));
        Assert.False(WindowsUpdateClient.TryParseEd25519Signature(Convert.ToBase64String(new byte[65]), out _));
    }

    [Fact]
    public void ParseServerManifestResponse_RequiresValidMsiSignature()
    {
        var sha = new string('b', 64);
        var missingSigManifest = $$"""
            {
              "version": "0.11.212",
              "tag": "connect./0.11.212",
              "page_url": "https://deytt.space/download/",
              "windows_msi_url": "https://deytt.space/connect/releases/connect-windows-0.11.212.msi",
              "windows_msi_size": 91477366,
              "windows_msi_sha256": "{{sha}}"
            }
            """;
        var badSigManifest = $$"""
            {
              "version": "0.11.212",
              "tag": "connect./0.11.212",
              "page_url": "https://deytt.space/download/",
              "windows_msi_url": "https://deytt.space/connect/releases/connect-windows-0.11.212.msi",
              "windows_msi_size": 91477366,
              "windows_msi_sha256": "{{sha}}",
              "windows_msi_signature": "bad-sig"
            }
            """;

        Assert.Null(WindowsUpdateClient.ParseServerManifestResponse(missingSigManifest, WindowsUpdatePackageKind.Msi));
        Assert.Null(WindowsUpdateClient.ParseServerManifestResponse(badSigManifest, WindowsUpdatePackageKind.Msi));
    }
}

