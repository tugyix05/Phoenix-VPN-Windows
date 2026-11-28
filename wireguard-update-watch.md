# WireGuard update watch — Phoenix VPN for Windows

Prepared 2026-11-28 15:45 Asia/Yangon (research stage). NOT yet installed as a cron —
install once v1.0.0 ships so the baseline is the shipped DLLs, or install now and let
the first run record the baseline from the first release.

## Why this exists (user's own words, 2026-11-28 ~14:59 Yangon, side chat Phoenix and P Tunnel)

- "Wireguard Update တက်ရင် မင်းကိုယ်တိုင် ဒေါင်းပြီး စစ်"
- "ငါ့ app မှာ လိုအပ်လား မလိုအပ်ရင် update မပြဘူး"
- "လိုအပ်ရင် ငါ့ app ကို လိုတာ အစားထိုး / App မှာ update ပြ phoenix vpn လို"
- Main agent promised the same turn: "ဒီ watch ကို သီးသန့် စောင့်ကြည့်မှုအဖြစ် ထားမယ်"
- Verified 2026-11-28 15:40: NO such cron exists yet (live `cron.list` — only
  `wgtunnel-upstream-watch`, which watches the P-Tunnel upstream repo, a different thing).

## What the app bundles (from the repo, read 2026-11-28)

Repo: tugyix05/Phoenix-VPN-Windows — `.github/workflows/build.yml`
- `tunnel.dll` — built fresh from WireGuard/wireguard-windows HEAD at build time
  (`git clone --depth 1 https://github.com/WireGuard/wireguard-windows.git`, then
  `embeddable-dll-service/build.bat`). NO version pin — tracks upstream HEAD.
- `wireguard.dll` (WireGuardNT) — downloaded pinned:
  `https://download.wireguard.com/wireguard-nt/wireguard-nt-1.1.zip`
  (amd64 `wireguard.dll` inside). PINNED to 1.1 — a newer wireguard-nt is the
  concrete thing to watch for here.
- The app itself has a Phoenix-style in-app update check (GitHub Releases version
  check, `UpdateChecker.cs`) — so an app update surfaces in-app, never from the
  official WireGuard updater (the app bundles NO wireguard.exe / no official updater).

## Proposed cron (install with cron.add once a goal exists for the PC VPN app)

- id: `wireguard-update-watch`
- title: "WireGuard update watch (Phoenix VPN for Windows)"
- schedule: daily 11:16 Asia/Yangon (distinct from yt-dlp 08:16, wgtunnel 09:16, Happ 10:16)
- owner: `goal:<phoenix-vpn-windows goal slug>` — create the goal/tracked item first;
  no goal exists yet as of 2026-11-28 (user_goal.search "Phoenix VPN Windows PC" = 0).
- delivery: main chat (38b66e87-459c-4b52-90c4-6a1d4e050e27)
- predicted_connector_permissions: [] (uses the authenticated gh.py CLI, like the
  yt-dlp monitor — see the rate-limit note below)

## Job body (paste into the cron)

Monitor WireGuard upstream for Phoenix VPN for Windows. The app bundles ONLY
tunnel.dll + wireguard.dll — NO wireguard.exe, NO official updater — so no official
WireGuard update prompt can ever appear; app updates surface only through the app's
own Phoenix-style in-app version check.

Baseline file: `~/workspace/phoenix-pc-vpn/hidden_files/wireguard_baseline.txt`
(first run: create it from the SHIPPED v1.0.0 — tunnel.dll source commit = the
wg-win HEAD the CI build cloned (read it from the CI run log), wireguard.dll =
wireguard-nt 1.1. Until v1.0.0 ships, record-only and stay silent.)

Each run:
1. Latest wireguard-windows release — use the AUTHENTICATED gh.py CLI, never raw
   unauthenticated curl: unauthenticated api.github.com is RATE-LIMITED from this
   VM (verified 2026-11-28 15:40: "API rate limit exceeded for 104.29.196.211").
   `python3 /home/hatch/workspace/skills/github/bin/gh.py api GET /repos/WireGuard/wireguard-windows/releases/latest`
   (JSON-parse the tag_name, like the yt-dlp monitor does).
2. Newer wireguard-nt — check https://download.wireguard.com/wireguard-nt/ for a
   wireguard-nt-x.y.zip newer than the baseline (baseline 1.1).
3. Compare both against the baseline file. If NEITHER changed: stay silent
   (no user notification for no-change), record the check only.
4. If something changed: DOWNLOAD it yourself and check it before reporting —
   does the change touch the embedded DLLs the app uses (embeddable-dll-service /
   tunnel.dll, or wireguard-nt / wireguard.dll)? Is it a security fix, a behaviour
   change, or only installer/UI changes the app never ships? Decide NEEDED vs NOT
   NEEDED with the evidence.
   - NOT NEEDED: record the version in the baseline file, stay silent.
   - NEEDED: alert the user with the assessment (what changed, why the app needs
     it, which DLL), and prepare the swap (new DLL + app version bump via the
     in-app update path). Do NOT build, commit, push, or publish on the watch
     alone — builds are go-word gated; the user decides, then the normal Phoenix
     full chain applies (VT before release, per rule 32).
5. Never trigger the official WireGuard updater and never suggest installing the
   official WireGuard app — the whole point of this app is standalone.

## Things this watch does NOT cover

- The P-Tunnel upstream (zaneschepke/wgtunnel) — covered by `wgtunnel-upstream-watch`.
- yt-dlp — covered by `ytdlp-release-monitor`.
- The scanner endpoints feed — the app fetches it live at connect time.
