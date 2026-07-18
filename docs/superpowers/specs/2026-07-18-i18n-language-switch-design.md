# 界面语言切换(i18n)— 设计方案

日期:2026-07-18
状态:已确认(用户选 6 语、范围含网页与桌面组件、语言选择器放工具栏)

## 需求

网页看板与 NodeWidget 桌面组件的界面支持语言切换。语言集 6 种:English、简体中文、日本語、Deutsch、Français、Español。默认英语。

## 方案(用户已选)

语言字典**内联**在各自程序内(index.html 内联 JS 对象、NodeWidget.cs 内联 C# 字典)。落选方案:独立语言 JSON 文件按需加载——PanelServer 只路由 `/` 与 `/api/nodes`,取不到额外文件,且破坏"单文件、file:// 可开"的特性。

## 网页(index.html)

- `I18N` 对象含 en/zh/ja/de/fr/es 六语,`t(key)` 取词,当前语言缺词回退英文;带参数文案用 `{}` 模板(如 `{n} days left`、toast 的主机名)。
- 默认 `en`;选择存 `localStorage['lang']`;切换同时更新 `<html lang>`。
- 选择器:工具栏右侧下拉 `<select>`,直角、38px 高、mono 字体,与搜索框/筛选按钮同风格;选项显示语言自名。
- 覆盖文案:页面标题、统计标签、筛选按钮、搜索占位符、离线提示(连接中/无法连接/数据源错误等)、toast(节点上线/掉线/恢复/移除)、卡片徽标(update/密钥过期)、详情弹窗全部字段名与取值(身份/连接/路由、在线/离线、永不过期/已过期/X 天后、待审批、已开启/关闭等)、相对时间 fmtLastSeen。
- 切换即时生效:重填静态文案 + 重渲染统计/网格/离线提示/已打开的弹窗。
- 不译:direct/relay/local、DERP、rx/tx、FQDN、IP、Tailscale SSH 等技术词。

## NodeWidget(C#)

- 右键菜单新增 **Language** 子菜单(6 项自名,勾选当前);默认 English,存 widget.ini `lang=`。
- 字典覆盖:菜单 8 项(总在最前/钉在桌面/隐私模式/显示设备别名/背景不透明度/立即刷新/打开控制面板/退出)+ "— 无数据 —"。切换立即更新菜单文本并重绘。
- 绘制界面(LIVE/OFFLINE 头部、`3s/5m` 离线时长、direct/relay、`n/m UP`)已语言中立,不动。
- 网页与组件的语言设置各自独立,不同步。

## 顺带修正

PanelServer 的错误信息"未配置 TS_API_KEY,且本机无可用的 tailscale CLI"改为英文(前端只翻译"数据源错误"前缀,详情透传)。存档的 server.py 不动。

## 验证

- 网页:六语依次切换,统计/筛选/卡片/弹窗/离线提示/toast 全部跟随;刷新页面语言保持;清 localStorage 后默认英语;file:// 直开不报错。
- 组件:Language 子菜单切换后菜单立即变语言;重启组件语言保持;widget.ini 出现 lang=。
