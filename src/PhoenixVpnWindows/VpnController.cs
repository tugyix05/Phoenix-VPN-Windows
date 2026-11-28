// Phoenix VPN for Windows — connection controller.
// One tap connects, Phoenix-style: fetch feed → probe all endpoints in
// parallel (first-wins) → start exactly ONE tunnel to the winner.
// No winner in 3 rounds → "No endpoint connected" (Phoenix's exhausted
// message) and stop. No auto-reconnect loop in v1.

using System.IO;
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
    public const string TunnelName = "Phoenix";

    private readonly string _appDir;
    private readonly string _confPath;
    private CancellationTokenSource? _cts;

    public VpnStatus Status { get; private set; } = VpnStatus.Disconnected;
    public Endpoint? CurrentEndpoint { get; private set; }
    public string StatusMessage { get; private set; } = "Disconnected";
    public WgIdentity? Identity { get; private set; }

    public event Action? Changed;

    public VpnController()
    {
        _appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PhoenixVpnWindows");
        Directory.CreateDirectory(_appDir);
        _confPath = Path.Combine(_appDir, "phoenix.conf");
        LoadIdentity();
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

    // ---- connect / disconnect ----

    public async Task ConnectAsync()
    {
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
        if (Status is VpnStatus.Probing or VpnStatus.Connecting or VpnStatus.Connected)
            return;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        try
        {
            SetStatus(VpnStatus.Probing, "Probing endpoints…");
            var endpoints = await Feed.FetchEndpointsAsync(ct: ct).ConfigureAwait(false);
            var winner = await WgProber.ProbeWithRetryAsync(
                endpoints, maxRounds: 3, flowsPerEndpoint: 2, ct).ConfigureAwait(false);

            if (winner is null)
            {
                SetStatus(VpnStatus.NoEndpoint, "No endpoint connected");
                return;
            }

            SetStatus(VpnStatus.Connecting, $"Connecting to {winner.Value.Endpoint}…");
            CurrentEndpoint = winner.Value.Endpoint;

            var conf = VpnConfig.GenerateTunnelConf(
                Identity, winner.Value.Endpoint, winner.Value.LocalPort);
            await File.WriteAllTextAsync(_confPath, conf, ct).ConfigureAwait(false);

            // Start the tunnel service (ephemeral: removed when the UI exits).
            await Task.Run(() => Service.Add(_confPath, ephemeral: true), ct).ConfigureAwait(false);

            // Confirm the handshake landed (up to ~10s).
            var connected = await WaitForHandshakeAsync(ct).ConfigureAwait(false);
            if (connected)
            {
                SetStatus(VpnStatus.Connected, $"Connected — {winner.Value.Endpoint}");
            }
            else
            {
                await DisconnectAsync().ConfigureAwait(false);
                SetStatus(VpnStatus.NoEndpoint, "No endpoint connected");
            }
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

    public async Task DisconnectAsync()
    {
        _cts?.Cancel();
        _cts = null;
        CurrentEndpoint = null;
        try
        {
            await Task.Run(() => Service.Remove(_confPath, waitForStop: true)).ConfigureAwait(false);
        }
        catch { /* service already gone */ }
        SetStatus(VpnStatus.Disconnected, "Disconnected");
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

    private void SetStatus(VpnStatus status, string message)
    {
        Status = status;
        StatusMessage = message;
        Changed?.Invoke();
    }
}
