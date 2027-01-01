using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DeyttConnect.Windows.Controls;
using Xunit;

namespace DeyttConnect.Windows.HeadlessTests;

public sealed class StartupSplashOverlayTests
{
    [Fact]
    public void ClassicSplashMatchesAndroidVectorTimingsAndPositions()
    {
        Assert.Equal(new[] { '.', '/', 'c' }, StartupSplashOverlay.Characters);
        Assert.Equal(new[] { 140L, 320L, 500L }, StartupSplashOverlay.RevealTimes);
        Assert.Equal(0.8275862068965517, StartupSplashOverlay.GetClassicOuterScale(380), 10);
        Assert.Equal(1.0, StartupSplashOverlay.GetClassicOuterScale(381), 10);

        Assert.Equal(140.25, StartupSplashOverlay.GetClassicTerminalX(0), 6);
        Assert.Equal(132.13, StartupSplashOverlay.GetClassicTerminalX(140), 6);
        Assert.Equal(119.399, StartupSplashOverlay.GetClassicTerminalX(320), 6);
        Assert.Equal(92.893, StartupSplashOverlay.GetClassicTerminalX(500), 6);
        Assert.Equal(92.893, StartupSplashOverlay.GetClassicTerminalX(680), 6);
        Assert.Equal(96.808, StartupSplashOverlay.GetClassicTerminalX(1100), 6);
        Assert.Equal(96.808, StartupSplashOverlay.GetClassicTerminalX(0, reduceMotion: true), 6);

        Assert.Equal(16.24, StartupSplashOverlay.GetClassicSlashX(500), 6);
        Assert.Equal(13.63, StartupSplashOverlay.GetClassicSlashX(1100), 6);
        Assert.Equal(13.63, StartupSplashOverlay.GetClassicSlashX(0, reduceMotion: true), 6);

        Assert.Equal(41.702, StartupSplashOverlay.GetClassicLetterX(500), 6);
        Assert.Equal(36.482, StartupSplashOverlay.GetClassicLetterX(1100), 6);
        Assert.Equal(36.482, StartupSplashOverlay.GetClassicLetterX(0, reduceMotion: true), 6);

        Assert.Equal(4.0, StartupSplashOverlay.GetClassicCursorX(0), 6);
        Assert.Equal(20.24, StartupSplashOverlay.GetClassicCursorX(140), 6);
        Assert.Equal(45.702, StartupSplashOverlay.GetClassicCursorX(320), 6);
        Assert.Equal(98.714, StartupSplashOverlay.GetClassicCursorX(500), 6);
        Assert.Equal(90.884, StartupSplashOverlay.GetClassicCursorX(1100), 6);
        Assert.Equal(90.884, StartupSplashOverlay.GetClassicCursorX(0, reduceMotion: true), 6);

        Assert.Equal(1.22, StartupSplashOverlay.StrikeScaleForSegment(0, 0.0), 6);
        Assert.Equal(0.96, StartupSplashOverlay.StrikeScaleForSegment(0, 1.0), 6);
        Assert.Equal(1.0, StartupSplashOverlay.StrikeScaleForSegment(1, 1.0), 6);
    }

    [Fact]
    public void ClassicCursorBlinksWithAndroid650msCycleAndTiming()
    {
        Assert.Equal(1.0, StartupSplashOverlay.GetCursorAlpha(679));
        Assert.Equal(1.0, StartupSplashOverlay.GetCursorAlpha(680));
        Assert.Equal(1.0, StartupSplashOverlay.GetCursorAlpha(1004));
        Assert.Equal(0.0, StartupSplashOverlay.GetCursorAlpha(1005));
        Assert.Equal(0.0, StartupSplashOverlay.GetCursorAlpha(1329));
        Assert.Equal(1.0, StartupSplashOverlay.GetCursorAlpha(1330));
        Assert.Equal(1.0, StartupSplashOverlay.GetCursorAlpha(1005, reduceMotion: true));

        Assert.Equal(1100L, StartupSplashOverlay.SplashAlignEndMs);
        Assert.Equal(220L, StartupSplashOverlay.SplashExitHoldMs);
        Assert.Equal(1320L, StartupSplashOverlay.SplashExitStartMs);
        Assert.Equal(340L, StartupSplashOverlay.SplashExitDurationMs);
        Assert.Equal(1660L, StartupSplashOverlay.TotalDurationMs);
    }

    [Fact]
    public void MaterialSplashUsesRefinedTilesAndSmoothCriticallyDampedSpring()
    {
        var darkDot = StartupSplashOverlay.GetMaterialTilePalette(0, isDark: true);
        var darkSlash = StartupSplashOverlay.GetMaterialTilePalette(1, isDark: true);
        var darkC = StartupSplashOverlay.GetMaterialTilePalette(2, isDark: true);
        Assert.Equal(Color.Parse("#FFD7EF"), darkDot.Fill);
        Assert.Equal(Color.Parse("#663558"), darkDot.Foreground);
        Assert.Equal(Color.Parse("#CFBCFF"), darkSlash.Fill);
        Assert.Equal(Color.Parse("#352359"), darkSlash.Foreground);
        Assert.Equal(Color.Parse("#BDEEDD"), darkC.Fill);
        Assert.Equal(Color.Parse("#173E35"), darkC.Foreground);

        var lightDot = StartupSplashOverlay.GetMaterialTilePalette(0, isDark: false);
        var lightSlash = StartupSplashOverlay.GetMaterialTilePalette(1, isDark: false);
        var lightC = StartupSplashOverlay.GetMaterialTilePalette(2, isDark: false);
        Assert.Equal(Color.Parse("#F9D8EC"), lightDot.Fill);
        Assert.Equal(Color.Parse("#5C264C"), lightDot.Foreground);
        Assert.Equal(Color.Parse("#DED0FC"), lightSlash.Fill);
        Assert.Equal(Color.Parse("#321E63"), lightSlash.Foreground);
        Assert.Equal(Color.Parse("#BDEEDD"), lightC.Fill);
        Assert.Equal(Color.Parse("#114237"), lightC.Foreground);

        Assert.Equal(0.0, StartupSplashOverlay.MaterialSpring(0.0), 6);
        for (int ms = 10; ms <= 1000; ms += 10)
        {
            double value = StartupSplashOverlay.MaterialSpring(ms / 1000.0);
            Assert.InRange(value, 0.0, 1.02);
        }
        Assert.InRange(StartupSplashOverlay.MaterialSpring(1.0), 0.995, 1.005);

        Assert.Equal(Colors.Black, StartupSplashOverlay.GetBackgroundColor(false, Color.Parse("#15131D")));
        Assert.Equal(Color.Parse("#15131D"), StartupSplashOverlay.GetBackgroundColor(true, Color.Parse("#15131D")));
    }

    [AvaloniaFact]
    public void SplashRendersClassicAndMaterialFramesWithoutErrors()
    {
        var captureDir = Environment.GetEnvironmentVariable("DEYTT_SPLASH_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(captureDir))
            Directory.CreateDirectory(captureDir);

        var frames = new (string Name, long Elapsed, bool Material, bool IsDark, bool ReduceMotion)[]
        {
            ("classic-350.png", 350, false, true, false),
            ("classic-1200.png", 1200, false, true, false),
            ("classic-reduced.png", 0, false, true, true),
            ("md3-dark-350.png", 350, true, true, false),
            ("md3-dark-1200.png", 1200, true, true, false),
            ("md3-light-1200.png", 1200, true, false, false),
            ("md3-dark-reduced.png", 0, true, true, true),
        };

        var size = new PixelSize(960, 540);
        var overlay = new StartupSplashOverlay();
        overlay.Measure(new Size(size.Width, size.Height));
        overlay.Arrange(new Rect(0, 0, size.Width, size.Height));

        foreach (var frame in frames)
        {
            using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
            using (var ctx = bitmap.CreateDrawingContext())
            {
                overlay.RenderFrame(ctx, frame.Elapsed, frame.Material, frame.IsDark, frame.ReduceMotion, exitAlphaOverride: 1.0);
            }

            if (!string.IsNullOrWhiteSpace(captureDir))
            {
                bitmap.Save(Path.Combine(captureDir, frame.Name));
            }
        }
    }

    [AvaloniaFact]
    public void SplashClockStartsOnFirstRenderSoEarlyDismissDoesNotSkipAnimation()
    {
        var overlay = new StartupSplashOverlay();
        overlay.Start(reduceMotion: false);
        overlay.RequestDismiss();

        var stopwatch = (System.Diagnostics.Stopwatch)typeof(StartupSplashOverlay)
            .GetField("_stopwatch", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(overlay)!;
        var dismissStartMs = (long)typeof(StartupSplashOverlay)
            .GetField("_dismissStartMs", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(overlay)!;

        Assert.False(stopwatch.IsRunning);
        Assert.Equal(StartupSplashOverlay.SplashExitStartMs, dismissStartMs);

        var size = new PixelSize(640, 360);
        overlay.Measure(new Size(size.Width, size.Height));
        overlay.Arrange(new Rect(0, 0, size.Width, size.Height));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var ctx = bitmap.CreateDrawingContext())
        {
            overlay.Render(ctx);
        }

        Assert.True(stopwatch.IsRunning);
        Assert.True(overlay.IsVisible);
        overlay.Finish();
    }
}
