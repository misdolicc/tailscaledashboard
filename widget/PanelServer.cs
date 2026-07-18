// ==================================================================
// PanelServer — 控制面板内置后端（server.py 的 C# 移植）
// ------------------------------------------------------------------
// 职责与 server.py 对齐：
//   /            -> index.html（磁盘副本优先，其次编译内嵌资源）
//   /api/nodes   -> 归一化节点列表，source 二选一自动降级：
//       live  : Admin API devices?fields=all + 本机 CLI 叠加 direct/relay
//       local : 无 API Key 时仅用本机 tailscale status --json
//       都不可用时返回 source=error，前端显示离线遮罩
//
// 差异（有意为之）：
//   - 绑定 127.0.0.1 而非 0.0.0.0：仅本机访问，避免防火墙弹窗
//   - 不支持 TS_CA_BUNDLE / TS_LOCAL / TS_TAILSCALE_BIN（需要请用 archive/server.py）
// ==================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace TsWidget
{
    class PanelServer
    {
        // ---- 配置（.env 或环境变量，环境变量优先）----
        public static int Port = 8787;
        static string apiKey = "";
        static string tailnet = "-";
        static bool detectExit = true;
        static double cacheTtl = 5;
        static bool insecure = false;

        const string ApiBase = "https://api.tailscale.com/api/v2";
        static readonly string[] ExitRoutes = { "0.0.0.0/0", "::/0" };

        TcpListener listener;
        volatile bool running;

        static readonly object cacheLock = new object();
        static DateTime cacheAt = DateTime.MinValue;
        static string cacheJson;

        public bool IsRunning { get { return running; } }

        // ------------------------------------------------------------
        // .env 加载：exe 目录优先，其次上级目录（项目根）
        // ------------------------------------------------------------
        public static void LoadEnv()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Dictionary<string, string> f = new Dictionary<string, string>();
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] cands = {
                Path.Combine(baseDir, ".env"),
                Path.GetFullPath(Path.Combine(baseDir, "..", ".env"))
            };
            foreach (string p in cands)
            {
                try
                {
                    if (!File.Exists(p)) continue;
                    foreach (string raw in File.ReadAllLines(p, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line == "" || line.StartsWith("#")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim().Trim('"').Trim('\'');
                        if (!f.ContainsKey(k)) f[k] = v;
                    }
                    break;   // 找到第一个 .env 即止，与 server.py 单文件语义一致
                }
                catch { }
            }
            apiKey = EnvOr("TS_API_KEY", f, "");
            tailnet = EnvOr("TS_TAILNET", f, "-");
            if (tailnet == "") tailnet = "-";
            int port;
            if (int.TryParse(EnvOr("PORT", f, "8787"), out port) && port > 0) Port = port;
            detectExit = EnvOr("TS_DETECT_EXIT", f, "1") != "0";
            double ttl;
            if (double.TryParse(EnvOr("TS_CACHE_TTL", f, "5"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out ttl)) cacheTtl = ttl;
            insecure = EnvOr("TS_INSECURE", f, "") == "1";
        }

        static string EnvOr(string key, Dictionary<string, string> file, string def)
        {
            string v = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrEmpty(v)) return v.Trim();
            return file.TryGetValue(key, out v) ? v : def;
        }

        // ------------------------------------------------------------
        // 生命周期
        // ------------------------------------------------------------
        public bool Start()
        {
            if (running) return true;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Start();
            }
            catch { listener = null; return false; }   // 端口被占（如 server.py 已运行）
            running = true;
            Thread t = new Thread(AcceptLoop);
            t.IsBackground = true;
            t.Start();
            return true;
        }

        public void Stop()
        {
            running = false;
            try { if (listener != null) listener.Stop(); } catch { }
            listener = null;
        }

        void AcceptLoop()
        {
            while (running)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch { break; }   // Stop() 会让 Accept 抛异常退出
                ThreadPool.QueueUserWorkItem(delegate { Handle(c); });
            }
        }

        // ------------------------------------------------------------
        // 极简 HTTP/1.1：GET/HEAD、Connection: close
        // ------------------------------------------------------------
        void Handle(TcpClient c)
        {
            try
            {
                using (c)
                using (NetworkStream ns = c.GetStream())
                {
                    c.ReceiveTimeout = 10000;
                    c.SendTimeout = 30000;
                    string reqLine = ReadRequestLine(ns);
                    if (reqLine == null) return;
                    string[] parts = reqLine.Split(' ');
                    if (parts.Length < 2) return;
                    string method = parts[0];
                    bool head = method == "HEAD";
                    string path = parts[1].Split('?')[0];

                    if (method != "GET" && method != "HEAD")
                        Write(ns, 405, "text/plain", Encoding.UTF8.GetBytes("405 method not allowed"), head);
                    else if (path == "/api/nodes")
                        Write(ns, 200, "application/json", Encoding.UTF8.GetBytes(GetNodesJson()), head);
                    else if (path == "/api/acl")
                        Write(ns, 200, "application/json", Encoding.UTF8.GetBytes(GetAclJson()), head);
                    else if (path == "/" || path == "/index.html")
                        Write(ns, 200, "text/html", GetIndexHtml(), head);
                    else
                        Write(ns, 404, "text/plain", Encoding.UTF8.GetBytes("404 not found"), head);
                }
            }
            catch { }
        }

        static string ReadRequestLine(NetworkStream ns)
        {
            // 读到空行（头部结束）为止，只关心第一行；上限 16KB 防滥用
            MemoryStream ms = new MemoryStream();
            byte[] buf = new byte[1024];
            while (ms.Length < 16384)
            {
                int n = ns.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
                string s = Encoding.ASCII.GetString(ms.ToArray());
                if (s.Contains("\r\n\r\n") || s.Contains("\n\n"))
                {
                    int end = s.IndexOf('\n');
                    return end > 0 ? s.Substring(0, end).TrimEnd('\r') : null;
                }
            }
            return null;
        }

        static void Write(NetworkStream ns, int code, string ctype, byte[] body, bool headOnly)
        {
            string status = code == 200 ? "200 OK" : code == 404 ? "404 Not Found" : "405 Method Not Allowed";
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append("\r\n");
            sb.Append("Content-Type: ").Append(ctype).Append("; charset=utf-8\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            sb.Append("Cache-Control: no-store\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] hdr = Encoding.ASCII.GetBytes(sb.ToString());
            ns.Write(hdr, 0, hdr.Length);
            if (!headOnly) ns.Write(body, 0, body.Length);
        }

        // ------------------------------------------------------------
        // index.html：磁盘副本优先（exe 目录、上级目录），其次内嵌资源
        // ------------------------------------------------------------
        static byte[] GetIndexHtml()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] cands = {
                Path.Combine(baseDir, "index.html"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "index.html"))
            };
            foreach (string p in cands)
                try { if (File.Exists(p)) return File.ReadAllBytes(p); } catch { }
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("index.html"))
                {
                    if (s != null)
                    {
                        MemoryStream ms = new MemoryStream();
                        s.CopyTo(ms);
                        return ms.ToArray();
                    }
                }
            }
            catch { }
            return Encoding.UTF8.GetBytes("<h1>index.html missing</h1>");
        }

        // ------------------------------------------------------------
        // /api/nodes（带缓存；锁内计算避免并发重复拉取）
        // ------------------------------------------------------------
        static string GetNodesJson()
        {
            lock (cacheLock)
            {
                if (cacheJson != null && (DateTime.UtcNow - cacheAt).TotalSeconds < cacheTtl)
                    return cacheJson;
                string json = ComputeJson();
                cacheAt = DateTime.UtcNow;
                cacheJson = json;
                return json;
            }
        }

        // ------------------------------------------------------------
        // /api/acl：Admin API ACL 策略原样透传（60s 缓存）。
        // Accept: application/json 让 Admin API 返回标准 JSON 而非 HuJSON。
        // 无 Key / 请求失败返回 {"error": "..."}，前端据此静默禁用互访高亮。
        // ------------------------------------------------------------
        static readonly object aclLock = new object();
        static DateTime aclAt = DateTime.MinValue;
        static string aclJson;

        static string GetAclJson()
        {
            lock (aclLock)
            {
                if (aclJson != null && (DateTime.UtcNow - aclAt).TotalSeconds < 60)
                    return aclJson;
                string json;
                if (apiKey == "")
                    json = "{\"error\":\"no API key\"}";
                else
                {
                    try
                    {
                        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ApiBase + "/tailnet/" + tailnet + "/acl");
                        req.Headers["Authorization"] = "Bearer " + apiKey;
                        req.Accept = "application/json";
                        req.Timeout = 15000;
                        req.ReadWriteTimeout = 15000;
                        if (insecure) req.ServerCertificateValidationCallback = delegate { return true; };
                        using (WebResponse resp = req.GetResponse())
                        using (StreamReader rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                            json = rd.ReadToEnd();
                    }
                    catch (Exception e)
                    {
                        JavaScriptSerializer ser = new JavaScriptSerializer();
                        json = "{\"error\":" + ser.Serialize(e.Message) + "}";
                    }
                }
                aclAt = DateTime.UtcNow;
                aclJson = json;
                return json;
            }
        }

        static string ComputeJson()
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 32 * 1024 * 1024;
            Dictionary<string, object> resp = new Dictionary<string, object>();
            if (apiKey != "")
            {
                try
                {
                    resp["source"] = "live";
                    resp["tailnet"] = tailnet;
                    resp["nodes"] = FetchLive(ser);
                }
                catch (WebException we)
                {
                    resp.Clear();
                    resp["source"] = "error";
                    HttpWebResponse hr = we.Response as HttpWebResponse;
                    if (hr != null)
                    {
                        resp["error"] = "Tailscale API HTTP " + (int)hr.StatusCode;
                        try
                        {
                            using (StreamReader rd = new StreamReader(hr.GetResponseStream(), Encoding.UTF8))
                            {
                                string detail = rd.ReadToEnd();
                                resp["detail"] = detail.Length > 300 ? detail.Substring(0, 300) : detail;
                            }
                        }
                        catch { }
                    }
                    else resp["error"] = we.Message;
                }
                catch (Exception e)
                {
                    resp.Clear();
                    resp["source"] = "error";
                    resp["error"] = e.Message;
                }
            }
            else
            {
                List<Dictionary<string, object>> local = BuildFromLocal(ser);
                if (local != null)
                {
                    resp["source"] = "local";
                    resp["tailnet"] = tailnet;
                    resp["nodes"] = local;
                }
                else
                {
                    resp["source"] = "error";
                    resp["error"] = "TS_API_KEY not set and no usable tailscale CLI found";
                }
            }
            return ser.Serialize(resp);
        }

        // ------------------------------------------------------------
        // live：Admin API + 本机 CLI 叠加
        // ------------------------------------------------------------
        static List<Dictionary<string, object>> FetchLive(JavaScriptSerializer ser)
        {
            Dictionary<string, object> data = ApiGet(ser, "/tailnet/" + tailnet + "/devices?fields=all");
            object[] devices = (data != null ? Arr(data, "devices") : null) ?? new object[0];

            // 本机 tailscale status --json：其 Online 对本机可见的 peer 最准，
            // 同时提供 direct/relay、rx/tx、握手时间的叠加数据
            Dictionary<string, Dictionary<string, object>> peerMap = LocalPeerMap(ser);

            List<Dictionary<string, object>> nodes = new List<Dictionary<string, object>>();
            foreach (object o in devices)
            {
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d == null) continue;
                object[] addrs = Arr(d, "addresses");
                string ip = PickIp(addrs);
                Dictionary<string, object> li;
                peerMap.TryGetValue(ip, out li);
                bool online = IsOnline(d)
                    || (li != null && li["online"] is bool && (bool)li["online"]);
                List<string> tags = CleanTags(Arr(d, "tags"));
                List<string> aclTags = new List<string>(tags);   // 真实 ACL 身份 tag（合成 exit-node/untagged 之前）
                bool ex = detectExit && IsExitNode(d);
                if (ex && !tags.Contains("exit-node")) tags.Add("exit-node");

                string name = Str(d, "name");
                string host = Str(d, "hostname");
                if (host == "") host = name.Split('.')[0];
                if (host == "") host = "unknown";
                string version = Str(d, "clientVersion");
                version = (version == "" ? "?" : version).Split('-')[0];
                string distro = "";
                object distroRaw;
                d.TryGetValue("distro", out distroRaw);
                Dictionary<string, object> distroD = distroRaw as Dictionary<string, object>;
                if (distroD != null)
                {
                    string dn = Str(distroD, "name"), dv = Str(distroD, "version");
                    distro = (dn + " " + dv).Trim();
                }
                else distro = distroRaw as string ?? "";

                Dictionary<string, object> n = new Dictionary<string, object>();
                n["host"] = host;
                n["name"] = (name == "" ? host : name).TrimEnd('.');
                n["os"] = NormOs(Str(d, "os"));
                n["distro"] = distro;
                n["ip"] = ip;
                n["ipv6"] = PickIpv6(addrs);
                n["status"] = online ? "online" : "offline";
                n["lastSeen"] = online ? null : Get(d, "lastSeen");
                n["conn"] = null;          // 下方用本机 status 叠加 direct/relay
                n["connDetail"] = null;
                n["latency"] = online ? PickLatency(d) : null;
                n["rx"] = null; n["tx"] = null; n["handshake"] = null;
                n["tags"] = tags.Count > 0 ? tags : new List<string> { "untagged" };
                n["aclTags"] = aclTags;
                n["exit"] = ex;
                n["version"] = version;
                n["updateAvailable"] = Bool(d, "updateAvailable");
                n["user"] = Str(d, "user");
                n["expires"] = Bool(d, "keyExpiryDisabled") ? null : Get(d, "expires");
                n["keyExpiryDisabled"] = Bool(d, "keyExpiryDisabled");
                n["created"] = Get(d, "created");
                n["advertisedRoutes"] = Arr(d, "advertisedRoutes") ?? new object[0];
                n["enabledRoutes"] = Arr(d, "enabledRoutes") ?? new object[0];
                n["sshEnabled"] = Bool(d, "sshEnabled");
                n["derp"] = DerpList(d, 6);
                nodes.Add(n);
            }

            // 叠加真实路径 + rx/tx + 握手时间
            foreach (Dictionary<string, object> n in nodes)
            {
                Dictionary<string, object> info;
                string ip = n["ip"] as string ?? "";
                if (!peerMap.TryGetValue(ip, out info)) continue;
                if (info["conn"] != null)
                {
                    n["conn"] = info["conn"];
                    n["connDetail"] = info["detail"];
                }
                n["rx"] = info["rx"];
                n["tx"] = info["tx"];
                n["handshake"] = info["handshake"];
            }

            SortNodes(nodes);
            return nodes;
        }

        static Dictionary<string, object> ApiGet(JavaScriptSerializer ser, string path)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ApiBase + path);
            req.Headers["Authorization"] = "Bearer " + apiKey;
            req.Accept = "application/json";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            if (insecure) req.ServerCertificateValidationCallback = delegate { return true; };
            using (WebResponse resp = req.GetResponse())
            using (StreamReader rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return ser.DeserializeObject(rd.ReadToEnd()) as Dictionary<string, object>;
        }

        // ------------------------------------------------------------
        // local：仅本机 tailscale status --json
        // ------------------------------------------------------------
        static List<Dictionary<string, object>> BuildFromLocal(JavaScriptSerializer ser)
        {
            Dictionary<string, object> status = LocalStatus(ser);
            if (status == null) return null;
            List<Dictionary<string, object>> nodes = new List<Dictionary<string, object>>();

            object selfO;
            status.TryGetValue("Self", out selfO);
            Dictionary<string, object> self = selfO as Dictionary<string, object>;
            if (self != null) nodes.Add(LocalNode(self, true));

            object peersO;
            status.TryGetValue("Peer", out peersO);
            Dictionary<string, object> peers = peersO as Dictionary<string, object>;
            if (peers != null)
                foreach (KeyValuePair<string, object> kv in peers)
                {
                    Dictionary<string, object> p = kv.Value as Dictionary<string, object>;
                    if (p != null) nodes.Add(LocalNode(p, false));
                }

            SortNodes(nodes);
            return nodes;
        }

        static Dictionary<string, object> LocalNode(Dictionary<string, object> p, bool isSelf)
        {
            bool online = isSelf || Bool(p, "Online");
            string conn = null, detail = null;
            if (isSelf) { conn = "local"; detail = "this device"; }
            else
            {
                string cur = Str(p, "CurAddr"), relay = Str(p, "Relay");
                if (cur != "") { conn = "direct"; detail = cur; }
                else if (relay != "") { conn = "relay"; detail = relay; }
            }
            List<string> tags = CleanTags(Arr(p, "Tags"));
            List<string> aclTags = new List<string>(tags);   // 真实 ACL 身份 tag（合成前）
            bool ex = Bool(p, "ExitNodeOption");
            if (ex && !tags.Contains("exit-node")) tags.Add("exit-node");
            object[] ips = Arr(p, "TailscaleIPs");
            string host = Str(p, "HostName");
            if (host == "") host = "unknown";
            string dns = Str(p, "DNSName").TrimEnd('.');

            Dictionary<string, object> n = new Dictionary<string, object>();
            n["host"] = host;
            n["name"] = dns == "" ? host : dns;
            n["os"] = NormOs(Str(p, "OS"));
            n["distro"] = "";
            n["ip"] = PickIp(ips);
            n["ipv6"] = PickIpv6(ips);
            n["status"] = online ? "online" : "offline";
            n["lastSeen"] = online ? null : Get(p, "LastSeen");
            n["conn"] = conn;
            n["connDetail"] = detail;
            n["latency"] = null;   // 本机 status 不含延迟数值
            n["rx"] = Get(p, "RxBytes");
            n["tx"] = Get(p, "TxBytes");
            n["handshake"] = CleanTs(Str(p, "LastHandshake"));
            n["tags"] = tags.Count > 0 ? tags : new List<string> { "untagged" };
            n["aclTags"] = aclTags;
            n["exit"] = ex;
            n["version"] = "?";
            n["updateAvailable"] = false;
            n["user"] = "";
            n["expires"] = null;
            n["keyExpiryDisabled"] = false;
            n["created"] = CleanTs(Str(p, "Created"));
            n["advertisedRoutes"] = ex ? new object[] { "0.0.0.0/0" } : new object[0];
            n["enabledRoutes"] = Arr(p, "PrimaryRoutes") ?? new object[0];
            n["sshEnabled"] = false;
            n["derp"] = new object[0];
            return n;
        }

        // 按 IPv4 建 { ip: {conn, detail, rx, tx, handshake} }，供 live 列表叠加
        static Dictionary<string, Dictionary<string, object>> LocalPeerMap(JavaScriptSerializer ser)
        {
            Dictionary<string, Dictionary<string, object>> m =
                new Dictionary<string, Dictionary<string, object>>();
            Dictionary<string, object> status = LocalStatus(ser);
            if (status == null) return m;

            object selfO;
            status.TryGetValue("Self", out selfO);
            Dictionary<string, object> self = selfO as Dictionary<string, object>;
            if (self != null)
            {
                string ip = PickIp(Arr(self, "TailscaleIPs"));
                if (ip.StartsWith("100.")) m[ip] = PeerEntry(self, "local", "this device", true);
            }
            object peersO;
            status.TryGetValue("Peer", out peersO);
            Dictionary<string, object> peers = peersO as Dictionary<string, object>;
            if (peers != null)
                foreach (KeyValuePair<string, object> kv in peers)
                {
                    Dictionary<string, object> p = kv.Value as Dictionary<string, object>;
                    if (p == null) continue;
                    string conn = null, detail = null;
                    string cur = Str(p, "CurAddr"), relay = Str(p, "Relay");
                    if (cur != "") { conn = "direct"; detail = cur; }
                    else if (relay != "") { conn = "relay"; detail = relay; }
                    string ip = PickIp(Arr(p, "TailscaleIPs"));
                    if (ip.StartsWith("100.")) m[ip] = PeerEntry(p, conn, detail, Bool(p, "Online"));
                }
            return m;
        }

        static Dictionary<string, object> PeerEntry(Dictionary<string, object> p, string conn, string detail, bool online)
        {
            Dictionary<string, object> e = new Dictionary<string, object>();
            e["conn"] = conn;
            e["detail"] = detail;
            e["online"] = online;
            e["rx"] = Get(p, "RxBytes");
            e["tx"] = Get(p, "TxBytes");
            e["handshake"] = CleanTs(Str(p, "LastHandshake"));
            return e;
        }

        static Dictionary<string, object> LocalStatus(JavaScriptSerializer ser)
        {
            string json = WidgetForm.RunTailscaleCli();
            if (json == null) return null;
            try { return ser.DeserializeObject(json) as Dictionary<string, object>; }
            catch { return null; }
        }

        // ------------------------------------------------------------
        // 字段处理（与 server.py 同名函数一一对应）
        // ------------------------------------------------------------
        static string NormOs(string raw)
        {
            string o = (raw ?? "").ToLowerInvariant();
            if (o.Contains("win")) return "windows";
            if (o.Contains("mac") || o.Contains("darwin")) return "macos";
            if (o == "ios" || o.Contains("iphone") || o.Contains("ipad")) return "ios";
            if (o.Contains("android")) return "android";
            if (o.Contains("linux") || o.Contains("freebsd") || o.Contains("openbsd")) return "linux";
            return "unknown";
        }

        static string PickIp(object[] addrs)
        {
            if (addrs == null || addrs.Length == 0) return "—";
            foreach (object a in addrs)
            {
                string s = a as string;
                if (s != null && s.StartsWith("100.")) return s;
            }
            return addrs[0] as string ?? "—";
        }

        static object PickIpv6(object[] addrs)
        {
            if (addrs == null) return null;
            foreach (object a in addrs)
            {
                string s = a as string;
                if (s != null && s.Contains(":")) return s;
            }
            return null;
        }

        // clientConnectivity.latency 中取代表性延迟：优先 preferred DERP，否则最小值
        static object PickLatency(Dictionary<string, object> dev)
        {
            Dictionary<string, object> lat = LatencyMap(dev);
            if (lat == null) return null;
            double? best = null;
            foreach (KeyValuePair<string, object> kv in lat)
            {
                Dictionary<string, object> info = kv.Value as Dictionary<string, object>;
                if (info == null || !info.ContainsKey("latencyMs")) continue;
                double ms = Convert.ToDouble(info["latencyMs"], CultureInfo.InvariantCulture);
                if (Bool(info, "preferred")) return (int)Math.Round(ms);
                if (best == null || ms < best.Value) best = ms;
            }
            return best == null ? null : (object)(int)Math.Round(best.Value);
        }

        static object DerpList(Dictionary<string, object> dev, int limit)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            Dictionary<string, object> lat = LatencyMap(dev);
            if (lat != null)
                foreach (KeyValuePair<string, object> kv in lat)
                {
                    Dictionary<string, object> info = kv.Value as Dictionary<string, object>;
                    if (info == null || !info.ContainsKey("latencyMs")) continue;
                    Dictionary<string, object> row = new Dictionary<string, object>();
                    row["region"] = kv.Key;
                    row["ms"] = Math.Round(Convert.ToDouble(info["latencyMs"], CultureInfo.InvariantCulture), 1);
                    row["preferred"] = Bool(info, "preferred");
                    rows.Add(row);
                }
            rows.Sort(delegate (Dictionary<string, object> a, Dictionary<string, object> b)
            {
                return ((double)a["ms"]).CompareTo((double)b["ms"]);
            });
            if (rows.Count > limit) rows.RemoveRange(limit, rows.Count - limit);
            return rows;
        }

        static Dictionary<string, object> LatencyMap(Dictionary<string, object> dev)
        {
            object ccO;
            dev.TryGetValue("clientConnectivity", out ccO);
            Dictionary<string, object> cc = ccO as Dictionary<string, object>;
            if (cc == null) return null;
            object latO;
            cc.TryGetValue("latency", out latO);
            return latO as Dictionary<string, object>;
        }

        static object CleanTs(string iso)
        {
            if (string.IsNullOrEmpty(iso) || iso.StartsWith("0001-01-01")) return null;
            return iso;
        }

        static bool SeenRecently(string iso, double secs)
        {
            if (string.IsNullOrEmpty(iso)) return false;
            try
            {
                DateTime t = DateTime.Parse(iso, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                return (DateTime.UtcNow - t).TotalSeconds <= secs;
            }
            catch { return false; }
        }

        // connectedToControl 仅在为 true 时可信——实测大量在线设备该字段为 false
        // （只反映轮询瞬间是否挂着控制面连接）。false 时继续用 lastSeen 新鲜度兜底。
        static bool IsOnline(Dictionary<string, object> dev)
        {
            if (Bool(dev, "connectedToControl")) return true;
            if (Bool(dev, "online")) return true;
            return SeenRecently(Str(dev, "lastSeen"), 300);
        }

        static bool IsExitNode(Dictionary<string, object> dev)
        {
            object[] routes = Arr(dev, "advertisedRoutes");
            if (routes == null) return false;
            foreach (object r in routes)
                foreach (string er in ExitRoutes)
                    if ((r as string) == er) return true;
            return false;
        }

        // "tag:server" -> "server"
        static List<string> CleanTags(object[] raw)
        {
            List<string> tags = new List<string>();
            if (raw != null)
                foreach (object t in raw)
                {
                    string s = t as string;
                    if (s == null) continue;
                    int c = s.IndexOf(':');
                    tags.Add(c >= 0 ? s.Substring(c + 1) : s);
                }
            return tags;
        }

        static void SortNodes(List<Dictionary<string, object>> nodes)
        {
            nodes.Sort(delegate (Dictionary<string, object> a, Dictionary<string, object> b)
            {
                bool ao = (string)a["status"] == "online", bo = (string)b["status"] == "online";
                if (ao != bo) return ao ? -1 : 1;
                return string.Compare((string)a["host"], (string)b["host"],
                    StringComparison.OrdinalIgnoreCase);
            });
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            d.TryGetValue(key, out v);
            return v as string ?? "";
        }

        static bool Bool(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v is bool && (bool)v;
        }

        static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            d.TryGetValue(key, out v);
            return v;
        }

        static object[] Arr(Dictionary<string, object> d, string key)
        {
            object v;
            d.TryGetValue(key, out v);
            return v as object[];
        }
    }
}
