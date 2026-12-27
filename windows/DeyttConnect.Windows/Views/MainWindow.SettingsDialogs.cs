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
                    var name = OperatingSystem.IsLinux()
                        ? Path.GetFileName(p.MainModule?.FileName)
                        : p.ProcessName;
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
