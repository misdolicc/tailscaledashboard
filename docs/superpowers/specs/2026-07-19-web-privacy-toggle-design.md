# 网页看板隐私模式开关 — 设计方案

日期:2026-07-19
状态:已确认(用户选:默认开启、眼睛图标切换、图标表示当前状态)

## 需求

网页看板(index.html)当前对所有敏感字段(主机名/系统与版本/IPv4/IPv6/用户邮箱/标签/连接明细/路由)**恒定高斯模糊**,悬停单个字段才揭示。用户希望把这层模糊做成**可开关的隐私模式**,加一个开关按钮。

桌面组件 NodeWidget 已有"隐私模式"(右键菜单,`privacy=1/0` 存 widget.ini,默认关)。本次给网页补齐同类能力,术语与其保持一致。两端设置各自独立,不同步。

## 方案(用户已选)

**CSS 根类切换,零重渲染。** 现有 `blur(html)` 辅助函数已给所有敏感字段包上 `.blur-field`。无需改动任何 JS 渲染逻辑,只在根元素(`<body>`)上加/去 `.privacy-off` 类,由 CSS 决定模糊是否生效。

落选方案:在 `blur()` 函数里按状态决定是否包裹 `.blur-field`——需要在切换时整屏重渲染节点网格与已打开弹窗,复杂且无必要。

## 行为

- **隐私开(默认)**:`.blur-field` 照旧 `filter: blur(5px)`,悬停单个字段 `filter: blur(0)` 揭示。与当前行为完全一致。
- **隐私关**:所有敏感字段明文显示,悬停不再有特殊效果。
- 装饰性 `backdrop-filter: blur()`(卡片/面板玻璃拟态)与离线整屏遮罩(`.offline-overlay`)是状态/观感效果,**不受隐私开关影响**。

## 网页改动(index.html)

### CSS(新增,置于现有 `.blur-field:hover` 规则之后以保证覆盖)
```css
.privacy-off .blur-field,
.privacy-off .blur-field:hover { filter: none; cursor: auto; }
```
说明:`.privacy-off .blur-field:hover` 与现有 `.blur-field:hover` 特异度相同,靠源码顺序取胜(本规则在后)。

### 按钮
- 工具栏(`.toolbar`)语言选择器 `#lang-sel` 之后新增 `<button id="privacy-toggle" class="privacy-toggle">`。
- 样式复用 `.lang-sel` 观感:38px 高、直角、`var(--border)` 边框、`var(--bg-panel)` 底、mono、悬停 `border-color: var(--accent-dim)`;内容为 inline SVG 眼睛图标(项目一贯用 inline SVG)。
- 两个图标(**表示当前状态**:眼睛画的是"此刻能否看见内容"):
  - 隐私**开**(内容模糊中,看不见)→ 划线闭眼图标(眼睛加一条斜杠)。
  - 隐私**关**(内容明文,看得见)→ 睁眼图标(经典眼睛轮廓)。
  - 即:闭眼=正被隐藏,睁眼=正被显示,与用户确认的"图标表示当前状态"一致。
- `aria-label`/`title` 本地化,随状态与语言更新。

### 状态与持久化(仿照现有 `lang`)
- 读:`let privacy = localStorage.getItem('privacy'); privacy = (privacy === null) ? true : privacy === '1';`——`null`(未设置)默认**开启**;存 `'1'`/`'0'`。
- `setPrivacy(on)`:`document.body.classList.toggle('privacy-off', !on)` → 写 `localStorage['privacy']` → 换图标 → 刷新按钮 `title`/`aria-label`。
- 页面加载时以读到的值调用一次 `setPrivacy`(默认开则不加 `.privacy-off`)。
- 按钮点击:`setPrivacy(!privacy)`。

### i18n(6 语各加 2 键,用于按钮 tooltip / 无障碍标签)
复用组件"隐私模式"措辞为词干,加状态后缀:

| 键 | en | zh | ja | de | fr | es |
|---|---|---|---|---|---|---|
| `privacyOn` | Privacy mode: on | 隐私模式:开 | プライバシーモード:オン | Privatsphäre-Modus: an | Mode confidentialité : activé | Modo privado: activado |
| `privacyOff` | Privacy mode: off | 隐私模式:关 | プライバシーモード:オフ | Privatsphäre-Modus: aus | Mode confidentialité : désactivé | Modo privado: desactivado |

隐私开时 `title` 取 `privacyOn`,关时取 `privacyOff`。语言切换(`setLang`)的文案刷新路径中同步更新按钮 `title`/`aria-label`(接入现有静态文案重填逻辑)。

## 数据流

按钮点击 → `setPrivacy` → 切 `body.privacy-off` 类 + 写 localStorage + 换图标 + 更新 title → CSS 即时响应。全程无节点重渲染。

## 顺带

无。不动 `blur()` 函数、不动节点渲染、不动组件、不动装饰模糊与离线遮罩。

## 验证

纯静态单文件前端,无测试框架,验证方式为浏览器手动 / 截图:

1. 默认打开(清 localStorage 后)→ 敏感字段模糊,与现状一致;按钮显示睁眼图标。
2. 点击按钮 → 全部敏感字段变明文;按钮变划线闭眼图标。
3. 再点 → 恢复模糊;悬停单字段仍可揭示。
4. 刷新页面 → 上次隐私状态保持(localStorage)。
5. 隐私关状态下切换语言 → 按钮 tooltip 跟随语言变化,状态不变。
6. file:// 直开不报错;装饰性玻璃模糊与离线遮罩不受影响。
