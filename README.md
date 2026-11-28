# Phoenix VPN for Windows

One Windows app (single .exe + installer), standalone — the official
WireGuard app is NOT needed. Phoenix-style: fetch the scanner feed, probe
ALL endpoints in parallel (fresh socket per flow = fresh CGNAT draw),
first answer wins, start exactly ONE tunnel to the winner.

## How one tap connects (same as Phoenix VPN v1.72+ parallel walk)

1. Fetch the scanner feed (`endpoints.json`, 20 endpoints, all :500).
2. Probe ALL endpoints in parallel with raw-UDP handshake initiations
   (Noise_IKpsk2, 148 bytes, dummy static key — field-proven on MPT).
3. First endpoint that answers wins; start exactly ONE tunnel to it.
4. No winner in a round → re-roll all, up to 3 rounds → then show
   "No endpoint connected" and stop.

## Stack

- C# .NET 8 WPF (same as Phoenix Leecher — one stack for his Windows apps).
- Tunnel engine: official `tunnel.dll` + `wireguard.dll` (WireGuardNT),
  from wireguard-windows `embeddable-dll-service`. The tunnel runs as a
  Windows service (`WireGuardTunnel$Phoenix`) with
  `SERVICE_SID_TYPE_UNRESTRICTED` (essential — the driver refuses otherwise).
- Prober: BouncyCastle (X25519, ChaCha20-Poly1305, BLAKE2s), ported from
  Phoenix Android `WgProber.kt`. Verified byte-identical to an independent
  Python reference (see `spec.md` verification log).
- Build: GitHub CI `windows-latest` + `dotnet 8.0.x` + Inno Setup (same as
  Leecher). `tunnel.dll` is built from wireguard-windows in CI;
  `wireguard.dll` is downloaded from download.wireguard.com.

## First run

Import your existing PC `.conf` (wgcf config) once — PrivateKey, Address,
DNS stay on the PC only, never sent anywhere. The app regenerates the
tunnel .conf per connect with the probe winner as Endpoint and the
winner's local UDP port as ListenPort (Phoenix v1.77 R2, warmed flow reuse).

## Project layout

- `src/PhoenixVpnWindows.Core/` — feed fetcher, prober, .conf parser
  (net8.0, cross-platform; verified locally).
- `src/PhoenixVpnWindows/` — WPF app + TunnelDll service manager
  (net8.0-windows; builds on CI, also builds locally with
  `-p:EnableWindowsTargeting=true`).
- `src/ProbeTest/` — console test: live probe + deterministic initiation
  dump for cross-checking.
- `installer/setup.iss` — Inno Setup 6 (admin required).
- `.github/workflows/build.yml` — CI: tunnel.dll + wireguard.dll + publish
  + installer + release.

## Status

v1 code written 2026-11-28. Prober verified byte-identical; WPF app
compiles (locally with EnableWindowsTargeting, and on CI). Awaiting repo
location to push + CI build. Field test on the user's PC is ground truth.
