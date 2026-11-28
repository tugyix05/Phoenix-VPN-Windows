// PGuard — scanner feed fetcher.
// Same live feed Phoenix VPN (Android) pulls, same relay-first order:
//   1. Lovable relay https://ipmh.lovable.app/api/test-relay
//   2. GitHub raw https://raw.githubusercontent.com/tugyix05/Warp-IP-Scanner/main/endpoints.json
//   3. Bundled trio (DEFAULT-3 rule) — never ship with zero endpoints.
//
// Relay-first (Phoenix spec 2026-10-28, user go-word for PGuard 2026-11-28
// "Phoenix လို လုပ်မယ်"): the Lovable relay is tried before GitHub raw,
// because the relay is reachable on networks where GitHub is not (home
// WiFi) and works with no VPN. Raw stays as the fallback for when the
// relay itself is down. The relay serves the same file byte-identical
// (verified 2026-10-28 for Phoenix; re-verified live 2026-11-28 for
// PGuard — relay and raw both HTTP 200, 2254 B, byte-identical).

using System.Text.Json;

namespace PhoenixVpnWindows.Core;

public static class Feed
{
    /// <summary>Lovable feed relay (Phoenix relay-first, proven live, no-VPN everywhere).</summary>
    public const string RelayUrl = "https://ipmh.lovable.app/api/test-relay";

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
    /// Relay-first (like Phoenix): Lovable relay, then GitHub raw, then the
    /// bundled trio when both are unreachable or malformed.
    /// An explicit url overrides the order (single attempt, for tests).
    /// </summary>
    public static async Task<IReadOnlyList<Endpoint>> FetchEndpointsAsync(
        string? url = null, CancellationToken ct = default)
    {
        if (url is not null)
        {
            return await TryFetchAsync(url, ct).ConfigureAwait(false)
                ?? BundledTrio;
        }

        return await TryFetchAsync(RelayUrl, ct).ConfigureAwait(false)
            ?? await TryFetchAsync(FeedUrl, ct).ConfigureAwait(false)
            ?? BundledTrio;
    }

    /// <summary>One feed URL: parsed endpoint list, or null on any failure.</summary>
    private static async Task<IReadOnlyList<Endpoint>?> TryFetchAsync(
        string url, CancellationToken ct)
    {
        try
        {
            var json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("endpoints", out var arr) ||
                arr.ValueKind != JsonValueKind.Array)
            {
                return null;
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

            return list.Count > 0 ? list : null;
        }
        catch
        {
            return null;
        }
    }
}
