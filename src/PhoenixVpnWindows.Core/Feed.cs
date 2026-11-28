// Phoenix VPN for Windows — scanner feed fetcher.
// Same live feed Phoenix VPN (Android) pulls:
//   https://raw.githubusercontent.com/tugyix05/Warp-IP-Scanner/main/endpoints.json
// Fallback when unreachable: the bundled trio (DEFAULT-3 rule) — never ship
// with zero endpoints.

using System.Text.Json;

namespace PhoenixVpnWindows.Core;

public static class Feed
{
    public const string FeedUrl =
        "https://raw.githubusercontent.com/tugyix05/Warp-IP-Scanner/main/endpoints.json";

    /// <summary>Bundled trio (DEFAULT-3): fixed fallback when the feed is unreachable.</summary>
    public static readonly IReadOnlyList<Endpoint> BundledTrio = new[]
    {
        new Endpoint("162.159.192.28", 500),
        new Endpoint("162.159.192.26", 500),
        new Endpoint("162.159.192.18", 500),
    };

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    /// <summary>
    /// Fetch the live feed and return its endpoints (publisher order).
    /// Returns the bundled trio when the feed is unreachable or malformed.
    /// </summary>
    public static async Task<IReadOnlyList<Endpoint>> FetchEndpointsAsync(
        string? url = null, CancellationToken ct = default)
    {
        try
        {
            var json = await Http.GetStringAsync(url ?? FeedUrl, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("endpoints", out var arr) ||
                arr.ValueKind != JsonValueKind.Array)
            {
                return BundledTrio;
            }

            var list = new List<Endpoint>();
            foreach (var item in arr.EnumerateArray())
            {
                if (!item.TryGetProperty("ip", out var ipEl) ||
                    ipEl.ValueKind != JsonValueKind.String)
                    continue;
                var ip = ipEl.GetString();
                if (string.IsNullOrWhiteSpace(ip))
                    continue;
                var port = 500;
                if (item.TryGetProperty("port", out var portEl) &&
                    portEl.ValueKind == JsonValueKind.Number)
                {
                    port = portEl.GetInt32();
                }
                list.Add(new Endpoint(ip, port));
            }

            return list.Count > 0 ? list : BundledTrio;
        }
        catch
        {
            return BundledTrio;
        }
    }
}
