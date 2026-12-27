using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Win32;
using DeyttConnect.Windows.Controls;
using DeyttConnect.Windows.Services;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.UI;
namespace DeyttConnect.Windows.Views;

public partial class MainWindow : Window
{
    private RouteCountryQuality CountryRouteQuality(IReadOnlyList<WindowsRoute> routes)
    {
        var measured = routes
            .Select(route => _routeProbeResults.GetValueOrDefault(route.Tag))
            .Where(sample => sample?.LatencyMilliseconds is > 0 and <= 8_000)
            .Select(sample => sample!)
            .ToArray();
        var grades = new Dictionary<string, RouteQualityGrade>(StringComparer.Ordinal);
        if (measured.Length == 0)
            return new RouteCountryQuality(null, grades, null);

        var fastest = measured.Min(sample => sample.LatencyMilliseconds!.Value);
        var slowest = measured.Max(sample => sample.LatencyMilliseconds!.Value);
        var firstTag = measured.MinBy(sample => sample.RouteTag, StringComparer.Ordinal)!.RouteTag;
        foreach (var sample in measured)
        {
            var latency = sample.LatencyMilliseconds!.Value;
            grades[sample.RouteTag] = fastest == slowest
                ? sample.RouteTag == firstTag ? RouteQualityGrade.Good : RouteQualityGrade.Medium
                : latency == fastest ? RouteQualityGrade.Good
                : latency == slowest ? RouteQualityGrade.Poor : RouteQualityGrade.Medium;
        }

        var complete = measured.Where(sample => sample.BytesPerSecond is > 0).ToArray();
        var bestTag = SelectBestMeasuredRoute(complete);
        if (complete.Length > 1)
        {
            var ranked = complete.OrderByDescending(sample => sample.BytesPerSecond)
                .ThenBy(sample => sample.LatencyMilliseconds)
                .ThenBy(sample => sample.RouteTag, StringComparer.Ordinal).ToArray();
            for (var index = 0; index < ranked.Length; index++)
                grades[ranked[index].RouteTag] = index == 0 ? RouteQualityGrade.Good
                    : index / (double)ranked.Length >= 2d / 3d
                        ? RouteQualityGrade.Poor : RouteQualityGrade.Medium;
        }

        var average = (long)Math.Round(measured.Average(sample => (double)sample.LatencyMilliseconds!.Value),
            MidpointRounding.AwayFromZero);
        var summary = Copy($"HTTPS · лучший отклик {fastest} · средний {average} · худший {slowest} мс",
            $"HTTPS · fastest {fastest} · avg {average} · slowest {slowest} ms");
        return new RouteCountryQuality(summary, grades, bestTag);
    }

    internal static string? SelectBestMeasuredRoute(IReadOnlyList<WindowsRouteProbeResult> samples)
    {
        var complete = samples.Where(sample => sample.LatencyMilliseconds is > 0 and <= 8_000 &&
                                                sample.BytesPerSecond is > 0).ToArray();
        if (complete.Length == 0)
            return null;
        if (complete.Length == 1)
            return complete[0].RouteTag;

        var fastestLatency = complete.Min(sample => sample.LatencyMilliseconds!.Value);
        var latencyTolerance = Math.Max(5L, (long)Math.Ceiling(fastestLatency * 0.10));
        return complete
            .Where(sample => sample.LatencyMilliseconds!.Value <= fastestLatency + latencyTolerance)
            .OrderByDescending(sample => sample.BytesPerSecond)
            .ThenBy(sample => sample.LatencyMilliseconds)
            .ThenBy(sample => sample.RouteTag, StringComparer.Ordinal)
            .First().RouteTag;
    }

    private Control RouteOption(WindowsRoute route, RouteCountryQuality quality,
        IReadOnlyList<WindowsRoute> countryRoutes)
    {
        var selected = _selectedRoute == route.Id;
        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(_compactLayout ? "40,*,Auto" : "40,2*,1,*,1,*,Auto"),
            RowDefinitions = new RowDefinitions(_compactLayout ? "Auto,Auto" : "Auto"),
            ColumnSpacing = _compactLayout ? 8 : 24,
            RowSpacing = 6,
            MinHeight = 76,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        var protocolLogo = new ProtocolLogo(route.Protocol)
        {
            Width = 36,
            Height = 36,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        };
        AutomationProperties.SetName(protocolLogo, route.ProtocolName);
        body.Children.Add(protocolLogo);
        if (_compactLayout)
            Grid.SetRowSpan(protocolLogo, 2);
        var labels = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var protocolTitle = WindowsRouteCatalog.FormatRouteTitle(route);
        var protocolTitleText = DeyttTheme.RawTextBlock(protocolTitle, 14,
            DeyttTheme.Text, FontWeight.SemiBold, wrap: false);
        protocolTitleText.TextTrimming = TextTrimming.CharacterEllipsis;
        labels.Children.Add(protocolTitleText);
        var detail = WindowsRouteCatalog.FormatRouteDetail(route, _language == "en");
        var protocolDetail = DeyttTheme.RawTextBlock(detail, 13, DeyttTheme.Muted, wrap: false);
        protocolDetail.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(protocolDetail, detail);
        AutomationProperties.SetHelpText(protocolDetail, detail);
        labels.Children.Add(protocolDetail);
        var measured = _routeProbeResults.GetValueOrDefault(route.Tag);
        var status = DeyttTheme.RawTextBlock(Copy("не измерено", "not measured"),
            13, DeyttTheme.Muted, wrap: false);
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        labels.Children.Add(status);
        Grid.SetColumn(labels, 1);
        body.Children.Add(labels);
        if (_compactLayout)
            Grid.SetRow(labels, 0);

        var latencyText = PositiveLatency(measured?.LatencyMilliseconds) is { } probeLatency
            ? $"{probeLatency} {Copy("мс", "ms")}" : Copy("не измерено", "not measured");
        var speedText = measured?.BytesPerSecond is { } bytesPerSecond && bytesPerSecond > 0
                    ? $"{(bytesPerSecond * 8d / 1_000_000d).ToString("0.#", UiCulture)} {LocalizedSpeedUnit(_language)}"
            : Copy("не измерено", "not measured");
        if (!_compactLayout)
        {
            var firstDivider = new Border
            {
                Width = 1,
                Height = 30,
                Background = DeyttTheme.Brush(DeyttTheme.Line),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            Grid.SetColumn(firstDivider, 2);
            body.Children.Add(firstDivider);
        }

        var latencyMetric = RouteMeasurement(_compactLayout ? Copy("ОТКЛИК", "RESPONSE") : "", latencyText,
            quality.Grades.GetValueOrDefault(route.Tag) switch
            {
                RouteQualityGrade.Good => DeyttTheme.Mint,
                RouteQualityGrade.Medium => DeyttTheme.Amber,
                RouteQualityGrade.Poor => DeyttTheme.Coral,
                _ => DeyttTheme.Text,
            }, measured?.Stage is "latency" or "retry", _reduceMotion);
        var latencyHelpText = Copy(
            "Время до первого ответа по HTTPS через выбранный маршрут. Это не ICMP-пинг.",
            "Time to the first HTTPS response through the selected route. This is not an ICMP ping.");
        ToolTip.SetTip(latencyMetric, latencyHelpText);
        AutomationProperties.SetHelpText(latencyMetric, latencyHelpText);

        if (!_compactLayout)
        {
            var secondDivider = new Border
            {
                Width = 1,
                Height = 30,
                Background = DeyttTheme.Brush(DeyttTheme.Line),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            Grid.SetColumn(secondDivider, 4);
            body.Children.Add(secondDivider);
        }

        var speedMetric = RouteMeasurement(_compactLayout ? Copy("СКОРОСТЬ", "SPEED") : "", speedText,
            quality.BestTag == route.Tag ? DeyttTheme.Mint : DeyttTheme.Text,
              measured?.Stage is "waiting_speed" or "download", _reduceMotion);
        if (_compactLayout)
        {
            var metricGroup = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 14 };
            Grid.SetColumn(speedMetric, 1);
            metricGroup.Children.Add(latencyMetric);
            metricGroup.Children.Add(speedMetric);
            Grid.SetColumn(metricGroup, 1);
            Grid.SetRow(metricGroup, 1);
            body.Children.Add(metricGroup);
        }
        else
        {
            Grid.SetColumn(latencyMetric, 3);
            body.Children.Add(latencyMetric);
            Grid.SetColumn(speedMetric, 5);
            body.Children.Add(speedMetric);
        }

        void RefreshRow()
        {
            var current = _routeProbeResults.GetValueOrDefault(route.Tag);
            var currentQuality = CountryRouteQuality(countryRoutes);
            var routeStatus = current is null
                ? Copy("не измерено", "not measured")
                : RouteProbeStatus(route, currentQuality, current);
            status.Text = routeStatus.Length > 0
                ? routeStatus
                : Copy("замер выполнен", "measured");
            status.IsVisible = true;
            status.Foreground = DeyttTheme.Brush(current?.Stage is "error" or "cancelled"
                ? DeyttTheme.Coral : DeyttTheme.Muted);
            ToolTip.SetTip(status, status.Text);
            AutomationProperties.SetHelpText(status, status.Text);
            var latencyValue = current?.LatencyMilliseconds is { } ping
                ? $"{ping} {Copy("мс", "ms")}" : Copy("не измерено", "not measured");
            var speedValue = current?.BytesPerSecond is { } bytes && bytes > 0
                ? $"{(bytes * 8d / 1_000_000d).ToString("0.#", UiCulture)} {LocalizedSpeedUnit(_language)}"
                : Copy("не измерено", "not measured");
            var grade = currentQuality.Grades.GetValueOrDefault(route.Tag);
            var latencyColor = grade switch
            {
                RouteQualityGrade.Good => DeyttTheme.Mint,
                RouteQualityGrade.Medium => DeyttTheme.Amber,
                RouteQualityGrade.Poor => DeyttTheme.Coral,
                _ => DeyttTheme.Text,
            };
            var speedColor = currentQuality.BestTag == route.Tag ? DeyttTheme.Mint : DeyttTheme.Text;
            UpdateRouteMeasurement(latencyMetric, _compactLayout ? Copy("ОТКЛИК", "RESPONSE") : "", latencyValue,
                latencyColor, current?.Stage is "latency" or "retry", _reduceMotion);
            UpdateRouteMeasurement(speedMetric, _compactLayout ? Copy("СКОРОСТЬ", "SPEED") : "", speedValue,
                speedColor, current?.Stage is "waiting_speed" or "download", _reduceMotion);
        }
        _routeOptionRefreshActions[route.Tag] = RefreshRow;
        RefreshRow();

        Control action = new Border
        {
            Width = 26,
            Height = 26,
            Background = DeyttTheme.Brush(selected ? DeyttTheme.MintSurface : Colors.Transparent),
            CornerRadius = new CornerRadius(9),
            Child = DeyttTheme.TextBlock(selected ? "✓" : "›", 16,
                selected ? DeyttTheme.Mint : DeyttTheme.Muted,
                selected ? FontWeight.SemiBold : FontWeight.Medium, wrap: false),
        };
        Grid.SetColumn(action, _compactLayout ? 2 : 6);
        action.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        body.Children.Add(action);
        var button = DeyttTheme.Action(body, () =>
        {
            SelectRoute(route.Id);
        });
        button.Padding = new Thickness(0);
        button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(button, $"RouteOption-{route.Id}");
        AutomationProperties.SetName(button, $"{protocolTitle} · {RouteCountryName(route)}");
        return new Border
        {
            Background = DeyttTheme.Brush(selected ? DeyttTheme.Selected : Colors.Transparent),
            BorderBrush = DeyttTheme.Brush(selected ? DeyttTheme.SelectedLine : Colors.Transparent),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 8),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Child = button,
        };
    }

    private static StackPanel RouteMeasurement(string label, string value, Color valueColor,
        bool active, bool reducedMotion)
    {
        var cell = new StackPanel
        {
            Spacing = 2,
            MinWidth = 74,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        if (!string.IsNullOrWhiteSpace(label))
            cell.Children.Add(DeyttTheme.TextBlock(label, 9, DeyttTheme.Muted,
                FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false));
        if (active && (value.StartsWith('—') || value is "не измерено" or "not measured"))
        {
            var dots = DeyttTheme.TextBlock(reducedMotion ? "···" : "·", 14,
                DeyttTheme.Sky, FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false);
            dots.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            cell.Children.Add(dots);
            if (!reducedMotion)
            {
                var step = 0;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(340) };
                timer.Tick += (_, _) => dots.Text = new string('·', 1 + (++step % 3));
                dots.AttachedToVisualTree += (_, _) => timer.Start();
                dots.DetachedFromVisualTree += (_, _) => timer.Stop();
            }
        }
        else
            cell.Children.Add(DeyttTheme.RawTextBlock(value, 14, valueColor,
                FontWeight.SemiBold, DeyttTheme.JetBrainsMono, wrap: false));
        return cell;
    }

    private static void UpdateRouteMeasurement(StackPanel cell, string label, string value,
        Color valueColor, bool active, bool reducedMotion)
    {
        var replacement = RouteMeasurement(label, value, valueColor, active, reducedMotion);
        cell.Children.Clear();
        while (replacement.Children.Count > 0)
        {
            var child = replacement.Children[0];
            replacement.Children.RemoveAt(0);
            cell.Children.Add(child);
        }
    }

    private string RouteProbeStatus(WindowsRoute route, RouteCountryQuality quality,
        WindowsRouteProbeResult? measured) => measured is null ? string.Empty : measured.Stage switch
        {
            "queued" => Copy("в очереди", "queued"),
            "latency" => Copy("проверяем отклик", "measuring latency"),
            "retry" => Copy("повторяем замер", "retrying measurement"),
            "waiting_speed" => Copy("отклик получен · измеряем скорость", "latency received · measuring speed"),
            "download" => FormatProbeDownloadProgress(measured),
            "error" => measured.Error ?? Copy("не удалось проверить маршрут", "could not check this route"),
            "cancelled" => Copy("замер остановлен", "measurement stopped"),
            "complete" when measured.LatencyMilliseconds is null => measured.Error ?? Copy("нет ответа", "no response"),
            "complete" when quality.BestTag == route.Tag => Copy("лучший результат", "best result"),
            _ => string.Empty,
        };

    private async Task ShowAwgRouteChoicesAsync(WindowsRoute route)
    {
        var choice = await ChooseOptionAsync(route.ProfileName ?? AwgProtocolTitle(route.Protocol),
            Copy("Выберите маршрут или проверьте этот выход отдельно.",
                "Select this route or measure this exit separately."),
            [
                (Copy("Выбрать маршрут", "Select route"),
                    Copy("Использовать для подключения", "Use for the next connection"), "select"),
                (Copy("Подключить и проверить", "Connect and measure"),
                    Copy("Временная проверка без смены выбранного маршрута",
                        "Temporary measurement without changing your selected route"), "measure"),
            ]);
        if (choice == "select")
            SelectRoute(route.Id);
        else if (choice == "measure")
        {
            if (_routeProbeInProgress || !CanRunRouteDiagnostics())
            {
                ShowInfoDialog(Copy("Проверка недоступна", "Measurement unavailable"),
                    IsRouteProbeTransitioning(_vpnSnapshot.State)
                        ? Copy("Дождитесь завершения смены состояния VPN.",
                            "Wait for the VPN state transition to finish.")
                        : Copy("Дождитесь окончания текущей проверки или отключите VPN.",
                            "Wait for the current measurement to finish or disconnect the VPN."));
                return;
            }
            if (IsVpnDisplayConnected() && route.Tag == (_vpnSnapshot.ActiveRouteTag ?? _vpnSnapshot.RouteTag))
                RefreshHomeConnectionMeasurement(forceRefresh: true);
            else
                await ProbeRoutesAsync([route.Tag]);
        }
    }

    private Control QuickOption(WindowsRoute route, string glyph, string title, string subtitle)
    {
        var selected = _selectedRoute == route.Id;
        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("48,*,Auto"),
            MinHeight = 72,
            ColumnSpacing = 12,
        };
        Control icon;
        if (route.Protocol == "LTE")
        {
            icon = RouteFlagVisual.Create("EU", 48, 30);
        }
        else if (route.CountryCode == "RU-DE")
        {
            icon = new NavigationIcon(NavigationIconKind.Routes, selected: true);
        }
        else
        {
            var glyphIcon = DeyttTheme.RawTextBlock(glyph, 23, DeyttTheme.Sky,
                FontWeight.SemiBold, wrap: false);
            glyphIcon.Width = 34;
            glyphIcon.Height = 34;
            glyphIcon.TextAlignment = TextAlignment.Center;
            glyphIcon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            icon = glyphIcon;
        }
        icon.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        icon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        var iconCell = new Border
        {
            Width = 40,
            Height = 40,
            Background = DeyttTheme.Brush(DeyttTheme.SkySurface),
            CornerRadius = new CornerRadius(12),
            Child = icon,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        body.Children.Add(iconCell);
        var labels = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var titleText = DeyttTheme.TextBlock(title, 16, DeyttTheme.Text, FontWeight.SemiBold, wrap: false);
        titleText.TextTrimming = TextTrimming.CharacterEllipsis;
        labels.Children.Add(titleText);
        var subtitleText = DeyttTheme.TextBlock(subtitle, 13, DeyttTheme.Muted, wrap: false);
        subtitleText.TextTrimming = TextTrimming.CharacterEllipsis;
        labels.Children.Add(subtitleText);
        Grid.SetColumn(labels, 1);
        body.Children.Add(labels);
        var action = DeyttTheme.TextBlock(selected ? Copy("ВЫБРАН", "SELECTED") : Copy("выбрать", "select"),
            13, selected ? DeyttTheme.Mint : DeyttTheme.Muted,
            FontWeight.SemiBold, wrap: false);
        action.Width = 72;
        action.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(action, 2);
        body.Children.Add(action);
        var button = DeyttTheme.Action(body, () => SelectRoute(route.Id));
        button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        button.Padding = new Thickness(12, 8);
        return button;
    }

    private string FormatProbeDownloadProgress(WindowsRouteProbeResult probe)
    {
        var received = probe.BytesReceived ?? 0;
        var total = probe.TotalBytes ?? 0;
        var progress = total > 0
            ? $"{FormatBytes(received)}/{FormatBytes(total)}"
            : FormatBytes(received);
        return Copy($"Скорость · получено {progress}", $"Speed · received {progress}");
    }

}
