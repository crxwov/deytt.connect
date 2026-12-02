namespace DeyttConnect.Protocol;

public sealed record LocalResourceResult(string Name, bool Available, long? Milliseconds, string? Error, int? HttpStatus = null, string? Http = null, string? Tls12 = null, string? Tls13 = null);
public sealed record LocalStrategyResult(string Strategy, string State, IReadOnlyList<LocalResourceResult> Resources)
{
    public int Successes => Resources.Count(resource => resource.Available);
    public int HttpResponses => Resources.Count(resource => resource.HttpStatus.HasValue);
    public int PrimarySuccesses => Resources.Count(resource => resource.Available && resource.Name is "youtube" or "discord");
    public int ServiceSuccesses => Resources.Count(resource => resource.Available &&
        (resource.Name.StartsWith("youtube", StringComparison.Ordinal) || resource.Name.StartsWith("discord", StringComparison.Ordinal)));
    public long ResponseTime => (long)Math.Round(Resources.Where(resource => resource.Available)
        .Select(resource => resource.Milliseconds ?? 0).DefaultIfEmpty().Average());
}

public static class LocalBypass
{
    public const string RouteId = "local:zapret";
    public const string DefaultStrategy = "ALT11";
    // Flowseal resource categories, measured with structured HTTPS results only.
    public static readonly (string Name, string Url)[] Resources =
    [
        ("youtube", "https://www.youtube.com/"),
        ("youtube video redirect", "https://redirector.googlevideo.com/"),
        ("discord", "https://discord.com/"),
        ("discord gateway", "https://gateway.discord.gg/"),
        ("discord cdn", "https://cdn.discordapp.com/"),
        ("discord updates", "https://updates.discord.com/"),
        ("youtube short", "https://youtu.be/"),
        ("youtube image", "https://i.ytimg.com/"),
        ("google", "https://www.google.com/"),
        ("gstatic", "https://www.gstatic.com/"),
        ("cloudflare", "https://www.cloudflare.com/"),
        ("cloudflare cdn", "https://cdnjs.cloudflare.com/"),
        ("cloudflare dns 1", "ping:1.1.1.1"),
        ("cloudflare dns 2", "ping:1.0.0.1"),
        ("google dns 1", "ping:8.8.8.8"),
        ("google dns 2", "ping:8.8.4.4"),
    ];

    public static string? Recommend(IEnumerable<LocalStrategyResult> results, string current) => results
        .Where(result => result.State == "complete" && result.PrimarySuccesses > 0)
        .OrderByDescending(result => result.PrimarySuccesses).ThenByDescending(result => result.ServiceSuccesses)
        .ThenByDescending(result => result.Successes).ThenBy(result => result.ResponseTime)
        .ThenByDescending(result => result.Strategy == current).Select(result => result.Strategy).FirstOrDefault();
}
