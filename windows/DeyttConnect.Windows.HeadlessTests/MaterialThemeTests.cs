using DeyttConnect.Windows.UI;
using DeyttConnect.Windows.Services;
using Xunit;

namespace DeyttConnect.Windows.HeadlessTests;

public sealed class MaterialThemeTests
{
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void MaterialPaletteTracksBrightnessAndRestoresClassic()
    {
        var material = DeyttTheme.IsMaterial;
        var dark = DeyttTheme.IsDark;
        try
        {
            Assert.Equal("material", new WindowsPreferences().InterfaceStyle);
            DeyttTheme.IsMaterial = true;
            DeyttTheme.SetDark(false);
            Assert.Equal("#fff4effa", DeyttTheme.Background.ToString().ToLowerInvariant());
            DeyttTheme.SetDark(true);
            Assert.Equal("#ffcfbcff", DeyttTheme.Blue.ToString().ToLowerInvariant());
            foreach (var darkMode in new[] { true, false })
            {
                DeyttTheme.SetDark(darkMode);
                var label = DeyttTheme.TextBlock("Continue");
                var action = DeyttTheme.DialogPrimaryButton(label, () => { });
                Assert.Equal(DeyttTheme.Blue, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(action.Background).Color);
                Assert.Equal(DeyttTheme.OnPrimary, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(label.Foreground).Color);
            }
            DeyttTheme.SetDark(true);
            DeyttTheme.IsMaterial = false;
            DeyttTheme.SetDark(true);
            Assert.Equal("#ff050505", DeyttTheme.Background.ToString().ToLowerInvariant());
        }
        finally
        {
            DeyttTheme.IsMaterial = material;
            DeyttTheme.SetDark(dark);
        }
    }
}
