// Phoenix VPN for Windows — WireGuard identity (.conf) import.
// The user's existing PC .conf (wgcf config) is imported once at first run.
// PrivateKey, Address, DNS stay on the PC only — never sent anywhere.
// The tunnel .conf is regenerated per connect with the probe winner as Endpoint.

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
    /// <summary>Config generator: GET returns a fresh WireGuard .conf (new private key each request).</summary>
    public const string GeneratorUrl = "https://pguard.val.run/";

    /// <summary>Lovable .conf relay (tugyi9776 account, project pguard-conf-proxy): proxies pguard.val.run server-side; reachable without VPN where pguard.val.run is not. Tried first.</summary>
    public const string ConfRelayUrl = "https://pguard-conf-proxy.lovable.app/api/pguard-conf";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    /// <summary>Fetch a fresh .conf: Lovable relay first, then the generator directly. Returns null on failure.</summary>
    public static async Task<string?> FetchFreshConfAsync(CancellationToken ct = default)
    {
        return await TryFetchConfAsync(ConfRelayUrl, ct).ConfigureAwait(false)
            ?? await TryFetchConfAsync(GeneratorUrl, ct).ConfigureAwait(false);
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
