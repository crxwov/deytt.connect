using System.Text.Json;
using DeyttConnect.Windows.Services;
using Xunit;

namespace DeyttConnect.Windows.HeadlessTests;

public sealed class LinuxUpdateTests
{
    [Theory]
    [InlineData(WindowsUpdatePackageKind.Deb, "deytt-connect_0.11.144_amd64.deb")]
    [InlineData(WindowsUpdatePackageKind.Rpm, "deytt-connect-0.11.144-1.x86_64.rpm")]
    [InlineData(WindowsUpdatePackageKind.Arch, "deytt-connect-0.11.144-1-x86_64.pkg.tar.zst")]
    public void Selects_verified_asset_for_package_format(WindowsUpdatePackageKind kind, string asset)
    {
        const string tag = "connect./0.11.128";
        const string releaseRoot = "https://github.com/crxwov/deytt.connect/releases";
        var json = JsonSerializer.Serialize(new[]
        {
            new
            {
                draft = false,
                prerelease = false,
                tag_name = tag,
                html_url = $"{releaseRoot}/tag/{tag}",
                assets = new[]
                {
                    new
                    {
                        name = asset,
                        browser_download_url = $"{releaseRoot}/download/{tag}/{asset}",
                        digest = "sha256:" + new string('a', 64),
                        size = 1000L,
                    },
                },
            },
        });

        var release = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json, kind);
        Assert.NotNull(release);
        Assert.Equal(asset, release.AssetName);
        Assert.True(release.CanDownloadVerifiedPackage);
        Assert.Null(WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json,
            WindowsUpdatePackageKind.Msi));
    }

    [Theory]
    [InlineData("ID=arch", WindowsUpdatePackageKind.Arch)]
    [InlineData("ID=manjaro\nID_LIKE=arch", WindowsUpdatePackageKind.Arch)]
    [InlineData("ID=fedora", WindowsUpdatePackageKind.Rpm)]
    [InlineData("ID=opensuse-tumbleweed\nID_LIKE=\"opensuse suse\"", WindowsUpdatePackageKind.Rpm)]
    [InlineData("ID=ubuntu\nID_LIKE=debian", WindowsUpdatePackageKind.Deb)]
    [InlineData("", WindowsUpdatePackageKind.Deb)]
    public void Detects_linux_package_kind_from_os_release(string content, WindowsUpdatePackageKind expected)
    {
        var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected, WindowsUpdateClient.DetectLinuxPackageKind(lines));
    }

    [Fact]
    public void Builds_linux_install_command_for_supported_formats()
    {
        Assert.Equal(["apt-get", "install", "-y", "/tmp/a.deb"],
            WindowsUpdateClient.BuildLinuxInstallCommand(WindowsUpdatePackageKind.Deb, "/tmp/a.deb"));
        Assert.Equal(["pacman", "-U", "--noconfirm", "/tmp/a.pkg.tar.zst"],
            WindowsUpdateClient.BuildLinuxInstallCommand(WindowsUpdatePackageKind.Arch, "/tmp/a.pkg.tar.zst"));
        Assert.Null(WindowsUpdateClient.BuildLinuxInstallCommand(WindowsUpdatePackageKind.Msi, "/tmp/a.msi"));
    }

    [Theory]
    [InlineData(WindowsUpdatePackageKind.Deb, "deb-sig", "deytt-connect_0.11.218_amd64.deb")]
    [InlineData(WindowsUpdatePackageKind.Rpm, "rpm-sig", "deytt-connect-0.11.218-1.x86_64.rpm")]
    [InlineData(WindowsUpdatePackageKind.Arch, "arch-sig", "deytt-connect-0.11.218-1-x86_64.pkg.tar.zst")]
    public void Extracts_inline_ed25519_signature_for_linux_assets(
        WindowsUpdatePackageKind kind, string marker, string asset)
    {
        const string tag = "connect./0.11.218";
        const string releaseRoot = "https://github.com/crxwov/deytt.connect/releases";
        var fakeSig = Convert.ToBase64String(Enumerable.Range(1, 64).Select(i => (byte)i).ToArray());
        var json = JsonSerializer.Serialize(new[]
        {
            new
            {
                draft = false,
                prerelease = false,
                tag_name = tag,
                html_url = $"{releaseRoot}/tag/{tag}",
                body = $"### что изменилось:\n- тест\n\n<!-- {marker}:{fakeSig} -->",
                assets = new[]
                {
                    new
                    {
                        name = asset,
                        browser_download_url = $"{releaseRoot}/download/{tag}/{asset}",
                        digest = "sha256:" + new string('b', 64),
                        size = 2000L,
                    },
                },
            },
        });

        var release = WindowsUpdateClient.ParseLatestWindowsReleaseResponse(json, kind);
        Assert.NotNull(release);
        Assert.Equal(fakeSig, release.AssetSignature);
    }

    [Theory]
    [InlineData("systemd", true)]
    [InlineData("systemd-journald", true)]
    [InlineData("gvfsd-fuse", true)]
    [InlineData("DeyttConnect.Windows", true)]
    [InlineData("firefox", false)]
    [InlineData("telegram-desktop", false)]
    public void Filters_linux_system_processes_for_split_tunnel_picker(string processName, bool expectedSystem)
    {
        Assert.Equal(expectedSystem, DeyttConnect.Windows.Views.MainWindow.IsLinuxSystemProcess(processName));
    }

    [Fact]
    public void Parses_desktop_entry_name_and_executable_basename()
    {
        string[] entry =
        [
            "[Desktop Entry]",
            "Name=Firefox Web Browser",
            "Exec=/usr/lib/firefox/firefox %u",
            "Type=Application",
            "[Desktop Action new-window]",
            "Name=Open a New Window",
        ];
        var parsed = DeyttConnect.Windows.Views.MainWindow.ParseDesktopAppEntries(entry);
        Assert.Equal("Firefox Web Browser", parsed["firefox"]);

        string[] hidden =
        [
            "[Desktop Entry]",
            "Name=Hidden Helper",
            "Exec=/usr/bin/helper",
            "NoDisplay=true",
        ];
        Assert.Empty(DeyttConnect.Windows.Views.MainWindow.ParseDesktopAppEntries(hidden));
    }
}
