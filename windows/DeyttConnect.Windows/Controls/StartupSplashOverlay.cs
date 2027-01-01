using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using DeyttConnect.Windows.UI;

namespace DeyttConnect.Windows.Controls;

/// <summary>
/// Native Avalonia startup splash: exact Android vector terminal animation for Classic
/// and a refined 3-tile Material Design 3 emblem animation for Material.
/// </summary>
public sealed class StartupSplashOverlay : Control
{
    public const long SplashAlignEndMs = 1100L;
    public const long SplashExitHoldMs = 220L;
    public const long SplashExitStartMs = SplashAlignEndMs + SplashExitHoldMs; // 1320ms
    public const long SplashExitDurationMs = 340L;
    public const long TotalDurationMs = SplashExitStartMs + SplashExitDurationMs; // 1660ms
    internal const long CursorBlinkStartMs = 680L;
    internal const long CursorBlinkPeriodMs = 650L;

    internal static readonly char[] Characters = ['.', '/', 'c'];
    internal static readonly long[] RevealTimes = [140L, 320L, 500L];
    internal static readonly long[] MaterialTileStartTimes = [60L, 170L, 280L];

    private const double ClassicViewportSize = 288.0;
    private const double ClassicSmallOuterScale = 0.8275862068965517;
    private const double ClassicPivotY = 172.02559716796875;

    private const string DotPathData =
        "M8.699950439453126 166.82879150390625Q6.843971679687501 166.82879150390625 5.318590087890625 165.94720141601562Q3.79320849609375 165.065611328125 2.9116184082031253 163.54022973632811Q2.0300283203125002 162.01484814453124 2.0300283203125002 160.1588693847656Q2.0300283203125002 158.26809204101562 2.9116184082031253 156.76010974121093Q3.79320849609375 155.25212744140623 5.318590087890625 154.3705373535156Q6.843971679687501 153.488947265625 8.699950439453126 153.488947265625Q10.590727783203125 153.488947265625 12.098710083007813 154.3705373535156Q13.6066923828125 155.25212744140623 14.488282470703126 156.76010974121093Q15.36987255859375 158.26809204101562 15.36987255859375 160.1588693847656Q15.36987255859375 162.01484814453124 14.488282470703126 163.54022973632811Q13.6066923828125 165.065611328125 12.098710083007813 165.94720141601562Q10.590727783203125 166.82879150390625 8.699950439453126 166.82879150390625Z";

    private const string SlashPathData =
        "M17.0288056640625 121.15959716796874H25.8563037109375L9.616303710937501 167.79159716796875H0.7888056640625001Z";

    private const string LetterPathData =
        "M52.38553344726563 148.02523681640625Q51.73593627929688 153.74402124023436 48.435741943359375 158.0592120361328Q45.13554760742188 162.37440283203125 39.75315893554688 164.77559716796873Q34.37077026367188 167.17679150390623 27.43398583984375 167.17679150390623Q19.84759716796875 167.17679150390623 14.163604248046877 164.33479150390622Q8.479611328125001 161.49279150390623 5.3186148681640635 156.38299291992186Q2.157618408203125 151.2731943359375 2.157618408203125 144.47559716796874Q2.157618408203125 137.678 5.3186148681640635 132.56820141601563Q8.479611328125001 127.45840283203124 14.163604248046877 124.61640283203124Q19.84759716796875 121.77440283203124 27.43398583984375 121.77440283203124Q34.37077026367188 121.77440283203124 39.75315893554688 124.17559716796873Q45.13554760742188 126.57679150390624 48.435741943359375 130.88038159179686Q51.73593627929688 135.1839716796875 52.38553344726563 140.92595751953124H40.28691186523438Q39.71850903320313 138.17672778320312 38.03649133300782 136.22210583496093Q36.3544736328125 134.26748388671874 33.669046020507814 133.21767114257813Q30.983618408203128 132.1678583984375 27.410784423828126 132.1678583984375Q23.350741943359377 132.1678583984375 20.410109375 133.6468760986328Q17.469476806640625 135.12589379882812 15.891858398437499 137.89832495117187Q14.314239990234375 140.67075610351563 14.314239990234375 144.47559716796874Q14.314239990234375 148.28043823242186 15.891858398437499 151.03547009277344Q17.469476806640625 153.790501953125 20.410109375 155.2869189453125Q23.350741943359377 156.7833359375 27.410784423828126 156.7833359375Q30.983618408203128 156.7833359375 33.669046020507814 155.77992248535156Q36.3544736328125 154.77650903320313 38.03649133300782 152.81028637695312Q39.71850903320313 150.8440637207031 40.28691186523438 148.02523681640625Z";

    private const string CursorPathData =
        "M1.5,124.46559716796874H2.0Q3.5,124.46559716796874 3.5,125.96559716796874V167.04559716796874Q3.5,168.54559716796874 2.0,168.54559716796874H1.5Q0,168.54559716796874 0,167.04559716796874V125.96559716796874Q0,124.46559716796874 1.5,124.46559716796874Z";

    private static readonly Lazy<Geometry> DotGeometry = new(() => Geometry.Parse(DotPathData));
    private static readonly Lazy<Geometry> SlashGeometry = new(() => Geometry.Parse(SlashPathData));
    private static readonly Lazy<Geometry> LetterGeometry = new(() => Geometry.Parse(LetterPathData));
    private static readonly Lazy<Geometry> CursorGeometry = new(() => Geometry.Parse(CursorPathData));

    private static readonly float[][] StrikeY =
    [
        [-5f, 4f, 3f],
        [-7f, -2f, -3f],
        [-5f, 3f, 2f],
    ];

    private static readonly float[][] StrikeRotation =
    [
        [0f, -2.5f, -2f],
        [0f, 2.5f, 2f],
        [0f, -2f, -1.5f],
    ];

    private static readonly double[] ClassicPivotX =
    [
        8.700000000000001,
        13.311,
        27.086000000000002,
    ];

    private static readonly double[] MaterialTileWidths = [48.0, 56.0, 72.0];
    private static readonly double[] MaterialSettledCenters = [-72.0, -12.0, 60.0];

    private static readonly (Color Fill, Color Foreground)[] MaterialDarkPalette =
    [
        (Color.Parse("#FFD7EF"), Color.Parse("#663558")),
        (Color.Parse("#CFBCFF"), Color.Parse("#352359")),
        (Color.Parse("#BDEEDD"), Color.Parse("#173E35")),
    ];

    private static readonly (Color Fill, Color Foreground)[] MaterialLightPalette =
    [
        (Color.Parse("#F9D8EC"), Color.Parse("#5C264C")),
        (Color.Parse("#DED0FC"), Color.Parse("#321E63")),
        (Color.Parse("#BDEEDD"), Color.Parse("#114237")),
    ];

    private readonly Stopwatch _stopwatch = new();
    private readonly DispatcherTimer _timer;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _reduceMotion;
    private bool _finished;
    private bool _dismissRequested;
    private long _dismissStartMs;

    public StartupSplashOverlay()
    {
        ZIndex = 5000;
        IsHitTestVisible = true;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _timer.Tick += OnTimerTick;
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_finished) return;

        if (!_stopwatch.IsRunning)
        {
            InvalidateVisual();
            return;
        }

        long elapsed = _stopwatch.ElapsedMilliseconds;
        if (_dismissRequested)
        {
            if (elapsed >= _dismissStartMs + SplashExitDurationMs)
            {
                Finish();
                return;
            }
        }
        else if (elapsed >= 6000L)
        {
            RequestDismiss();
        }

        InvalidateVisual();
    }

    public void RequestDismiss()
    {
        if (_finished || _dismissRequested) return;
        _dismissRequested = true;
        long elapsed = _stopwatch.IsRunning ? _stopwatch.ElapsedMilliseconds : 0L;
        _dismissStartMs = _reduceMotion ? elapsed : Math.Max(elapsed, SplashExitStartMs);
    }

    public Task WaitForCompletionAsync() => _completion.Task;

    public void Start(bool reduceMotion = false)
    {
        _reduceMotion = reduceMotion;
        if (_finished) return;
        if (_timer.IsEnabled) return;
        IsVisible = true;
        IsHitTestVisible = true;
        _stopwatch.Reset();
        _timer.Start();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_timer.IsEnabled && !_finished)
        {
            Start(_reduceMotion);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
        _stopwatch.Stop();
        _completion.TrySetResult();
    }

    public void Finish()
    {
        if (_finished) return;
        _finished = true;
        _timer.Stop();
        _stopwatch.Stop();

        Dispatcher.UIThread.Post(() =>
        {
            IsVisible = false;
            IsHitTestVisible = false;
            _completion.TrySetResult();
        }, DispatcherPriority.Normal);
    }

    private static double EvaluateCubicBezier(double x1, double y1, double x2, double y2, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        double u = t;
        for (int i = 0; i < 5; i++)
        {
            double currentX = 3 * (1 - u) * (1 - u) * u * x1 + 3 * (1 - u) * u * u * x2 + u * u * u;
            double slopeX = 3 * (1 - u) * (1 - u) * x1 + 6 * (1 - u) * u * (x2 - x1) + 3 * u * u * (1 - x2);
            if (Math.Abs(slopeX) < 1e-6) break;
            u -= (currentX - t) / slopeX;
            u = Math.Clamp(u, 0.0, 1.0);
        }
        return 3 * (1 - u) * (1 - u) * u * y1 + 3 * (1 - u) * u * u * y2 + u * u * u;
    }

    private static double StrikeCurve(double t) => EvaluateCubicBezier(0.2, 0.0, 0.0, 1.0, t);
    private static double AlignCurve(double t) => EvaluateCubicBezier(0.16, 1.0, 0.3, 1.0, t);

    internal static double MaterialSpring(double elapsedSeconds)
    {
        if (elapsedSeconds <= 0.0) return 0.0;
        const double zeta = 0.88;
        const double omega = 10.5;
        double omegaD = omega * Math.Sqrt(1.0 - zeta * zeta);
        double decay = Math.Exp(-zeta * omega * elapsedSeconds);
        double value = 1.0 - decay * (Math.Cos(omegaD * elapsedSeconds) +
                                      (zeta / Math.Sqrt(1.0 - zeta * zeta)) * Math.Sin(omegaD * elapsedSeconds));
        return Math.Clamp(value, 0.0, 1.02);
    }

    internal static double GetClassicOuterScale(double width) =>
        width <= 380.0 ? ClassicSmallOuterScale : 1.0;

    internal static double GetClassicTerminalX(long elapsed, bool reduceMotion = false)
    {
        if (reduceMotion || elapsed >= SplashAlignEndMs) return 96.808;
        if (elapsed < 140L) return 140.25;
        if (elapsed < 320L) return 132.13;
        if (elapsed < 500L) return 119.399;
        if (elapsed < 680L) return 92.893;
        double p = AlignCurve((elapsed - 680.0) / 420.0);
        return 92.893 + (96.808 - 92.893) * p;
    }

    internal static double GetClassicSlashX(long elapsed, bool reduceMotion = false)
    {
        if (reduceMotion || elapsed >= SplashAlignEndMs) return 13.63;
        if (elapsed < 680L) return 16.24;
        double p = AlignCurve((elapsed - 680.0) / 420.0);
        return 16.24 + (13.63 - 16.24) * p;
    }

    internal static double GetClassicLetterX(long elapsed, bool reduceMotion = false)
    {
        if (reduceMotion || elapsed >= SplashAlignEndMs) return 36.482;
        if (elapsed < 680L) return 41.702;
        double p = AlignCurve((elapsed - 680.0) / 420.0);
        return 41.702 + (36.482 - 41.702) * p;
    }

    internal static double GetClassicCursorX(long elapsed, bool reduceMotion = false)
    {
        if (reduceMotion || elapsed >= SplashAlignEndMs) return 90.884;
        if (elapsed < 140L) return 4.0;
        if (elapsed < 320L) return 20.24;
        if (elapsed < 500L) return 45.702;
        if (elapsed < 680L) return 98.714;
        double p = AlignCurve((elapsed - 680.0) / 420.0);
        return 98.714 + (90.884 - 98.714) * p;
    }

    internal static double StrikeScaleForSegment(int segment, double fraction)
    {
        double from = segment == 0 ? 1.22 : 0.96;
        double to = segment == 0 ? 0.96 : 1.0;
        return from + (to - from) * fraction;
    }

    internal static double GetCursorAlpha(long elapsed, bool reduceMotion = false)
    {
        if (reduceMotion || elapsed < CursorBlinkStartMs) return 1.0;
        long blinkElapsed = (elapsed - CursorBlinkStartMs) % CursorBlinkPeriodMs;
        return blinkElapsed < CursorBlinkPeriodMs / 2 ? 1.0 : 0.0;
    }

    internal static Color GetBackgroundColor(bool material, Color materialBackground) =>
        material ? materialBackground : Colors.Black;

    internal static (Color Fill, Color Foreground) GetMaterialTilePalette(int index, bool isDark) =>
        isDark ? MaterialDarkPalette[index] : MaterialLightPalette[index];

    internal static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0.0, 1.0) * 255.0), color.R, color.G, color.B);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_finished) return;
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;

        if (!_stopwatch.IsRunning)
        {
            _stopwatch.Start();
        }

        long elapsed = _stopwatch.ElapsedMilliseconds;
        RenderFrame(context, elapsed, DeyttTheme.IsMaterial, DeyttTheme.IsDark, _reduceMotion);
    }

    internal void RenderFrame(
        DrawingContext context,
        long elapsed,
        bool material,
        bool isDark,
        bool reduceMotion,
        double exitAlphaOverride = -1.0)
    {
        double width = Bounds.Width;
        double height = Bounds.Height;
        if (width <= 0 || height <= 0) return;

        double exitAlpha = exitAlphaOverride >= 0.0
            ? Math.Clamp(exitAlphaOverride, 0.0, 1.0)
            : (!_dismissRequested || elapsed < _dismissStartMs)
                ? 1.0
                : Math.Clamp(1.0 - AlignCurve((elapsed - _dismissStartMs) / (double)SplashExitDurationMs), 0.0, 1.0);
        if (exitAlpha <= 0.001) return;

        var materialBackground = isDark ? Color.Parse("#15131D") : Color.Parse("#F4EFFA");
        var background = GetBackgroundColor(material, materialBackground);
        context.FillRectangle(new SolidColorBrush(WithAlpha(background, exitAlpha)), new Rect(0, 0, width, height));

        RenderClassicVector(context, width, height, elapsed, reduceMotion, exitAlpha, material: material, isDark: isDark);
    }

    private static void RenderClassicVector(
        DrawingContext context,
        double width,
        double height,
        long elapsed,
        bool reduceMotion,
        double exitAlpha,
        bool material = false,
        bool isDark = true)
    {
        double outerScale = GetClassicOuterScale(width);
        double offsetX = (width - ClassicViewportSize) / 2.0;
        double offsetY = (height - ClassicViewportSize) / 2.0;
        double terminalX = GetClassicTerminalX(elapsed, reduceMotion);
        double aligned = reduceMotion ? 1.0 : AlignCurve(Math.Clamp((elapsed - 680.0) / 420.0, 0.0, 1.0));

        var primaryColor = material
            ? (isDark ? Color.Parse("#CFBCFF") : Color.Parse("#655096"))
            : Colors.White;
        var letterColor = material
            ? (isDark ? Color.Parse("#F3EDFC") : Color.Parse("#282137"))
            : Colors.White;
        var markBrush = new SolidColorBrush(WithAlpha(primaryColor, exitAlpha));
        var letterBrush = new SolidColorBrush(WithAlpha(letterColor, exitAlpha));
        Geometry[] geometries = [DotGeometry.Value, SlashGeometry.Value, LetterGeometry.Value];
        double[] groupX = [0.0, GetClassicSlashX(elapsed, reduceMotion), GetClassicLetterX(elapsed, reduceMotion)];

        var viewportTransform =
            Matrix.CreateTranslation(-ClassicViewportSize / 2.0, -ClassicViewportSize / 2.0) *
            Matrix.CreateScale(outerScale, outerScale) *
            Matrix.CreateTranslation(ClassicViewportSize / 2.0 + offsetX, ClassicViewportSize / 2.0 + offsetY);

        using (context.PushTransform(viewportTransform))
        using (context.PushTransform(Matrix.CreateTranslation(terminalX, 0.0)))
        {
            for (int i = 0; i < geometries.Length; i++)
            {
                if (!reduceMotion && elapsed < RevealTimes[i]) continue;

                double translateY = 0.0;
                double rotation = 0.0;
                double scale = 1.0;
                if (!reduceMotion)
                {
                    if (elapsed < CursorBlinkStartMs)
                    {
                        double rawStrike = Math.Clamp((elapsed - RevealTimes[i]) / 100.0, 0.0, 1.0);
                        int segment = rawStrike < 0.5 ? 0 : 1;
                        double fraction = StrikeCurve(Math.Clamp(rawStrike * 2.0 - segment, 0.0, 1.0));
                        translateY = StrikeY[i][segment] + (StrikeY[i][segment + 1] - StrikeY[i][segment]) * fraction;
                        rotation = StrikeRotation[i][segment] + (StrikeRotation[i][segment + 1] - StrikeRotation[i][segment]) * fraction;
                        scale = StrikeScaleForSegment(segment, fraction);
                    }
                    else
                    {
                        translateY = StrikeY[i][2] * (1.0 - aligned);
                        rotation = StrikeRotation[i][2] * (1.0 - aligned);
                        scale = 1.0;
                    }
                }

                double pivotX = ClassicPivotX[i];
                var glyphTransform =
                    Matrix.CreateTranslation(-pivotX, -ClassicPivotY) *
                    Matrix.CreateScale(scale, scale) *
                    Matrix.CreateRotation(rotation * Math.PI / 180.0) *
                    Matrix.CreateTranslation(pivotX + groupX[i], ClassicPivotY + translateY);

                using (context.PushTransform(glyphTransform))
                {
                    context.DrawGeometry(i < 2 ? markBrush : letterBrush, null, geometries[i]);
                }
            }

            double cursorAlpha = GetCursorAlpha(elapsed, reduceMotion);
            if (cursorAlpha > 0.001)
            {
                var cursorBrush = new SolidColorBrush(WithAlpha(primaryColor, cursorAlpha * exitAlpha));
                double cursorX = GetClassicCursorX(elapsed, reduceMotion);
                using (context.PushTransform(Matrix.CreateTranslation(cursorX, 0.0)))
                {
                    context.DrawGeometry(cursorBrush, null, CursorGeometry.Value);
                }
            }
        }
    }

    private static void RenderMaterialTiles(
        DrawingContext context,
        double width,
        double height,
        long elapsed,
        bool isDark,
        bool reduceMotion,
        double exitAlpha)
    {
        double unitScale = Math.Clamp(Math.Min(width, height) / 680.0, 0.72, 1.15);
        double exitScale = 1.0 - 0.02 * (1.0 - exitAlpha);
        double centerX = width / 2.0;
        double centerY = height / 2.0;

        var typeface = new Typeface(DeyttTheme.Unbounded, FontStyle.Normal, FontWeight.Bold);

        using (context.PushTransform(
            Matrix.CreateTranslation(-centerX, -centerY) *
            Matrix.CreateScale(exitScale, exitScale) *
            Matrix.CreateTranslation(centerX, centerY)))
        {
            for (int i = 0; i < Characters.Length; i++)
            {
                long startMs = MaterialTileStartTimes[i];
                double enter = reduceMotion ? 1.0 : MaterialSpring((elapsed - startMs) / 1000.0);
                double tileAlpha = reduceMotion ? 1.0 : Math.Clamp((elapsed - startMs) / 140.0, 0.0, 1.0);
                if (tileAlpha <= 0.001 || enter <= 0.001) continue;

                double settle = reduceMotion
                    ? 1.0
                    : AlignCurve(Math.Clamp((elapsed - (660.0 + i * 45.0)) / 380.0, 0.0, 1.0));

                double baseCenter = MaterialSettledCenters[i] * unitScale;
                double offsetX = baseCenter * (1.24 - 0.24 * enter) + (i - 1) * 6.0 * unitScale * (1.0 - settle);
                double offsetY = (1.0 - enter) * (i == 1 ? -32.0 : 32.0) * unitScale;

                double tileScale = 0.68 + 0.32 * enter;
                double tileW = MaterialTileWidths[i] * unitScale * tileScale;
                double tileH = (64.0 + 14.0 * settle) * unitScale * tileScale;
                double radius = (Math.Min(tileW, tileH) / 2.0) * (1.0 - settle) + (18.0 * unitScale) * settle;

                var (fillColor, fgColor) = GetMaterialTilePalette(i, isDark);
                double alpha = tileAlpha * exitAlpha;
                var tileRect = new Rect(
                    centerX + offsetX - tileW / 2.0,
                    centerY + offsetY - tileH / 2.0,
                    tileW,
                    tileH);
                context.DrawRectangle(new SolidColorBrush(WithAlpha(fillColor, alpha)), null, tileRect, radius, radius);

                double fontSize = 48.0 * unitScale * tileScale;
                var glyphText = new FormattedText(
                    Characters[i].ToString(),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    fontSize,
                    new SolidColorBrush(WithAlpha(fgColor, alpha)));
                double glyphYOffset = i == 0 ? 7.0 * unitScale * tileScale : 0.0;
                double glyphX = centerX + offsetX - glyphText.Width / 2.0;
                double glyphY = centerY + offsetY + glyphYOffset - glyphText.Height / 2.0;
                context.DrawText(glyphText, new Point(glyphX, glyphY));
            }
        }
    }
}
