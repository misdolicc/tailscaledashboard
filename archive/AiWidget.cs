// ==================================================================
// AI Status Widget — 桌面悬浮小卡片
// ------------------------------------------------------------------
// 独立单程序，不依赖任何后端：每 5 秒探测一次目标地址（默认
// http://100.95.108.16:11434，Ollama），有任何 HTTP 响应即视为在线，
// 大字显示"AI已上线"；连不通显示"AI离线"。
//
// 交互与 NodeWidget 一致：左键拖动；右键菜单：总在最前 / 钉在桌面 /
// 退出。位置与开关记忆在 exe 旁 aiwidget.ini（可加 url= 覆盖目标）。
// 构建：build-ai.cmd（Windows 自带 csc，无需 SDK）
// ==================================================================
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AiWidget
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new CardForm());
        }
    }

    class CardForm : Form
    {
        // ---- EMBER 主题（与 NodeWidget / 网页看板一致）----
        static readonly Color ColBg     = ColorTranslator.FromHtml("#12100c");
        static readonly Color ColDim    = ColorTranslator.FromHtml("#96876f");
        static readonly Color ColOk     = ColorTranslator.FromHtml("#8ec07c");
        static readonly Color ColBad    = ColorTranslator.FromHtml("#fb4934");
        static readonly Color ColHair   = Color.FromArgb(34, 250, 189, 47);
        static readonly Color ColBorder = Color.FromArgb(70, 250, 189, 47);

        const int PollMs = 5000;
        const int W = 216;
        const int H = 86;

        string url = "http://100.95.108.16:11434";
        int state = 0;                    // 0=检测中 1=在线 2=离线
        string footLine = "CHECKING…";
        bool pinned = false;
        volatile bool checking = false;

        Font fBig, fSmall;
        System.Windows.Forms.Timer timer;
        bool dragging = false;
        Point dragStart;
        string iniPath;
        ToolStripMenuItem miTop, miPin;

        public CardForm()
        {
            iniPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "aiwidget.ini");
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = ColBg;
            Width = W; Height = H;
            Text = "AI Status";

            fBig   = new Font("Microsoft YaHei", 17f, FontStyle.Bold);
            fSmall = new Font("Consolas", 8f);

            LoadIni();
            BuildMenu();

            MouseDown += OnDragDown;
            MouseMove += OnDragMove;
            MouseUp   += OnDragUp;
            FormClosing += delegate { SaveIni(); };

            timer = new System.Windows.Forms.Timer();
            timer.Interval = PollMs;
            timer.Tick += delegate { CheckAsync(); };
            timer.Start();
            CheckAsync();
        }

        // ------------------------------------------------------------
        // 钉在桌面（与 NodeWidget 相同实现）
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
        }

        // ------------------------------------------------------------
        // 绘制
        // ------------------------------------------------------------
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(ColBg);

            using (Pen pen = new Pen(ColBorder))
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

            string txt; Color c;
            if (state == 1) { txt = "Connected"; c = ColOk; }
            else if (state == 2) { txt = "Disconnected"; c = ColBad; }
            else { txt = "检测中…"; c = ColDim; }

            // 大字水平居中
            Size ts = TextRenderer.MeasureText(txt, fBig);
            int cy = 34;
            TextRenderer.DrawText(g, txt, fBig,
                new Point((Width - ts.Width) / 2, cy - ts.Height / 2), c);

            // 底部小字：目标 + 检测时间
            using (Pen hair = new Pen(ColHair))
                g.DrawLine(hair, 10, Height - 24, Width - 10, Height - 24);
            TextRenderer.DrawText(g, footLine, fSmall,
                new Rectangle(0, Height - 22, Width, 18), ColDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // ------------------------------------------------------------
        // 探测：有任何 HTTP 响应（含 4xx/5xx）都算通，只有连不上才算离线
        // ------------------------------------------------------------
        void CheckAsync()
        {
            if (checking) return;
            checking = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = Probe(url, 3000);
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        state = ok ? 1 : 2;
                        string host = url.Replace("http://", "").Replace("https://", "");
                        footLine = host + " · " + DateTime.Now.ToString("HH:mm:ss");
                        Invalidate();
                        checking = false;
                    });
                }
                catch { checking = false; }
            });
        }

        static bool Probe(string u, int timeoutMs)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(u);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Method = "GET";
                req.Proxy = null;
                using (req.GetResponse()) return true;
            }
            catch (WebException ex)
            {
                // 服务器有响应（哪怕是 404/500）也说明端口通
                return ex.Response != null;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------
        // 拖动（钉在桌面时锁定）
        // ------------------------------------------------------------
        void OnDragDown(object s, MouseEventArgs e)
        {
            if (pinned) return;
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
            miTop = new ToolStripMenuItem("总在最前");
            miTop.Checked = TopMost;
            miTop.Click += delegate
            {
                TopMost = !TopMost;
                if (TopMost && pinned) { pinned = false; miPin.Checked = false; }
                miTop.Checked = TopMost;
                SaveIni();
            };

            miPin = new ToolStripMenuItem("钉在桌面");
            miPin.Checked = pinned;
            miPin.Click += delegate
            {
                pinned = !pinned;
                if (pinned)
                {
                    if (TopMost) { TopMost = false; miTop.Checked = false; }
                    SendToBack();
                }
                miPin.Checked = pinned;
                SaveIni();
            };

            ToolStripMenuItem miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { Close(); };

            m.Items.Add(miTop);
            m.Items.Add(miPin);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(miExit);
            ContextMenuStrip = m;
        }

        // ------------------------------------------------------------
        // 配置
        // ------------------------------------------------------------
        void LoadIni()
        {
            int x = 80, y = 80;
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
                        else if (k == "url" && v != "") url = v;
                    }
                }
            }
            catch { }
            if (pinned) TopMost = false;
            Location = new Point(x, y);
        }

        void SaveIni()
        {
            try
            {
                File.WriteAllText(iniPath, string.Format(
                    "x={0}\r\ny={1}\r\ntopmost={2}\r\npin={3}\r\nurl={4}\r\n",
                    Location.X, Location.Y, TopMost ? 1 : 0, pinned ? 1 : 0, url));
            }
            catch { }
        }
    }
}
