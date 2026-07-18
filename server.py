#!/usr/bin/env python3
"""
Tailscale Node Monitor — 零依赖 Python 后端代理
================================================
职责：
  1. 提供静态前端 (index.html)
  2. /api/nodes  ->  归一化的节点列表，数据来源三选一（自动降级）：
       - live : Admin API 设备列表 + 本机 `tailscale status --json` 叠加真实 direct/relay
       - local: 无 API Key 时，仅用本机 `tailscale status --json`
       - mock : 两者都不可用时，前端回退内置演示数据

只用 Python 标准库，无需 pip install。

配置（环境变量，或同目录下的 .env 文件）：
  TS_API_KEY      Tailscale API access token（tskey-api-...）。未配置则尝试本机 CLI。
  TS_TAILNET      Tailnet 名称，例如 example.com 或 your-org.ts.net。默认 "-"（当前 key 所属 tailnet）。
  PORT            监听端口，默认 8787。
  TS_DETECT_EXIT  是否检测出口节点（读取 advertisedRoutes，无额外请求）。默认 1。
  TS_CACHE_TTL    /api/nodes 结果缓存秒数，避免频繁轮询打爆 API/CLI。默认 5。
  TS_LOCAL        是否读取本机 tailscale CLI 以获取 direct/relay。默认 1，设 0 关闭。
  TS_TAILSCALE_BIN 指定 tailscale 可执行文件路径（默认自动查找 PATH 与常见安装位置）。

运行：
  python server.py
然后浏览器打开 http://localhost:8787
"""

import json
import os
import shutil
import ssl
import subprocess
import sys
import time
import urllib.request
import urllib.error
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parent
API_BASE = "https://api.tailscale.com/api/v2"

# Windows 控制台默认可能是 cp1252，无法输出中文/特殊字符——转成 UTF-8 且不因编码报错。
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass


# ------------------------------------------------------------------
# 配置加载
# ------------------------------------------------------------------
def load_dotenv():
    env_path = BASE_DIR / ".env"
    if not env_path.exists():
        return
    for line in env_path.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, val = line.split("=", 1)
        val = val.strip().strip('"').strip("'")
        os.environ.setdefault(key.strip(), val)


load_dotenv()
API_KEY = os.environ.get("TS_API_KEY", "").strip()
TAILNET = os.environ.get("TS_TAILNET", "-").strip() or "-"
PORT = int(os.environ.get("PORT", "8787"))
DETECT_EXIT = os.environ.get("TS_DETECT_EXIT", "1") != "0"
CACHE_TTL = float(os.environ.get("TS_CACHE_TTL", "5"))
CA_BUNDLE = os.environ.get("TS_CA_BUNDLE", "").strip()
INSECURE = os.environ.get("TS_INSECURE", "") == "1"
LOCAL_ENABLED = os.environ.get("TS_LOCAL", "1") != "0"
TAILSCALE_BIN_OVERRIDE = os.environ.get("TS_TAILSCALE_BIN", "").strip()

_cache = {"t": 0.0, "data": None}


def build_ssl_context():
    """TLS 上下文。默认严格校验证书；可用 TS_CA_BUNDLE 指定自定义/企业根证书；
    TS_INSECURE=1 完全关闭校验（仅用于调试，会通过未验证连接发送 API token）。"""
    if INSECURE:
        return ssl._create_unverified_context()
    if CA_BUNDLE:
        return ssl.create_default_context(cafile=CA_BUNDLE)
    return ssl.create_default_context()


SSL_CTX = build_ssl_context()


# ------------------------------------------------------------------
# Tailscale API
# ------------------------------------------------------------------
def api_get(path):
    req = urllib.request.Request(
        API_BASE + path,
        headers={"Authorization": "Bearer " + API_KEY, "Accept": "application/json"},
    )
    with urllib.request.urlopen(req, timeout=15, context=SSL_CTX) as resp:
        return json.loads(resp.read().decode("utf-8"))


def norm_os(raw):
    o = (raw or "").lower()
    if "win" in o:
        return "windows"
    if "mac" in o or "darwin" in o:
        return "macos"
    if o == "ios" or "iphone" in o or "ipad" in o:
        return "ios"
    if "android" in o:
        return "android"
    if "linux" in o or "freebsd" in o or "openbsd" in o:
        return "linux"
    return "unknown"


def pick_ip(addresses):
    addresses = addresses or []
    for a in addresses:
        if a.startswith("100."):
            return a
    return addresses[0] if addresses else "—"


def pick_latency(dev):
    """从 clientConnectivity.latency 中取一个代表性延迟（优先 preferred DERP）。"""
    cc = dev.get("clientConnectivity") or {}
    lat = cc.get("latency") or {}
    best = None
    for _region, info in lat.items():
        if not isinstance(info, dict):
            continue
        ms = info.get("latencyMs")
        if ms is None:
            continue
        if info.get("preferred"):
            return round(ms)
        best = ms if best is None else min(best, ms)
    return round(best) if best is not None else None


def pick_ipv6(addresses):
    for a in addresses or []:
        if ":" in a:
            return a
    return None


def derp_list(dev, limit=6):
    """clientConnectivity.latency -> [{region, ms, preferred}]，按延迟升序取前 limit。"""
    cc = dev.get("clientConnectivity") or {}
    lat = cc.get("latency") or {}
    rows = []
    for region, info in lat.items():
        if not isinstance(info, dict):
            continue
        ms = info.get("latencyMs")
        if ms is None:
            continue
        rows.append({
            "region": region,
            "ms": round(ms, 1),
            "preferred": bool(info.get("preferred")),
        })
    rows.sort(key=lambda r: r["ms"])
    return rows[:limit]


def clean_ts(iso):
    """过滤掉 tailscale 的零值时间戳（0001-01-01...）。"""
    if not iso or iso.startswith("0001-01-01"):
        return None
    return iso


EXIT_ROUTES = ("0.0.0.0/0", "::/0")


def seen_recently(iso, secs):
    """lastSeen (ISO) 是否在最近 secs 秒内——作为 online 的兜底判断。"""
    if not iso:
        return False
    try:
        t = datetime.strptime(iso, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except Exception:
        return False
    return (datetime.now(timezone.utc) - t).total_seconds() <= secs


def is_online(dev):
    """connectedToControl/online 仅在为 True 时可信——实测大量在线设备的
    connectedToControl 为 False（它只反映轮询瞬间是否挂着控制面连接）。
    为 False/缺失时继续用 lastSeen 新鲜度兜底。"""
    if dev.get("connectedToControl") is True:
        return True
    if dev.get("online") is True:
        return True
    return seen_recently(dev.get("lastSeen"), 300)


def is_exit_node(dev):
    """出口节点广告默认路由。fields=all 已直接返回 advertisedRoutes，无需额外请求。"""
    return any(r in EXIT_ROUTES for r in (dev.get("advertisedRoutes") or []))


# ------------------------------------------------------------------
# 本机 tailscale CLI —— 提供真实的 direct/relay 路径（Admin API 给不了）
# ------------------------------------------------------------------
_TS_BIN_CACHE = {"resolved": False, "path": None}


def find_tailscale():
    if _TS_BIN_CACHE["resolved"]:
        return _TS_BIN_CACHE["path"]
    path = None
    if TAILSCALE_BIN_OVERRIDE:
        path = TAILSCALE_BIN_OVERRIDE
    else:
        path = shutil.which("tailscale")
        if not path:
            for cand in (
                r"C:\Program Files\Tailscale\tailscale.exe",
                r"C:\Program Files (x86)\Tailscale\tailscale.exe",
                "/usr/bin/tailscale",
                "/usr/local/bin/tailscale",
                "/Applications/Tailscale.app/Contents/MacOS/Tailscale",
            ):
                if Path(cand).exists():
                    path = cand
                    break
    _TS_BIN_CACHE["resolved"] = True
    _TS_BIN_CACHE["path"] = path
    return path


def get_local_status():
    """运行 `tailscale status --json`，返回解析后的 dict；不可用时返回 None。"""
    if not LOCAL_ENABLED:
        return None
    ts = find_tailscale()
    if not ts:
        return None
    try:
        out = subprocess.run(
            [ts, "status", "--json"],
            capture_output=True,
            timeout=10,
        )
        if out.returncode != 0 or not out.stdout:
            return None
        return json.loads(out.stdout.decode("utf-8", "replace"))
    except Exception:
        return None


def classify_conn(peer):
    """direct: CurAddr 非空；relay: 仅有 Relay(DERP 区域)；否则未知。"""
    cur = (peer.get("CurAddr") or "").strip()
    relay = (peer.get("Relay") or "").strip()
    if cur:
        return "direct", cur
    if relay:
        return "relay", relay
    return None, None


def peer_ip4(peer):
    for ip in peer.get("TailscaleIPs") or []:
        if ip.startswith("100."):
            return ip
    ips = peer.get("TailscaleIPs") or []
    return ips[0] if ips else "—"


def local_peer_map(status):
    """按 Tailscale IPv4 建立 { ip: {conn, detail, rx, tx, handshake} }，供 API 列表叠加。"""
    m = {}
    if not status:
        return m

    def entry(p, conn, detail):
        return {
            "conn": conn,
            "detail": detail,
            "rx": p.get("RxBytes"),
            "tx": p.get("TxBytes"),
            "handshake": clean_ts(p.get("LastHandshake")),
        }

    me = status.get("Self")
    if me:
        for ip in me.get("TailscaleIPs") or []:
            if ip.startswith("100."):
                m[ip] = entry(me, "local", "this device")
    for _key, p in (status.get("Peer") or {}).items():
        conn, detail = classify_conn(p)
        for ip in p.get("TailscaleIPs") or []:
            if ip.startswith("100."):
                m[ip] = entry(p, conn, detail)
    return m


def build_from_local():
    """无 API Key 时，仅凭本机 `tailscale status --json` 构建节点列表。"""
    status = get_local_status()
    if not status:
        return None
    nodes = []

    def add(p, is_self=False):
        online = True if is_self else bool(p.get("Online"))
        conn, detail = ("local", "this device") if is_self else classify_conn(p)
        tags = [t.split(":", 1)[1] if ":" in t else t for t in (p.get("Tags") or [])]
        ex = bool(p.get("ExitNodeOption"))
        if ex and "exit-node" not in tags:
            tags.append("exit-node")
        ips = p.get("TailscaleIPs") or []
        nodes.append({
            "host": p.get("HostName") or "unknown",
            "name": (p.get("DNSName") or "").rstrip(".") or p.get("HostName") or "unknown",
            "os": norm_os(p.get("OS")),
            "distro": "",
            "ip": peer_ip4(p),
            "ipv6": next((x for x in ips if ":" in x), None),
            "status": "online" if online else "offline",
            "lastSeen": None if online else p.get("LastSeen"),
            "conn": conn,
            "connDetail": detail,
            "latency": None,  # 本机 status 不含延迟数值
            "rx": p.get("RxBytes"),
            "tx": p.get("TxBytes"),
            "handshake": clean_ts(p.get("LastHandshake")),
            "tags": tags or ["untagged"],
            "exit": ex,
            "version": "?",
            "updateAvailable": False,
            "user": "",
            "expires": None,
            "keyExpiryDisabled": False,
            "created": clean_ts(p.get("Created")),
            "advertisedRoutes": (["0.0.0.0/0"] if ex else []),
            "enabledRoutes": p.get("PrimaryRoutes") or [],
            "sshEnabled": False,
            "derp": [],
        })

    me = status.get("Self")
    if me:
        add(me, is_self=True)
    for _key, p in (status.get("Peer") or {}).items():
        add(p)
    nodes.sort(key=lambda n: (n["status"] != "online", n["host"].lower()))
    return nodes


def fetch_nodes():
    data = api_get("/tailnet/%s/devices?fields=all" % TAILNET)
    devices = data.get("devices", []) or []

    nodes = []
    for d in devices:
        online = is_online(d)
        # tags 形如 "tag:server" -> "server"
        tags = [t.split(":", 1)[1] if ":" in t else t for t in (d.get("tags") or [])]
        ex = DETECT_EXIT and is_exit_node(d)
        if ex and "exit-node" not in tags:
            tags.append("exit-node")

        host = d.get("hostname") or (d.get("name") or "").split(".")[0] or "unknown"
        version = (d.get("clientVersion") or "?").split("-")[0]
        addrs = d.get("addresses")
        distro_raw = d.get("distro")
        if isinstance(distro_raw, dict):
            distro = " ".join(
                x for x in (distro_raw.get("name"), distro_raw.get("version")) if x
            )
        else:
            distro = distro_raw or ""

        nodes.append({
            "host": host,
            "name": (d.get("name") or host).rstrip("."),
            "os": norm_os(d.get("os")),
            "distro": distro,
            "ip": pick_ip(addrs),
            "ipv6": pick_ipv6(addrs),
            "status": "online" if online else "offline",
            "lastSeen": None if online else d.get("lastSeen"),  # ISO 字符串
            "conn": None,        # 下方用本机 status 叠加 direct/relay
            "connDetail": None,
            "latency": pick_latency(d) if online else None,
            "rx": None, "tx": None, "handshake": None,  # 下方用本机 status 叠加
            "tags": tags or ["untagged"],
            "exit": ex,
            "version": version,
            "updateAvailable": bool(d.get("updateAvailable")),
            "user": d.get("user") or "",
            "expires": None if d.get("keyExpiryDisabled") else d.get("expires"),
            "keyExpiryDisabled": bool(d.get("keyExpiryDisabled")),
            "created": d.get("created"),
            "advertisedRoutes": d.get("advertisedRoutes") or [],
            "enabledRoutes": d.get("enabledRoutes") or [],
            "sshEnabled": bool(d.get("sshEnabled")),
            "derp": derp_list(d),
        })

    # 用本机 `tailscale status --json` 叠加真实路径 + rx/tx + 握手时间
    peer_map = local_peer_map(get_local_status())
    if peer_map:
        for n in nodes:
            info = peer_map.get(n["ip"])
            if not info:
                continue
            if info["conn"]:
                n["conn"] = info["conn"]
                n["connDetail"] = info["detail"]
            n["rx"] = info.get("rx")
            n["tx"] = info.get("tx")
            n["handshake"] = info.get("handshake")

    # 在线优先，其次按主机名排序
    nodes.sort(key=lambda n: (n["status"] != "online", n["host"].lower()))
    return nodes


def compute_nodes():
    """返回 (source, nodes)。有 API Key 用 Admin API(+本机路径叠加)；否则退回纯本机；再否则 None。"""
    if API_KEY:
        return "live", fetch_nodes()
    local = build_from_local()
    if local is not None:
        return "local", local
    return "mock", None


def get_cached():
    now = time.time()
    if _cache["data"] is not None and now - _cache["t"] < CACHE_TTL:
        return _cache["data"]
    result = compute_nodes()
    _cache["t"] = now
    _cache["data"] = result
    return result


# ------------------------------------------------------------------
# HTTP server
# ------------------------------------------------------------------
CONTENT_TYPES = {
    ".html": "text/html",
    ".js": "application/javascript",
    ".css": "text/css",
    ".svg": "image/svg+xml",
    ".ico": "image/x-icon",
    ".json": "application/json",
}


class Handler(BaseHTTPRequestHandler):
    server_version = "TSMonitor/1.0"

    def _send(self, code, body, ctype="application/json"):
        data = body.encode("utf-8") if isinstance(body, str) else body
        self.send_response(code)
        self.send_header("Content-Type", ctype + "; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(data)

    def _json(self, code, obj):
        self._send(code, json.dumps(obj, ensure_ascii=False), "application/json")

    def do_GET(self):
        path = self.path.split("?", 1)[0]

        if path == "/api/nodes":
            self.handle_api_nodes()
            return

        self.serve_static(path)

    do_HEAD = do_GET

    def handle_api_nodes(self):
        try:
            source, nodes = get_cached()
            if nodes is None:
                self._json(200, {
                    "source": "mock",
                    "tailnet": TAILNET,
                    "nodes": [],
                    "error": "未配置 TS_API_KEY，且本机无可用的 tailscale CLI",
                })
                return
            self._json(200, {"source": source, "tailnet": TAILNET, "nodes": nodes})
        except urllib.error.HTTPError as e:
            detail = ""
            try:
                detail = e.read().decode("utf-8", "ignore")[:300]
            except Exception:
                pass
            self._json(200, {
                "source": "error",
                "error": "Tailscale API HTTP %s" % e.code,
                "detail": detail,
            })
        except Exception as e:
            self._json(200, {"source": "error", "error": str(e)})

    def serve_static(self, path):
        rel = "index.html" if path in ("/", "") else path.lstrip("/")
        try:
            target = (BASE_DIR / rel).resolve()
            target.relative_to(BASE_DIR)  # 防目录穿越
        except Exception:
            self._send(403, "403 forbidden", "text/plain")
            return
        if not target.is_file():
            self._send(404, "404 not found", "text/plain")
            return
        ctype = CONTENT_TYPES.get(target.suffix.lower(), "application/octet-stream")
        self._send(200, target.read_bytes(), ctype)

    def log_message(self, fmt, *args):
        # 安静一些：只记录非静态请求
        if "/api/" in self.path:
            print("[%s] %s %s" % (self.log_date_time_string(), self.command, self.path))


def main():
    key_state = "configured" if API_KEY else "NOT set"
    ts_bin = find_tailscale() if LOCAL_ENABLED else None
    if not LOCAL_ENABLED:
        local_state = "disabled (TS_LOCAL=0)"
    elif ts_bin:
        local_state = "%s (direct/relay enabled)" % ts_bin
    else:
        local_state = "tailscale CLI not found"
    if API_KEY:
        mode = "live (Admin API + local paths)"
    elif ts_bin:
        mode = "local (tailscale CLI only)"
    else:
        mode = "mock (frontend demo data)"
    print("=" * 52)
    print("  TAILSCALE NODE MONITOR - backend proxy")
    print("=" * 52)
    print("  URL         : http://localhost:%d" % PORT)
    print("  Data source : %s" % mode)
    print("  Tailnet     : %s" % TAILNET)
    print("  API Key     : %s" % key_state)
    print("  Local CLI   : %s" % local_state)
    print("  Exit detect : %s" % ("on" if DETECT_EXIT else "off"))
    print("  Cache TTL   : %ss" % CACHE_TTL)
    if CA_BUNDLE:
        print("  CA bundle   : %s" % CA_BUNDLE)
    if INSECURE:
        print("  !! WARNING  : TLS verification DISABLED (TS_INSECURE=1)")
    print("=" * 52)
    print("  Ctrl+C to stop")
    server = ThreadingHTTPServer(("0.0.0.0", PORT), Handler)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n已停止。")
        server.server_close()


if __name__ == "__main__":
    main()
