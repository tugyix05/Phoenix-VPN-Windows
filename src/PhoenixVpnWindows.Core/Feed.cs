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
    /// cached feed (last-known good), then the bundled trio when all are
    /// unreachable or malformed.
    /// An explicit url overrides the order (single attempt, for tests).
    /// When cachePath is set, a successful live fetch is saved there
    /// (best-effort) so a later Connect can use it when the feed is down.
    /// </summary>
    public static async Task<IReadOnlyList<Endpoint>> FetchEndpointsAsync(
        string? url = null, string? cachePath = null, CancellationToken ct = default)
    {
        if (url is not null)
        {
            var single = await TryFetchAsync(url, ct).ConfigureAwait(false);
            return single?.Endpoints ?? BundledTrio;
        }

        var relay = await TryFetchAsync(RelayUrl, ct).ConfigureAwait(false);
        if (relay is not null)
        {
            WriteCacheBestEffort(cachePath, relay.Value.Json);
            return relay.Value.Endpoints;
        }

        var raw = await TryFetchAsync(FeedUrl, ct).ConfigureAwait(false);
        if (raw is not null)
        {
            WriteCacheBestEffort(cachePath, raw.Value.Json);
            return raw.Value.Endpoints;
        }

        // Live feed unreachable: fall back to the cached feed
        // (last-known good) before the bundled trio.
        var cached = TryReadCache(cachePath);
        if (cached is not null)
            return cached;

        return BundledTrio;
    }

    /// <summary>One feed URL: parsed endpoint list + raw JSON, or null on any failure.</summary>
    private static async Task<(IReadOnlyList<Endpoint> Endpoints, string Json)?> TryFetchAsync(
        string url, CancellationToken ct)
    {
        try
        {
            var json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            var list = ParseEndpoints(json);
            return list is null ? null : (list, json);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Parse a feed JSON document into endpoints (publisher order).
    /// Returns null when the document has no usable "endpoints" array.</summary>
    private static IReadOnlyList<Endpoint>? ParseEndpoints(string json)
    {
        try
        {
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

    /// <summary>Best-effort: save the raw feed JSON to the cache file.
    /// Never throws — a failed cache write must not break the connect.</summary>
    private static void WriteCacheBestEffort(string? cachePath, string json)
    {
        if (cachePath is null)
            return;
        try
        {
            File.WriteAllText(cachePath, json);
        }
        catch { /* cache write is best-effort */ }
    }

    /// <summary>Best-effort: read the cached feed and parse it with the
    /// same parsing as a live fetch. Null when the cache file is missing
    /// or unparsable.</summary>
    private static IReadOnlyList<Endpoint>? TryReadCache(string? cachePath)
    {
        if (cachePath is null)
            return null;
        try
        {
            if (!File.Exists(cachePath))
                return null;
            return ParseEndpoints(File.ReadAllText(cachePath));
        }
        catch
        {
            return null;
        }
    }
}
