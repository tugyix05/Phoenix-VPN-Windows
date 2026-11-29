// PGuard — connection controller.
// One tap connects, Phoenix-style: fetch feed → probe all endpoints in
// parallel (first-wins) → start exactly ONE tunnel to the winner.
// No winner in 3 rounds → "No endpoint connected" (Phoenix's exhausted
// message) and stop. No auto-reconnect loop in v1.
//
// Resilience (user 2026-11-28 15:58 — Phoenix VPN's network errors as
// lessons, built in from v1, NOT deferred):
//  - Idle-stall: tunnel up, handshake OK, data flowed, then internet dies
//    (route/NAT-state stuck; Phoenix 2026-11-24). WireGuard's own
//    rx/handshake watchdog is blind to it (ping replies are rx). Fix:
//    HTTP generate_204 health check through the tunnel every 15s;
//    2 consecutive failures with the network up = endpoint dead → failover.
//  - Network flap: line drops briefly and returns → auto-reconnect.
//    Watch NetworkChange.NetworkAvailabilityChanged; on network-available,
//    re-connect if the user still wants the VPN on (DesiredOn).

using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using PhoenixVpnWindows.Core;
using Tunnel;

namespace PhoenixVpnWindows;

public enum VpnStatus
{
    Disconnected,
    Probing,
    Connecting,
    Connected,
    NoEndpoint,
    Error,
}

public sealed class VpnController
{
    public const string TunnelName = "PGuard";

    private readonly string _appDir;
    private readonly string _confPath;
    private CancellationTokenSource? _cts;

    // ---- resilience state ----
    /// <summary>True when the user wants the VPN on (tapped Connect, not Disconnect).</summary>
    public bool DesiredOn { get; private set; }
    private System.Threading.Timer? _healthTimer;
    private int _consecutiveHealthFailures;
    private readonly List<DateTime> _failoverTimes = new();
    private int _resilienceBusy; // 0 = free, 1 = an auto failover/reconnect is running
    private bool _failoverBlocked; // cap hit: stop auto-failover until a manual Connect
    private static readonly HttpClient HealthHttp = new() { Timeout = TimeSpan.FromSeconds(5) };
    private const string HealthUrl = "https://connectivitycheck.gstatic.com/generate_204";
    private const int HealthIntervalSeconds = 15;
    private const int HealthFailuresToFailover = 2;
    private const int MaxFailoversPerWindow = 3;
    private static readonly TimeSpan FailoverWindow = TimeSpan.FromMinutes(5);

    public VpnStatus Status { get; private set; } = VpnStatus.Disconnected;
    public Endpoint? CurrentEndpoint { get; private set; }
    public string StatusMessage { get; private set; } = "Disconnected";
    public WgIdentity? Identity { get; private set; }

    public event Action? Changed;

    public VpnController()
    {
        _appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PGuard");
        Directory.CreateDirectory(_appDir);
        _confPath = Path.Combine(_appDir, "pguard.conf");
        LoadIdentity();
        // Network flap: line drops briefly and returns -> auto-reconnect.
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    // ---- identity (imported .conf, stays on this PC only) ----

    private string IdentityPath => Path.Combine(_appDir, "identity.txt");

    private void LoadIdentity()
    {
        try
        {
            if (File.Exists(IdentityPath))
                Identity = VpnConfig.ParseConf(File.ReadAllText(IdentityPath));
        }
        catch { Identity = null; }
    }

    /// <summary>Import the user's existing PC .conf (wgcf). Returns false when it cannot be parsed.</summary>
    public bool ImportConf(string confText)
    {
        var id = VpnConfig.ParseConf(confText);
        if (id is null)
            return false;
        Identity = id;
        File.WriteAllText(IdentityPath, confText);
        Changed?.Invoke();
        return true;
    }

    public bool HasIdentity => Identity is not null;

    /// <summary>
    /// Current tunnel transfer counters (per session; reset to 0 on each
    /// Connect — the ephemeral tunnel service recreates the driver counters).
    /// Sums all peers' RxBytes/TxBytes from the WireGuard driver.
    /// Null when no tunnel/adapter is available. Never throws.
    /// </summary>
    public (ulong RxBytes, ulong TxBytes)? GetTransferBytes()
    {
        try
        {
            var adapter = Service.GetAdapter(_confPath);
            var cfg = adapter.GetConfiguration();
            ulong rx = 0, tx = 0;
            foreach (var peer in cfg.Peers)
            {
                rx += peer.RxBytes;
                tx += peer.TxBytes;
            }
            return (rx, tx);
        }
        catch
        {
            return null;
        }
    }

    // ---- connect / disconnect ----

    public async Task ConnectAsync()
    {
        // Don't start a second connect while one is already running.
        // (This guard MUST be at the top: the fresh-config fetch below sets
        // Status to Probing, so a guard placed after the fetch would always
        // trip on first run and the connect would never proceed — field test
        // 2026-11-29: stuck on "Getting a fresh config…" until restart.)
        if (Status is VpnStatus.Probing or VpnStatus.Connecting or VpnStatus.Connected)
            return;

        // The user wants the VPN on (manual tap, failover, or network-return
        // auto-reconnect all funnel here). A manual tap also resets the
        // failover cap, so a fresh attempt is never blocked by an old cap.
        DesiredOn = true;
        _failoverBlocked = false;
        _failoverTimes.Clear();
        _consecutiveHealthFailures = 0;
        // No identity yet: auto-fetch a fresh .conf from the generator
        // (pguard.val.run) and store it — one fetch, reused afterwards.
        // Manual import (Import .conf button) always overrides it.
        if (Identity is null)
        {
            SetStatus(VpnStatus.Probing, "Getting a fresh config…");
            var fresh = await VpnConfig.FetchFreshConfAsync().ConfigureAwait(false);
            if (fresh is not null && ImportConf(fresh))
            {
                // Identity stored; continue to connect below.
            }
            else
            {
                SetStatus(VpnStatus.Error, "Could not fetch a config — import your PC .conf first.");
                return;
            }
        }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        try
        {
            SetStatus(VpnStatus.Probing, "Probing endpoints…");
            var endpoints = await Feed.FetchEndpointsAsync(
                cachePath: Path.Combine(_appDir, "endpoints.json"), ct: ct).ConfigureAwait(false);
            var responders = await WgProber.ProbeRespondersWithRetryAsync(
                endpoints, maxRounds: 3, flowsPerEndpoint: 2, ct).ConfigureAwait(false);

            if (responders.Count == 0)
            {
                SetStatus(VpnStatus.NoEndpoint, "No endpoint connected");
                return;
            }

            // Phoenix-like walk: try each responder in response order. A probe
            // answer only proves the endpoint responds to a dummy initiation;
            // the real tunnel handshake can still fail (stuck route, loaded
            // endpoint). Only after EVERY responder fails do we give up.
            foreach (var responder in responders)
            {
                // Stop walking if the user disconnected meanwhile.
                if (!DesiredOn || ct.IsCancellationRequested)
                    return;

                SetStatus(VpnStatus.Connecting, $"Connecting to {responder.Endpoint}…");
                CurrentEndpoint = responder.Endpoint;

                var conf = VpnConfig.GenerateTunnelConf(
                    Identity, responder.Endpoint, responder.LocalPort);
                await File.WriteAllTextAsync(_confPath, conf, ct).ConfigureAwait(false);

                // Start the tunnel service (ephemeral: removed when the UI exits).
                await Task.Run(() => Service.Add(_confPath, ephemeral: true), ct).ConfigureAwait(false);

                // Confirm the handshake landed (up to ~10s).
                var connected = await WaitForHandshakeAsync(ct).ConfigureAwait(false);
                if (connected)
                {
                    SetStatus(VpnStatus.Connected, $"Connected — {responder.Endpoint}");
                    StartHealthMonitor();
                    return;
                }

                // Handshake never landed on this responder: tear the tunnel
                // down and try the next responder. DesiredOn stays true
                // (the user still wants the VPN on).
                await TeardownTunnelAsync().ConfigureAwait(false);
                if (!DesiredOn)
                    return;
                // Teardown cancels the shared token; start a fresh one for
                // the next responder attempt.
                _cts = new CancellationTokenSource();
                ct = _cts.Token;
            }

            SetStatus(VpnStatus.NoEndpoint, "No endpoint connected");
        }
        catch (OperationCanceledException)
        {
            SetStatus(VpnStatus.Disconnected, "Disconnected");
        }
        catch (Exception ex)
        {
            SetStatus(VpnStatus.Error, ex.Message);
        }
    }

    /// <summary>User-initiated disconnect: VPN off, no auto-reconnect.</summary>
    public async Task DisconnectAsync()
    {
        DesiredOn = false;
        StopHealthMonitor();
        await TeardownTunnelAsync().ConfigureAwait(false);
        SetStatus(VpnStatus.Disconnected, "Disconnected");
    }

    /// <summary>Remove the tunnel service without touching DesiredOn (used by
    /// failover and by the connect-failure path).</summary>
    private async Task TeardownTunnelAsync()
    {
        _cts?.Cancel();
        _cts = null;
        CurrentEndpoint = null;
        try
        {
            await Task.Run(() => Service.Remove(_confPath, waitForStop: true)).ConfigureAwait(false);
        }
        catch { /* service already gone */ }
    }

    private async Task<bool> WaitForHandshakeAsync(CancellationToken ct)
    {
        for (var i = 0; i < 20 && !ct.IsCancellationRequested; i++)
        {
            try
            {
                var adapter = Service.GetAdapter(_confPath);
                var cfg = adapter.GetConfiguration();
                foreach (var peer in cfg.Peers)
                {
                    if (peer.LastHandshake != default)
                        return true;
                }
            }
            catch { /* adapter not up yet */ }
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        return false;
    }

    // ---- resilience: idle-stall detection + auto-reconnect ----

    private void StartHealthMonitor()
    {
        StopHealthMonitor();
        _consecutiveHealthFailures = 0;
        _healthTimer = new System.Threading.Timer(
            _ => _ = HealthCheckTickAsync(),
            null,
            TimeSpan.FromSeconds(HealthIntervalSeconds),
            TimeSpan.FromSeconds(HealthIntervalSeconds));
    }

    private void StopHealthMonitor()
    {
        _healthTimer?.Dispose();
        _healthTimer = null;
        _consecutiveHealthFailures = 0;
    }

    /// <summary>Idle-stall probe: HTTP generate_204 through the tunnel.
    /// WireGuard's rx/handshake watchdog is blind to a stuck route (ping
    /// replies are rx), so this is the detector that catches it. 2
    /// consecutive failures with the network up = endpoint dead → failover.
    /// If the network itself is down, it is an outage, not a stall — wait.</summary>
    private async Task HealthCheckTickAsync()
    {
        try
        {
            if (Status != VpnStatus.Connected || _failoverBlocked)
                return;
            if (!NetworkInterface.GetIsNetworkAvailable())
            {
                _consecutiveHealthFailures = 0;
                return;
            }
            var ok = false;
            try
            {
                using var resp = await HealthHttp.GetAsync(HealthUrl).ConfigureAwait(false);
                ok = resp.StatusCode == System.Net.HttpStatusCode.NoContent;
            }
            catch { ok = false; }
            if (ok)
            {
                _consecutiveHealthFailures = 0;
                return;
            }
            _consecutiveHealthFailures++;
            if (_consecutiveHealthFailures >= HealthFailuresToFailover)
            {
                _consecutiveHealthFailures = 0;
                await FailoverAsync().ConfigureAwait(false);
            }
        }
        catch { /* health check never crashes the app */ }
    }

    /// <summary>Network flap: the line dropped and came back. Re-connect
    /// only if the user still wants the VPN on and we are not already
    /// connected or connecting.</summary>
    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!e.IsAvailable || !DesiredOn)
            return;
        if (Status is VpnStatus.Connected or VpnStatus.Probing or VpnStatus.Connecting)
            return;
        _ = ReconnectAsync();
    }

    private async Task ReconnectAsync()
    {
        if (Interlocked.CompareExchange(ref _resilienceBusy, 1, 0) != 0)
            return;
        try
        {
            await ConnectAsync().ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _resilienceBusy, 0);
        }
    }

    /// <summary>Idle-stall failover: switch to another endpoint. Capped at
    /// 3 in 5 minutes — beyond that, stop auto-failover and let the user
    /// tap Connect (which resets the cap).</summary>
    private async Task FailoverAsync()
    {
        if (Interlocked.CompareExchange(ref _resilienceBusy, 1, 0) != 0)
            return;
        try
        {
            if (_failoverBlocked || !DesiredOn)
                return;
            var now = DateTime.UtcNow;
            _failoverTimes.RemoveAll(t => now - t > FailoverWindow);
            if (_failoverTimes.Count >= MaxFailoversPerWindow)
            {
                _failoverBlocked = true;
                StopHealthMonitor();
                SetStatus(VpnStatus.NoEndpoint, "Connection unstable — tap Connect to retry");
                return;
            }
            _failoverTimes.Add(now);
            StopHealthMonitor();
            SetStatus(VpnStatus.Probing, "Connection stalled — switching endpoint…");
            await TeardownTunnelAsync().ConfigureAwait(false);
            SetStatus(VpnStatus.Disconnected, "Disconnected");
            await ConnectAsync().ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _resilienceBusy, 0);
        }
    }

    private void SetStatus(VpnStatus status, string message)
    {
        Status = status;
        StatusMessage = message;
        Changed?.Invoke();
    }
}
