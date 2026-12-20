using DeyttConnect.Windows.Views;
using Xunit;

namespace DeyttConnect.Windows.HeadlessTests;

public sealed class MainWindowChromeTests
{
    [Fact]
    public void ApplyWindowCornerPreference_RequestsRoundedCornersForCustomWindows11Chrome()
    {
        var handle = new IntPtr(123);
        (IntPtr Handle, int Attribute, int Preference)? applied = null;

        MainWindow.ApplyWindowCornerPreference(
            handle,
            useSystemWindowChrome: false,
            isWindows11: true,
            (window, attribute, preference) => applied = (window, attribute, preference));

        Assert.True(applied.HasValue);
        Assert.Equal((handle, 33, 2), applied.Value);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ApplyWindowCornerPreference_SkipsSystemChromeAndOlderWindows(bool useSystemWindowChrome, bool isWindows11)
    {
        var applied = false;

        MainWindow.ApplyWindowCornerPreference(
            new IntPtr(123),
            useSystemWindowChrome,
            isWindows11,
            (_, _, _) => applied = true);

        Assert.False(applied);
    }

    [Fact]
    public void ApplyWindowCornerPreference_SkipsMissingWindowHandle()
    {
        var applied = false;

        MainWindow.ApplyWindowCornerPreference(
            IntPtr.Zero,
            useSystemWindowChrome: false,
            isWindows11: true,
            (_, _, _) => applied = true);

        Assert.False(applied);
    }
}
