// ProbeTest: verifies the WireGuard handshake prober.
// Modes:
//   (no args)  — probe the live feed for a winner (needs outbound UDP).
//   --dump <file> — write ONE deterministic initiation (fixed ephemeral key,
//                    fixed timestamp, fixed sender index) to <file> for
//                    cross-checking against wireguard-go's ConsumeMessageInitiation.
//
// Run: dotnet run --project src/ProbeTest

using Org.BouncyCastle.Crypto.Parameters;
using PhoenixVpnWindows.Core;

if (args.Length == 2 && args[0] == "--dump")
{
    // Fixed ephemeral private key (32 bytes of 0x02, clamped by BouncyCastle).
    var ephPrivBytes = Enumerable.Repeat((byte)0x02, 32).ToArray();
    var ePriv = new X25519PrivateKeyParameters(ephPrivBytes, 0);
    // FIXED timestamp (deterministic): TAI64N for unix 1700000000, nsec 0.
    // tai = (1<<62) + 1700000000 + 37.
    var tai = (1L << 62) + 1700000000L + 37L;
    var ts = new byte[12];
    ts[0] = (byte)(tai >> 56); ts[1] = (byte)(tai >> 48);
    ts[2] = (byte)(tai >> 40); ts[3] = (byte)(tai >> 32);
    ts[4] = (byte)(tai >> 24); ts[5] = (byte)(tai >> 16);
    ts[6] = (byte)(tai >> 8);  ts[7] = (byte)tai;
    // nsec = 0 → bytes 8..11 stay zero.
    var (packet, senderIndex) = WgProber.BuildInitiation(ePriv, ts, 12345);
    await File.WriteAllBytesAsync(args[1], packet);
    Console.WriteLine($"dumped {packet.Length} bytes, senderIndex={senderIndex}");
    Console.WriteLine($"hex: {Convert.ToHexString(packet).ToLowerInvariant()}");
    return 0;
}

var endpoints = await Feed.FetchEndpointsAsync();
Console.WriteLine($"feed: {endpoints.Count} endpoints");
foreach (var ep in endpoints.Take(5))
    Console.WriteLine($"  {ep}");

var winner = await WgProber.ProbeWithRetryAsync(endpoints, maxRounds: 3, flowsPerEndpoint: 2);
if (winner is null)
{
    Console.WriteLine("RESULT: NO WINNER — no endpoint answered in 3 rounds.");
    Console.WriteLine("This VM may block outbound UDP :500, or the network path differs from MPT.");
    return 1;
}

Console.WriteLine($"RESULT: WINNER {winner.Value.Endpoint} (local port {winner.Value.LocalPort}) — initiation is well-formed, endpoint answered.");
return 0;
