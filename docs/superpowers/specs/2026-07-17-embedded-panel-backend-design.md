# NodeWidget 内置控制面板后端 — 设计方案

日期:2026-07-17
状态:已确认(用户在三方案中选择"完整移植到 C#")

## 需求

把网页控制面板的后端内置进 NodeWidget.exe:右键"打开控制面板"= 启动内置后端 + 弹出浏览器;取消勾选 = 关闭后端。exe 自包含,不再依赖 Python/server.py。

## 方案(用户已选)

server.py 的 live + local 两种数据源完整移植到 C#,新文件 `widget/PanelServer.cs`;index.html 编译时经 `csc /res:` 内嵌进 exe(运行时磁盘副本优先,便于改前端不重编译)。落选方案:exe 托管 python 子进程(依赖 Python)、仅内置 local 模式(网页缺延迟/版本/到期数据)。

## 架构

- **HTTP 服务**:TcpListener 手写极简 HTTP/1.1(GET/HEAD,Connection: close),绑定 **127.0.0.1**(与 server.py 的 0.0.0.0 不同——避免防火墙弹窗,仅本机访问)。路由仅 `/`(index.html)与 `/api/nodes`。
- **数据构建**:移植 fetch_nodes(Admin API `devices?fields=all` + 本机 CLI 叠加 direct/relay/rx/tx/握手)、build_from_local(纯 CLI)、5 秒缓存;JSON 字段名与 server.py 逐一对齐,前端无感。
- **配置**:读 exe 目录及其上级的 `.env`(环境变量优先),支持 TS_API_KEY / TS_TAILNET / PORT / TS_DETECT_EXIT / TS_CACHE_TTL / TS_INSECURE。不支持(留给 server.py):TS_CA_BUNDLE、TS_LOCAL、TS_TAILSCALE_BIN。
- **TLS**:HttpWebRequest 走 Windows 证书库(本机的拦截代理根证书已在库中,预期无需 TS_INSECURE;若设置了则仅对 API 请求禁用校验)。强制 Tls12。
- **生命周期**:菜单项"打开控制面板"改为可勾选——未勾选点击 → Start()+开浏览器+打勾;已勾选点击 → Stop()+去勾。状态存 widget.ini(`panel=`),启动时若 panel=1 静默恢复后端(不弹浏览器)。窗体关闭时 Stop()。端口被占(如 server.py 已在跑)→ Start() 返回 false,不打勾,仍开浏览器(用外部后端)。
- **联动**:widget 自身轮询 localhost:PORT/api/nodes,后端开启后头部数据源自动变 LIVE。

## 验证

编译后以 panel=1 启动:curl /api/nodes 应返回 source=live 且含 latency/version 字段;curl / 应返回 index.html;widget 头部显示 LIVE;取消勾选后端口应释放。
