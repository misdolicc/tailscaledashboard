# Tailscale Node Monitor

**English** | [简体中文](README.zh-CN.md)

![Tailscale Dashboard](head.png)

A clean Tailscale node monitoring dashboard.

- `index.html` — the web dashboard frontend.
- `widget/` — NodeWidget, a floating desktop widget with a **built-in control-panel backend**.
- `archive/` — archived: the Python backend `server.py` and the standalone AI status card AiWidget (no longer maintained, see `archive/README.md`).

### Dashboard features

- **Overview stats**: total / online / offline / exit nodes / keys expiring soon / updates available.
- **Node cards**: status, OS, version, IP, tags, connection path (direct/relay/local), latency + **latency trend sparkline**, rx/tx traffic.
- **Node detail modal**: click a card to see FQDN, IPv4/IPv6, owner, distro, version/updates, connection & latency trend, traffic, last handshake, key-expiry countdown, exit/subnet routes (enabled vs pending approval), SSH, and per-DERP-region latency.
- **Ops alerts**: keys expiring in ≤7 days turn yellow, ≤3 days red; nodes with updates get an `⬆ update` badge; toasts pop up bottom-right when nodes go offline, recover, or join.
- **Search / filter**: by hostname / IP / OS / tag; quick filters for all / online / offline / exit.
- **Multi-language**: switch between English / 简体中文 / 日本語 / Deutsch / Français / Español in the toolbar (defaults to English, saved in browser localStorage).

### Data sources (automatic fallback)

| source | condition | content |
|--------|-----------|---------|
| `live` | `TS_API_KEY` configured | Admin API device list **+** local `tailscale status --json` overlay for real direct/relay paths |
| `local` | no API key, but tailscale is installed and connected locally | local `tailscale status --json` only (direct/relay available, no latency numbers) |
| other | backend not running / network down / no data source configured | the frontend shows **no fake data** — just a full-screen blur with an offline note, retrying every 8s |

**Conn path detection** (from the local machine's perspective): `CurAddr` non-empty → `direct` (shows the peer endpoint); otherwise `Relay` set → `relay` (shows the DERP region, e.g. `via SIN`); the machine itself → `local`.

## Desktop widget (widget/)

A browser-free, always-on desktop mini window showing each node's basics (status light, hostname, IP, direct/relay, latency + **mini latency sparkline**, offline duration). Square-cornered window.

- **Zero dependencies**: C# built with the .NET Framework 4.8 toolchain that ships with Windows; `widget\build.cmd` produces a single `NodeWidget.exe` (~19KB, ~35MB RAM, idle CPU ≈ 0)
- **Automatic data-source fallback**: prefers the dashboard backend `/api/nodes`; calls `tailscale status --json` directly when the backend is down; shows offline when neither is available
- **Interactions**: drag with the left mouse button; right-click menu — always on top / **pin to desktop** (stays under all windows, above the wallpaper; mutually exclusive with always-on-top) / privacy mode (masks hostnames and IPs) / language (6 languages, default English) / refresh now / open control panel / exit
- Position and toggles are remembered in `widget.ini` next to the exe

```
cd widget
build.cmd        # build
NodeWidget.exe   # run
```

## Quick start

### Connect real data
1. Generate an **API access token** (`tskey-api-...`) in the [Tailscale admin console](https://login.tailscale.com/admin/settings/keys).
2. Copy the config template (Windows PowerShell):
   ```
    Copy-Item .env.example .env
   ```
   Edit `.env` and fill in at least `TS_API_KEY` (`TS_TAILNET` can stay `-`).
3. Start the backend: run `widget\NodeWidget.exe`, right-click it and check "Open control panel" (built-in backend, bound to 127.0.0.1, local access only).
4. Open <http://localhost:8787> in your browser.

## Configuration

| variable | description | default |
|----------|-------------|---------|
| `TS_API_KEY` | Tailscale API token, required | — |
| `TS_TAILNET` | tailnet name, `-` means the token's default | `-` |
| `PORT` | listen port | `8787` |
| `TS_DETECT_EXIT` | detect exit nodes (reads `advertisedRoutes`, no extra requests) | `1` |
| `TS_CACHE_TTL` | `/api/nodes` cache TTL in seconds | `5` |
| `TS_CA_BUNDLE` | custom/corporate root CA PEM path (for TLS-intercepting proxies; `archive/server.py` only) | — |
| `TS_INSECURE` | `1` disables TLS verification, debugging only (insecure) | `0` |

## Notes / known limitations

- **Latency**: from the Admin API's `clientConnectivity` (latency to DERP); shows `—` when unavailable. No latency numbers in `local` mode.
- **Connection path**: from local `tailscale status --json`, i.e. the path **from this machine to that node** (results differ on another machine). Shows `n/a` without the local CLI.
- **Online detection**: `connectedToControl` first, then `online`, falling back to `lastSeen` freshness (within 5 minutes).
- **TLS-intercepting networks**: the built-in backend uses the Windows certificate store — once the proxy's root certificate is installed system-wide, verification just works.

## API

`GET /api/nodes` returns:
```json
{
  "source": "live",
  "tailnet": "your-org.ts.net",
  "nodes": [
    {
      "host": "ts-gateway-01",
      "os": "linux",
      "ip": "100.64.0.1",
      "status": "online",
      "lastSeen": null,
      "conn": null,
      "latency": 8,
      "tags": ["server", "exit-node"],
      "exit": true,
      "version": "1.78.1"
    }
  ]
}
```
`source` is one of `live` (real data), `local` (local CLI only), or `error` (no key configured or API error).
