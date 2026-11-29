# PGuard — single-app spec (v1)

Prepared 2026-11-28 14:40+ Yangon, after the user's go-word.
Status: SPEC ONLY — no code written, no build started. Build is for the main agent.

## User's words (go-word)

- 2026-11-28 14:30 Yangon (side chat Phoenix and P Tunnel): "Pc wiregurd က on/off ခဏခဏ လုပ်ပြီး ချိတ်နေရတယ် Phoenix vpn လို လုပ်လို့ရလား"
- 2026-11-28 14:36: "Ip scanner နဲ့ ချိတ်လို့ရလား"
- 2026-11-28 14:37: "Pc network မှာ ip scanner ထဲက ep တွေ အလုပ်လုပ်တယ်" (confirmed — design validated)
- 2026-11-28 14:39: "ငါက app တစ်ခုတည်းသုံးချင်တာ နှစ်ခုပေါင်းပြီး phoenix vpn လို အလုပ်လုပ်ချင်တာ"
- 2026-11-28 14:40: **"Single app build လုပ်" — GO-WORD GIVEN. Build authorized.**

Superseded: the earlier helper + official-WireGuard-app plan. He explicitly rejected
two apps. Do not re-offer the helper route.

## What v1 is

One Windows app (single .exe + installer), standalone — the official WireGuard
app is NOT needed and can be uninstalled after the field test passes.
Phoenix-like UI: big Connect / Disconnect, status, current endpoint shown.
No config files to hunt for after first-run import.

How one tap connects (same as Phoenix VPN v1.72+ parallel walk):
1. Fetch the scanner feed (see below) — 20 endpoints.
2. Probe ALL endpoints in parallel with raw-UDP handshake initiations
   (fresh socket per flow = fresh CGNAT draw, same flow-lottery fix as Phoenix).
3. First endpoint that answers wins; start exactly ONE tunnel to the winner.
4. No winner in a round → re-roll all, up to 3 rounds → then show
   "No endpoint connected" (Phoenix's exhausted message) and stop.

## Verified facts (checked 2026-11-28, research stage)

- Feed live: `https://raw.githubusercontent.com/tugyix05/Warp-IP-Scanner/main/endpoints.json`
  — HTTP 200, 2,254 B, `updated_at 2026-11-26T13:23:22Z`, isp MPT,
  20 endpoints, ALL port 500, `generator_url https://pguard.val.run/`,
  `update_url` = haven Lovable route. Feed is the same one Phoenix pulls.
- Probe constants, ported from Phoenix main (verified from GitHub main,
  `WgProber.kt`, NOT the stale local tree):
  - Initiation: 148-byte Noise_IKpsk2 handshake, MAC1 required, MAC2 zeros.
  - Static private key: FIXED 32 zero bytes (dummy) — field-proven on MPT;
    fresh random static keys never landed (wg_probe.py 0/45+). Ephemeral key
    fresh random per initiation. Real account private key NEVER used in probing.
  - Peer public key (Cloudflare WARP, public, same for all endpoints):
    `bmXOC+F1FxEMF9dyiK2H5/1SUtzH0JuVo51h2wPfgyo=`
  - Classification by SHAPE only: 92-byte type-2 packet = answer (responder
    answers with ITS OWN session index — never match receiver index).
    Type-3 cookie = alive but loaded, noted not counted.
  - 2 flows (fresh sockets) per endpoint per round; round timeout ~2s +
    300 ms grace; max 3 rounds. Winner's local UDP port reused as the
    tunnel's ListenPort (Phoenix v1.77 R2 — the warmed flow is reused).
- Tunnel engine path (researched, official upstream):
  - `wireguard-windows` repo, `embeddable-dll-service`: `tunnel.dll` +
    `wireguard.dll` (WireGuardNT), with a C# DemoUI host — the exact pattern
    for a C# app embedding a tunnel. Exported entry `WireGuardTunnelService`,
    plus `WireGuardGenerateKeypair`.
  - Constraint that shapes the design: the tunnel runs as a Windows SERVICE
    (`WireGuardTunnel$<Name>`), and the service MUST be created with
    `SERVICE_SID_TYPE_UNRESTRICTED` or the driver refuses it. The C# host
    registers/starts/stops that service; the UI itself is a normal app.
  - `tunnel.dll` is built with Go 1.24.4 + llvm-mingw + Wintun 0.14.1
    (upstream `build.cmd` downloads them).
- Build path precedent: Phoenix Leecher builds on GitHub CI
  `windows-latest` + `dotnet 8.0.x` (C# .NET 8 WPF, Inno Setup installer).
  This VM has NO dotnet/Go toolchain — local build is not possible here;
  CI is the path, same as Leecher.
- Fallback when the feed is unreachable: the bundled trio, DEFAULT-3 rule —
  162.159.192.28:500 / .26:500 / .18:500 (never ship with zero endpoints).

## Design decisions (for the build)

- Stack: C# .NET 8 WPF (same as Leecher — one stack for his Windows apps),
  official `tunnel.dll` + `wireguard.dll` bundled, Inno Setup installer.
- Identity: FIRST RUN imports his existing PC `.conf` (wgcf config) —
  PrivateKey, Address, DNS stay on the PC only, never sent anywhere.
  Alternative if his .conf is lost: generate a fresh one from the feed's
  `generator_url` (pguard.val.run). Do NOT invent a new key silently.
- UI v1 (Phoenix-like, minimal): Connect/Disconnect button, status
  (Disconnected / Probing… / Connected), current endpoint + ping, Refresh
  (re-probe). No tabs, no settings maze.
- Drop handling v1: tunnel down / no handshake → re-probe (max 3 rounds),
  then stop with "No endpoint connected". No auto-reconnect loop.

## Resilience v1 (user 2026-11-28 15:58 — Phoenix VPN's network errors as lessons, NOT deferred for PGuard)

Phoenix Android hit two failure modes; PGuard handles both from v1.
- **Idle-stall (data flows, then internet dies while tunnel is up):** the
  2026-11-24 Phoenix incident — tunnel up, handshake OK, DATA rising, live
  PING worked, internet dead (route/NAT-state stuck). WireGuard's own
  rx/handshake watchdog is BLIND to it (ping replies are rx, so rx never
  goes flat). PGuard fix: HTTP GET `https://connectivitycheck.gstatic.com/generate_204`
  (expect 204) through the tunnel every 15s while Connected. 2 consecutive
  failures WITH the underlying network up = endpoint dead → failover
  (disconnect + re-probe, same as Refresh). Gate: if the underlying network
  itself is down (`NetworkInterface.GetIsNetworkAvailable()` false), do NOT
  failover — just wait. Failover cap: max 3 health-triggered failovers in
  5 minutes, then stop with a message (no infinite flap loop).
- **Network flap (line drops briefly, then returns):** when the network
  drops and comes back, PGuard MUST auto-reconnect. Watch
  `NetworkChange.NetworkAvailabilityChanged` (+ `NetworkAddressChanged`);
  on network-available, if the user still wants the VPN on (desired state),
  re-run Connect (re-probe). Desired state: true when the user taps
  Connect, false when they tap Disconnect. No reconnect when the user
  deliberately disconnected.
- Name: "PGuard" (user's call, 2026-11-28).

## Open questions — ask BEFORE / at build start (do not guess)

1. Which `.conf` does he use on the PC now — the wgcf one? He will need to
   point the new app at it once (or paste its contents). Private key never
   leaves the PC.
2. Does he have admin rights on the PC? One-time admin is needed for the
   service + driver install. If not admin, the service model cannot install.
3. Repo location for the new app (tugyix05 org — myokooo2004 is banned, never
   use it; never GitHub for mods, but this is his own app like Phoenix/Leecher).
4. Windows version (10/11, 64-bit assumed — confirm if the installer fails).

## Out of scope for v1 (do NOT bundle)

- The deferred Phoenix idle-stall HTTP-probe fix is deferred ONLY for
  Phoenix VPN (Android) itself (user deferred 2026-11-24; raise only next
  time Phoenix VPN itself is fixed, never build on reminder). For PGuard
  it is IN scope — see "Resilience v1" above (user 2026-11-28 15:58).
- Auto-start on boot, kill-switch, multi-profile, location choice
  (WireGuard WARP = own-country IP only — same note as on ipmh).

## Definition of done (field test on his PC)

1. Installs without the official WireGuard app present; one-time admin prompt only.
2. First run imports his `.conf`; one tap on Connect connects first try
   (no manual on/off toggling), endpoint shown, internet works.
3. Disconnect works; reconnect re-probes and lands again.
4. Official WireGuard app uninstalled only AFTER 1–3 pass.
5. Installer + version recorded; link delivered in a code block (his rule).

## Verification log (main agent, 2026-11-28)

- **Research FULL report arrived (2026-11-28 16:07, saved to
  `~/workspace/research_notes/pguard-ci-20261128/report.md`):** headline
  confirmed — run 8's config is verified correct and should pass. Key
  verified facts: `None` + `CopyToPublishDirectory` is the correct
  mechanism (Link flattens to publish root); `Exists()` resolves against
  the dotnet process CWD, not the project dir (MSBuild issue #13237) —
  the `$(MSBuildProjectDirectory)` fix is the correct one; `global.json`
  is the ONLY thing that stops the muxer picking SDK 11 (setup-dotnet's
  `dotnet-version: '8.0.x'` alone does not); setup.iss relative paths
  resolve against the script's dir (run-5 fix was right); ISCC path
  correct. **.NET 8 is EOL since 2026-11-10** — 8.0.428 is the FINAL
  .NET 8 SDK, no more security updates; plan a .NET 10 (LTS) move later,
  NOT mid-fix. **Post-run-9 cleanup (robustness, not fixes):** clone
  pinned `--branch v1.1.1` wireguard-windows; cache `wg-win/.deps` with
  actions/cache@v4 (kills the run-6 transient 502 class); upgrade to
  actions/checkout@v7 + setup-dotnet@v6 (kills Node 20 deprecation);
  ISCC Test-Path guard + LASTEXITCODE check. Optional Link-flattened
  csproj (DLLs to publish root, setup.iss reverts) is an ALTERNATIVE
  layout — do NOT mix with the current publish\Native\ layout; run 9
  tests publish\Native\ with the deterministic Copy-Item.
  type=1, sender index LE, MAC1 at 116, MAC2 zeros at 132.
  Reference script: `~/workspace/tmp/ref_initiation.py`; C# dump: `/tmp/initiation.bin`.
- **Live probe NOT verifiable from this VM:** outbound UDP is blocked by the
  sandbox ("Operation not permitted" for all UDP, incl. DNS 8.8.8.8:53).
  ProbeTest returns NO WINNER here for that reason only — NOT a packet bug.
  Ground truth is the user's PC field test on MPT (UDP allowed there).
- **Feed verified live:** endpoints.json HTTP 200, 20 endpoints, all :500.
- **dotnet SDK 8.0.428 installed** at `~/workspace/dotnet-sdk` (local compile
  verification works for the net8.0 Core library; WPF app builds on CI).
- **WPF app BUILDS (2026-11-28 15:00):** full solution compiles — Core
  (net8.0) + WPF app (net8.0-windows, UseWPF) + ProbeTest. Verified locally
  with `-p:EnableWindowsTargeting=true` (0 errors). `dotnet publish`
  produces a single-file self-contained exe (162 MB). Native DLLs
  (tunnel.dll, wireguard.dll) are NOT in the local build — CI builds
  tunnel.dll from wireguard-windows and downloads wireguard.dll, then
  bundles both. Installer (Inno Setup, admin) + CI workflow written.
  Code is ready to push — BLOCKED on repo location (user has not answered).
- **Go detour abandoned:** initial Go + wireguard-go plan dropped in favour of
  this spec's C# WPF + official tunnel.dll approach. Go scratch dir removed.

## Sources

- Side chat Phoenix and P Tunnel, 2026-11-28 14:30–14:40 Yangon (user messages
  above; go-word "Single app build လုပ်" 14:40:41 Yangon).
- Feed: https://raw.githubusercontent.com/tugyix05/Warp-IP-Scanner/main/endpoints.json
  (live-checked 2026-11-28, HTTP 200, 20 endpoints, all :500). Relay-first
  (Phoenix-like, user go-word 2026-11-28 "Phoenix လို လုပ်မယ်"): try Lovable
  relay `https://ipmh.lovable.app/api/test-relay` FIRST, then GitHub raw,
  then bundled trio. Relay re-verified live 2026-11-28: HTTP 200, 2254 B,
  byte-identical to raw.
- Probe: https://raw.githubusercontent.com/tugyix05/Phoenix-VPN/main/app/src/main/java/com/phoenix/phoenixvpn/vpn/WgProber.kt
  (GitHub main, read 2026-11-28).
- Engine: WireGuard/wireguard-windows `embeddable-dll-service`
  (https://deepwiki.com/WireGuard/wireguard-windows/12.2-embeddable-dll-service)
  and amneziawg-windows build docs (Go 1.24.4 / Wintun 0.14.1).
- CI precedent: ~/workspace/phoenix-leecher/.github/workflows/build.yml
  (windows-latest, dotnet 8.0.x).

## v1.0.1 (2026-11-29, user go-word 09:49 — field-test fixes from v1.0.0)
Field test 2026-11-29 found: (1) "Access is denied" on Connect (app ran unelevated); (2) fresh-install .conf fetch only works with a VPN on (pguard.val.run unreachable without VPN on MPT); (3) EP walk missing — probe winner's handshake failure ended at "No endpoint connected" with no next-responder try; (4) no EP cache. Plus user UI requests: Transfer, hide "Disconnected", tray icon, × hides.
1. **requireAdministrator manifest** — `app.manifest` (`level="requireAdministrator"`); Windows prompts for elevation at launch (like the official WireGuard app). Fixes the Access-denied field failure.
2. **Transfer received/sent** — `VpnController.GetTransferBytes()` (peer RxBytes/TxBytes via `WireGuardGetConfiguration`); `TransferText` under Endpoint, 1s `DispatcherTimer`, human-readable B/KB/MB/GB; per-session (resets on each Connect); blank when disconnected.
3. **Hide 'Disconnected' text** — `UpdateUi()` shows blank when status is Disconnected; other messages unchanged.
4. **Tray icon + right-click Exit** — `System.Windows.Forms.NotifyIcon` (pguard.ico) + `ContextMenuStrip` with "Exit" (disconnects if connected, then closes). WPF has no built-in NotifyIcon; csproj gains `<UseWindowsForms>true</UseWindowsForms>`. (Side effect: CS0104 ambiguities — `Application`, `Timer`, `OpenFileDialog`, `MessageBox` fully qualified.)
5. **× hides window only** — `Closing` handler: unless `_allowClose` (set only by tray Exit), cancels close, `Hide()` + `ShowInTaskbar=false`; app + VPN keep running. Tray icon Click/DoubleClick restores.
6. **Phoenix-like EP walk** — `Prober.ProbeRespondersAsync` collects ALL type-2 responders in response order; `ProbeRespondersWithRetryAsync` (up to 3 rounds); `ConnectAsync` loops responders (tunnel + 10s handshake each); only after ALL fail → "No endpoint connected". `TeardownTunnelAsync()` cancels the shared token, so the loop recreates the CTS after each teardown and checks `DesiredOn`.
7. **EP cache (Phoenix-style)** — `Feed.FetchEndpointsAsync(cachePath)`; successful relay/raw fetches best-effort write raw JSON to `%APPDATA%\PGuard\endpoints.json`; fallback order relay → raw → cache file → BundledTrio.
8. **Relay-first .conf fetch** — `VpnConfig.ConfRelayUrl = https://pguard-conf-proxy.lovable.app/api/pguard-conf` (Lovable project `pguard-conf-proxy`, tugyi9776 account; proxies `https://pguard.val.run/` server-side, public, no auth; verified HTTP 200, valid .conf). `FetchFreshConfAsync` tries relay first, then direct `pguard.val.run`. Fixes the fresh-install chicken-and-egg (first run needs .conf, .conf needs VPN).
- Version bumped to 1.0.1 (csproj `<Version>`, manifest `assemblyIdentity`).

## v1.0.2 (2026-11-29, user go-word "Auto launch မှာ တန်းရအောင်လုပ်" — fix the installer auto-launch)
Field test 2026-11-29 10:15: after install, the setup's auto-launch of PGuard.exe failed with "CreateProcess failed; code 740. The requested operation requires elevation."
CAUSE PINNED (official Inno Setup [Run] docs, verified 2026-11-29): a [Run] entry with the `postinstall` flag launches the program as the ORIGINAL non-elevated user by default — `runascurrentuser` is "the default behavior when the postinstall flag is not used". So the elevated installer launched PGuard as a standard user, and CreateProcess on the requireAdministrator exe returned 740. (Same bug + same fix in the fieldtoolkit.com v4.4.1 changelog, which used `shellexec`; `runascurrentuser` is the documented flag for inheriting Setup's admin credentials.)
FIX (single flag, setup.iss [Run] only): add `runascurrentuser` — the launched PGuard inherits Setup's admin credentials, so the auto-launch works directly with no extra UAC prompt. No code change; version bumped to 1.0.2 (csproj + manifest).

## v1.0.2 — folded in (2026-11-29, before delivery; user field-test feedback)
- **Hide Endpoint line** (user 2026-11-29 10:25, "အလယ်စာကြောင်း Endpoint ကို ဖျောက်မယ်" + "Connected, Transfer ပဲကျန်မယ်"): the "Endpoint: …" line duplicated the endpoint already shown in the "Connected — …" status line. Removed EndpointText from MainWindow.xaml and its UpdateUi assignment; TransferText margin 20→0, UpdateText margin 40→20 so only Connected + Transfer remain, no gap. UpdateText (update notification) kept.
- **Fresh-config stuck fix** (user 2026-11-29 10:24, "Getting a fresh config ဖြစ်နေတုန်း exit ထွက်ပြီး ပြန်ဖွင့်ရင် conf ရောက်နေတယ်"): CAUSE PINNED (code-verified VpnController.ConnectAsync): the fetch set Status=Probing ("Getting a fresh config…"), then the re-entrancy guard `if (Status is Probing/Connecting/Connected) return;` placed AFTER the fetch always tripped — the connect returned without ever probing. The identity WAS saved (hence reopening worked: Identity non-null → fetch skipped → connects). FIX: moved the guard to the TOP of ConnectAsync (before DesiredOn/fetch), so it only blocks a genuinely concurrent second connect. First-run now proceeds fetch → probe → connect in one tap.
