using System.Globalization;
using System.Text.RegularExpressions;

namespace DeyttConnect.Protocol;

public static class RouteRegion
{
    private static readonly Regex NetworkTag = new(@"\Aroute:([A-Z]{2}):(VLESS|TROJAN|HYSTERIA2|TUIC|ANYTLS)\z",
        RegexOptions.CultureInvariant);

    public static bool IsCountryCode(string? code) => code is [>= 'A' and <= 'Z', >= 'A' and <= 'Z'];

    public static bool TryParseTag(string tag, out string country, out string protocol)
    {
        var match = NetworkTag.Match(tag);
        country = match.Groups[1].Value;
        protocol = match.Groups[2].Value;
        return match.Success;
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

    public static string Flag(string code) => IsCountryCode(code)
        ? string.Concat(char.ConvertFromUtf32(0x1F1E6 + code[0] - 'A'), char.ConvertFromUtf32(0x1F1E6 + code[1] - 'A'))
        : "\u25c9";
}
