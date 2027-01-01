using System.Text.Json;
using DeyttConnect.Windows.Services;
using Xunit;

namespace DeyttConnect.Windows.Tests;

public sealed class WindowsPreferencesLegacyLayoutTests
{
    [Theory]
    [InlineData("material")]
    [InlineData("classic")]
    public void SavedHorizonLayoutIsIgnoredWithoutChangingInterfaceStyle(string interfaceStyle)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var legacyJson = JsonSerializer.Serialize(new
        {
            InterfaceStyle = interfaceStyle,
            HomeLayout = "horizon",
        }, options);

        var preferences = JsonSerializer.Deserialize<WindowsPreferences>(legacyJson, options);
        Assert.NotNull(preferences);
        Assert.Equal(interfaceStyle, preferences.InterfaceStyle);
        Assert.DoesNotContain("homeLayout", JsonSerializer.Serialize(preferences, options));
    }
}
