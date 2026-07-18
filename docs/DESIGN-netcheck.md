# 设计方案：NetCheck — 桌面网络联通检测卡

> 状态：**待确认，未开工**。确认后实现为 `widget/NetWidget.cs`（同目录、同构建方式）。

---

## 一、你机器的实际配置（已探测，方案依据）

| 服务 | 实测形态 | 可靠的检测入口 |
|---|---|---|
| **Tailscale** | `tailscaled` 服务 + CLI，BackendState=Running，SelfOnline=True，IP 100.74.92.44 | `tailscale status --json`（已在 NodeWidget 验证过） |
| **Clash Verge** | `clash-verge`(GUI) + `verge-mihomo`(内核)，**只监听混合端口 7897**，外部控制器(9090)未开放 | 经 `127.0.0.1:7897` 代理发探测请求（实测 204 · 598ms ✓） |
| **RustDesk** | 3 个进程 + Windows 服务 `RustDesk`(Running/自启)，**无本地监听端口**（未开直连 IP 访问） | 查服务状态 + 进程存在性（端口探测不可用） |
| 直连外网 | msftconnecttest 可达（实测 200 · 809ms） | HTTP 探测作为基线行 |

结论：三个服务的检测方法**各不相同**（CLI / 代理请求 / 服务查询），不能用一个通用的"ping 端口"打发，这正是方案的核心。

---

## 二、检测项设计（每行一个，语义从严）

| 行 | 判定逻辑 | 绿 | 黄 | 红 | 右侧细节 |
|---|---|---|---|---|---|
| **Internet** | GET `msftconnecttest.com/connecttest.txt`（可配） | 有响应 | — | 超时/拒绝 | 延迟 ms |
| **Tailscale** | `tailscale status --json` | Running 且 SelfOnline | Running 但未登录/离线 | CLI 不存在或 Stopped | 本机 100.x IP |
| **Clash Verge** | 经 `127.0.0.1:7897` 代理 GET `gstatic.com/generate_204` | 204（**代理链路真通**） | 7897 端口通但代理请求失败（内核活着、出口断） | 端口不通 | 延迟 ms |
| **RustDesk** | 服务 `RustDesk` 状态 + rustdesk 进程 | 服务 Running 且有进程 | 服务在、进程不在（或反之） | 都没有 | 服务状态 |
| **AI (Ollama)** | 现有逻辑：`100.95.108.16:11434` 任何 HTTP 响应 | 有响应 | — | 连不通 | 延迟 ms |

- 绿=真正可用，黄=半死（最有排障价值的状态），红=不可用
- **一眼原则**：全绿时整卡安静（大部分是暗色文字）；任何黄/红行自己跳出来

## 三、UI 布局（沿用 EMBER + 直角 + 发丝线）

```
┌──────────────────────────────┐
│ NET · 14:22:05        5/5 OK │   ← 头行：时间 + 汇总（同 NodeWidget 风格）
│ ──────────────────────────── │
│ ● Internet            812ms  │
│ ● Tailscale     100.74.92.44 │
│ ● Clash Verge         598ms  │
│ ● RustDesk         running   │
│ ● AI               11434 ok  │
└──────────────────────────────┘
```
- 宽 ~240px，行高 ~26px，总高随行数自适应（5 行约 190px）
- 状态灯：绿呼吸（各自相位）/ 黄常亮 / 红常亮
- 名称白字（异常时变红/黄），细节右对齐暗字

## 四、技术方案

- **单文件 `NetWidget.cs`**，同 `build.cmd` 方式用系统自带 csc 编译，单 exe 零依赖（预计 ~20KB / 内存 ~33MB）
- 每个检测项独立跑在线程池上、各自超时（3s），互不阻塞；结果 BeginInvoke 回 UI
- **检测周期分层**：本地类（Tailscale CLI / RustDesk 服务）5s；网络类（Internet / Clash / AI）10s——经代理的探测会走一点点真实流量（每次一个 204 空响应），10s 一次足够灵敏又不扰民
- 交互复用现有模式：左键拖动（钉住锁定）、右键菜单（总在最前 / 钉在桌面 / 立即刷新 / 退出）、`netwidget.ini` 记忆位置
- **ini 可配**：`clash_port=7897`、`ai_url=…`、`internet_url=…`、各行开关（如 `check_ai=0` 隐藏该行）

## 五、待确认的点

1. **AI 行合并进来后，独立的 AiWidget 还留吗？**（建议：合并进 NetCheck，AiWidget 退役，桌面少一张卡）
2. Clash 行用"真实代理链路"判定 OK 吗？（每 10s 经代理发一个 204 空请求；若不想走代理流量可降级为只测端口，但就分不出"内核活着但出口断"了）
3. 行标签用英文（Internet/Tailscale/…，同你把 AI 卡改英文的偏好）还是中文？
4. 检测周期 5s/10s 的分层可以吗？

确认后开工。
