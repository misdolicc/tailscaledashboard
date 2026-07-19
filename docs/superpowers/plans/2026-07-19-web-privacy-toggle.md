# 网页看板隐私模式开关 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 给网页看板(index.html)加一个眼睛图标隐私开关,把现有恒定的敏感字段模糊变成可开关、可记忆的隐私模式。

**Architecture:** 现有 `blur()` 已给所有敏感字段包上 `.blur-field`。在 `<body>` 上加/去 `.privacy-off` 根类,由一条 CSS 规则控制模糊是否生效——零节点重渲染。工具栏加一个眼睛图标按钮驱动开关,状态存 localStorage,tooltip 走现有 6 语 i18n。

**Tech Stack:** 单文件静态前端(HTML + 内联 CSS + 原生 JS),无构建、无测试框架。验证方式为浏览器手动检查(含 DevTools)。

## Global Constraints

- 只改 `index.html` 一个文件;不动 `blur()` 函数、节点渲染、桌面组件、装饰性 `backdrop-filter` 与离线遮罩 `.offline-overlay`。
- 默认隐私**开启**:`localStorage['privacy']` 为 `null`(未设置)时视为开;存 `'1'`/`'0'`。
- 图标**表示当前状态**:隐私开(模糊中,看不见)=划线闭眼图标;隐私关(明文,看得见)=睁眼图标。
- 6 语 tooltip:en/zh/ja/de/fr/es,缺词回退英文(项目现有 `t()` 机制)。
- 保持"单文件、file:// 可直开"特性:图标用 inline SVG,不引外部资源。

---

### Task 1: 展示层 — CSS 规则、按钮样式与标记、i18n 文案

本任务只加"静态外壳":一条隐私关闭 CSS 规则、工具栏里的按钮(暂无行为)、6 语 tooltip 文案。交付后按钮已渲染,并可在 DevTools 手动给 `<body>` 加 `class="privacy-off"` 验证模糊被关掉。

**Files:**
- Modify: `index.html`(CSS 段 ~L136 与 ~L376;标记 ~L463;i18n 段 6 处 focusExit 行)

**Interfaces:**
- Produces:
  - CSS 类 `.privacy-off`(加在 `<body>` 上时,`.privacy-field` 停止模糊)。
  - DOM 元素 `#privacy-toggle`(`<button>`,Task 2 挂事件与图标)。
  - i18n 键 `privacyOn`、`privacyOff`(6 语齐全,Task 2 用作 tooltip)。

- [ ] **Step 1: 加隐私关闭的 CSS 规则**

在 `index.html` 找到 `.blur-field:hover { filter: blur(0); }`(约 L376),在其**下一行**插入:

```css
  .privacy-off .blur-field,
  .privacy-off .blur-field:hover { filter: none; cursor: auto; }
```
(置于 `:hover` 规则之后,靠源码顺序在同特异度下取胜。)

- [ ] **Step 2: 加按钮样式**

在 `.lang-sel option { ... }` 规则(约 L136)**之后**插入:

```css
  .privacy-toggle {
    height: 38px; width: 40px; flex-shrink: 0; padding: 0;
    display: flex; align-items: center; justify-content: center;
    border: 1px solid var(--border); background: var(--bg-panel);
    color: var(--text-dim); cursor: pointer; transition: all 0.16s ease;
  }
  .privacy-toggle:hover { color: var(--text); border-color: var(--accent-dim); }
  .privacy-toggle svg { width: 18px; height: 18px; }
```

- [ ] **Step 3: 加按钮标记**

在工具栏语言选择器 `</select>`(约 L463)与其后的 `</div>`(L464)之间插入:

```html
    <button id="privacy-toggle" class="privacy-toggle" type="button" aria-label="Privacy mode"></button>
```

- [ ] **Step 4: 加 6 语 i18n 键**

在每种语言块的 `focusExit: '...'` 所在行**末尾的 `'` 之后加逗号并换行追加**两键(6 处,逐行改)。对应文案:

- en(约 L536,`focusExit: 'Exit focus'`)→ 追加:
```js
    privacyOn: 'Privacy mode: on', privacyOff: 'Privacy mode: off',
```
- zh(约 L560,`focusExit: '退出聚焦'`)→ 追加:
```js
    privacyOn: '隐私模式:开', privacyOff: '隐私模式:关',
```
- ja(约 L584,`focusExit: 'フォーカス解除'`)→ 追加:
```js
    privacyOn: 'プライバシーモード:オン', privacyOff: 'プライバシーモード:オフ',
```
- de(约 L608,`focusExit: 'Fokus beenden'`)→ 追加:
```js
    privacyOn: 'Privatsphäre-Modus: an', privacyOff: 'Privatsphäre-Modus: aus',
```
- fr(约 L632,`focusExit: 'Quitter le focus'`)→ 追加:
```js
    privacyOn: 'Mode confidentialité : activé', privacyOff: 'Mode confidentialité : désactivé',
```
- es(约 L656,`focusExit: 'Salir del enfoque'`)→ 追加:
```js
    privacyOn: 'Modo privado: activado', privacyOff: 'Modo privado: desactivado',
```

注意:原 focusExit 行是各语言块的**最后一行**,行尾没有逗号;追加时先给该行结尾补一个逗号,再另起一行写上面的键。

- [ ] **Step 5: 手动验证(DevTools)**

浏览器打开 `index.html`(file:// 直开即可):
- 工具栏语言选择器右侧出现一个空的方形按钮(38px 高,暂无图标——图标由 Task 2 注入)。
- 控制台执行 `t('privacyOn')` 应返回当前语言的"隐私模式:开"类文案;`t('privacyOff')` 返回"关"文案。
- 控制台执行 `document.body.classList.add('privacy-off')` → 页面上原本模糊的主机名/IP/标签立即变清晰;`document.body.classList.remove('privacy-off')` → 恢复模糊。
- 装饰性卡片玻璃模糊、离线遮罩不受影响。

预期:以上全部符合。若按钮未出现或类切换无效,检查插入位置。

- [ ] **Step 6: 提交**

```bash
git add index.html
git commit -m "网页:隐私模式展示层(CSS 根类 + 眼睛按钮壳 + 6 语文案)"
```

---

### Task 2: 行为层 — 眼睛图标、状态、切换、持久化与语言联动

给 Task 1 的按钮注入图标与行为:默认开、点击切换、localStorage 记忆、tooltip 随状态与语言更新。

**Files:**
- Modify: `index.html`(常量 ~L508;状态 ~L662;函数 ~L687;applyStatic ~L676;底部 wiring ~L1375)

**Interfaces:**
- Consumes(来自 Task 1):`.privacy-off` 类、`#privacy-toggle` 按钮、`privacyOn`/`privacyOff` i18n 键。
- Produces:
  - `let privacy`(布尔全局状态)。
  - `function setPrivacy(on)`:切 `body.privacy-off` + 写 localStorage + 更新按钮图标/tooltip。
  - `function updatePrivacyBtn()`:按当前 `privacy` 与 `lang` 刷新图标与 `title`/`aria-label`。
  - 常量 `EYE_ICON`(睁眼)、`EYE_OFF_ICON`(划线闭眼)。

- [ ] **Step 1: 加两个眼睛图标常量**

在 `const CROSSHAIR = '...';`(约 L508)**之后**插入:

```js
// 隐私开关图标:睁眼=正被显示(隐私关),划线闭眼=正被隐藏(隐私开)
const EYE_ICON = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M1 12s4-7 11-7 11 7 11 7-4 7-11 7-11-7-11-7z"/><circle cx="12" cy="12" r="3"/></svg>';
const EYE_OFF_ICON = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19m-6.72-1.07a3 3 0 1 1-4.24-4.24"/><line x1="1" y1="1" x2="23" y2="23"/></svg>';
```

- [ ] **Step 2: 加隐私状态读取**

在 `if (!I18N[lang]) lang = 'en';`(约 L662)**之后**插入:

```js
let privacy = localStorage.getItem('privacy');
privacy = (privacy === null) ? true : privacy === '1';   // 默认开启
```

- [ ] **Step 3: 加 updatePrivacyBtn 与 setPrivacy 函数**

在 `setLang` 函数结尾的 `}`(约 L687)**之后**插入:

```js
function updatePrivacyBtn() {
  const btn = document.getElementById('privacy-toggle');
  if (!btn) return;
  btn.innerHTML = privacy ? EYE_OFF_ICON : EYE_ICON;
  const label = t(privacy ? 'privacyOn' : 'privacyOff');
  btn.title = label;
  btn.setAttribute('aria-label', label);
}

function setPrivacy(on) {
  privacy = on;
  localStorage.setItem('privacy', on ? '1' : '0');
  document.body.classList.toggle('privacy-off', !on);
  updatePrivacyBtn();
}
```

- [ ] **Step 4: 让语言切换同步刷新按钮 tooltip**

在 `applyStatic()` 函数里,`document.getElementById('search').placeholder = t('searchPh');`(约 L676)**之后**加一行:

```js
  updatePrivacyBtn();
```

- [ ] **Step 5: 挂按钮事件并应用初始状态**

在底部语言切换 wiring 块(`langSel.addEventListener('change', ...)`,约 L1375)**之后**插入:

```js
// 隐私模式开关
const privacyBtn = document.getElementById('privacy-toggle');
privacyBtn.addEventListener('click', () => setPrivacy(!privacy));
setPrivacy(privacy);   // 应用初始:根类 + 图标 + 持久化默认值
```

- [ ] **Step 6: 手动验证(浏览器)**

清掉旧状态后逐项验证:
1. DevTools 控制台 `localStorage.removeItem('privacy')` 并刷新 → 敏感字段模糊(与改动前一致);按钮显示**划线闭眼**图标。
2. 点击按钮 → 全部敏感字段变明文;按钮变**睁眼**图标。
3. 再点 → 恢复模糊;此时悬停单个字段仍能揭示(现有 hover 行为不受影响)。
4. 刷新页面 → 上次隐私状态保持(localStorage 记忆)。
5. 隐私关状态下用语言选择器切几种语言 → 悬停按钮,tooltip 文案随语言变化,隐私状态不变。
6. file:// 直开无报错;装饰玻璃模糊与离线遮罩不受影响。

预期:以上全部符合。

- [ ] **Step 7: 提交**

```bash
git add index.html
git commit -m "网页:隐私模式开关行为(眼睛图标切换 + localStorage 记忆 + 语言联动)"
```

---

## Self-Review

**Spec coverage(逐条对照设计文档):**
- CSS 根类切换零重渲染 → Task 1 Step 1 + Task 2 Step 3(`setPrivacy` 切类)。✅
- 按钮放语言选择器旁、复用 lang-sel 观感 → Task 1 Step 2–3。✅
- 睁眼/划线闭眼、表示当前状态 → Task 2 Step 1 + `updatePrivacyBtn` 映射(privacy 开→EYE_OFF)。✅
- 默认开启 + localStorage 记忆 → Task 2 Step 2/3/5。✅
- 6 语 tooltip + 语言联动 → Task 1 Step 4 + Task 2 Step 4。✅
- 不动 blur()/渲染/组件/装饰模糊/离线遮罩 → 全程只加不改这些。✅

**Placeholder scan:** 无 TBD/TODO;每步含完整可粘贴代码与具体验证。✅

**Type/名称一致性:** `privacy`、`setPrivacy`、`updatePrivacyBtn`、`EYE_ICON`/`EYE_OFF_ICON`、`.privacy-off`、`#privacy-toggle`、`privacyOn`/`privacyOff` 在两任务间引用一致。图标映射一致:privacy=true → `EYE_OFF_ICON`(隐藏中)。✅
