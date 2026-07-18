# 存档

不再维护、但保留备查的历史程序。

## server.py — Python 版后端代理

已被 `widget/PanelServer.cs`（NodeWidget 内置后端）完整取代。功能对齐，另支持
`TS_CA_BUNDLE` / `TS_LOCAL` / `TS_TAILSCALE_BIN` 三个 PanelServer 没有的配置项，
需要这些时仍可使用。

注意：server.py 从**自身所在目录**托管静态文件，直接在本目录运行会找不到
`index.html`（`/api/nodes` 不受影响）。要完整运行，先把仓库根的 `index.html`
复制到本目录。

## AiWidget — AI 在线状态小卡片

独立桌面小组件，每 5s 探测 Ollama 地址（默认 `http://100.95.108.16:11434`），
显示"AI已上线/AI离线"。构建：`build-ai.cmd`（Windows 自带 csc）。
其功能已并入 `docs/DESIGN-netcheck.md` 的 NetCheck 方案（待实现）。
