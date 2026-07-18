# 悬浮高亮互访设备 — 设计方案

日期:2026-07-18
状态:已确认(用户选 ACL 前端求值 + 颜色边框/箭头角标)

## 需求

网页看板:鼠标悬浮某设备卡片时,高亮所有与其可互访的设备,并区分方向——悬浮设备能访问它(出)/它能访问悬浮设备(入)/双向。

## 方案(用户已选)

ACL 策略前端求值。落选:逐设备调 ACL preview 接口(每刷新 N 个请求,慢且耗配额)、仅本机 CLI 视角(算不出任意两台设备互访)。

## 后端(PanelServer.cs)

- 新路由 `GET /api/acl`:有 API Key 时请求 Admin API `GET /tailnet/{tailnet}/acl`,带 `Accept: application/json`(拿标准 JSON,免 HuJSON 解析),60 秒缓存,原样透传;无 Key 或失败返回 `{"error": "..."}`。

## 前端求值器(index.html)

- 加载后拉 `/api/acl`,每 60 秒刷新;失败 → 矩阵置空,悬浮无高亮(静默禁用)。
- 设备身份:归属用户 user、tags、IPv4(均已在 /api/nodes)。规则集 = `acls`(action=accept)+ `grants`。
- 选择器支持:`*`;`user@…`(仅匹配该用户的未打 tag 设备);`group:`(查 groups 段);`tag:`;`autogroup:member`(未打 tag);`autogroup:tagged`(打了 tag);`autogroup:self`(仅 dst,与 src 同用户且均未打 tag);IPv4/CIDR;hosts 别名。dst 剥端口后缀,端口不参与判定。
- 不支持的选择器(autogroup:admin、ipset:、posture、via 等)按不匹配处理,控制台提示一次——宁可漏判不误判。
- nodes 或 ACL 更新后重算 N×N 方向矩阵(按 IP 对存 bool,N<100 开销可忽略)。

## 悬浮交互

- grid 事件委托 mouseover/mouseout。悬浮卡片 H 时其他卡片按矩阵加类:
  - `rel-both` 绿框发光 + 「⇄」角标(双向)
  - `rel-out` 琥珀框 + 「→」(H 能访问它)
  - `rel-in` 蓝框 + 「←」(它能访问 H)
  - `rel-none` 压暗至 30% 透明度
  - H 自身 `rel-self` 金色边框
- 移出网格清除全部类;角标 title 提示进六语字典(双向互访/可被悬浮设备访问/可访问悬浮设备 3 条);离线设备照常参与判定。

## 测试

扩展 Node 桩冒烟测试:构造含 groups/hosts/tag/user/autogroup:self/CIDR/端口后缀/grants 的策略与设备表,断言矩阵方向;六语词条完整性照旧。

## 已知限制(写入 README)

端口粒度、用户角色类 autogroup、posture/via、SSH 规则不参与判定;这些场景漏判(不高亮),不误判。ACL 求值基于 Admin API 策略文件,与实际下发的 packet filter 可能存在少数偏差。
