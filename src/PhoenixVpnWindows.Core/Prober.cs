// Phoenix VPN for Windows — WireGuard handshake prober.
// Port of Phoenix Android WgProber.kt buildInitiation() (Noise_IKpsk2).
// Proves an endpoint is reachable on THIS network path by sending a real
// 148-byte handshake initiation and watching for a 92-byte type-2 response.
// The static key is a FIXED dummy (32 zero bytes) — field-proven on MPT.
// The real account private key is NEVER used in probing.

using System.Net;
using System.Net.Sockets;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace PhoenixVpnWindows.Core;

public sealed record Endpoint(string Ip, int Port)
{
    public override string ToString() => $"{Ip}:{Port}";
}

public static class WgProber
{
    /// <summary>Cloudflare WARP peer public key (public, same for all WARP endpoints).</summary>
    public const string PeerPublicB64 = "bmXOC+F1FxEMF9dyiK2H5/1SUtzH0JuVo51h2wPfgyo=";

    private static readonly byte[] ProtocolName =
        "Noise_IKpsk2_25519_ChaChaPoly_BLAKE2s"u8.ToArray();
    private static readonly byte[] Identifier =
        "WireGuard v1 zx2c4 Jason@zx2c4.com"u8.ToArray();
    private static readonly byte[] Mac1Prefix = "mac1----"u8.ToArray();
    private static readonly byte[] ZeroNonce = new byte[12];

    /// <summary>Fixed dummy static private key — 32 zero bytes, exactly the Scanner engine's key.</summary>
    private static readonly byte[] DummyStaticPrivate = new byte[32];

    public const int InitiationSize = 148;
    public const int ResponseSize = 92;
    public const int MessageResponseType = 2;
    public const int MessageCookieType = 3;

    /// <summary>Build one 148-byte handshake initiation. Returns (packet, senderIndex).</summary>
    public static (byte[] Packet, uint SenderIndex) BuildInitiation()
    {
        var random = new SecureRandom();
        var ePriv = new X25519PrivateKeyParameters(random);
        return BuildInitiation(ePriv, Tai64n(), (uint)Random.Shared.NextInt64(1, uint.MaxValue));
    }

    /// <summary>Build an initiation with FIXED inputs (deterministic — for cross-checking against wireguard-go).</summary>
    public static (byte[] Packet, uint SenderIndex) BuildInitiation(
        X25519PrivateKeyParameters ePriv, byte[] timestamp, uint senderIndex)
    {
        var peerPublic = Convert.FromBase64String(PeerPublicB64);
        var peerKey = new X25519PublicKeyParameters(peerPublic, 0);

        var ePub = ePriv.GeneratePublicKey().GetEncoded();

        // Fixed dummy static key.
        var sPriv = new X25519PrivateKeyParameters(DummyStaticPrivate, 0);
        var sPub = sPriv.GeneratePublicKey().GetEncoded();

        // NOTE: the PSK is mixed ONLY in the response message, never here.
        var chainingKey = Blake2s(ProtocolName);
        var handshakeHash = Blake2s(Concat(Blake2s(Concat(chainingKey, Identifier)), peerPublic));

        // -> e: hash mix AND chaining-key step (KDF1 over the ephemeral pubkey)
        chainingKey = Kdf1(chainingKey, ePub);
        handshakeHash = Blake2s(Concat(handshakeHash, ePub));

        // es
        var dh1 = new byte[32];
        var agreement1 = new X25519Agreement();
        agreement1.Init(ePriv);
        agreement1.CalculateAgreement(peerKey, dh1, 0);
        var (ck1, tempKey1) = Hkdf(chainingKey, dh1);
        chainingKey = ck1;

        // -> s (encrypted static public)
        var encStatic = ChaChaEncrypt(tempKey1, handshakeHash, sPub);
        handshakeHash = Blake2s(Concat(handshakeHash, encStatic));

        // ss — the temp_key from THIS step encrypts the timestamp (no psk step)
        var dh2 = new byte[32];
        var agreement2 = new X25519Agreement();
        agreement2.Init(sPriv);
        agreement2.CalculateAgreement(peerKey, dh2, 0);
        var (_, tempKey2) = Hkdf(chainingKey, dh2);

        // Encrypted timestamp (TAI64N; exact value does not matter for a
        // probe against an unknown peer with no stored replay state).
        var encTimestamp = ChaChaEncrypt(tempKey2, handshakeHash, timestamp);

        var body = new byte[116];
        body[0] = 1;
        BitConverter.GetBytes(senderIndex).CopyTo(body, 4);
        Array.Copy(ePub, 0, body, 8, 32);
        Array.Copy(encStatic, 0, body, 40, 48);
        Array.Copy(encTimestamp, 0, body, 88, 28);

        // mac1 (keyed BLAKE2s-16 over the message; the responder drops the
        // packet without a valid mac1) + mac2 (zeros: no cookie seen).
        var mac1Key = Blake2s(Concat(Mac1Prefix, peerPublic));
        var mac1 = Blake2sKeyed(mac1Key, body, 16);

        var packet = new byte[148];
        Array.Copy(body, 0, packet, 0, 116);
        Array.Copy(mac1, 0, packet, 116, 16);
        // bytes 132..147 (mac2) stay zero.
        return (packet, senderIndex);
    }

    /// <summary>TAI64N timestamp, 12 bytes big-endian (8s seconds + 4s nanoseconds).</summary>
    public static byte[] Tai64n()
    {
        var now = DateTimeOffset.UtcNow;
        var sec = now.ToUnixTimeSeconds();
        var nsec = (int)((now.ToUnixTimeMilliseconds() % 1000L) * 1_000_000L);
        var tai = (1L << 62) + sec + 37L;
        var buf = new byte[12];
        buf[0] = (byte)(tai >> 56); buf[1] = (byte)(tai >> 48);
        buf[2] = (byte)(tai >> 40); buf[3] = (byte)(tai >> 32);
        buf[4] = (byte)(tai >> 24); buf[5] = (byte)(tai >> 16);
        buf[6] = (byte)(tai >> 8);  buf[7] = (byte)tai;
        buf[8] = (byte)(nsec >> 24); buf[9] = (byte)(nsec >> 16);
        buf[10] = (byte)(nsec >> 8); buf[11] = (byte)nsec;
        return buf;
    }

    /// <summary>BLAKE2s, unkeyed, 32-byte output.</summary>
    public static byte[] Blake2s(byte[] data)
    {
        var digest = new Blake2sDigest();
        digest.BlockUpdate(data, 0, data.Length);
        var outp = new byte[32];
        digest.DoFinal(outp, 0);
        return outp;
    }

    /// <summary>BLAKE2s, keyed, outLen-byte output (MAC1 uses 16).</summary>
    public static byte[] Blake2sKeyed(byte[] key, byte[] data, int outLen)
    {
        var digest = new Blake2sDigest(key, outLen, null, null);
        digest.BlockUpdate(data, 0, data.Length);
        var outp = new byte[outLen];
        digest.DoFinal(outp, 0);
        return outp;
    }

    /// <summary>HMAC-BLAKE2s (Noise HKDF primitive).</summary>
    public static byte[] HmacBlake2s(byte[] key, byte[] msg)
    {
        var mac = new Org.BouncyCastle.Crypto.Macs.HMac(new Blake2sDigest());
        mac.Init(new KeyParameter(key));
        mac.BlockUpdate(msg, 0, msg.Length);
        var outp = new byte[32];
        mac.DoFinal(outp, 0);
        return outp;
    }

    /// <summary>Noise HKDF (2 outputs): (new chaining key, temp key).</summary>
    public static (byte[] Ck, byte[] TempKey) Hkdf(byte[] chainingKey, byte[] ikm)
    {
        var temp = HmacBlake2s(chainingKey, ikm);
        var out1 = HmacBlake2s(temp, new byte[] { 0x01 });
        var out2 = HmacBlake2s(temp, Concat(out1, new byte[] { 0x02 }));
        return (out1, out2);
    }

    /// <summary>WireGuard KDF with one output (ephemeral chaining step).</summary>
    public static byte[] Kdf1(byte[] chainingKey, byte[] ikm)
    {
        var temp = HmacBlake2s(chainingKey, ikm);
        return HmacBlake2s(temp, new byte[] { 0x01 });
    }

    /// <summary>ChaCha20-Poly1305 encrypt (12 zero nonce, aad as associated data).</summary>
    public static byte[] ChaChaEncrypt(byte[] key, byte[] aad, byte[] plain)
    {
        var cipher = new ChaCha20Poly1305();
        cipher.Init(true, new AeadParameters(new KeyParameter(key), 128, ZeroNonce, aad));
        var outp = new byte[plain.Length + 16];
        var len = cipher.ProcessBytes(plain, 0, plain.Length, outp, 0);
        len += cipher.DoFinal(outp, len);
        return outp[..len];
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        Array.Copy(a, 0, r, 0, a.Length);
        Array.Copy(b, 0, r, a.Length, b.Length);
        return r;
    }

    // ============================================================
    // Parallel probe: fire all endpoints, first response wins.
    // ============================================================

    /// <summary>
    /// Probe all endpoints in parallel (fresh UDP socket per flow = fresh CGNAT draw).
    /// Returns the first endpoint that answers with a type-2 handshake response,
    /// plus the local UDP port of the winning socket (reuse it as the tunnel's
    /// ListenPort — Phoenix v1.77 R2, the warmed flow is reused).
    /// Returns null when no endpoint answers within the round timeout.
    /// Classification by SHAPE only: 92-byte type-2 = answer. Type-3 cookie =
    /// alive but loaded, noted not counted.
    /// </summary>
    public static async Task<(Endpoint Endpoint, int LocalPort)?> ProbeFirstAsync(
        IReadOnlyList<Endpoint> endpoints,
        int flowsPerEndpoint = 2,
        TimeSpan? roundTimeout = null,
        CancellationToken ct = default)
    {
        var timeout = roundTimeout ?? TimeSpan.FromSeconds(2) + TimeSpan.FromMilliseconds(300);
        var tcs = new TaskCompletionSource<(Endpoint, int)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        var tasks = new List<Task>();
        foreach (var ep in endpoints)
        {
            for (var f = 0; f < flowsPerEndpoint; f++)
            {
                tasks.Add(ProbeOneAsync(ep, tcs, cts.Token));
            }
        }

        try
        {
            // Wait for the first winner, or for all probes to finish / timeout.
            var winner = await tcs.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
            return winner;
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            await cts.CancelAsync().ConfigureAwait(false);
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { /* ignore */ }
        }
    }

    private static async Task ProbeOneAsync(
        Endpoint ep, TaskCompletionSource<(Endpoint, int)?> tcs, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient();
            udp.Connect(ep.Ip, ep.Port);
            var (packet, _) = BuildInitiation();
            await udp.SendAsync(packet, packet.Length).ConfigureAwait(false);
            var localPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            while (!ct.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                var buf = result.Buffer;
                if (buf.Length == ResponseSize &&
                    BitConverter.ToUInt32(buf, 0) == MessageResponseType)
                {
                    tcs.TrySetResult((ep, localPort));
                    return;
                }
                // Type-3 cookie (64 bytes) = alive but loaded: noted, not counted.
            }
        }
        catch (OperationCanceledException) { /* round over */ }
        catch (SocketException) { /* dead flow / unreachable */ }
        catch (ObjectDisposedException) { /* socket closed */ }
    }

    /// <summary>
    /// Probe with re-roll: up to maxRounds rounds, first winner wins.
    /// Returns null when no endpoint answers in any round (exhausted).
    /// </summary>
    public static async Task<(Endpoint Endpoint, int LocalPort)?> ProbeWithRetryAsync(
        IReadOnlyList<Endpoint> endpoints,
        int maxRounds = 3,
        int flowsPerEndpoint = 2,
        CancellationToken ct = default)
    {
        for (var round = 0; round < maxRounds; round++)
        {
            var winner = await ProbeFirstAsync(endpoints, flowsPerEndpoint, null, ct)
                .ConfigureAwait(false);
            if (winner is not null)
                return winner;
            if (ct.IsCancellationRequested)
                return null;
        }
        return null;
    }

    /// <summary>
    /// Probe all endpoints in parallel, collecting ALL endpoints that answer
    /// with a 92-byte type-2 handshake response within the round timeout,
    /// in response order (first responder first). Unlike ProbeFirstAsync,
    /// this keeps every responder — the caller can walk the list
    /// (Phoenix-style) when the first winner's tunnel fails to handshake.
    /// A probe answer only proves the endpoint responds to a dummy
    /// initiation; the real tunnel handshake can still fail (stuck route,
    /// loaded endpoint). Type-3 cookie = alive but loaded, noted not counted.
    /// </summary>
    public static async Task<IReadOnlyList<(Endpoint Endpoint, int LocalPort)>> ProbeRespondersAsync(
        IReadOnlyList<Endpoint> endpoints,
        int flowsPerEndpoint = 2,
        TimeSpan? roundTimeout = null,
        CancellationToken ct = default)
    {
        var timeout = roundTimeout ?? TimeSpan.FromSeconds(2) + TimeSpan.FromMilliseconds(300);
        var responders = new List<(Endpoint, int)>();
        var gate = new object();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        var tasks = new List<Task>();
        foreach (var ep in endpoints)
        {
            for (var f = 0; f < flowsPerEndpoint; f++)
            {
                tasks.Add(ProbeOneCollectAsync(ep, responders, gate, cts.Token));
            }
        }

        try
        {
            // Wait for every probe to finish (each ends on a response or
            // on the round timeout cancelling it), bounded by the timeout.
            await Task.WhenAll(tasks).WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Round over: collect whatever responded so far.
        }
        catch (OperationCanceledException)
        {
            // Outer cancellation.
        }
        finally
        {
            await cts.CancelAsync().ConfigureAwait(false);
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { /* ignore */ }
        }

        // Deduplicate by endpoint (2 flows per endpoint can both answer);
        // keep first-response order.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(Endpoint, int)>();
        lock (gate)
        {
            foreach (var r in responders)
            {
                if (seen.Add(r.Item1.ToString()))
                    result.Add(r);
            }
        }
        return result;
    }

    private static async Task ProbeOneCollectAsync(
        Endpoint ep, List<(Endpoint, int)> responders, object gate, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient();
            udp.Connect(ep.Ip, ep.Port);
            var (packet, _) = BuildInitiation();
            await udp.SendAsync(packet, packet.Length).ConfigureAwait(false);
            var localPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            while (!ct.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                var buf = result.Buffer;
                if (buf.Length == ResponseSize &&
                    BitConverter.ToUInt32(buf, 0) == MessageResponseType)
                {
                    lock (gate)
                    {
                        responders.Add((ep, localPort));
                    }
                    return;
                }
                // Type-3 cookie (64 bytes) = alive but loaded: noted, not counted.
            }
        }
        catch (OperationCanceledException) { /* round over */ }
        catch (SocketException) { /* dead flow / unreachable */ }
        catch (ObjectDisposedException) { /* socket closed */ }
    }

    /// <summary>
    /// Probe with re-roll: up to maxRounds rounds, returning the first
    /// non-empty responder list (all endpoints that answered in that round,
    /// in response order). Returns an empty list when no endpoint answers
    /// in any round (exhausted).
    /// </summary>
    public static async Task<IReadOnlyList<(Endpoint Endpoint, int LocalPort)>> ProbeRespondersWithRetryAsync(
        IReadOnlyList<Endpoint> endpoints,
        int maxRounds = 3,
        int flowsPerEndpoint = 2,
        CancellationToken ct = default)
    {
        for (var round = 0; round < maxRounds; round++)
        {
            var responders = await ProbeRespondersAsync(endpoints, flowsPerEndpoint, null, ct)
                .ConfigureAwait(false);
            if (responders.Count > 0)
                return responders;
            if (ct.IsCancellationRequested)
                return Array.Empty<(Endpoint, int)>();
        }
        return Array.Empty<(Endpoint, int)>();
    }
}
