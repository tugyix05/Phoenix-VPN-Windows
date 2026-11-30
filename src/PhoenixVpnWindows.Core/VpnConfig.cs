// Phoenix VPN for Windows — WireGuard identity (.conf) import.
// The user's existing PC .conf (wgcf config) is imported once at first run.
// PrivateKey, Address, DNS stay on the PC only — never sent anywhere.
// The tunnel .conf is regenerated per connect with the probe winner as Endpoint.

using System.Text.Json;

namespace PhoenixVpnWindows.Core;

/// <summary>WireGuard identity imported from the user's .conf.</summary>
public sealed record WgIdentity(
    string PrivateKey,
    string Address,
    string Dns,
    string PeerPublicKey,
    string AllowedIPs,
    int PersistentKeepalive)
{
    public const string DefaultAllowedIPs = "0.0.0.0/0";
    public const int DefaultKeepalive = 25;
}

public static class VpnConfig
{
    /// <summary>Config generator (ptugyi999 account, Lovable project Pguard Fresh Config Bridge): GET returns a fresh WireGuard .conf (new private key each request). Tried second.</summary>
    public const string GeneratorUrl = "https://pguard-fresh-config-bridge.lovable.app/api/pguard-conf";

    /// <summary>Lovable .conf generator (tugyi9776 account, project pguard-conf-proxy): generates a fresh WireGuard .conf itself server-side; reachable without VPN. Tried first.</summary>
    public const string ConfRelayUrl = "https://pguard-conf-proxy.lovable.app/api/pguard-conf";

    /// <summary>Remote .conf link list (conf-links.json in this repo): edit the file to change links — no app build needed. Fetched first when reachable; the hardcoded pair below is the fallback when it is not.</summary>
    public const string ConfLinksUrl = "https://raw.githubusercontent.com/tugyix05/Phoenix-VPN-Windows/main/conf-links.json";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    /// <summary>Fetch a fresh .conf: remote-config URLs first (when conf-links.json loads), then the hardcoded Lovable pair. Returns null on failure.</summary>
    public static async Task<string?> FetchFreshConfAsync(CancellationToken ct = default)
    {
        var urls = new List<string>();
        var configured = await FetchConfLinksAsync(ct).ConfigureAwait(false);
        if (configured is not null)
            urls.AddRange(configured);
        foreach (var fallback in new[] { ConfRelayUrl, GeneratorUrl })
        {
            if (!urls.Contains(fallback, StringComparer.OrdinalIgnoreCase))
                urls.Add(fallback);
        }

        foreach (var url in urls)
        {
            var conf = await TryFetchConfAsync(url, ct).ConfigureAwait(false);
            if (conf is not null)
                return conf;
        }
        return null;
    }

    /// <summary>One conf-links.json fetch: the "conf_urls" array (http/https strings, in try order), or null on any failure. Never throws.</summary>
    private static async Task<IReadOnlyList<string>?> FetchConfLinksAsync(CancellationToken ct)
    {
        try
        {
            var json = await Http.GetStringAsync(ConfLinksUrl, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("conf_urls", out var arr) ||
                arr.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var list = new List<string>();
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    continue;
                var url = item.GetString();
                if (string.IsNullOrWhiteSpace(url))
                    continue;
                url = url.Trim();
                if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                    !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!list.Contains(url, StringComparer.OrdinalIgnoreCase))
                    list.Add(url);
            }
            return list.Count > 0 ? list : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> TryFetchConfAsync(string url, CancellationToken ct)
    {
        try
        {
            var text = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }
    /// <summary>Parse a wgcf / WireGuard .conf file into an identity.</summary>
    public static WgIdentity? ParseConf(string text)
    {
        string? privateKey = null, address = null, dns = null;
        string? peerPublic = null, allowedIPs = null;
        var keepalive = WgIdentity.DefaultKeepalive;
        var section = "";

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq < 0)
                continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();

            if (section.Equals("Interface", StringComparison.OrdinalIgnoreCase))
            {
                if (key.Equals("PrivateKey", StringComparison.OrdinalIgnoreCase)) privateKey = value;
                else if (key.Equals("Address", StringComparison.OrdinalIgnoreCase)) address = value;
                else if (key.Equals("DNS", StringComparison.OrdinalIgnoreCase)) dns = value;
            }
            else if (section.Equals("Peer", StringComparison.OrdinalIgnoreCase))
            {
                if (key.Equals("PublicKey", StringComparison.OrdinalIgnoreCase)) peerPublic = value;
                else if (key.Equals("AllowedIPs", StringComparison.OrdinalIgnoreCase)) allowedIPs = value;
                else if (key.Equals("PersistentKeepalive", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(value, out var k)) keepalive = k;
            }
        }

        if (string.IsNullOrWhiteSpace(privateKey) ||
            string.IsNullOrWhiteSpace(address) ||
            string.IsNullOrWhiteSpace(peerPublic))
        {
            return null;
        }

        return new WgIdentity(
            privateKey.Trim(),
            address.Trim(),
            string.IsNullOrWhiteSpace(dns) ? "1.1.1.1" : dns.Trim(),
            peerPublic.Trim(),
            string.IsNullOrWhiteSpace(allowedIPs) ? WgIdentity.DefaultAllowedIPs : allowedIPs.Trim(),
            keepalive);
    }

    /// <summary>
    /// Generate the tunnel .conf for tunnel.dll: the identity plus the probe
    /// winner as Endpoint, and the winner's local UDP port as ListenPort
    /// (Phoenix v1.77 R2 — the warmed flow is reused).
    /// </summary>
    public static string GenerateTunnelConf(
        WgIdentity identity, Endpoint winner, int listenPort)
    {
        return
            "[Interface]\n" +
            $"PrivateKey = {identity.PrivateKey}\n" +
            $"Address = {identity.Address}\n" +
            $"DNS = {identity.Dns}\n" +
            $"ListenPort = {listenPort}\n" +
            "\n" +
            "[Peer]\n" +
            $"PublicKey = {identity.PeerPublicKey}\n" +
            $"AllowedIPs = {identity.AllowedIPs}\n" +
            $"Endpoint = {winner.Ip}:{winner.Port}\n" +
            $"PersistentKeepalive = {identity.PersistentKeepalive}\n";
    }
}
