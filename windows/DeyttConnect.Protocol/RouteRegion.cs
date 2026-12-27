using System.Globalization;

namespace DeyttConnect.Protocol;

public static class RouteRegion
{
    public static bool IsCountryCode(string? code) => NativeCore.IsCountryCode(code);

    public static bool TryParseTag(string tag, out string country, out string protocol)
    {
        var parsed = NativeCore.ParseTag(tag);
        if (parsed is null)
        {
            country = "";
            protocol = "";
            return false;
        }
        country = parsed.Country;
        protocol = parsed.Protocol;
        return true;
    }

    public static string Name(string code, bool english = false)
    {
        try
        {
            var region = new RegionInfo(code);
            return english ? region.EnglishName : region.DisplayName;
        }
        catch (ArgumentException)
        {
            return code;
        }
    }

    public static string Flag(string code) => NativeCore.Flag(code);
}
