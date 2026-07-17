# NodeWidget 背景不透明度可调 — 设计方案

日期:2026-07-17
状态:已实现

## 需求

NodeWidget 的黑色底色(#12100c)可调透明度;要求**仅背景透明、文字/图形保持完全不透明**(用户在两个方案中明确选择了此项,排除了整窗 Form.Opacity 方案)。

## 实现方式

- 窗口加 `WS_EX_LAYERED` 扩展样式(CreateParams),改用 `UpdateLayeredWindow` 逐像素 alpha 渲染。
- 原 `OnPaint` 逻辑迁移到 `RenderScene(Graphics, w, h)`:先画进 32 位 ARGB 位图,背景 `Clear(FromArgb(bgAlphaPct*255/100, ColBg))`,其余元素保持原 alpha;再由 `Redraw()` 经 `UpdateLayeredWindow` 整帧提交。
- 分层窗口收不到 WM_PAINT,所有 `Invalidate()` 调用点改为 `Redraw()`;`OnShown` 主动提交首帧。
- 文字从 `TextRenderer`(GDI,会把 alpha 通道写 0 造成"镂空")换成 `Graphics.DrawString` + `TextRenderingHint.AntiAliasGridFit`,测量用 `MeasureString` + `GenericTypographic` 保证左右对齐一致。

## 交互与配置

- 右键菜单新增"背景不透明度"子菜单:100% / 80% / 60% / 40% / 20%,当前档位打勾,选择后立即生效并保存。
- widget.ini 新键 `bgalpha=`(百分比),读取时钳制到 [20,100];无该键默认 100,与旧版观感一致。
- 不提供 0%:alpha=0 的像素会点击穿透,背景全透后窗口无法拖动/右键,20% 保底。

## 兼容性

拖动、钉在桌面(HWND_BOTTOM)、总在最前、右键菜单均与分层窗口兼容,未改动。AiWidget 不在本次范围。

## 验证记录

实机验证(150% DPI,Win10):100% 与 40% 两档分别启动截图对比——40% 下壁纸清晰透出、文字/状态灯完全不透明、布局对齐与原版一致;菜单子项、ini 持久化(载入路径)均正常。
