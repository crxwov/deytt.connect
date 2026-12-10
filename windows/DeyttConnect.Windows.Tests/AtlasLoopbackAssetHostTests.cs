using System.Net;
using DeyttConnect.Windows.Controls;
using Xunit;

namespace DeyttConnect.Windows.Tests;

public sealed class AtlasLoopbackAssetHostTests
{
    [Fact]
    public void UsesTheSharedDesktopVisualProfile()
    {
        using var host = AtlasLoopbackAssetHost.Start(Path.Combine(AppContext.BaseDirectory, "Assets", "route-map"));

        Assert.Equal("?profile=windows", host.AtlasUri.Query);
    }

    [Theory]
    [InlineData("fonts/Unbounded-Bold.ttf", "font/ttf")]
    [InlineData("protocol-marks/amnezia-mark.svg", "image/svg+xml")]
    [InlineData("dayti/dayti.js", "application/javascript")]
    [InlineData("dayti/sprites.png", "image/png")]
    [InlineData("dino/index.html", "text/html")]
    public async Task ServesBundledDesktopAssets(string path, string mediaType)
    {
        using var host = AtlasLoopbackAssetHost.Start(Path.Combine(AppContext.BaseDirectory, "Assets", "route-map"));
        using var client = new HttpClient();

        using var response = await client.GetAsync(new Uri(host.AtlasUri, path));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.NotEmpty(await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task DoesNotServeUnlistedFilesFromAssetDirectories()
    {
        using var host = AtlasLoopbackAssetHost.Start(Path.Combine(AppContext.BaseDirectory, "Assets", "route-map"));
        using var client = new HttpClient();

        using var response = await client.GetAsync(new Uri(host.AtlasUri, "dino/README.md"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
