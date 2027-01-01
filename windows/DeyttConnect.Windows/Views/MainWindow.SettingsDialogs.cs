using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DeyttConnect.Windows.Services;
using DeyttConnect.Windows.UI;

namespace DeyttConnect.Windows.Views;

public partial class MainWindow
{
    private sealed record RunningAppInfo(string ProcessName, string DisplayName, bool HasWindow);

    private static List<RunningAppInfo> GetRunningApplications()
    {
        if (OperatingSystem.IsLinux())
            return GetLinuxRunningApplications();

        var result = new List<RunningAppInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var systemProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "smss", "csrss", "wininit", "services",
            "lsass", "svchost", "fontdrvhost", "winlogon", "dwm", "conhost",
            "sihost", "taskhostw", "explorer", "ctfmon", "SecurityHealthSystray",
            "SecurityHealthService", "SearchHost", "StartMenuExperienceHost",
            "ShellExperienceHost", "RuntimeBroker", "audiodg", "wlanext",
            "DeyttConnect.Windows", "DeyttConnect.Windows.Service", "DeyttVpnEngine"
        };

        try
        {
            var processes = System.Diagnostics.Process.GetProcesses();
            foreach (var p in processes)
            {
                try
                {
                    var name = p.ProcessName;
                    if (string.IsNullOrWhiteSpace(name) || systemProcesses.Contains(name))
                        continue;

                    var exeName = OperatingSystem.IsWindows() && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        ? name + ".exe" : name;
                    if (!seen.Add(exeName))
                        continue;

                    string? windowTitle = null;
                    try
                    {
                        if (p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle))
                            windowTitle = p.MainWindowTitle.Trim();
                    }
                    catch
                    {
                    }

                    var hasWindow = !string.IsNullOrWhiteSpace(windowTitle);
                    var displayName = hasWindow ? windowTitle! : exeName;
                    if (displayName.Length > 45)
                        displayName = displayName.Substring(0, 42) + "…";

                    result.Add(new RunningAppInfo(exeName, displayName, hasWindow));
                }
                catch
                {
                }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }
        catch
        {
        }

        return result
            .OrderByDescending(x => x.HasWindow)
            .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<RunningAppInfo> GetLinuxRunningApplications()
    {
        var desktopNames = LoadLinuxDesktopAppNames();
        var result = new List<RunningAppInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                var pidText = Path.GetFileName(dir);
                if (pidText.Length == 0 || !pidText.All(char.IsAsciiDigit))
                    continue;
                try
                {
                    string? exeName = null;
                    var exePath = Path.Combine(dir, "exe");
                    try
                    {
                        var target = File.ResolveLinkTarget(exePath, returnFinalTarget: false)?.FullName;
                        if (!string.IsNullOrWhiteSpace(target))
                            exeName = Path.GetFileName(target);
                    }
                    catch
                    {
                    }

                    if (string.IsNullOrWhiteSpace(exeName))
                    {
                        var commPath = Path.Combine(dir, "comm");
                        if (File.Exists(commPath))
                            exeName = File.ReadAllText(commPath).Trim();
                    }

                    if (string.IsNullOrWhiteSpace(exeName) || IsLinuxSystemProcess(exeName))
                        continue;
                    if (!seen.Add(exeName))
                        continue;

                    var hasDesktop = desktopNames.TryGetValue(exeName, out var friendlyName) &&
                        !string.IsNullOrWhiteSpace(friendlyName);
                    var displayName = hasDesktop ? friendlyName! : exeName;
                    if (displayName.Length > 45)
                        displayName = displayName.Substring(0, 42) + "…";

                    result.Add(new RunningAppInfo(exeName, displayName, hasDesktop));
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return result
            .OrderByDescending(x => x.HasWindow)
            .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static bool IsLinuxSystemProcess(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return true;
        var lower = name.Trim().ToLowerInvariant();
        if (lower is "systemd" or "dbus-daemon" or "dbus-broker" or "pipewire" or "wireplumber" or
            "pulseaudio" or "xwayland" or "xorg" or "kthreadd" or "init" or "bash" or "sh" or "zsh" or
            "deyttconnect.windows" or "deyttconnect.windows.service" or "deyttvpnengine" or "xray" or
            "polkitd" or "networkmanager" or "wpa_supplicant" or "udevd" or "journald")
            return true;
        return lower.StartsWith("systemd-", StringComparison.Ordinal) ||
            lower.StartsWith("gvfs", StringComparison.Ordinal) ||
            lower.StartsWith("xdg-", StringComparison.Ordinal) ||
            lower.StartsWith("at-spi", StringComparison.Ordinal);
    }

    internal static Dictionary<string, string> ParseDesktopAppEntries(IEnumerable<string> lines)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? name = null;
        string? exec = null;
        var inEntry = false;
        var noDisplay = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inEntry = string.Equals(line, "[Desktop Entry]", StringComparison.Ordinal);
                continue;
            }
            if (!inEntry)
                continue;
            if (line.StartsWith("NoDisplay=", StringComparison.Ordinal))
                noDisplay = line["NoDisplay=".Length..].Equals("true", StringComparison.OrdinalIgnoreCase);
            else if (name is null && line.StartsWith("Name=", StringComparison.Ordinal))
                name = line["Name=".Length..].Trim();
            else if (exec is null && line.StartsWith("Exec=", StringComparison.Ordinal))
                exec = line["Exec=".Length..].Trim();
        }
        if (noDisplay || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exec))
            return map;
        var firstToken = exec.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim('"');
        if (!string.IsNullOrWhiteSpace(firstToken))
        {
            var bin = Path.GetFileName(firstToken);
            if (!string.IsNullOrWhiteSpace(bin))
                map[bin] = name;
        }
        return map;
    }

    private static Dictionary<string, string> LoadLinuxDesktopAppNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] dirs =
        [
            "/usr/share/applications",
            Path.Combine(home, ".local", "share", "applications"),
        ];
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir))
                continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.desktop"))
                {
                    try
                    {
                        foreach (var pair in ParseDesktopAppEntries(File.ReadLines(file)))
                            map.TryAdd(pair.Key, pair.Value);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }
        return map;
    }

    private IReadOnlyList<string>? ReadBypassSites()
    {
        if (_keysSnapshot?.ProfileJson is not { Length: > 0 } profile)
            return null;

        try
        {
            using var document = JsonDocument.Parse(profile);
            if (!document.RootElement.TryGetProperty("dns", out var dns) ||
                !dns.TryGetProperty("rules", out var rules) ||
                rules.ValueKind != JsonValueKind.Array)
                return null;

            var entries = rules.EnumerateArray().ToArray();
            if (entries.Length < 2)
                return null;

            static IEnumerable<string> ReadDomains(JsonElement rule, string property)
            {
                if (!rule.TryGetProperty(property, out var values) || values.ValueKind != JsonValueKind.Array)
                    return [];

                return values.EnumerateArray()
                    .Where(value => value.ValueKind == JsonValueKind.String)
                    .Select(value => value.GetString())
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => value!);
            }

            var suffixes = ReadDomains(entries[0], "domain_suffix")
                .Select(domain => domain.StartsWith('.') ? $"*{domain}" : $"*.{domain}");
            var exact = ReadDomains(entries[1], "domain");
            return suffixes.Concat(exact).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }

}
