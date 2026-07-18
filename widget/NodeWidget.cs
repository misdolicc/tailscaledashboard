// ==================================================================
// Tailscale Node Widget — 桌面悬浮小组件
// ------------------------------------------------------------------
// 零依赖：用 Windows 自带 .NET Framework 4.8 编译（见 build.cmd），
// 单个小 exe，常驻内存 ~20MB，空闲 CPU≈0。
//
// 数据源（自动降级）：
//   1. http://localhost:8787/api/nodes   （后端：内置 PanelServer 或外部 server.py）
//   2. tailscale status --json           （后端未运行时直接读本机 CLI）
//
// "打开控制面板"勾选后由 exe 内置后端（PanelServer.cs）托管网页，
// 取消勾选即关闭后端；无需 Python。
//
// 交互：
//   左键拖动移动；右键菜单：总在最前 / 钉在桌面 / 隐私模式 /
//   显示设备别名 / 背景不透明度 / 立即刷新 / 打开控制面板 / 退出。
//   位置与开关记忆在 exe 旁 widget.ini。
// ==================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace TsWidget
{
    class NodeInfo
    {
        public string Host = "";
        public string Alias = "";       // 管理后台的机器名(DNSName 首段)，未改名时为小写主机名
        public string Ip = "";
        public bool Online = false;
        public string Conn = "";        // direct | relay | local | ""
        public string ConnDetail = "";  // 对端地址 或 DERP 区域
        public int Latency = -1;        // -1 = 无数据
        public string SeenAgo = "";     // 离线时显示
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new WidgetForm());
        }
    }

    class WidgetForm : Form
    {
        // ---- EMBER 主题（与网页看板一致）----
        static readonly Color ColBg     = ColorTranslator.FromHtml("#12100c");
        static readonly Color ColText   = ColorTranslator.FromHtml("#ebdbb2");
        static readonly Color ColDim    = ColorTranslator.FromHtml("#96876f");
        static readonly Color ColAccent = ColorTranslator.FromHtml("#fabd2f");
        static readonly Color ColOk     = ColorTranslator.FromHtml("#8ec07c");
        static readonly Color ColWarn   = ColorTranslator.FromHtml("#fe8019");
        static readonly Color ColBad    = ColorTranslator.FromHtml("#fb4934");
        static readonly Color ColRose   = ColorTranslator.FromHtml("#d3869b");
        static readonly Color ColHair   = Color.FromArgb(34, 250, 189, 47);
        static readonly Color ColBorder = Color.FromArgb(70, 250, 189, 47);

        string apiUrl, panelUrl;         // 端口来自 .env 的 PORT（默认 8787）
        const int PollMs = 10000;
        const int W = 296;
        const int RowH = 34;
        const int HeadH = 26;
        const int Pad = 10;

        List<NodeInfo> nodes = new List<NodeInfo>();
        string footLine = "CONNECTING…";
        bool haveData = false;
        bool privacy = false;
        bool pinned = false;             // 钉在桌面：常驻所有窗口之下
        bool showAlias = false;          // 显示设备别名(管理后台机器名)而非主机名
        int bgAlphaPct = 100;            // 背景不透明度百分比(20~100)，100=完全不透明
        PanelServer panel = new PanelServer();   // 内置控制面板后端
        bool panelOn = false;            // 后端是否运行（勾选状态，记忆在 ini）
        volatile bool fetching = false;

        // 每节点延迟历史（按 IP），用于迷你趋势线
        Dictionary<string, List<int>> latHist = new Dictionary<string, List<int>>();
        const int HistMax = 20;

        Font fMain, fSmall, fHead;
        System.Windows.Forms.Timer timer;
        bool dragging = false;
        Point dragStart;
        string iniPath;
        ToolStripMenuItem miTop, miPin, miPrivacy, miAlias, miPanel;

        // ---- 界面语言（默认英语，存 widget.ini lang=；切换时整体重建菜单）----
        static readonly string[] LangCodes = { "en", "zh", "ja", "de", "fr", "es" };
        static readonly string[] LangNames = { "English", "简体中文", "日本語", "Deutsch", "Français", "Español" };
        string uiLang = "en";
        static readonly Dictionary<string, string[]> L = new Dictionary<string, string[]>
        {
            //           en                      zh              ja                        de                        fr                            es
            { "top",     new[] { "Always on top", "总在最前", "常に手前に表示", "Immer im Vordergrund", "Toujours au premier plan", "Siempre visible" } },
            { "pin",     new[] { "Pin to desktop", "钉在桌面", "デスクトップに固定", "Auf Desktop anheften", "Épingler au bureau", "Fijar al escritorio" } },
            { "privacy", new[] { "Privacy mode", "隐私模式", "プライバシーモード", "Privatsphäre-Modus", "Mode confidentialité", "Modo privado" } },
            { "alias",   new[] { "Show device aliases", "显示设备别名", "デバイス別名を表示", "Gerätealias anzeigen", "Afficher les alias", "Mostrar alias" } },
            { "alpha",   new[] { "Background opacity", "背景不透明度", "背景の不透明度", "Hintergrund-Deckkraft", "Opacité du fond", "Opacidad del fondo" } },
            { "refresh", new[] { "Refresh now", "立即刷新", "今すぐ更新", "Jetzt aktualisieren", "Actualiser", "Actualizar ahora" } },
            { "panel",   new[] { "Open control panel", "打开控制面板", "コントロールパネルを開く", "Bedienpanel öffnen", "Ouvrir le panneau", "Abrir panel de control" } },
            { "language",new[] { "Language", "语言", "言語", "Sprache", "Langue", "Idioma" } },
            { "exit",    new[] { "Exit", "退出", "終了", "Beenden", "Quitter", "Salir" } },
            { "nodata",  new[] { "— no data —", "— 无数据 —", "— データなし —", "— keine Daten —", "— aucune donnée —", "— sin datos —" } },
        };
        string T(string key)
        {
            int i = Array.IndexOf(LangCodes, uiLang);
            if (i < 0) i = 0;
            string[] arr;
            return L.TryGetValue(key, out arr) ? arr[i] : key;
        }

        public WidgetForm()
        {
            PanelServer.LoadEnv();
            apiUrl = "http://localhost:" + PanelServer.Port + "/api/nodes";
            panelUrl = "http://localhost:" + PanelServer.Port;
            iniPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "widget.ini");
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = ColBg;
            Width = W;
            Height = HeadH + Pad * 2 + RowH * 2;
            Text = "Tailscale Nodes";

            fMain  = new Font("Consolas", 9.5f);
            fSmall = new Font("Consolas", 8f);
            fHead  = new Font("Consolas", 8.5f, FontStyle.Bold);

            LoadIni();
            ClampToScreen();
            BuildMenu();

            if (panelOn)
            {
                panelOn = panel.Start();     // 静默恢复内置后端，不弹浏览器
                miPanel.Checked = panelOn;
            }

            MouseDown += OnDragDown;
            MouseMove += OnDragMove;
            MouseUp   += OnDragUp;
            FormClosing += delegate { SaveIni(); panel.Stop(); };

            timer = new System.Windows.Forms.Timer();
            timer.Interval = PollMs;
            timer.Tick += delegate { FetchAsync(); };
            timer.Start();
            FetchAsync();
        }

        // ------------------------------------------------------------
        // 钉在桌面：窗口保持在 Z 序最底（所有窗口之下，壁纸之上）。
        // 通过拦截 WM_WINDOWPOSCHANGING 把任何抬升请求改写为 HWND_BOTTOM。
        // ------------------------------------------------------------
        const int WM_WINDOWPOSCHANGING = 0x0046;
        const uint SWP_NOZORDER = 0x0004;
        static readonly IntPtr HWND_BOTTOM = new IntPtr(1);

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x, y, cx, cy;
            public uint flags;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_WINDOWPOSCHANGING && pinned && !TopMost)
            {
                WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
                wp.hwndInsertAfter = HWND_BOTTOM;
                wp.flags &= ~SWP_NOZORDER;
                Marshal.StructureToPtr(wp, m.LParam, false);
            }
            base.WndProc(ref m);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (pinned) SendToBack();
            Redraw();   // 分层窗口不收 WM_PAINT，需主动提交首帧，否则窗口不可见
        }

        // ------------------------------------------------------------
        // 分层窗口：背景按 bgAlphaPct 透明，文字/图形保持完全不透明。
        // 内容先画进 32 位 ARGB 位图，再经 UpdateLayeredWindow 整帧提交。
        // ------------------------------------------------------------
        const int WS_EX_LAYERED = 0x00080000;
        const int ULW_ALPHA = 2;
        const byte AC_SRC_OVER = 0;
        const byte AC_SRC_ALPHA = 1;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED;
                return cp;
            }
        }

        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hDC);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObj);
        [DllImport("user32.dll")]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst,
            ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc,
            int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int x, y; public POINT(int a, int b) { x = a; y = b; } }
        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int cx, cy; public SIZE(int a, int b) { cx = a; cy = b; } }
        [StructLayout(LayoutKind.Sequential)]
        struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        // ------------------------------------------------------------
        // 绘制（渲染到 ARGB 位图后经 UpdateLayeredWindow 提交）
        // 注意：文字必须用 GDI+ DrawString——TextRenderer(GDI) 会把
        // alpha 通道写 0，在分层窗口上文字会变成透明镂空。
        // ------------------------------------------------------------
        void Redraw()
        {
            if (!IsHandleCreated) return;
            int w = Width, h = Height;
            if (w <= 0 || h <= 0) return;
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                    RenderScene(g, w, h);

                IntPtr screenDc = GetDC(IntPtr.Zero);
                IntPtr memDc = CreateCompatibleDC(screenDc);
                IntPtr hBmp = IntPtr.Zero, oldBmp = IntPtr.Zero;
                try
                {
                    hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                    oldBmp = SelectObject(memDc, hBmp);
                    POINT dst = new POINT(Left, Top);
                    POINT src = new POINT(0, 0);
                    SIZE size = new SIZE(w, h);
                    BLENDFUNCTION blend = new BLENDFUNCTION();
                    blend.BlendOp = AC_SRC_OVER;
                    blend.SourceConstantAlpha = 255;
                    blend.AlphaFormat = AC_SRC_ALPHA;
                    UpdateLayeredWindow(Handle, screenDc, ref dst, ref size,
                        memDc, ref src, 0, ref blend, ULW_ALPHA);
                }
                finally
                {
                    if (oldBmp != IntPtr.Zero) SelectObject(memDc, oldBmp);
                    if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                    DeleteDC(memDc);
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        void RenderScene(Graphics g, int w, int h)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.FromArgb(bgAlphaPct * 255 / 100, ColBg));

            // 直角边框
            using (Pen pen = new Pen(ColBorder))
                g.DrawRectangle(pen, 0, 0, w - 1, h - 1);

            int y = Pad;

            // ---- 头部：左=数据源·同步时间，右=在线统计 ----
            int up = 0;
            for (int i = 0; i < nodes.Count; i++) if (nodes[i].Online) up++;
            DrawStr(g, footLine, fHead, ColDim, Pad + 2, y + 3);
            string upTxt = haveData ? (up + "/" + nodes.Count + " UP") : "--";
            float uw = MeasureW(g, upTxt, fHead);
            DrawStr(g, upTxt, fHead, up == nodes.Count && haveData ? ColOk : ColWarn,
                w - Pad - uw, y + 3);
            y += HeadH;

            using (Pen hair = new Pen(ColHair))
                g.DrawLine(hair, Pad, y - 4, w - Pad, y - 4);

            // ---- 节点行 ----
            if (!haveData)
            {
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    using (SolidBrush b = new SolidBrush(ColDim))
                        g.DrawString(T("nodata"), fMain, b, new RectangleF(0, y, w, RowH), sf);
                }
                y += RowH;
            }
            else
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    NodeInfo n = nodes[i];
                    int cy = y + RowH / 2;

                    // 状态灯（方形）
                    Color dotC = n.Online ? ColOk : ColBad;
                    using (SolidBrush b = new SolidBrush(dotC))
                        g.FillRectangle(b, Pad + 2, cy - 4, 8, 8);
                    if (n.Online)
                        using (Pen glow = new Pen(Color.FromArgb(70, dotC)))
                            g.DrawRectangle(glow, Pad, cy - 6, 12, 12);

                    int tx = Pad + 20;

                    // 行1：主机名/别名 + 右侧延迟/离线时长
                    string shown = (showAlias && n.Alias != "") ? n.Alias : n.Host;
                    string host = privacy ? Mask(shown) : shown;
                    if (host.Length > 20) host = host.Substring(0, 19) + "…";
                    DrawStr(g, host, fMain, n.Online ? ColText : ColDim, tx, y + 1);

                    string right1; Color right1C;
                    if (!n.Online) { right1 = n.SeenAgo; right1C = ColDim; }
                    else if (n.Latency >= 0)
                    {
                        right1 = n.Latency + "ms";
                        right1C = n.Latency <= 20 ? ColOk : n.Latency <= 80 ? ColWarn : ColBad;
                    }
                    else { right1 = "up"; right1C = ColOk; }
                    float r1w = MeasureW(g, right1, fMain);
                    DrawStr(g, right1, fMain, right1C, w - Pad - r1w, y + 1);

                    // 迷你延迟趋势线（延迟数值左侧）
                    List<int> hist;
                    if (n.Online && latHist.TryGetValue(n.Ip, out hist) && hist.Count >= 2)
                        DrawSpark(g, hist, (int)(w - Pad - r1w) - 6 - 44, y + 4, 44, 10, right1C);

                    // 行2：IP + 右侧连接方式
                    string ip = privacy ? MaskIp(n.Ip) : n.Ip;
                    DrawStr(g, ip, fSmall, ColDim, tx, y + 17);

                    string conn = ""; Color connC = ColDim;
                    if (n.Conn == "direct") { conn = "direct"; connC = ColOk; }
                    else if (n.Conn == "relay")
                    {
                        conn = "relay" + (n.ConnDetail != "" ? "·" + n.ConnDetail.ToUpperInvariant() : "");
                        connC = ColWarn;
                    }
                    else if (n.Conn == "local") { conn = "local"; connC = ColRose; }
                    if (conn != "")
                    {
                        float cw = MeasureW(g, conn, fSmall);
                        DrawStr(g, conn, fSmall, connC, w - Pad - cw, y + 17);
                    }

                    y += RowH;
                }
            }
        }

        // GDI+ 文字绘制/测量（GenericTypographic：无额外留白，度量与绘制一致）
        static void DrawStr(Graphics g, string s, Font f, Color c, float x, float y)
        {
            using (SolidBrush b = new SolidBrush(c))
                g.DrawString(s, f, b, x, y, StringFormat.GenericTypographic);
        }

        static float MeasureW(Graphics g, string s, Font f)
        {
            return g.MeasureString(s, f, PointF.Empty, StringFormat.GenericTypographic).Width;
        }

        static void DrawSpark(Graphics g, List<int> vals, int x, int y, int w, int h, Color c)
        {
            int min = int.MaxValue, max = int.MinValue;
            for (int i = 0; i < vals.Count; i++)
            {
                if (vals[i] < min) min = vals[i];
                if (vals[i] > max) max = vals[i];
            }
            int span = max - min; if (span == 0) span = 1;
            PointF[] pts = new PointF[vals.Count];
            float step = (float)w / (vals.Count - 1);
            for (int i = 0; i < vals.Count; i++)
            {
                float px = x + i * step;
                float py = y + h - ((float)(vals[i] - min) / span) * (h - 2) - 1;
                pts[i] = new PointF(px, py);
            }
            using (Pen p = new Pen(Color.FromArgb(190, c), 1f))
                g.DrawLines(p, pts);
        }

        static string Mask(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (s.Length <= 2) return s + "***";
            return s.Substring(0, 2) + new string('*', Math.Min(6, s.Length - 2));
        }

        static string MaskIp(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return ip;
            int i = ip.IndexOf('.');
            return i > 0 ? ip.Substring(0, i) + ".***.***.***" : "***";
        }

        void FitHeight()
        {
            int rows = haveData ? Math.Max(1, nodes.Count) : 1;
            int h = HeadH + Pad * 2 + RowH * rows;
            if (Height != h) Height = h;
        }

        // ------------------------------------------------------------
        // 拖动
        // ------------------------------------------------------------
        void OnDragDown(object s, MouseEventArgs e)
        {
            if (pinned) return;   // 钉在桌面时锁定位置，不可拖动
            if (e.Button == MouseButtons.Left) { dragging = true; dragStart = e.Location; }
        }
        void OnDragMove(object s, MouseEventArgs e)
        {
            if (dragging)
                Location = new Point(Location.X + e.X - dragStart.X, Location.Y + e.Y - dragStart.Y);
        }
        void OnDragUp(object s, MouseEventArgs e)
        {
            if (dragging) { dragging = false; SaveIni(); }
        }

        // ------------------------------------------------------------
        // 菜单
        // ------------------------------------------------------------
        void BuildMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            miTop = new ToolStripMenuItem(T("top"));
            miTop.Checked = TopMost;
            miTop.Click += delegate
            {
                TopMost = !TopMost;
                if (TopMost && pinned) { pinned = false; miPin.Checked = false; }  // 与钉桌面互斥
                miTop.Checked = TopMost;
                SaveIni();
            };

            miPin = new ToolStripMenuItem(T("pin"));   // 常驻所有窗口之下
            miPin.Checked = pinned;
            miPin.Click += delegate
            {
                pinned = !pinned;
                if (pinned)
                {
                    if (TopMost) { TopMost = false; miTop.Checked = false; }       // 与总在最前互斥
                    SendToBack();
                }
                miPin.Checked = pinned;
                SaveIni();
            };

            miPrivacy = new ToolStripMenuItem(T("privacy"));
            miPrivacy.Checked = privacy;
            miPrivacy.Click += delegate { privacy = !privacy; miPrivacy.Checked = privacy; Redraw(); SaveIni(); };

            miAlias = new ToolStripMenuItem(T("alias")); // 显示管理后台的机器名而非主机名
            miAlias.Checked = showAlias;
            miAlias.Click += delegate { showAlias = !showAlias; miAlias.Checked = showAlias; Redraw(); SaveIni(); };

            // 背景不透明度：仅底色变透明，文字/图形始终清晰
            ToolStripMenuItem miAlpha = new ToolStripMenuItem(T("alpha"));
            int[] alphaPresets = new int[] { 100, 80, 60, 40, 20 };
            for (int i = 0; i < alphaPresets.Length; i++)
            {
                int pct = alphaPresets[i];
                ToolStripMenuItem it = new ToolStripMenuItem(pct + "%");
                it.Checked = bgAlphaPct == pct;
                it.Click += delegate
                {
                    bgAlphaPct = pct;
                    foreach (ToolStripItem x in miAlpha.DropDownItems)
                    {
                        ToolStripMenuItem mi = x as ToolStripMenuItem;
                        if (mi != null) mi.Checked = mi == it;
                    }
                    SaveIni();
                    Redraw();
                };
                miAlpha.DropDownItems.Add(it);
            }

            // 语言子菜单：选项显示各语言自名，切换后整体重建菜单
            ToolStripMenuItem miLang = new ToolStripMenuItem(T("language"));
            for (int li = 0; li < LangCodes.Length; li++)
            {
                string code = LangCodes[li];
                ToolStripMenuItem it = new ToolStripMenuItem(LangNames[li]);
                it.Checked = uiLang == code;
                it.Click += delegate { uiLang = code; SaveIni(); BuildMenu(); Redraw(); };
                miLang.DropDownItems.Add(it);
            }

            ToolStripMenuItem miRefresh = new ToolStripMenuItem(T("refresh"));
            miRefresh.Click += delegate { FetchAsync(); };

            miPanel = new ToolStripMenuItem(T("panel")); // 勾选=内置后端运行中
            miPanel.Checked = panelOn;
            miPanel.Click += delegate
            {
                if (!panelOn)
                {
                    panelOn = panel.Start();     // 端口被占（如 server.py 已在跑）则不接管
                    miPanel.Checked = panelOn;
                    try { Process.Start(panelUrl); } catch { }
                    SaveIni();
                    FetchAsync();                // 立即换用内置后端刷新数据源
                }
                else
                {
                    panel.Stop();
                    panelOn = false;
                    miPanel.Checked = false;
                    SaveIni();
                }
            };

            ToolStripMenuItem miExit = new ToolStripMenuItem(T("exit"));
            miExit.Click += delegate { Close(); };

            m.Items.Add(miTop);
            m.Items.Add(miPin);
            m.Items.Add(miPrivacy);
            m.Items.Add(miAlias);
            m.Items.Add(miAlpha);
            m.Items.Add(miLang);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(miRefresh);
            m.Items.Add(miPanel);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(miExit);
            ContextMenuStrip = m;
        }

        // ------------------------------------------------------------
        // 配置
        // ------------------------------------------------------------
        void LoadIni()
        {
            int x = 60, y = 60;
            try
            {
                if (File.Exists(iniPath))
                {
                    foreach (string line in File.ReadAllLines(iniPath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        if (k == "x") int.TryParse(v, out x);
                        else if (k == "y") int.TryParse(v, out y);
                        else if (k == "topmost") TopMost = v == "1";
                        else if (k == "pin") pinned = v == "1";
                        else if (k == "privacy") privacy = v == "1";
                        else if (k == "alias") showAlias = v == "1";
                        else if (k == "panel") panelOn = v == "1";
                        else if (k == "lang") { if (Array.IndexOf(LangCodes, v) >= 0) uiLang = v; }
                        else if (k == "bgalpha")
                        {
                            int a;
                            if (int.TryParse(v, out a)) bgAlphaPct = Math.Max(20, Math.Min(100, a));
                        }
                    }
                }
            }
            catch { }
            if (pinned) TopMost = false;   // 两者互斥，钉桌面优先
            Location = new Point(x, y);
        }

        void SaveIni()
        {
            try
            {
                File.WriteAllText(iniPath, string.Format(
                    "x={0}\r\ny={1}\r\ntopmost={2}\r\npin={3}\r\nprivacy={4}\r\nalias={5}\r\npanel={6}\r\nbgalpha={7}\r\nlang={8}\r\n",
                    Location.X, Location.Y, TopMost ? 1 : 0, pinned ? 1 : 0, privacy ? 1 : 0,
                    showAlias ? 1 : 0, panelOn ? 1 : 0, bgAlphaPct, uiLang));
            }
            catch { }
        }

        void ClampToScreen()
        {
            Rectangle wa = Screen.FromPoint(Location).WorkingArea;
            int x = Math.Max(wa.Left, Math.Min(Location.X, wa.Right - 60));
            int y = Math.Max(wa.Top, Math.Min(Location.Y, wa.Bottom - 60));
            Location = new Point(x, y);
        }

        // ------------------------------------------------------------
        // 数据获取（后台线程，UI 用 BeginInvoke 更新）
        // ------------------------------------------------------------
        void FetchAsync()
        {
            if (fetching) return;
            fetching = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<NodeInfo> list = null;
                string src = "";
                try
                {
                    string json = HttpGet(apiUrl, 4000);
                    if (json != null) list = ParseApi(json, out src);
                    if (list == null)
                    {
                        json = RunTailscaleCli();
                        if (json != null) { list = ParseCli(json); src = "cli"; }
                    }
                }
                catch { list = null; }

                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (list != null && list.Count > 0)
                        {
                            nodes = list;
                            haveData = true;
                            footLine = src.ToUpperInvariant() + " · " + DateTime.Now.ToString("HH:mm:ss");

                            // 记录延迟历史（仅在线且有数值），并清理已消失的节点
                            Dictionary<string, bool> alive = new Dictionary<string, bool>();
                            for (int i = 0; i < list.Count; i++)
                            {
                                NodeInfo n = list[i];
                                if (n.Ip == "") continue;
                                alive[n.Ip] = true;
                                if (n.Online && n.Latency >= 0)
                                {
                                    List<int> h;
                                    if (!latHist.TryGetValue(n.Ip, out h))
                                        latHist[n.Ip] = h = new List<int>();
                                    h.Add(n.Latency);
                                    if (h.Count > HistMax) h.RemoveAt(0);
                                }
                            }
                            List<string> gone = new List<string>();
                            foreach (string k in latHist.Keys) if (!alive.ContainsKey(k)) gone.Add(k);
                            for (int i = 0; i < gone.Count; i++) latHist.Remove(gone[i]);
                        }
                        else
                        {
                            footLine = "OFFLINE · " + DateTime.Now.ToString("HH:mm:ss");
                        }
                        FitHeight();
                        Redraw();
                        fetching = false;
                    });
                }
                catch { fetching = false; }
            });
        }

        static string HttpGet(string url, int timeoutMs)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null;                    // 本机请求，绕过系统代理探测更快
                using (WebResponse resp = req.GetResponse())
                using (StreamReader rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return rd.ReadToEnd();
            }
            catch { return null; }
        }

        // ---- 解析仪表盘后端 /api/nodes ----
        static List<NodeInfo> ParseApi(string json, out string src)
        {
            src = "";
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 8 * 1024 * 1024;
                Dictionary<string, object> root = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return null;
                object so; root.TryGetValue("source", out so);
                src = so as string ?? "";
                if (src != "live" && src != "local") return null;
                object no; root.TryGetValue("nodes", out no);
                object[] arr = no as object[];
                if (arr == null) return null;

                List<NodeInfo> list = new List<NodeInfo>();
                foreach (object o in arr)
                {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    NodeInfo n = new NodeInfo();
                    n.Host = Str(d, "host");
                    n.Alias = FirstLabel(Str(d, "name"));
                    n.Ip = Str(d, "ip");
                    n.Online = Str(d, "status") == "online";
                    n.Conn = Str(d, "conn");
                    n.ConnDetail = Str(d, "connDetail");
                    object lat; d.TryGetValue("latency", out lat);
                    if (lat != null) n.Latency = Convert.ToInt32(lat, CultureInfo.InvariantCulture);
                    if (!n.Online) n.SeenAgo = Ago(Str(d, "lastSeen"));
                    list.Add(n);
                }
                SortNodes(list);
                return list.Count > 0 ? list : null;
            }
            catch { return null; }
        }

        // ---- 直接读本机 tailscale status --json（PanelServer 也复用）----
        internal static string RunTailscaleCli()
        {
            string[] cands = new string[] {
                "tailscale",
                @"C:\Program Files\Tailscale\tailscale.exe",
                @"C:\Program Files (x86)\Tailscale\tailscale.exe"
            };
            foreach (string exe in cands)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(exe, "status --json");
                    psi.UseShellExecute = false;
                    psi.RedirectStandardOutput = true;
                    psi.CreateNoWindow = true;
                    psi.StandardOutputEncoding = Encoding.UTF8;
                    using (Process p = Process.Start(psi))
                    {
                        string outp = p.StandardOutput.ReadToEnd();
                        if (!p.WaitForExit(6000)) { try { p.Kill(); } catch { } continue; }
                        if (p.ExitCode == 0 && outp.Length > 2) return outp;
                    }
                }
                catch { }
            }
            return null;
        }

        static List<NodeInfo> ParseCli(string json)
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 8 * 1024 * 1024;
                Dictionary<string, object> root = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return null;
                List<NodeInfo> list = new List<NodeInfo>();

                object selfO; root.TryGetValue("Self", out selfO);
                Dictionary<string, object> self = selfO as Dictionary<string, object>;
                if (self != null)
                {
                    NodeInfo me = CliNode(self);
                    me.Online = true; me.Conn = "local"; me.ConnDetail = "";
                    list.Add(me);
                }

                object peersO; root.TryGetValue("Peer", out peersO);
                Dictionary<string, object> peers = peersO as Dictionary<string, object>;
                if (peers != null)
                {
                    foreach (KeyValuePair<string, object> kv in peers)
                    {
                        Dictionary<string, object> p = kv.Value as Dictionary<string, object>;
                        if (p == null) continue;
                        NodeInfo n = CliNode(p);
                        string cur = Str(p, "CurAddr");
                        string relay = Str(p, "Relay");
                        if (cur != "") { n.Conn = "direct"; n.ConnDetail = cur; }
                        else if (relay != "") { n.Conn = "relay"; n.ConnDetail = relay; }
                        list.Add(n);
                    }
                }
                SortNodes(list);
                return list.Count > 0 ? list : null;
            }
            catch { return null; }
        }

        static NodeInfo CliNode(Dictionary<string, object> d)
        {
            NodeInfo n = new NodeInfo();
            n.Host = Str(d, "HostName");
            n.Alias = FirstLabel(Str(d, "DNSName"));
            object ipsO; d.TryGetValue("TailscaleIPs", out ipsO);
            object[] ips = ipsO as object[];
            if (ips != null)
                foreach (object ip in ips)
                {
                    string s = ip as string;
                    if (s != null && s.StartsWith("100.")) { n.Ip = s; break; }
                }
            object on; d.TryGetValue("Online", out on);
            n.Online = on is bool && (bool)on;
            if (!n.Online) n.SeenAgo = Ago(Str(d, "LastSeen"));
            return n;
        }

        static void SortNodes(List<NodeInfo> list)
        {
            list.Sort(delegate (NodeInfo a, NodeInfo b)
            {
                if (a.Online != b.Online) return a.Online ? -1 : 1;
                return string.Compare(a.Host, b.Host, StringComparison.OrdinalIgnoreCase);
            });
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v; d.TryGetValue(key, out v);
            return v as string ?? "";
        }

        // 取 DNS 名首段作为设备别名，如 "laptop.tail7546dd.ts.net." -> "laptop"
        static string FirstLabel(string fqdn)
        {
            if (string.IsNullOrEmpty(fqdn)) return "";
            int dot = fqdn.IndexOf('.');
            return dot > 0 ? fqdn.Substring(0, dot) : fqdn;
        }

        static string Ago(string iso)
        {
            if (string.IsNullOrEmpty(iso) || iso.StartsWith("0001")) return "";
            try
            {
                DateTime t = DateTime.Parse(iso, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                TimeSpan d = DateTime.UtcNow - t;
                if (d.TotalSeconds < 60) return (int)d.TotalSeconds + "s";
                if (d.TotalMinutes < 60) return (int)d.TotalMinutes + "m";
                if (d.TotalHours < 24) return (int)d.TotalHours + "h";
                return (int)d.TotalDays + "d";
            }
            catch { return ""; }
        }
    }
}
