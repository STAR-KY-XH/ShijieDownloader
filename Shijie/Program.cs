using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Shijie
{
    internal enum BackendKind { None, Exe, Python }

    internal static class Backend
    {
        public static readonly string AppDir = ResolveAppDir();

        static string ResolveAppDir()
        {
            string location = typeof(Backend).Assembly.Location;
            if (!string.IsNullOrEmpty(location)) return Path.GetDirectoryName(location);
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (string.IsNullOrEmpty(baseDir)) return "";
            return baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        public static string ToolsDir { get { return Path.Combine(AppDir, "tools"); } }
        public static string ExePath { get { return Path.Combine(ToolsDir, "yt-dlp.exe"); } }
        public static string FfmpegPath { get { return Path.Combine(ToolsDir, "ffmpeg.exe"); } }
        public static string ParentDir { get { return Path.GetDirectoryName(AppDir); } }
        public static string PyLib { get { return Path.Combine(ParentDir, "pylib"); } }
        public static string PythonPath { get { return @"G:\Python\python.exe"; } }

        // 火绒 HIPS 会拦 %TEMP% 下 PyInstaller 的解压（yt-dlp 报 Could not create temporary directory），
        // 把子进程 TEMP/TMP 钉到程序自己的 _tmp 目录，绕开系统临时目录。
        static string toolTemp = null;
        public static string ToolTemp()
        {
            if (toolTemp != null) return toolTemp;
            string d = Path.Combine(AppDir, "_tmp");
            try { Directory.CreateDirectory(d); toolTemp = d; }
            catch { toolTemp = Path.GetTempPath(); }
            return toolTemp;
        }
        public static void PrepTmp(ProcessStartInfo psi)
        {
            try
            {
                string t = ToolTemp();
                psi.EnvironmentVariables["TEMP"] = t;
                psi.EnvironmentVariables["TMP"] = t;
            }
            catch { }
        }

        public static BackendKind Kind = BackendKind.None;
        public static string FileName = "";
        public static string PrefixArgs = "";
        public static string Version = "";
        public static bool HasFfmpeg = false;
        public static StringBuilder Diag = new StringBuilder();

        public static bool Init()
        {
            Diag.Length = 0;
            HasFfmpeg = File.Exists(FfmpegPath);
            Diag.AppendLine("exe_exists=" + File.Exists(ExePath) + " python_exists=" + File.Exists(PythonPath) + " pylib_exists=" + Directory.Exists(PyLib) + " ffmpeg=" + HasFfmpeg);
            if (File.Exists(ExePath))
            {
                string v;
                if (TryVersion(ExePath, "", out v)) { Kind = BackendKind.Exe; FileName = ExePath; PrefixArgs = ""; Version = v; Diag.AppendLine("exe_ok=" + v); return true; }
            }
            if (File.Exists(PythonPath) && Directory.Exists(PyLib))
            {
                string v;
                if (TryVersion(PythonPath, "-m yt_dlp ", out v)) { Kind = BackendKind.Python; FileName = PythonPath; PrefixArgs = "-m yt_dlp "; Version = v; Diag.AppendLine("py_ok=" + v); return true; }
            }
            Kind = BackendKind.None;
            return false;
        }

        static bool TryVersion(string exe, string prefix, out string version)
        {
            version = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, prefix + "--version");
                psi.UseShellExecute = false;
                PrepTmp(psi);
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                if (prefix.Length > 0)
                {
                    Environment.SetEnvironmentVariable("PYTHONPATH", PyLib);
                    Environment.SetEnvironmentVariable("PYTHONUTF8", "1");
                }
                using (Process p = Process.Start(psi))
                {
                    string outp = p.StandardOutput.ReadToEnd();
                    string errp = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(25000)) { try { p.Kill(); } catch { } Diag.AppendLine("timeout:" + exe); return false; }
                    version = (outp == null ? "" : outp).Trim();
                    Diag.AppendLine("try " + exe + " exit=" + p.ExitCode + " out=" + version.Replace("\n", "\\n") + " err=" + (errp == null ? "" : errp.Trim().Replace("\n", "\\n")));
                    return p.ExitCode == 0 && version.Length > 0;
                }
            }
            catch (Exception ex)
            {
                Diag.AppendLine("exception " + exe + ": " + ex.Message);
                return false;
            }
        }
    }

    // 子进程输出解码器。
    // 背景：yt-dlp 是 Python/PyInstaller 打包的，某些构建在"管道不是控制台"时仍按系统代码页(cp936)
    // 写字节，而标准 StreamReader 只会用一种编码解——于是日文/中文全变成 U+FFFD。
    // 做法：直接读原始字节、按行切分，每行先严格按 UTF-8 解（失败说明是本地代码页），
    // 再退回 GB18030（cp936 的超集）。这样 ASCII 进度行和中文标题都能正确显示。
    internal static class StreamText
    {
        static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        static Encoding gb;
        static Encoding Gb()
        {
            if (gb == null)
            {
                try { gb = Encoding.GetEncoding(936); }
                catch { gb = Encoding.Default; }
            }
            return gb;
        }

        public static string Decode(byte[] buf, int off, int n)
        {
            if (n <= 0) return "";
            try { return StrictUtf8.GetString(buf, off, n); }
            catch
            {
                try { return Gb().GetString(buf, off, n); }
                catch { return Encoding.UTF8.GetString(buf, off, n); }
            }
        }

        static string TakeLine(List<byte> buf)
        {
            int len = buf.Count;
            if (len > 0 && buf[len - 1] == (byte)'\r') len--;
            byte[] arr = new byte[len];
            buf.CopyTo(0, arr, 0, len);
            buf.Clear();
            return Decode(arr, 0, arr.Length);
        }

        public static string ReadAll(Stream s)
        {
            StringBuilder sb = new StringBuilder();
            List<byte> buf = new List<byte>(8192);
            byte[] chunk = new byte[8192];
            int r;
            while ((r = s.Read(chunk, 0, chunk.Length)) > 0)
            {
                for (int i = 0; i < r; i++)
                {
                    if (chunk[i] == (byte)'\n') sb.Append(TakeLine(buf)).Append("\r\n");
                    else buf.Add(chunk[i]);
                }
            }
            if (buf.Count > 0) sb.Append(TakeLine(buf));
            return sb.ToString();
        }

        public static void Pump(Stream s, Action<string> onLine)
        {
            List<byte> buf = new List<byte>(8192);
            byte[] chunk = new byte[8192];
            int r;
            while ((r = s.Read(chunk, 0, chunk.Length)) > 0)
            {
                for (int i = 0; i < r; i++)
                {
                    if (chunk[i] == (byte)'\n') onLine(TakeLine(buf));
                    else buf.Add(chunk[i]);
                }
            }
            if (buf.Count > 0) onLine(TakeLine(buf));
        }
    }

    // ── 统一视觉主题：黑底 + 蓝字 ─────────────────────────────
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(9, 12, 18);            // 窗口底色
        public static readonly Color Panel = Color.FromArgb(17, 23, 33);        // 输入框 / 列表底
        public static readonly Color Card = Color.FromArgb(26, 35, 50);         // 卡片底（上）
        public static readonly Color CardHi = Color.FromArgb(33, 44, 62);       // 卡片底（下）
        public static readonly Color Edge = Color.FromArgb(46, 62, 85);         // 边框
        public static readonly Color EdgeHi = Color.FromArgb(62, 88, 122);      // 悬停边框
        public static readonly Color Text = Color.FromArgb(232, 238, 247);      // 主文字
        public static readonly Color TextDim = Color.FromArgb(130, 148, 172);   // 次要文字
        public static readonly Color Accent = Color.FromArgb(76, 157, 255);     // 主蓝
        public static readonly Color Accent2 = Color.FromArgb(124, 92, 255);    // 渐变紫
        public static readonly Color AccentDeep = Color.FromArgb(28, 68, 122);  // 按下 / 悬停的深蓝
        public static readonly Color Good = Color.FromArgb(53, 224, 161);       // 正常状态绿
        public static readonly Color Warn = Color.FromArgb(255, 179, 71);       // 警告琥珀

        // 全站转角风格：true = 直角矩形（哥哥喜欢方的），false = 圆角
        public static bool Square = true;

        // 自定义背景：Wall = 已经 cover 缩放并压暗的整窗合成图，WallPath = 用户选的图片
        public static Bitmap Wall;
        public static string WallPath = "";
        public static int BgMode = 0;   // 0=清晰（图最透） 1=均衡 2=暗底（字最稳）

        // 背景压暗强度（上浅下深）
        public static void WallAlpha(out int top, out int bottom)
        {
            if (BgMode <= 0) { top = 42; bottom = 84; }
            else if (BgMode == 1) { top = 96; bottom = 158; }
            else { top = 150; bottom = 214; }
        }

        // 卡片实色程度：图想看清就把卡片放透
        // 卡片上的小标题颜色：图透出来的时候深灰会糊，改近白
        public static Color LabelColor
        {
            get { return (Wall != null && BgMode <= 0) ? Color.FromArgb(228, 236, 248) : TextDim; }
        }

        public static int CardAlpha
        {
            get
            {
                if (BgMode <= 0) return 152;
                if (BgMode == 1) return 202;
                return 238;
            }
        }

        // 控件在窗体客户区里的绝对偏移（无边框窗体没有非客户区，直接换算即可）
        public static Point FormOffset(Control c)
        {
            Form f = c.FindForm();
            if (f == null) return c.Location;
            try { return f.PointToClient(c.PointToScreen(Point.Empty)); }
            catch { return c.Location; }
        }

        // 把整窗背景按控件位置裁一块贴上去：窗体、标题条、卡片共用同一张合成图，
        // 所以图片在跨控件的地方不会错位，也不用给每个控件单独设 BackgroundImage。
        public static void DrawWall(Graphics g, Control c)
        {
            if (Wall == null || c == null || c.Width < 1 || c.Height < 1) return;
            Point o = FormOffset(c);
            Rectangle src = new Rectangle(o.X, o.Y, c.Width, c.Height);
            src.Intersect(new Rectangle(0, 0, Wall.Width, Wall.Height));
            if (src.Width < 1 || src.Height < 1) return;
            Rectangle dst = new Rectangle(src.X - o.X, src.Y - o.Y, src.Width, src.Height);
            g.DrawImage(Wall, dst, src, GraphicsUnit.Pixel);
        }

        // 圆角矩形路径：卡片 / 按钮 / 输入框共用
        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            if (Square) { GraphicsPath sq = new GraphicsPath(); sq.AddRectangle(r); return sq; }
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            GraphicsPath path = new GraphicsPath();
            if (d <= 1) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        // Win10 1809+ / Win11：让系统标题栏也变成深色，避免"黑窗体 + 白标题栏"割裂
        public static void DarkTitleBar(Form f)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(f.Handle, 20, ref on, sizeof(int)) != 0)
                    DwmSetWindowAttribute(f.Handle, 19, ref on, sizeof(int));
            }
            catch { }
        }

        static void ComboDraw(object sender, DrawItemEventArgs e)
        {
            ComboBox cb = (ComboBox)sender;
            bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            using (SolidBrush bg = new SolidBrush(sel ? Theme.AccentDeep : cb.BackColor)) e.Graphics.FillRectangle(bg, e.Bounds);
            if (e.Index < 0 || e.Index >= cb.Items.Count) return;
            using (SolidBrush fg = new SolidBrush(sel ? Color.White : Text))
                e.Graphics.DrawString(cb.Items[e.Index].ToString(), cb.Font, fg, e.Bounds.X + 4, e.Bounds.Y + (e.Bounds.Height - cb.Font.Height) / 2);
            e.DrawFocusRectangle();
        }

        public static void Apply(Control c)
        {
            if (c is RoundedCard)
            {
                // 圆角外露的底色由控件自己决定（大卡片=窗体底色，输入框=卡片色），
                // 这里绝不能统一覆盖，否则输入框四角会在浅色卡片上露出深色方角。
            }
            else if (c is GlowButton || c is HeaderStrip || c is DarkListView)
            {
                // 自绘控件，颜色在各自 OnPaint 里
            }
            else if (c is BorderBox)
            {
                // 容器底色由 WrapBox 决定，别被主题覆盖（否则输入框下半截会露出窗体黑底）
            }
            else if (c is Form)
            {
                c.BackColor = Bg;
                c.ForeColor = Text;
            }
            else if (c is TextBox || c is RichTextBox)
            {
                c.BackColor = Panel;
                c.ForeColor = Text;
            }
            else if (c is ListView)
            {
                c.BackColor = Panel;
                c.ForeColor = Text;
            }
            else if (c is ComboBox)
            {
                ComboBox cb = (ComboBox)c;
                cb.FlatStyle = FlatStyle.Flat;
                cb.BackColor = Panel;
                cb.ForeColor = Text;
                cb.DrawMode = DrawMode.OwnerDrawFixed;
                cb.DrawItem -= ComboDraw;
                cb.DrawItem += ComboDraw;
            }
            else if (c is Button)
            {
                Button b = (Button)c;
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = Panel;
                b.ForeColor = Text;
                b.FlatAppearance.BorderColor = Edge;
                b.FlatAppearance.BorderSize = 1;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(43, 60, 85);
                b.FlatAppearance.MouseDownBackColor = Accent;
            }
            else if (c is ToggleCheck)
            {
                c.BackColor = Color.Transparent;
                c.ForeColor = Text;
            }
            else if (c is CheckBox)
            {
                CheckBox cbx = (CheckBox)c;
                cbx.FlatStyle = FlatStyle.Flat;   // System 风格会忽略 ForeColor，勾选框文字变黑
                cbx.BackColor = Color.Transparent;   // 卡片是渐变，实色底会露出一块色差
                cbx.ForeColor = Text;
                cbx.FlatAppearance.BorderColor = Edge;
            }
            else if (c is Label)
            {
                c.BackColor = Color.Transparent;
                c.ForeColor = Text;
            }
            else if (c is PictureBox)
            {
                c.BackColor = Panel;
            }
            else if (c is SpeedChart || c is NeonBar)
            {
                // 自绘控件，颜色在各自 OnPaint 里
            }
            else
            {
                c.BackColor = Bg;
                c.ForeColor = Text;
            }

            for (int i = 0; i < c.Controls.Count; i++) Apply(c.Controls[i]);
        }
    }

    // ── 圆角卡片：所有分组的底，垂直渐变 + 1px 描边 ─────────────
    internal class RoundedCard : Panel
    {
        int _radius = 12;
        public bool ShowBorder = true;
        public bool Glass = true;      // 有背景图时卡片半透明，让图片透出来
        public Color TopFill;
        public Color BottomFill;

        // 半径改了就重算裁剪区：圆角之外必须是“真透明”（让父容器透出来），
        // 只靠 OnPaint 画圆角会在四角留下 BackColor 的深色方角（浅色卡片上就是那个奇怪缺口）。
        public int Radius
        {
            get { return _radius; }
            set { _radius = value < 0 ? 0 : value; ApplyRegion(); }
        }

        public RoundedCard() : this(Theme.Card, Theme.CardHi) { }

        public RoundedCard(Color top, Color bottom)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TopFill = top;
            BottomFill = bottom;
            BackColor = Theme.Bg;   // 圆角之外露出的颜色（有 Region 时基本看不到）
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRegion();
        }

        void ApplyRegion()
        {
            // 只有大卡片（嵌在深底上的）用 Region 硬裁；小输入框半径小、周边是浅色卡片，
            // 硬裁会把 1px 描边裁成锯齿，所以小框靠 BackColor 对齐卡片色 + 抗锯齿填充解决。
            if (_radius < 10)
            {
                Region = null;
                return;
            }
            if (Width < 3 || Height < 3)
            {
                Region = null;
                return;
            }
            using (GraphicsPath gp = Theme.RoundRect(new Rectangle(0, 0, Width, Height), _radius))
                Region = new Region(gp);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (r.Width < 2 || r.Height < 2) return;
            bool glass = Glass && Theme.Wall != null;
            if (glass) Theme.DrawWall(e.Graphics, this);
            int ca = Theme.CardAlpha;
            Color tf = glass ? Color.FromArgb(ca, TopFill) : TopFill;
            Color bf = glass ? Color.FromArgb(Math.Min(255, ca + 8), BottomFill) : BottomFill;
            using (GraphicsPath gp = Theme.RoundRect(r, Radius))
            {
                using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, r.Width, r.Height), tf, bf, LinearGradientMode.Vertical))
                    e.Graphics.FillPath(br, gp);
                if (ShowBorder) using (Pen p = new Pen(Theme.Edge)) e.Graphics.DrawPath(p, gp);
            }
        }
    }

    // ── 自绘按钮：主按钮蓝紫渐变，次按钮描边，悬停提亮 ───────────
    internal sealed class GlowButton : Button
    {
        public bool Primary;
        public int Radius = 9;
        bool hover;
        bool down;

        public GlowButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Color.Transparent;
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 9F);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs mevent) { down = true; Invalidate(); base.OnMouseDown(mevent); }
        protected override void OnMouseUp(MouseEventArgs mevent) { down = false; Invalidate(); base.OnMouseUp(mevent); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (r.Width < 2 || r.Height < 2) return;
            bool on = Enabled;
            using (GraphicsPath gp = Theme.RoundRect(r, Radius))
            {
                if (Primary && on)
                {
                    Color c1 = down ? Theme.AccentDeep : (hover ? Color.FromArgb(35, 104, 182) : Color.FromArgb(32, 94, 164));
                    Color c2 = hover ? Color.FromArgb(96, 65, 196) : Color.FromArgb(83, 52, 174);
                    using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, r.Width, r.Height), c1, c2, LinearGradientMode.Horizontal))
                        g.FillPath(br, gp);
                }
                else if (Primary)
                {
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(34, 42, 56))) g.FillPath(br, gp);
                }
                else
                {
                    Color fill = down ? Color.FromArgb(25, 34, 47) : (hover ? Color.FromArgb(31, 42, 58) : Color.FromArgb(21, 29, 41));
                    using (SolidBrush br = new SolidBrush(fill)) g.FillPath(br, gp);
                    using (Pen p = new Pen(hover && on ? Theme.EdgeHi : Theme.Edge)) g.DrawPath(p, gp);
                }
            }
            Color fg = !on ? Color.FromArgb(92, 106, 126) : (Primary ? Color.White : Theme.Text);
            TextRenderer.DrawText(g, Text, Font, r, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (Focused && Width > 8 && Height > 8)
                using (Pen focus = new Pen(Color.White))
                {
                    focus.DashStyle = DashStyle.Dot;
                    g.DrawRectangle(focus, Rectangle.Inflate(r, -3, -3));
                }
        }
    }

    // ── 播放列表：深色表头 + 斑马行 + 自绘勾选框（点整行切换） ──
    internal sealed class DarkListView : ListView
    {
        static readonly Font HeadFont = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        static readonly Font CellFont = new Font("Microsoft YaHei UI", 9F);

        public DarkListView()
        {
            OwnerDraw = true;
            View = View.Details;
            FullRowSelect = true;
            MultiSelect = true;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            Font = CellFont;
            HideSelection = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            SmallImageList = new ImageList();
            SmallImageList.ImageSize = new Size(1, 28);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            ListViewHitTestInfo hit = HitTest(e.Location);
            if (hit.Item != null)
            {
                hit.Item.Checked = !hit.Item.Checked;
                Invalidate();
            }
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush bg = new SolidBrush(Theme.CardHi)) e.Graphics.FillRectangle(bg, e.Bounds);
            using (SolidBrush fg = new SolidBrush(Theme.TextDim))
                e.Graphics.DrawString(e.Header.Text, HeadFont, fg, e.Bounds.X + 12, e.Bounds.Y + (e.Bounds.Height - HeadFont.Height) / 2);
            using (Pen p = new Pen(Theme.Edge)) e.Graphics.DrawLine(p, e.Bounds.X, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            e.DrawDefault = false;
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            bool sel = e.Item.Selected;
            Color bg = sel ? Color.FromArgb(32, 72, 124) : (e.ItemIndex % 2 == 0 ? Theme.Panel : Color.FromArgb(19, 26, 36));
            using (SolidBrush b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
            if (e.ColumnIndex == 0)
            {
                Rectangle cb = new Rectangle(e.Bounds.X + 10, e.Bounds.Y + (e.Bounds.Height - 14) / 2, 14, 14);
                using (SolidBrush fill = new SolidBrush(e.Item.Checked ? Theme.Accent : Color.FromArgb(14, 19, 27))) e.Graphics.FillRectangle(fill, cb);
                using (Pen pen = new Pen(e.Item.Checked ? Theme.Accent : Theme.EdgeHi)) e.Graphics.DrawRectangle(pen, cb);
                if (e.Item.Checked)
                {
                    using (Pen tick = new Pen(Color.White, 1.8f))
                    {
                        e.Graphics.DrawLine(tick, cb.Left + 3, cb.Top + 7, cb.Left + 6, cb.Top + 10);
                        e.Graphics.DrawLine(tick, cb.Left + 6, cb.Top + 10, cb.Left + 11, cb.Top + 4);
                    }
                }
                using (SolidBrush fg = new SolidBrush(sel ? Color.White : Theme.TextDim))
                    e.Graphics.DrawString(e.SubItem.Text, CellFont, fg, e.Bounds.X + 30, e.Bounds.Y + (e.Bounds.Height - CellFont.Height) / 2);
                return;
            }
            using (SolidBrush fg = new SolidBrush(sel ? Color.White : Theme.Text))
                e.Graphics.DrawString(e.SubItem.Text, CellFont, fg, e.Bounds.X + 12, e.Bounds.Y + (e.Bounds.Height - CellFont.Height) / 2);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Columns.Count == 4)
            {
                int fixedW = Columns[0].Width + Columns[2].Width + Columns[3].Width;
                int w = Width - fixedW - 4;
                if (w > 160) Columns[1].Width = w;
            }
        }
    }

    // ── 顶部品牌条：渐变底 + logo + 标题 + 右侧状态胶囊 ─────────
    internal sealed class HeaderStrip : Control
    {
        static readonly Font TitleFont = new Font("Microsoft YaHei UI", 15.5F, FontStyle.Bold);
        static readonly Font SubFont = new Font("Microsoft YaHei UI", 8.5F);
        static readonly Font ChipFont = new Font("Microsoft YaHei UI", 8.5F);

        public HeaderStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleName = "窗口操作";
            AccessibleDescription = "按 Enter 或空格打开窗口操作菜单";
            AccessibleRole = AccessibleRole.ToolBar;
        }

        int hoverBtn = -1;
        Rectangle bgRect = Rectangle.Empty;
        bool hoverBg;
        public Action PickBgHandler;      // 左键：选背景图
        public Action ClearBgHandler;     // 右键（无菜单时）：恢复纯色
        public ContextMenuStrip BgMenu;   // 右键：背景强度 / 清除 / 换图
        const int BtnW = 44;
        const int BtnH = 30;
        ContextMenuStrip windowActions;

        protected override bool IsInputKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            return code == Keys.Enter || code == Keys.Space || base.IsInputKey(keyData);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                Form form = FindForm();
                if (form != null)
                {
                    if (windowActions == null)
                    {
                        windowActions = new ContextMenuStrip();
                        windowActions.Items.Add("最小化", null, delegate { form.WindowState = FormWindowState.Minimized; });
                        windowActions.Items.Add("最大化 / 还原", null, delegate { form.WindowState = form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; });
                        windowActions.Items.Add("设置背景", null, delegate { if (PickBgHandler != null) PickBgHandler(); });
                        windowActions.Items.Add("关闭窗口", null, delegate { form.Close(); });
                    }
                    windowActions.Show(this, new Point(Math.Max(0, Width - 160), Height));
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && windowActions != null) windowActions.Dispose();
            base.Dispose(disposing);
        }

        Rectangle BtnRect(int i)
        {
            return new Rectangle(Width - 6 - (3 - i) * BtnW, 8, BtnW, BtnH);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ReleaseCapture();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hb = bgRect.Width > 0 && bgRect.Contains(e.Location);
            if (hb != hoverBg) { hoverBg = hb; Invalidate(); }
            if (hb)
            {
                if (hoverBtn != -1) { hoverBtn = -1; Invalidate(); }
                Cursor = Cursors.Hand;
                return;
            }
            int idx = -1;
            for (int i = 0; i < 3; i++) if (BtnRect(i).Contains(e.Location)) { idx = i; break; }
            if (idx != hoverBtn) { hoverBtn = idx; Invalidate(); }
            Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverBtn != -1) { hoverBtn = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (bgRect.Width > 0 && bgRect.Contains(e.Location))
            {
                if (e.Button == MouseButtons.Right)
                {
                    if (BgMenu != null) BgMenu.Show(this, e.Location);
                    else if (ClearBgHandler != null) ClearBgHandler();
                }
                else if (e.Button == MouseButtons.Left) { if (PickBgHandler != null) PickBgHandler(); }
                return;
            }
            Form f = FindForm();
            if (f == null || e.Button != MouseButtons.Left) return;
            for (int i = 0; i < 3; i++)
            {
                if (!BtnRect(i).Contains(e.Location)) continue;
                if (i == 0) f.WindowState = FormWindowState.Minimized;
                else if (i == 1) f.WindowState = f.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                else f.Close();
                return;
            }
            if (e.Clicks == 2)
            {
                f.WindowState = f.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                return;
            }
            ReleaseCapture();
            SendMessage(f.Handle, 0xA1, (IntPtr)0x2, IntPtr.Zero);   // WM_NCLBUTTONDOWN / HTCAPTION
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int w = Width, h = Height;

            if (Theme.Wall != null)
            {
                Theme.DrawWall(g, this);
                int ha = 96 + Theme.BgMode * 44;
                using (LinearGradientBrush bgo = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(w, 2), Math.Max(h, 2)), Color.FromArgb(Math.Min(255, ha + 30), 9, 12, 18), Color.FromArgb(Math.Min(255, ha + 74), 9, 12, 18), LinearGradientMode.Vertical))
                    g.FillRectangle(bgo, 0, 0, w, h);
            }
            else
            {
                using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(w, 2), Math.Max(h, 2)), Color.FromArgb(20, 28, 41), Theme.Bg, LinearGradientMode.Vertical))
                    g.FillRectangle(bg, 0, 0, w, h);
            }
            using (Pen line = new Pen(Theme.Edge)) g.DrawLine(line, 0, h - 1, w, h - 1);

            Rectangle lg = new Rectangle(18, 12, 36, 36);
            using (GraphicsPath gp = Theme.RoundRect(lg, 11))
            using (LinearGradientBrush br = new LinearGradientBrush(lg, Theme.Accent, Theme.Accent2, LinearGradientMode.ForwardDiagonal))
                g.FillPath(br, gp);

            int cx = lg.Left + lg.Width / 2;
            using (Pen ap = new Pen(Color.White, 2.2f))
            {
                ap.StartCap = LineCap.Round;
                ap.EndCap = LineCap.Round;
                g.DrawLine(ap, cx, lg.Top + 9, cx, lg.Top + 23);
                g.DrawLine(ap, cx - 5, lg.Top + 18, cx, lg.Top + 23);
                g.DrawLine(ap, cx + 5, lg.Top + 18, cx, lg.Top + 23);
            }
            using (SolidBrush baseBar = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                g.FillRectangle(baseBar, cx - 8, lg.Top + 27, 16, 2);

            using (SolidBrush t = new SolidBrush(Theme.Text))
                g.DrawString("视界下载器", TitleFont, t, 66, 11);
            using (SolidBrush s = new SolidBrush(Theme.TextDim))
                g.DrawString("YouTube / Bilibili · 最高 4K · yt-dlp + ffmpeg", SubFont, s, 68, 37);

            // 右侧窗口按钮（— □ ✕）
            for (int i = 0; i < 3; i++)
            {
                Rectangle br = BtnRect(i);
                bool hot = hoverBtn == i;
                Color fg = Theme.TextDim;
                if (i == 2 && hot)
                {
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(214, 60, 74))) g.FillRectangle(hb, br);
                    fg = Color.White;
                }
                else if (hot)
                {
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(36, 48, 66))) g.FillRectangle(hb, br);
                    fg = Theme.Text;
                }
                int bx = br.Left + br.Width / 2, by = br.Top + br.Height / 2;
                using (Pen p = new Pen(fg, 1.4f))
                {
                    if (i == 0) g.DrawLine(p, bx - 5, by, bx + 5, by);
                    else if (i == 1) g.DrawRectangle(p, bx - 5, by - 5, 10, 10);
                    else
                    {
                        g.DrawLine(p, bx - 5, by - 5, bx + 5, by + 5);
                        g.DrawLine(p, bx + 5, by - 5, bx - 5, by + 5);
                    }
                }
            }

            // 「设背景 / 换背景」小按钮：左键选图，右键恢复纯色底。
            // 原来右边那颗「ffmpeg 就绪 · 日期」状态胶囊按需求去掉了，这里直接贴窗口按钮左侧。
            string bgLabel = Theme.Wall != null ? "换背景" : "设背景";
            SizeF bfs = g.MeasureString(bgLabel, ChipFont);
            int bw2 = (int)bfs.Width + 26;
            bgRect = new Rectangle(BtnRect(0).Left - bw2 - 10, (h - 24) / 2, bw2, 24);
            if (bgRect.X > 300)
            {
                using (GraphicsPath bgr = Theme.RoundRect(bgRect, 12))
                {
                    using (SolidBrush bb = new SolidBrush(Color.FromArgb(hoverBg ? 44 : 25, 34, 47))) g.FillPath(bb, bgr);
                    using (Pen bp = new Pen(hoverBg ? Theme.EdgeHi : Theme.Edge)) g.DrawPath(bp, bgr);
                }
                using (SolidBrush bt = new SolidBrush(hoverBg ? Theme.Text : Theme.TextDim))
                    g.DrawString(bgLabel, ChipFont, bt, bgRect.Left + 12, bgRect.Top + (24 - bfs.Height) / 2);
            }
            else bgRect = Rectangle.Empty;
            if (Focused && Width > 8 && Height > 8)
                using (Pen focus = new Pen(Color.White))
                {
                    focus.DashStyle = DashStyle.Dot;
                    g.DrawRectangle(focus, 3, 3, Width - 7, Height - 7);
                }
        }
    }
    // 勾选框：WinForms 原生 CheckBox 在深色 + 透明底的组合下画的是个纯白方块（选中和未选
    // 中长得一模一样，用户以为点不动），所以这里全自绘：选中 = 主色渐变方框 + 白勾，未选中 = 只有描边。
    internal sealed class ToggleCheck : Control
    {
        bool _checked;
        bool hover;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                AccessibleDescription = _checked ? "已选中" : "未选中";
                Invalidate();
                EventHandler h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        public event EventHandler CheckedChanged;

        public ToggleCheck()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 9F);
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
            AccessibleDescription = "未选中";
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName = Text; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { if (CanFocus) Focus(); Checked = !Checked; base.OnClick(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const int size = 15;
            if (Width < size + 8 || Height < size) return;
            Rectangle box = new Rectangle(0, (Height - size) / 2, size, size);
            using (GraphicsPath gp = Theme.RoundRect(box, 4))
            {
                if (_checked)
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(box.X, box.Y, box.Width, box.Height), Theme.Accent, Theme.Accent2, LinearGradientMode.Horizontal))
                        g.FillPath(bg, gp);
                    using (Pen tick = new Pen(Color.White, 2f))
                    {
                        tick.StartCap = LineCap.Round;
                        tick.EndCap = LineCap.Round;
                        tick.LineJoin = LineJoin.Round;
                        float x = box.X, y = box.Y, s = size;
                        g.DrawLines(tick, new PointF[] {
                            new PointF(x + s * 0.24f, y + s * 0.56f),
                            new PointF(x + s * 0.42f, y + s * 0.74f),
                            new PointF(x + s * 0.78f, y + s * 0.32f) });
                    }
                }
                else
                {
                    using (SolidBrush fill = new SolidBrush(hover ? Color.FromArgb(33, 44, 62) : Color.FromArgb(15, 21, 31)))
                        g.FillPath(fill, gp);
                    using (Pen edge = new Pen(hover ? Theme.EdgeHi : Theme.Edge))
                        g.DrawPath(edge, gp);
                }
            }
            Rectangle tr = new Rectangle(size + 7, 0, Width - size - 7, Height);
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? ForeColor : Theme.TextDim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (Focused && Width > 8 && Height > 8)
                using (Pen focus = new Pen(Color.White))
                {
                    focus.DashStyle = DashStyle.Dot;
                    g.DrawRectangle(focus, 2, 2, Width - 5, Height - 5);
                }
        }
    }

    // 进度条：WinForms 原生 ProgressBar 不吃自定义颜色（永远是系统绿），这里自绘一条蓝色霓虹条
    internal sealed class NeonBar : Control    {
        int _value;
        public int Value
        {
            get { return _value; }
            set
            {
                int v = value < 0 ? 0 : (value > 100 ? 100 : value);
                if (v == _value) return;
                _value = v;
                Invalidate();
            }
        }

        public NeonBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Width, h = Height;
            Rectangle r = new Rectangle(0, 0, w - 1, h - 1);
            if (r.Width > 2 && r.Height > 2)
            {
                using (GraphicsPath gp = Theme.RoundRect(r, 9))
                {
                    using (SolidBrush track = new SolidBrush(Color.FromArgb(13, 18, 27))) g.FillPath(track, gp);
                    int fillW = (int)((w - 2) * (_value / 100.0));
                    if (fillW > 6)
                    {
                        Rectangle fr = new Rectangle(1, 1, fillW, Math.Max(h - 2, 2));
                        using (GraphicsPath fgp = Theme.RoundRect(fr, 8))
                        using (LinearGradientBrush br = new LinearGradientBrush(fr, Theme.Accent, Theme.Accent2, LinearGradientMode.Horizontal))
                            g.FillPath(br, fgp);
                    }
                    using (Pen edge = new Pen(Color.FromArgb(52, 70, 96))) g.DrawPath(edge, gp);
                }
            }
            if (w < 12 || h < 4) return;      // 布局早期可能只有 0 宽，避开 GDI+ 参数异常
            string t = _value + "%";
            SizeF sz = g.MeasureString(t, Font);
            using (SolidBrush fg = new SolidBrush(_value > 60 ? Color.White : Theme.TextDim))
                g.DrawString(t, Font, fg, w - sz.Width - 10, (h - sz.Height) / 2f);
        }
    }

    // 下拉框：原生 ComboBox 的箭头按钮由系统主题绘制（白底），这里自绘一块深色按钮区
    internal sealed class DarkCombo : ComboBox
    {
        public DarkCombo()
        {
            FlatStyle = FlatStyle.Flat;
            DrawMode = DrawMode.OwnerDrawFixed;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            Font = new Font("Microsoft YaHei UI", 9F);
            ItemHeight = 18;
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // WM_PAINT / WM_NCPAINT / WM_SETFOCUS / WM_KILLFOCUS：补画箭头区
            if (m.Msg == 0x000F || m.Msg == 0x0085 || m.Msg == 0x0007 || m.Msg == 0x0008)
            {
                try { PaintArrowArea(); } catch { }
            }
        }

        void PaintArrowArea()
        {
            int bw = SystemInformation.VerticalScrollBarWidth;
            Rectangle btn = new Rectangle(ClientSize.Width - bw - 2, 0, bw + 2, ClientSize.Height);   // 多盖 2px 压住原生白线
            using (Graphics g = CreateGraphics())
            {
                using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, btn);
                using (Pen p = new Pen(Theme.Edge)) g.DrawLine(p, btn.Left + 1, btn.Top + 1, btn.Left + 1, btn.Bottom - 1);
                int cx = btn.Left + 2 + bw / 2;
                int cy = btn.Top + btn.Height / 2;
                Point[] tri = new Point[] {
                    new Point(cx - 4, cy - 2), new Point(cx + 5, cy - 2), new Point(cx, cy + 4) };
                using (SolidBrush tb = new SolidBrush(Theme.Text)) g.FillPolygon(tb, tri);
                // 原生 Flat 风格会画一圈系统白边，这里用主题色盖掉
                using (Pen frame = new Pen(Theme.Edge)) g.DrawRectangle(frame, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            }
        }
    }

    // 带 1px 主题描边的容器：给原生控件（TextBox 之类画不出边框的）套一层
    internal sealed class BorderBox : Panel
    {
        public BorderBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
            Padding = new Padding(1);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (SolidBrush bg = new SolidBrush(BackColor)) e.Graphics.FillRectangle(bg, ClientRectangle);
            using (Pen frame = new Pen(Theme.Edge)) e.Graphics.DrawRectangle(frame, 0, 0, Width - 1, Height - 1);
        }
    }

    internal sealed class SpeedChart : Control
    {
        // 多个下载槽位会从各自的输出线程调用 AddSample，而 OnPaint 在 UI 线程读——
        // 必须在锁内做快照，否则 samples.Count 在绘制途中变化会抛 IndexOutOfRange。
        readonly object sync = new object();
        readonly List<float> samples = new List<float>();
        const int Capacity = 300;

        public SpeedChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;   // 与卡片内底色一致
        }

        public void Clear()
        {
            lock (sync) samples.Clear();
            EtaText = "";
            ElapsedText = "";
            SubText = "";
            Invalidate();
        }

        public void AddSample(double bytesPerSec)
        {
            float mib = (float)(bytesPerSec / 1048576.0);
            if (mib < 0f) mib = 0f;
            lock (sync)
            {
                if (samples.Count >= Capacity) samples.RemoveAt(0);
                samples.Add(mib);
            }
            Invalidate();
        }

        float[] Snapshot()
        {
            lock (sync) return samples.ToArray();
        }

        public float CurrentMib { get { float[] a = Snapshot(); return a.Length == 0 ? 0f : a[a.Length - 1]; } }
        public int SampleCount { get { lock (sync) return samples.Count; } }
        public float AvgMib
        {
            get
            {
                float[] a = Snapshot();
                if (a.Length == 0) return 0f;
                float s = 0f;
                for (int i = 0; i < a.Length; i++) s += a[i];
                return s / a.Length;
            }
        }
        public float PeakMib
        {
            get
            {
                float[] a = Snapshot();
                float m = 0f;
                for (int i = 0; i < a.Length; i++) if (a[i] > m) m = a[i];
                return m;
            }
        }
        public string EtaText = "";
        public string ElapsedText = "";
        public string SubText = "";

        // 卡片变窄时自动降字号，保证状态行永远完整可见。
        // 注意：必须返回“新建的 Font”，绝不能把 baseFont（继承自窗体的共享字体）直接返回 ——
        // 调用处的 using 会把它 Dispose 掉，之后所有用该字体测宽/绘制的控件全会抛“参数无效”。
        static Font FitFont(Graphics g, string text, Font baseFont, float minSize, float maxWidth)
        {
            if (maxWidth < 40f) maxWidth = 40f;
            float size = baseFont.Size;
            while (size > minSize)
            {
                using (Font probe = new Font(baseFont.FontFamily, size, baseFont.Style))
                {
                    if (g.MeasureString(text, probe).Width <= maxWidth) break;
                }
                size -= 0.5f;
            }
            return new Font(baseFont.FontFamily, size, baseFont.Style);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Width, h = Height;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, 0, 0, w, h);

            float[] data = Snapshot();
            float peak = 0f;
            for (int i = 0; i < data.Length; i++) if (data[i] > peak) peak = data[i];

            float max = peak < 1f ? 1f : peak;
            max *= 1.15f;

            int top = 22;                 // 顶部留给状态文字，刻度不再往上挤
            int ph = h - top;

            using (Pen grid = new Pen(Color.FromArgb(30, 39, 52)))
            {
                for (int i = 1; i <= 3; i++)
                {
                    float y = h - 1 - ph * i / 4f;
                    g.DrawLine(grid, 0, y, w, y);
                }
            }

            int n = data.Length;
            if (n >= 2)
            {
                PointF[] pts = new PointF[n];
                for (int i = 0; i < n; i++)
                {
                    float x = w - 2 - (n - 1 - i) * (w - 4) / (float)(Capacity - 1);
                    float y = h - 2 - (data[i] / max) * (ph - 6);
                    pts[i] = new PointF(x, y);
                }
                PointF[] area = new PointF[n + 2];
                Array.Copy(pts, area, n);
                area[n] = new PointF(pts[n - 1].X, h - 2);
                area[n + 1] = new PointF(pts[0].X, h - 2);
                using (LinearGradientBrush fill = new LinearGradientBrush(new Rectangle(0, 0, w, Math.Max(h, 2)), Color.FromArgb(120, Theme.Accent), Color.FromArgb(0, Theme.Accent), LinearGradientMode.Vertical))
                    g.FillPolygon(fill, area);
                using (Pen line = new Pen(Theme.Accent, 1.8f))
                    g.DrawLines(line, pts);
                using (SolidBrush dot = new SolidBrush(Theme.Good))
                    g.FillEllipse(dot, pts[n - 1].X - 3f, pts[n - 1].Y - 3f, 6, 6);
            }

            using (SolidBrush axis = new SolidBrush(Color.FromArgb(150, Theme.TextDim)))
            {
                for (int i = 1; i <= 3; i++)
                {
                    float gy = h - 1 - ph * i / 4f;
                    string ax = string.Format("{0:0.#} MiB/s", max * i / 4f);
                    SizeF sz2 = g.MeasureString(ax, Font);
                    // 贴在网格线“上方”左上角，始终落在控件内，不会被底边裁掉
                    g.DrawString(ax, Font, axis, 7, gy - sz2.Height - 1, StringFormat.GenericTypographic);
                }
            }

            string info = string.Format("当前 {0:0.0} MiB/s   平均 {1:0.0} MiB/s   峰值 {2:0.0} MiB/s", CurrentMib, AvgMib, PeakMib);
            if (ElapsedText.Length > 0) info += "   实际耗时 " + ElapsedText;
            if (EtaText.Length > 0 && EtaText != "NA") info += "   预计剩余 " + EtaText;
            if (SubText.Length > 0) info += "   " + SubText;
            using (Font infof = FitFont(g, info, Font, 7.5f, w - 16))
            using (SolidBrush tb = new SolidBrush(Theme.Text))
                g.DrawString(info, infof, tb, 8, 3, StringFormat.GenericTypographic);

            // 边框：和进度条 / 日志框一致的细描边，否则深底下看不出波形图的边界
            using (GraphicsPath frameGp = Theme.RoundRect(new Rectangle(0, 0, w - 1, h - 1), 10))
            using (Pen frame = new Pen(Theme.Edge)) g.DrawPath(frame, frameGp);
        }
    }

    internal sealed class VideoItem
    {
        public string Id = "";
        public string Title = "";
        public string Uploader = "";
        public string DurationText = "";
    }

    internal sealed class ParseResult
    {
        public bool IsPlaylist;
        public string Title = "";
        public string Uploader = "";
        public string DurationText = "";
        public string MaxRes = "";
        public string ViewCount = "";
        public string VideoId = "";
        public string SourceUrl = "";
        public string Note = "";
        public int MaxH;
        public int MaxW;
        public List<VideoItem> Items = new List<VideoItem>();
    }

    internal sealed class DownloadHistoryEntry
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Uploader { get; set; }
        public string SourceUrl { get; set; }
        public string FilePath { get; set; }
        public long FileSize { get; set; }
        public string DownloadedAt { get; set; }

        public DownloadHistoryEntry()
        {
            Id = "";
            Title = "";
            Uploader = "";
            SourceUrl = "";
            FilePath = "";
            DownloadedAt = "";
        }
    }

    internal static class LocalStateFiles
    {
        // Publish from a unique temporary file beside the target. Never delete
        // the last good target as a fallback when replacement fails.
        internal static void WriteAtomically(string path, string text, Encoding encoding)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool created = false;
            try
            {
                using (FileStream stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    using (StreamWriter writer = new StreamWriter(stream, encoding))
                    {
                        writer.Write(text);
                        writer.Flush();
                        stream.Flush(true);
                    }
                }
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                if (created)
                {
                    try { File.Delete(tmp); }
                    catch (Exception ex) { Report("清理临时状态文件", ex); }
                }
            }
        }

        internal static void Report(string operation, Exception error)
        {
            string message = operation + "失败: " + error.GetType().Name;
            Trace.TraceError(message);
            Program.FileLog(message);
        }
    }

    internal static class DownloadHistory
    {
        static readonly object sync = new object();
        static List<DownloadHistoryEntry> entries;
        static bool historyWritable = true;
        static readonly Dictionary<string, string> localIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly string[] MediaExts = { ".mp4", ".mkv", ".webm", ".mp3", ".m4a", ".flv", ".mov", ".avi", ".ts", ".wav", ".ogg" };

        public static string HistoryPath { get { return Path.Combine(Backend.AppDir, "download_history.json"); } }

        static JavaScriptSerializer NewJson()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            return js;
        }

        static void EnsureLoaded()
        {
            if (entries != null) return;
            entries = new List<DownloadHistoryEntry>();
            try
            {
                string text = File.ReadAllText(HistoryPath, new UTF8Encoding(false, true));
                if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("下载历史为空");
                List<DownloadHistoryEntry> list = NewJson().Deserialize<List<DownloadHistoryEntry>>(text);
                if (list == null || list.Exists(e => e == null))
                    throw new InvalidDataException("下载历史格式无效");
                entries = list;
            }
            catch (FileNotFoundException) { /* No saved history yet. */ }
            catch (Exception ex)
            {
                // Keep unreadable/corrupt history untouched for manual recovery.
                historyWritable = false;
                LocalStateFiles.Report("读取下载历史（原文件已保留，本次会话停止写入）", ex);
            }
        }

        public static int Count
        {
            get { lock (sync) { EnsureLoaded(); return entries.Count; } }
        }

        static string IdFromPath(string path)
        {
            try
            {
                string name = Path.GetFileNameWithoutExtension(path);
                int rb = name.LastIndexOf(']');
                if (rb <= 0) return "";
                int lb = name.LastIndexOf('[', rb - 1);
                if (lb < 0 || rb <= lb + 1) return "";
                return name.Substring(lb + 1, rb - lb - 1).Trim();
            }
            catch { return ""; }
        }

        static bool IsMediaFile(string path)
        {
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            return Array.IndexOf(MediaExts, ext.ToLowerInvariant()) >= 0;
        }

        static void IndexDirectory(string dir)
        {
            try
            {
                foreach (string f in Directory.GetFiles(dir))
                {
                    if (!IsMediaFile(f)) continue;
                    string id = IdFromPath(f);
                    if (id.Length == 0) continue;
                    long len = 0;
                    try { len = new FileInfo(f).Length; } catch { continue; }
                    if (len <= 0) continue;
                    if (!localIndex.ContainsKey(id)) localIndex[id] = f;
                }
            }
            catch { }
            try
            {
                foreach (string sub in Directory.GetDirectories(dir)) IndexDirectory(sub);
            }
            catch { }
        }

        public static void BeginSession(string root)
        {
            lock (sync)
            {
                EnsureLoaded();
                localIndex.Clear();
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
                IndexDirectory(root);
                BackfillFromIndex();
            }
        }

        static void BackfillFromIndex()
        {
            bool changed = false;
            HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                if (!string.IsNullOrEmpty(entries[i].Id)) known.Add(entries[i].Id);
            }
            foreach (KeyValuePair<string, string> kv in localIndex)
            {
                if (known.Contains(kv.Key)) continue;
                try
                {
                    FileInfo fi = new FileInfo(kv.Value);
                    if (!fi.Exists || fi.Length <= 0) continue;
                    DownloadHistoryEntry e = new DownloadHistoryEntry();
                    e.Id = kv.Key;
                    string stem = Path.GetFileNameWithoutExtension(kv.Value);
                    int lb = stem.LastIndexOf('[');
                    e.Title = lb > 0 ? stem.Substring(0, lb).Trim() : stem;
                    e.FilePath = kv.Value;
                    e.FileSize = fi.Length;
                    e.DownloadedAt = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
                    entries.Add(e);
                    known.Add(kv.Key);
                    changed = true;
                }
                catch { }
            }
            if (changed) WriteHistory();
        }

        static void WriteHistory()
        {
            if (!historyWritable) return;
            try
            {
                string json = NewJson().Serialize(entries);
                LocalStateFiles.WriteAtomically(HistoryPath, json, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                LocalStateFiles.Report("保存下载历史（保留上次成功保存的记录）", ex);
            }
        }

        public static string FindExisting(string id, string title)
        {
            if (string.IsNullOrEmpty(id)) return null;
            id = id.Trim();
            if (id.Length == 0) return null;
            lock (sync)
            {
                EnsureLoaded();
                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    DownloadHistoryEntry e = entries[i];
                    if (!string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        if (!string.IsNullOrEmpty(e.FilePath) && File.Exists(e.FilePath) && new FileInfo(e.FilePath).Length > 0)
                            return e.FilePath;
                    }
                    catch { }
                }
                string local;
                if (localIndex.TryGetValue(id, out local))
                {
                    try { if (File.Exists(local) && new FileInfo(local).Length > 0) return local; }
                    catch { }
                }
                return null;
            }
        }

        public static void RecordFile(string path, ParseResult parse, string sourceUrl)
        {
            if (string.IsNullOrEmpty(path)) return;
            path = path.Trim();
            try
            {
                if (!File.Exists(path)) return;
                FileInfo fi = new FileInfo(path);
                if (fi.Length <= 0) return;
                string id = IdFromPath(path);
                if (id.Length == 0) return;
                string title = "";
                string uploader = "";
                if (parse != null)
                {
                    if (!parse.IsPlaylist && string.Equals(parse.VideoId, id, StringComparison.OrdinalIgnoreCase))
                    {
                        title = parse.Title;
                        uploader = parse.Uploader;
                    }
                    for (int i = 0; i < parse.Items.Count; i++)
                    {
                        VideoItem vi = parse.Items[i];
                        if (string.Equals(vi.Id, id, StringComparison.OrdinalIgnoreCase))
                        {
                            title = vi.Title;
                            uploader = vi.Uploader;
                            break;
                        }
                    }
                }
                if (title.Length == 0)
                {
                    string stem = Path.GetFileNameWithoutExtension(path);
                    int lb = stem.LastIndexOf('[');
                    if (lb > 0) title = stem.Substring(0, lb).Trim();
                    if (title.Length == 0) title = stem;
                }
                lock (sync)
                {
                    EnsureLoaded();
                    DownloadHistoryEntry found = null;
                    for (int i = entries.Count - 1; i >= 0; i--)
                    {
                        if (string.Equals(entries[i].Id, id, StringComparison.OrdinalIgnoreCase)) { found = entries[i]; break; }
                    }
                    if (found == null)
                    {
                        found = new DownloadHistoryEntry();
                        found.Id = id;
                        entries.Add(found);
                    }
                    found.Title = title;
                    found.Uploader = uploader;
                    found.FilePath = path;
                    found.FileSize = fi.Length;
                    if (!string.IsNullOrEmpty(sourceUrl)) found.SourceUrl = sourceUrl;
                    found.DownloadedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    localIndex[id] = path;
                    WriteHistory();
                }
            }
            catch { }
        }
    }
    internal sealed class MainForm : Form
    {
        readonly TextBox txtUrl = new TextBox();
        readonly GlowButton btnParse = new GlowButton();
        readonly PictureBox picThumb = new PictureBox();
        readonly Label lblInfo = new Label();
        readonly DarkListView lvList = new DarkListView();
        readonly DarkCombo cmbFormat = new DarkCombo();
        // MKV 容器：合并音画时用 mkv 包（av1/vp9+opus 塞 mp4 有兼容风险）
        readonly ToggleCheck chkMkv = new ToggleCheck();
        // Cookie 不再是「开关」：目录里只要有 cookies.txt 就自动用，没有就走游客/Edge 兜底。
        // 原来的勾选框会误导人以为不勾就不用 cookie，所以换成只读状态提示。
        readonly Label lblCookie = new Label();
        readonly GlowButton btnCookieHelp = new GlowButton();
        readonly GlowButton btnLoginYT = new GlowButton();
        readonly GlowButton btnLoginBili = new GlowButton();
        readonly GlowButton btnKillEdge = new GlowButton();
        readonly ToggleCheck chkClassify = new ToggleCheck();
        readonly Label lblParallel = new Label();
        readonly DarkCombo cmbParallel = new DarkCombo();
        readonly TextBox txtDir = new TextBox();
        readonly GlowButton btnBrowse = new GlowButton();
        readonly GlowButton btnSelAll = new GlowButton();
        readonly GlowButton btnStart = new GlowButton();
        readonly GlowButton btnPause = new GlowButton();
        readonly GlowButton btnCancel = new GlowButton();
        readonly GlowButton btnOpen = new GlowButton();
        readonly GlowButton btnUpdate = new GlowButton();
        readonly NeonBar bar = new NeonBar();
        readonly Label lblHint = new Label();
        readonly Label lblStatus = new Label();
        readonly SpeedChart chart = new SpeedChart();
        readonly TextBox txtLog = new TextBox();
        RoundedCard cardUrl, cardPreview, cardSetup, cardRun, cardChart, cardLog;
        HeaderStrip header;
        Panel body, bodyContent;
        Label[] cardLabels;

        // 暂停/继续：挂起 yt-dlp 进程（含并行槽位里所有子进程），不是中断。
        // 说明：Windows 没有 SIGSTOP，只能用 ntdll 的 NtSuspendProcess / NtResumeProcess。
        [System.Runtime.InteropServices.DllImport("ntdll.dll")]
        static extern int NtSuspendProcess(IntPtr processHandle);
        [System.Runtime.InteropServices.DllImport("ntdll.dll")]
        static extern int NtResumeProcess(IntPtr processHandle);

        bool paused;
        bool stopArmed;   // 已请求"跑完当前这一个再停"（再点一次终止＝立刻杀）

        Process proc;
        bool running;
        string lastDir = "";
        int okCount;
        int failCount;
        bool cancelled;
        int attempt;
        int netRetry;                  // 「失败自动重试一轮」的计数：每轮任务最多补跑一次
        int lastSerialMode;
        string lastSerialItems = null;
        bool lastUseCookies;
        string lastErrLine = "";
        string currentUrl = "";
        string parsedUrl = "";
        ParseResult parse = null;
        int fileIndex;
        int fileTotal;
        long lastBytes = -1;
        DateTime lastT;
        DateTime lastProgAt;
        bool stallNotified;
        bool botHintShown;
        readonly System.Windows.Forms.Timer watchdog = new System.Windows.Forms.Timer();

        // ── 播放列表并行下载：最多同时跑 N 个 yt-dlp（N = 1..9，由下拉框选） ──
        // 每个进程只负责一个条目（--playlist-items <序号>），跑完就从队列里补一个进来，
        // 这样既不会把整表塞进一个进程，也能把带宽/CPU 吃满。
        class Slot
        {
            public Process P;
            public string Item;
            public long LastBytes = -1;
            public DateTime LastT = DateTime.UtcNow;
            public bool BotHinted;
            public string ErrLine = "";
        }
        readonly object slotLock = new object();
        readonly List<Slot> slots = new List<Slot>();
        readonly List<string> itemQueue = new List<string>();
        readonly HashSet<string> retriedItems = new HashSet<string>();
        int parallelMax = 3;
        int itemsTotal;
        int itemsDone;
        int lastMode;
        bool parallelRunning;

        // ── 关闭策略：点 X 不直接退出，先问「最小化到托盘」还是「退出程序」 ──
        // 托盘模式下窗口隐藏但进程继续跑，正在进行的下载不受影响；只有用户在对话框里
        // 明确选「退出程序」（或托盘菜单里点退出）才会真正结束进程。
        bool exitConfirmed;
        NotifyIcon trayIcon;

        public MainForm()
        {
            Text = "视界下载器";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            ClientSize = new Size(940, 860);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9F);
            MinimumSize = new Size(880, 600);
            BackColor = Theme.Edge;   // 无边框窗体：四周 1px 露出的就是这个颜色，当作外描边
            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.None;   // 系统标题栏在 Win10 上改不了颜色（被强调色覆盖），直接自绘

            header = new HeaderStrip();
            header.SetBounds(1, 1, 938, 60);
            header.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            body = new Panel();
            body.SetBounds(1, 61, 938, 798);
            body.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            body.BackColor = Theme.Bg;   // 无边框窗体靠 header 的渐变和卡片自证边界
            body.AutoScroll = true;
            bodyContent = new Panel();
            bodyContent.SetBounds(0, 0, 938, 798);
            bodyContent.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            bodyContent.BackColor = Theme.Bg;

            // 先铺背景卡片（圆角渐变底），再把真正的控件叠上去
            cardUrl = NewCard(10, 10, 920, 52, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            cardPreview = NewCard(10, 74, 920, 196, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            cardSetup = NewCard(10, 282, 920, 124, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            cardRun = NewCard(10, 418, 920, 110, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            cardChart = NewCard(10, 540, 920, 140, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            cardLog = NewCard(10, 692, 920, 96, AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right);

            // ── 地址栏 ──
            Label l1 = CardLabel("视频地址", 14, 17, 64);
            RoundedCard boxUrl = WrapInput(txtUrl, 86, 11, 700, 30, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            txtUrl.Font = new Font("Consolas", 9.5F);
            txtUrl.Text = "";   // 不自动读取剪贴板，地址只由用户手动粘贴

            btnParse.SetBounds(802, 11, 104, 30);
            btnParse.Text = "解析预览";
            btnParse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnParse.Primary = true;
            btnParse.Click += BtnParseClick;
            cardUrl.Controls.AddRange(new Control[] { l1, boxUrl, btnParse });

            // ── 预览区 ──
            Label lp = CardLabel("预览", 14, 8, 60);
            picThumb.SetBounds(14, 32, 232, 148);
            picThumb.SizeMode = PictureBoxSizeMode.Zoom;
            picThumb.BackColor = Theme.Panel;
            picThumb.Visible = false;

            lblInfo.SetBounds(258, 32, 646, 148);
            lblInfo.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            lblInfo.BackColor = Theme.Panel;
            lblInfo.ForeColor = Theme.Text;
            lblInfo.Padding = new Padding(14, 12, 14, 12);
            lblInfo.Visible = false;

            lvList.SetBounds(14, 32, 886, 148);
            lvList.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            lvList.Columns.Add("#", 64);
            lvList.Columns.Add("标题", 610);
            lvList.Columns.Add("时长", 84);
            lvList.Columns.Add("作者", 128);
            lvList.Visible = false;

            lblHint.SetBounds(14, 32, 886, 148);
            lblHint.Text = "把视频 / 播放列表链接粘到上面，点「解析预览」——单视频看信息卡，列表看勾选清单";
            lblHint.TextAlign = ContentAlignment.MiddleCenter;
            lblHint.ForeColor = Theme.TextDim;
            lblHint.Font = new Font("Microsoft YaHei UI", 9.5F);
            lblHint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            lblHint.Visible = true;
            cardPreview.Controls.AddRange(new Control[] { lp, picThumb, lblInfo, lvList, lblHint });

            // ── 设置区 ──
            Label l2 = CardLabel("画质", 14, 17, 44);
            cmbFormat.SetBounds(60, 13, 214, 28);
            cmbFormat.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbFormat.Items.AddRange(new object[] { "自动（最高 4K）", "4K（2160p）", "2K（1440p）", "1080p", "720p", "480p", "360p", "仅音频 m4a", "原画·最高", "原画·AV1", "原画·HDR", "兼容 H.264", "仅音频·opus" });
            cmbFormat.SelectedIndex = 0;

            lblCookie.SetBounds(288, 19, 232, 20);
            lblCookie.AutoSize = false;
            lblCookie.TextAlign = ContentAlignment.MiddleLeft;
            lblCookie.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            btnCookieHelp.SetBounds(806, 16, 100, 26);
            btnCookieHelp.Text = "Cookie 获取";
            btnCookieHelp.Font = new Font("Microsoft YaHei UI", 8.6F);
            btnCookieHelp.Primary = false;
            btnCookieHelp.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnCookieHelp.Click += delegate { OpenCookieHelp(); };

            btnLoginYT.SetBounds(522, 16, 82, 26);
            btnLoginYT.Text = "油管登录";
            btnLoginYT.Font = new Font("Microsoft YaHei UI", 8.4F);
            btnLoginYT.Primary = false;
            btnLoginYT.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnLoginYT.Click += delegate { OpenLogin("youtube"); };

            btnLoginBili.SetBounds(606, 16, 78, 26);
            btnLoginBili.Text = "B站登录";
            btnLoginBili.Font = new Font("Microsoft YaHei UI", 8.4F);
            btnLoginBili.Primary = false;
            btnLoginBili.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnLoginBili.Click += delegate { OpenLogin("bilibili"); };

            btnKillEdge.SetBounds(692, 16, 108, 26);
            btnKillEdge.Text = "一键关闭 Edge";
            btnKillEdge.Font = new Font("Microsoft YaHei UI", 8.4F);
            btnKillEdge.Primary = false;
            btnKillEdge.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnKillEdge.Click += BtnKillEdgeClick;

            Label l3 = CardLabel("保存到", 14, 59, 44);
            RoundedCard boxDir = WrapInput(txtDir, 60, 53, 556, 30, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            txtDir.Text = DefaultDir();

            btnBrowse.SetBounds(624, 53, 92, 30);
            btnBrowse.Text = "浏览…";
            btnBrowse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnBrowse.Click += BtnBrowseClick;

            btnSelAll.SetBounds(724, 53, 182, 30);
            btnSelAll.Text = "全选 / 全不选";
            btnSelAll.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnSelAll.Visible = false;
            btnSelAll.Click += BtnSelAllClick;

            chkClassify.SetBounds(14, 96, 190, 22);
            chkClassify.Text = "按作者 / 年月分类";
            chkClassify.Checked = true;

            chkMkv.SetBounds(216, 96, 190, 22);
            chkMkv.Text = "合并成 MKV";
            chkMkv.Checked = false;

            lblParallel.SetBounds(660, 98, 96, 20);
            lblParallel.Text = "并行下载";
            lblParallel.ForeColor = Theme.TextDim;
            lblParallel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            cmbParallel.SetBounds(762, 94, 84, 28);
            cmbParallel.DropDownStyle = ComboBoxStyle.DropDownList;
            for (int i = 1; i <= 9; i++) cmbParallel.Items.Add(i.ToString());
            cmbParallel.SelectedIndex = 2;
            cmbParallel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            cardSetup.Controls.AddRange(new Control[] { l2, cmbFormat, lblCookie, btnLoginYT, btnLoginBili, btnKillEdge, btnCookieHelp, l3, boxDir, btnBrowse, btnSelAll, chkClassify, chkMkv, lblParallel, cmbParallel });

            // ── 操作条 + 进度 ──
            btnStart.SetBounds(14, 14, 146, 32);
            btnStart.Text = "开始下载";
            btnStart.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            btnStart.Primary = true;
            btnStart.Click += BtnStartClick;

            btnPause.SetBounds(168, 14, 96, 32);
            btnPause.Text = "暂停任务";
            btnPause.Enabled = false;
            btnPause.Click += BtnPauseClick;

            btnCancel.SetBounds(272, 14, 96, 32);
            btnCancel.Text = "取消任务";
            btnCancel.Enabled = false;
            btnCancel.Click += BtnCancelClick;

            btnOpen.SetBounds(376, 14, 120, 32);
            btnOpen.Text = "打开文件夹";
            btnOpen.Click += BtnOpenClick;

            // 一键更新 yt-dlp：YouTube 一改版，旧引擎就解析失败，比任何调参都值得一个按钮
            btnUpdate.SetBounds(790, 14, 116, 32);
            btnUpdate.Text = "更新引擎";
            btnUpdate.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnUpdate.Click += BtnUpdateClick;

            bar.SetBounds(14, 58, 886, 18);
            bar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            lblStatus.SetBounds(14, 82, 886, 18);
            lblStatus.Text = "就绪";
            lblStatus.ForeColor = Theme.TextDim;
            lblStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            cardRun.Controls.AddRange(new Control[] { btnStart, btnPause, btnCancel, btnOpen, btnUpdate, bar, lblStatus });

            // ── 速度波形 ──
            Label lc = CardLabel("速度曲线", 14, 8, 90);
            chart.SetBounds(14, 32, 886, 96);
            chart.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            cardChart.Controls.AddRange(new Control[] { lc, chart });

            // ── 日志 ──
            Label ll = CardLabel("日志", 14, 8, 60);
            cardLog.Padding = new Padding(14, 28, 14, 12);
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.Dock = DockStyle.Fill;
            txtLog.BackColor = Color.FromArgb(12, 17, 25);
            txtLog.ForeColor = Color.FromArgb(203, 214, 229);
            txtLog.Font = new Font("Consolas", 8.6F);
            txtLog.WordWrap = true;
            cardLog.Controls.AddRange(new Control[] { ll, txtLog });

            bodyContent.Controls.AddRange(new Control[] { cardUrl, cardPreview, cardSetup, cardRun, cardChart, cardLog });
            body.Controls.Add(bodyContent);
            body.Paint += delegate(object s2, PaintEventArgs pe) { Theme.DrawWall(pe.Graphics, (Control)s2); };
            bodyContent.Paint += delegate(object s2, PaintEventArgs pe) { Theme.DrawWall(pe.Graphics, (Control)s2); };
            Controls.AddRange(new Control[] { body, header });
            body.SizeChanged += delegate { LayoutScrollableBody(); };
            LayoutScrollableBody();

            header.PickBgHandler = PickBackground;
            header.ClearBgHandler = ClearBackground;
            header.BgMenu = BuildBgMenu();
            SizeChanged += delegate { if (Theme.Wall != null || Theme.WallPath.Length > 0) BuildWall(); };
            setCardsBack();

            // 启动后异步探测后端（python / yt-dlp / ffmpeg），避免首帧状态胶囊误报"ffmpeg 缺失"
            Load += delegate
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    try { Backend.Init(); } catch { }
                    if (header != null) header.Invalidate();
                });
            };

            FormClosing += MainFormClosing;
            FormClosed += delegate { DisposeTrayIcon(); };

            // 看门狗：yt-dlp 在"连接卡死/没有数据"时不会吐任何进度行，
            // 界面会一直像"卡住"——超时后明确告诉用户是网络在等数据。
            watchdog.Interval = 5000;
            watchdog.Tick += WatchdogTick;

            // 统一主题（黑底 + 蓝紫强调）
            Theme.Apply(this);
            UpdateCookieUi();
            // 贴片收尾：卡片上的标签保持暗色，信息卡回到深底
            cardLabels = new Label[] { l1, l2, l3, lp, lc, ll };
            ApplyLabelColors();
            lblHint.ForeColor = Theme.TextDim;
            lblStatus.ForeColor = Theme.TextDim;
            lblParallel.ForeColor = Theme.TextDim;
            lblInfo.BackColor = Theme.Panel;
            lblInfo.ForeColor = Theme.Text;
            picThumb.BackColor = Theme.Panel;
            txtLog.BackColor = Color.FromArgb(12, 17, 25);

            LoadUiPrefs();
            BuildWall();
        }

        // The inner layout must always be tall enough for every card.
        void LayoutScrollableBody()
        {
            int height = Math.Max(798, body.Height);
            int width = Math.Max(1, body.Width - (height > body.Height ? SystemInformation.VerticalScrollBarWidth : 0));
            bodyContent.Size = new Size(width, height);
        }

        // ── 自定义背景图：路径存 ui.cfg，启动时读；选图后立刻重合成并整窗重绘 ──
        string UiCfgPath { get { return Path.Combine(Application.StartupPath, "ui.cfg"); } }
        bool uiPrefsWritable = true;

        void LoadUiPrefs()
        {
            try
            {
                string[] lines = File.ReadAllLines(UiCfgPath, new UTF8Encoding(false, true));
                string pendingPath = Theme.WallPath;
                int pendingMode = Theme.BgMode;
                bool foundPath = false, foundMode = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    if (string.IsNullOrWhiteSpace(ln)) continue;
                    if (ln.StartsWith("bg=") && !foundPath) { pendingPath = ln.Substring(3).Trim(); foundPath = true; }
                    else if (ln.StartsWith("bgmode=") && !foundMode)
                    {
                        int mode;
                        if (!int.TryParse(ln.Substring(7).Trim(), out mode))
                            throw new InvalidDataException("背景模式无效");
                        pendingMode = Math.Max(0, Math.Min(2, mode));
                        foundMode = true;
                    }
                    else throw new InvalidDataException("界面配置格式无效");
                }
                if (!foundPath || !foundMode) throw new InvalidDataException("界面配置不完整");
                Theme.WallPath = pendingPath;
                Theme.BgMode = pendingMode;
            }
            catch (FileNotFoundException) { /* No saved preferences yet. */ }
            catch (Exception ex)
            {
                uiPrefsWritable = false;
                LocalStateFiles.Report("读取界面配置（原文件已保留，本次会话停止写入）", ex);
                MessageBox.Show("无法读取界面配置，原文件已保留。当前会话的背景设置将不会保存。", "视界下载器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void SaveUiPrefs()
        {
            if (!uiPrefsWritable) return;
            try
            {
                LocalStateFiles.WriteAtomically(UiCfgPath, "bg=" + Theme.WallPath + "\r\n" + "bgmode=" + Theme.BgMode + "\r\n", Encoding.UTF8);
            }
            catch (Exception ex)
            {
                LocalStateFiles.Report("保存界面配置", ex);
                MessageBox.Show("背景设置已应用于本次会话，但未能保存到磁盘。原配置不会被删除。", "视界下载器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void BuildWall()
        {
            if (Theme.Wall != null) { Theme.Wall.Dispose(); Theme.Wall = null; }
            string path = Theme.WallPath;
            if (path.Length == 0 || !File.Exists(path)) return;
            Bitmap src = null;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    src = new Bitmap(fs);   // 用流读，避免把用户选的文件锁住
            }
            catch { return; }
            try
            {
                int w = Math.Max(1, ClientSize.Width), h = Math.Max(1, ClientSize.Height);
                Bitmap wall = new Bitmap(w, h);
                using (Graphics gg = Graphics.FromImage(wall))
                {
                    gg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    gg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    // cover：等比放大到铺满，多余部分居中裁掉（不拉伸变形、不留黑边）
                    double sc = Math.Max((double)w / src.Width, (double)h / src.Height);
                    int dw = (int)Math.Ceiling(src.Width * sc), dh = (int)Math.Ceiling(src.Height * sc);
                    // 先画到 1/10 的小图上再放大回来 = 廉价模糊，图片不抢文字、也不显 JPEG 噪点
                    int sw = Math.Max(1, w / 10), sh = Math.Max(1, h / 10);
                    using (Bitmap small = new Bitmap(sw, sh))
                    {
                        using (Graphics sg = Graphics.FromImage(small))
                        {
                            sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            sg.DrawImage(src, new Rectangle(0, 0, sw, sh));
                        }
                        gg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        gg.DrawImage(small, new Rectangle(0, 0, w, h));
                    }
                    // 压暗：上浅下深，保证白字在任何亮图上都读得清
                    int at, ab;
                    Theme.WallAlpha(out at, out ab);
                    using (LinearGradientBrush ov = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(at, 6, 9, 14), Color.FromArgb(ab, 6, 9, 14), LinearGradientMode.Vertical))
                        gg.FillRectangle(ov, 0, 0, w, h);
                }
                Theme.Wall = wall;
            }
            finally { src.Dispose(); }
            ApplyLabelColors();
            if (header != null) header.Invalidate();
            if (body != null) body.Invalidate(true);
            Invalidate(true);
        }

        void ApplyLabelColors()
        {
            Color c = Theme.LabelColor;
            if (cardLabels != null)
                for (int i = 0; i < cardLabels.Length; i++) if (cardLabels[i] != null) cardLabels[i].ForeColor = c;
            if (lblHint != null) lblHint.ForeColor = c;
            if (lblStatus != null) lblStatus.ForeColor = c;
            if (lblParallel != null) lblParallel.ForeColor = c;
        }

        ContextMenuStrip BuildBgMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.BackColor = Theme.Card;
            m.ForeColor = Theme.Text;
            m.Renderer = new ToolStripProfessionalRenderer(new BgMenuColors());
            string[] names = new string[] { "清晰（壁纸最明显）", "均衡", "暗底（文字最稳）" };
            for (int i = 0; i < 3; i++)
            {
                int mode = i;
                ToolStripMenuItem it = new ToolStripMenuItem(names[i]);
                it.Checked = Theme.BgMode == mode;
                it.Tag = mode;
                it.Click += delegate
                {
                    Theme.BgMode = mode;
                    SaveUiPrefs();
                    BuildWall();
                    for (int k = 0; k < m.Items.Count; k++)
                    {
                        ToolStripMenuItem mi = m.Items[k] as ToolStripMenuItem;
                        if (mi != null && mi.Tag is int) mi.Checked = (int)mi.Tag == mode;
                    }
                };
                m.Items.Add(it);
            }
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem pick = new ToolStripMenuItem("选择图片…");
            pick.Click += delegate { PickBackground(); };
            m.Items.Add(pick);
            ToolStripMenuItem clr = new ToolStripMenuItem("清除背景");
            clr.Click += delegate { ClearBackground(); };
            m.Items.Add(clr);
            return m;
        }

        // 菜单配色（默认的 Office 蓝选中条跟深色界面不搭）
        sealed class BgMenuColors : ProfessionalColorTable
        {
            public override Color MenuItemSelected { get { return Color.FromArgb(38, 58, 88); } }
            public override Color MenuItemBorder { get { return Theme.Edge; } }
            public override Color MenuBorder { get { return Theme.Edge; } }
            public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
            public override Color SeparatorDark { get { return Theme.Edge; } }
            public override Color SeparatorLight { get { return Theme.Card; } }
        }

        void PickBackground()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "选一张背景图（左键换，右键清除）";
                d.Filter = "图片|*.jpg;*.jpeg;*.png;*.bmp;*.gif|所有文件|*.*";
                d.RestoreDirectory = true;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Theme.WallPath = d.FileName;
                SaveUiPrefs();
                BuildWall();
            }
        }

        void ClearBackground()
        {
            Theme.WallPath = "";
            SaveUiPrefs();
            BuildWall();
        }

        // 卡片先加进 body，再让它们沉到底层，这样上面的控件都浮在卡片之上
        // Cookie 来源固定成一条规则：目录里有 cookies.txt（>500 字节）就自动带 --cookies；
        // 没有就什么都不带（YouTube 会退回 tv_embedded 游客通道）。这里只负责把状态写清楚。
        void UpdateCookieUi()
        {
            string f = Path.Combine(Backend.ParentDir, "cookies.txt");
            bool ok = false;
            long len = 0;
            try
            {
                FileInfo fi = new FileInfo(f);
                ok = fi.Exists && fi.Length > 500;
                if (ok) len = fi.Length;
            }
            catch { }
            if (ok)
            {
                lblCookie.Text = string.Format("Cookie：cookies.txt 已就绪（{0:0.0} KB）", len / 1024.0);
                lblCookie.ForeColor = Color.FromArgb(53, 224, 161);
            }
            else
            {
                lblCookie.Text = "Cookie：缺少 cookies.txt（YouTube 会被判机器人）";
                lblCookie.ForeColor = Color.FromArgb(255, 179, 71);
            }
            EnsureCookieHelpFile();
        }

        // 点「Cookie 获取」直接落到本地说明：不依赖网络，也不猜扩展地址。
        void OpenCookieHelp()
        {
            try
            {
                string f = EnsureCookieHelpFile();
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f) { UseShellExecute = true });
            }
            catch (Exception ex) { Log("打开 Cookie 说明失败：" + ex.Message); }
        }

        // 内置登录（4K Downloader Plus 同款）：弹 WebView2 登录窗，登录完成后
        // 直接从 CookieManager 导出登录态写成 cookies.txt，不用装扩展、不用开 Edge。
        void OpenLogin(string site)
        {
            try
            {
                string profile = Path.Combine(Backend.ParentDir, "wv2profile");
                LoginForm f = new LoginForm(site, profile);
                f.Owner = this;
                f.ShowDialog(this);
                UpdateCookieUi();
                if (f.SavedOk) Log(f.SiteName + " 登录 Cookie 已写入 cookies.txt");
            }
            catch (Exception ex) { Log("内置登录打开失败：" + ex.Message); }
        }

        // 一键关掉 Edge：Cookies 导出/写 cookies.txt 时浏览器会锁库，先清场最省事。
        void BtnKillEdgeClick(object sender, EventArgs e)
        {
            int n = 0;
            try
            {
                foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName("msedge"))
                {
                    try { p.Kill(); n++; }
                    catch { }
                }
            }
            catch (Exception ex) { Log("关闭 Edge 失败：" + ex.Message); }
            if (n > 0) Log(string.Format("已强制关闭 Edge：{0} 个进程", n));
            else Log("当前没有运行中的 Edge，不用关。");
            UpdateCookieUi();
        }

        internal static string EnsureCookieHelpFile()
        {
            string f = Path.Combine(Backend.ParentDir, "Cookie获取说明.txt");
            try
            {
                if (File.Exists(f) && new FileInfo(f).Length > 200 && File.ReadAllText(f).Contains("内置登录")) return f;
                StringBuilder b = new StringBuilder();
                b.AppendLine("Cookie 获取说明（内置登录，不用装扩展）");
                b.AppendLine("==========================================================");
                b.AppendLine();
                b.AppendLine("1) 在设置区点「油管登录」→ 弹出内置浏览器，");
                b.AppendLine("   在页面里登录你的 Google 账号（登录后能正常看视频）。");
                b.AppendLine();
                b.AppendLine("2) 点窗口右上角「完成并保存 Cookie」，");
                b.AppendLine("   程序自动把登录态写进 cookies.txt，下载时自动带上。");
                b.AppendLine();
                b.AppendLine("3) B 站同理：点「B站登录」→ 扫码或账密登录 → 完成。");
                b.AppendLine();
                b.AppendLine("4) 之后直接下载即可，不需要 Edge、不需要任何扩展。");
                b.AppendLine();
                b.AppendLine("注意");
                b.AppendLine("----");
                b.AppendLine("- 登录窗口会记住登录态：下次只要打开窗口点一次「完成」，");
                b.AppendLine("  就能刷新 Cookie，不用重新登录。");
                b.AppendLine("- cookies.txt 同时保存油管和 B 站两套 Cookie，互不覆盖；");
                b.AppendLine("  以前用扩展导出的老 cookies.txt 也会保留合并。");
                b.AppendLine("- cookie 会过期：遇到「Sign in to confirm you are not a bot」");
                b.AppendLine("  或 B 站提示登录失效，重新进登录窗口点一次完成即可。");
                b.AppendLine("- 系统太旧没有 WebView2 运行时的话，登录窗口会给出安装链接，");
                b.AppendLine("  装一次以后就一劳永逸。");
                File.WriteAllText(f, b.ToString(), new UTF8Encoding(false));
            }
            catch { }
            return f;
        }

        void setCardsBack()
        {
            cardUrl.SendToBack();
            cardPreview.SendToBack();
            cardSetup.SendToBack();
            cardRun.SendToBack();
            cardChart.SendToBack();
            cardLog.SendToBack();
        }

        static RoundedCard NewCard(int x, int y, int w, int h, AnchorStyles a)
        {
            RoundedCard c = new RoundedCard();
            c.SetBounds(x, y, w, h);
            c.Anchor = a;
            return c;
        }

        static Label CardLabel(string text, int x, int y, int width)
        {
            Label l = new Label();
            l.Text = text;
            l.SetBounds(x, y, width, 20);
            l.ForeColor = Theme.TextDim;
            l.BackColor = Color.Transparent;
            return l;
        }

        static RoundedCard WrapInput(Control inner, int x, int y, int w, int h, AnchorStyles a)
        {
            RoundedCard box = new RoundedCard(Theme.Panel, Theme.Panel);
            box.BackColor = Theme.Card;   // 圆角外的那点像素要跟底下的卡片同色，不然露深色方角
            box.Glass = false;            // 输入框不透明：后面透出图片会看不清字
            box.Radius = 8;
            box.SetBounds(x, y, w, h);
            box.Anchor = a;
            TextBoxBase tb = inner as TextBoxBase;
            if (tb != null) tb.BorderStyle = BorderStyle.None;
            inner.BackColor = Theme.Panel;
            inner.ForeColor = Theme.Text;
            box.Controls.Add(inner);
            // 单行 EDIT 控件永远把文字顶在自己客户区的上沿，Dock=Fill 会把字顶到圆角框线上、
            // 下面留一大条空白。这里手动把它垂直居中（单行 TextBox 高度由字体决定，拉不高）。
            inner.Dock = DockStyle.None;
            if (tb != null) inner.Height = tb.PreferredHeight;  // 单行框的“自然高度”只有 TextBoxBase 有
            inner.Left = 10;
            inner.Width = Math.Max(40, w - 20);
            inner.Top = Math.Max(1, (h - inner.Height) / 2);
            inner.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            return box;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(this);   // 标题栏也深色
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            MaximizedBounds = Screen.FromControl(this).WorkingArea;   // 无边框窗体最大化时不要盖住任务栏
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW：无边框窗口也要有投影
                return cp;
            }
        }

        const int WM_NCHITTEST = 0x84;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
            {
                int sx = m.LParam.ToInt32();
                Point p = PointToClient(new Point((short)(sx & 0xffff), (short)((sx >> 16) & 0xffff)));
                int edge = 6;
                bool l = p.X <= edge, r = p.X >= ClientSize.Width - edge - 1;
                bool t = p.Y <= edge, b = p.Y >= ClientSize.Height - edge - 1;
                int hit = 0;
                if (t && l) hit = HTTOPLEFT;
                else if (t && r) hit = HTTOPRIGHT;
                else if (b && l) hit = HTBOTTOMLEFT;
                else if (b && r) hit = HTBOTTOMRIGHT;
                else if (l) hit = HTLEFT;
                else if (r) hit = HTRIGHT;
                else if (t) hit = HTTOP;
                else if (b) hit = HTBOTTOM;
                if (hit != 0) { m.Result = (IntPtr)hit; return; }
            }
            base.WndProc(ref m);
        }

        void WatchdogTick(object sender, EventArgs e)
        {
            if (!running) { watchdog.Stop(); return; }
            if (paused) { lastProgAt = DateTime.UtcNow; return; }   // 暂停期间不算卡住
            double silent = (DateTime.UtcNow - lastProgAt).TotalSeconds;
            if (silent > 15 && !stallNotified)
            {
                stallNotified = true;
                lblStatus.Text = "暂无新进度（" + (int)silent + " 秒），原因尚未确认";
                StreamLog("STALL " + (int)silent + "s 无进度行");
                Log("等待网络数据…（" + (int)silent + " 秒没有新数据，CDN/代理在卡）");
            }
        }

        static BorderBox WrapBox(Control inner, int x, int y, int w, int h, AnchorStyles anchor, Color fill)
        {
            BorderBox box = new BorderBox();
            box.SetBounds(x, y, w, h);
            box.Anchor = anchor;
            box.BackColor = fill;
            TextBoxBase tb = inner as TextBoxBase;
            if (tb != null) tb.BorderStyle = BorderStyle.None;
            inner.BackColor = fill;
            inner.Dock = DockStyle.Fill;
            box.Controls.Add(inner);
            return box;
        }

        static Label MakeLabel(string text, int x, int y, int width = 64)
        {
            Label l = new Label();
            l.Text = text;
            l.SetBounds(x, y, width, 20);
            l.ForeColor = Color.FromArgb(60, 70, 85);
            return l;
        }

        static string DefaultDir()
        {
            string d = @"D:\ASMR";
            try { Directory.CreateDirectory(d); } catch { }
            if (!Directory.Exists(d)) d = Path.Combine(Backend.ParentDir, "下载");
            try { Directory.CreateDirectory(d); } catch { }
            return d;
        }

        void Log(string s)
        {
            if (txtLog.Lines.Length > 600)
            {
                string[] keep = new string[300];
                Array.Copy(txtLog.Lines, txtLog.Lines.Length - 300, keep, 0, 300);
                txtLog.Lines = keep;
            }
            txtLog.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine);
            // 没有滚动条了，手动跟到末尾
            try { txtLog.SelectionStart = txtLog.TextLength; txtLog.SelectionLength = 0; txtLog.ScrollToCaret(); } catch { }
        }

        // 调试用：把 yt-dlp 每一行原始输出落盘，定位"波形图不动"到底是没收到行还是解析坏了。
        static void StreamLog(string s)
        {
            try
            {
                File.AppendAllText(Path.Combine(Backend.AppDir, "stream.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch { }
        }

        void BtnBrowseClick(object sender, EventArgs e)
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "选择保存文件夹";
                if (Directory.Exists(txtDir.Text)) d.SelectedPath = txtDir.Text;
                if (d.ShowDialog(this) == DialogResult.OK) txtDir.Text = d.SelectedPath;
            }
        }

        void BtnOpenClick(object sender, EventArgs e)
        {
            string d = (txtDir.Text ?? "").Trim().Trim('"');
            if (d.Length == 0 || !Directory.Exists(d)) d = DefaultDir();
            // 同时写界面日志框和 app.log：界面里那行给用户看，app.log 里那行给本小姐事后排查用
            bool ok = Program.OpenFolder(d, delegate(string s) { Log(s); Program.FileLog(s); });
            if (!ok)
            {
                try { Clipboard.SetText(d); } catch { }
                MessageBox.Show(this,
                    "打开文件夹失败：\n" + d + "\n\n路径已复制到剪贴板，可直接粘进资源管理器地址栏。\n\n" +
                    "（若本程序是被其他程序/沙箱拉起的，explorer.exe 可能起不来；" +
                    "从桌面快捷方式自己启动本程序通常就正常了。详情见 app.log）",
                    "打开文件夹", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void BtnSelAllClick(object sender, EventArgs e)
        {
            bool any = false;
            foreach (ListViewItem it in lvList.Items) if (it.Checked) { any = true; break; }
            foreach (ListViewItem it in lvList.Items) it.Checked = !any;
        }

        void MainFormClosing(object sender, FormClosingEventArgs e)
        {
            LogClose("CLOSING reason=" + e.CloseReason + " exitConfirmed=" + exitConfirmed + " running=" + running);
            // 用户点右上角 X：先问一句「托盘待命」还是「真退出」；
            // 只有系统关机（WindowsShutDown）不拦——那种情况下必须放行，否则关不掉。
            // 注意：CloseReason 不能只信 UserClosing —— 任务管理器/taskkill 发来的 WM_CLOSE
            // 会被 .NET 标成 TaskManagerClosing，一样该问用户。
            if (!exitConfirmed && e.CloseReason != CloseReason.WindowsShutDown)
            {
                e.Cancel = true;
                int choice = AskCloseChoice();
                if (choice == 0)
                {
                    MinimizeToTray();
                }
                else if (choice == 1)
                {
                    exitConfirmed = true;
                    if (paused) SetPaused(false);   // 别把挂起的 yt-dlp 留在后台
                    if (running) KillProcess();
                    Close();
                }
                return;
            }
            if (paused) SetPaused(false);
            if (running) KillProcess();
        }

        static void LogClose(string s)
        {
            try
            {
                File.AppendAllText(Path.Combine(Backend.AppDir, "app.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine);
            }
            catch { }
        }

        /// <summary>返回 0=最小化到托盘，1=退出程序，2=取消。</summary>
        int AskCloseChoice()
        {
            using (Form dlg = new Form())
            {
                dlg.Text = "关闭窗口";
                dlg.Icon = Icon;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MinimizeBox = false;
                dlg.MaximizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.ClientSize = new Size(266, 148);
                dlg.Font = Font;
                dlg.BackColor = Theme.Bg;
                dlg.HandleCreated += delegate { Theme.DarkTitleBar(dlg); };

                Label msg = new Label();
                msg.SetBounds(18, 16, 230, 56);
                msg.Text = running
                    ? "正在下载中。\r\n最小化到托盘继续下载；「退出程序」会中断下载。"
                    : "要最小化到托盘（双击图标恢复），还是直接退出程序？";
                msg.ForeColor = Theme.Text;
                msg.Font = new Font("Microsoft YaHei UI", 9.5F);

                Button bMin = new Button();
                bMin.Text = "最小化到托盘";
                bMin.SetBounds(14, 92, 116, 34);
                bMin.DialogResult = DialogResult.Yes;
                bMin.BackColor = Theme.AccentDeep;
                bMin.ForeColor = Color.White;
                bMin.FlatStyle = FlatStyle.Flat;
                bMin.FlatAppearance.BorderColor = Theme.Accent;
                bMin.FlatAppearance.BorderSize = 1;

                Button bExit = new Button();
                bExit.Text = "退出程序";
                bExit.SetBounds(138, 92, 106, 34);
                bExit.DialogResult = DialogResult.No;
                bExit.FlatStyle = FlatStyle.Flat;
                bExit.BackColor = Theme.Panel;
                bExit.ForeColor = Theme.Text;
                bExit.FlatAppearance.BorderColor = Theme.Edge;

                dlg.Controls.AddRange(new Control[] { msg, bMin, bExit });
                Theme.Apply(dlg);
                bMin.BackColor = Theme.AccentDeep;
                bMin.ForeColor = Color.White;
                bMin.FlatAppearance.BorderColor = Theme.Accent;
                dlg.AcceptButton = bMin;

                DialogResult r = dlg.ShowDialog(this);
                LogClose("CLOSE dialog result=" + r);
                if (r == DialogResult.Yes) return 0;
                if (r == DialogResult.No) return 1;
                return 2;
            }
        }

        void MinimizeToTray()
        {
            if (trayIcon == null)
            {
                trayIcon = new NotifyIcon();
                trayIcon.Icon = this.Icon != null ? this.Icon : SystemIcons.Application;
                trayIcon.Text = "视界下载器";
                ContextMenu menu = new ContextMenu();
                menu.MenuItems.Add("显示主窗口", delegate { ShowFromTray(); });
                menu.MenuItems.Add("退出程序", delegate { exitConfirmed = true; Close(); });
                trayIcon.ContextMenu = menu;
                trayIcon.DoubleClick += delegate { ShowFromTray(); };
            }
            trayIcon.Visible = true;
            Hide();
            ShowInTaskbar = false;
            trayIcon.BalloonTipTitle = "视界下载器";
            trayIcon.BalloonTipText = running
                ? "已最小化到托盘，下载在后台继续。双击图标恢复窗口。"
                : "已最小化到托盘。双击图标恢复窗口。";
            trayIcon.ShowBalloonTip(2500);
        }

        void ShowFromTray()
        {
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            if (trayIcon != null) trayIcon.Visible = false;
        }

        void DisposeTrayIcon()
        {
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
                trayIcon = null;
            }
        }

        static string Q(string s) { return "\"" + s + "\""; }

        static bool IsYoutube(string url)
        {
            return url.IndexOf("youtube.com", StringComparison.OrdinalIgnoreCase) >= 0
                || url.IndexOf("youtu.be", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // B 站（含 b23.tv 短链）：国内站点，必须直连，不能继承系统代理
        static bool IsBilibili(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            return url.IndexOf("bilibili.com", StringComparison.OrdinalIgnoreCase) >= 0
                || url.IndexOf("b23.tv", StringComparison.OrdinalIgnoreCase) >= 0
                || url.IndexOf("bili2233.cn", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string FmtDur(double sec)
        {
            if (sec <= 0) return "--:--";
            TimeSpan t = TimeSpan.FromSeconds(sec);
            if (t.TotalHours >= 1) return string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds);
            return string.Format("{0}:{1:00}", t.Minutes, t.Seconds);
        }

        // 代理来源优先级：环境变量 → Windows 系统代理（注册表 WinINET）。
        // 为什么必须读系统代理：像 M78 / Clash 这类客户端只写 WinINET，不写环境变量；
        // 而 yt-dlp 不认 WinINET，只认 --proxy / HTTP(S)_PROXY。读不到代理时它会直连，
        // YouTube 直连必然超时，最后撞上解析的 90 秒硬上限 → 表现为"解析超时"。
        static string SystemProxy()
        {
            try
            {
                Object v = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Internet Settings",
                    "ProxyEnable", null);
                if (v == null) return "";
                int en = 0;
                if (v is int) en = (int)v;
                else if (!int.TryParse(v.ToString(), out en)) en = 0;
                if (en == 0) return "";
                string srv = (string)Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Internet Settings",
                    "ProxyServer", null);
                if (string.IsNullOrEmpty(srv)) return "";
                string host = srv, scheme = "http";
                if (srv.IndexOf('=') >= 0)
                {
                    // 形如 "http=127.0.0.1:7890;https=127.0.0.1:7890"：优先取 https 段
                    host = "";
                    foreach (string part in srv.Split(';'))
                    {
                        string pt = part.Trim();
                        if (pt.Length == 0) continue;
                        int eq = pt.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = pt.Substring(0, eq).Trim().ToLower();
                        string val = pt.Substring(eq + 1).Trim();
                        if (val.Length == 0) continue;
                        if (key == "https") { scheme = "http"; host = val; break; }
                        if (key == "http" && host.Length == 0) host = val;
                    }
                }
                if (host.Length == 0) return "";
                if (host.IndexOf("://") < 0) host = scheme + "://" + host;
                return host;
            }
            catch { return ""; }
        }

        // 代理端口必须真的有人监听才用。
        // 现实场景：游戏加速器（M78/Nextin 这类 mihomo 内核）退出后，注册表里的
        // ProxyServer=127.0.0.1:7890 往往还留着；yt-dlp 拿到一个死代理会全程超时重试，
        // 表现就是「下载只有几十 KB/s」。这里先 TCP 探活，连不上就当没代理，直接直连。
        static bool ProxyAlive(string proxy)
        {
            try
            {
                string p = proxy.Trim();
                int schemeAt = p.IndexOf("://");
                if (schemeAt >= 0) p = p.Substring(schemeAt + 3);
                int slash = p.IndexOf('/');
                if (slash >= 0) p = p.Substring(0, slash);
                string host; int port = 80;
                int colon = p.LastIndexOf(':');
                if (colon > 0)
                {
                    host = p.Substring(0, colon);
                    int.TryParse(p.Substring(colon + 1), out port);
                    if (port <= 0) port = 80;
                }
                else host = p;
                if (host.Length == 0) return false;
                using (System.Net.Sockets.TcpClient tc = new System.Net.Sockets.TcpClient())
                {
                    IAsyncResult ar = tc.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(700)) return false;
                    tc.EndConnect(ar);
                    // 只测「端口是否在听」不够：加速器的内核经常端口开着、隧道却是断的
                    // （实测 M78 的 mihomo 在 7890 上直接 SSL 连接被拒，curl 报 rc=35）。
                    // 这里发一次 CONNECT 握手，只有回 200 才算真能用。
                    tc.ReceiveTimeout = 900;
                    System.Net.Sockets.NetworkStream ns = tc.GetStream();
                    byte[] req = System.Text.Encoding.ASCII.GetBytes(
                        "CONNECT www.youtube.com:443 HTTP/1.1\r\nHost: www.youtube.com:443\r\n\r\n");
                    ns.Write(req, 0, req.Length);
                    ns.ReadTimeout = 900;
                    byte[] buf = new byte[64];
                    int n = ns.Read(buf, 0, buf.Length);
                    if (n <= 0) return false;
                    string line = System.Text.Encoding.ASCII.GetString(buf, 0, n);
                    return line.StartsWith("HTTP/1.1 200") || line.StartsWith("HTTP/1.0 200");
                }
            }
            catch { return false; }
        }

        static string ProxyArg()
        {
            string proxy = Environment.GetEnvironmentVariable("HTTPS_PROXY");
            if (string.IsNullOrEmpty(proxy)) proxy = Environment.GetEnvironmentVariable("HTTP_PROXY");
            bool fromSystem = false;
            if (string.IsNullOrEmpty(proxy)) { proxy = SystemProxy(); fromSystem = true; }
            if (string.IsNullOrEmpty(proxy)) return "";
            string p = proxy;
            int semi = p.IndexOf(';');
            if (semi >= 0) p = p.Substring(0, semi);
            // 系统代理只取到「配置」，不代表它活着；环境变量是用户主动设的，尊重它。
            if (fromSystem && !ProxyAlive(p)) return "";
            return p;
        }

        static string FindOnPath(string exe)
        {
            string path = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(path)) return "";
            foreach (string part in path.Split(';'))
            {
                string dir = part.Trim();
                if (dir.Length == 0) continue;
                try
                {
                    string f = Path.Combine(dir, exe);
                    if (File.Exists(f)) return f;
                }
                catch { }
            }
            return "";
        }

        // YouTube 的 n/sig 挑战必须靠 JS 运行时解，否则播放接口只给 storyboard 图片格式。
        // 顺序：tools\deno.exe → PATH 里的 node → DSH 自带 node（本机存在）。
        static string JsRuntimeArg()
        {
            try
            {
                string deno = Path.Combine(Backend.ParentDir, "tools", "deno.exe");
                if (File.Exists(deno)) return "--js-runtimes " + Q("deno:" + deno) + " ";
                string node = FindOnPath("node.exe");
                if (node.Length > 0) return "--js-runtimes " + Q("node:" + node) + " ";
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string baseDir = Path.Combine(home, ".dsh", "dsh-runtimes");
                if (Directory.Exists(baseDir))
                {
                    string[] hits = Directory.GetFiles(baseDir, "node.exe", SearchOption.AllDirectories);
                    if (hits.Length > 0) return "--js-runtimes " + Q("node:" + hits[0]) + " ";
                }
            }
            catch { }
            return "";
        }

        string CommonArgs(bool useCookies, bool isYoutube, string url)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("--ignore-config --no-warnings --no-mtime --windows-filenames ");
            string proxy = ProxyArg();
            // B 站的流量必须直连：走香港代理反而更慢、还会被风控判异地。
            // 注意这里不是"不传 --proxy"就完事——yt-dlp 会读环境变量 HTTP(S)_PROXY，
            // 必须显式传空串覆盖成直连。
            if (IsBilibili(url)) sb.Append("--proxy \"\" ");
            else if (proxy.Length > 0) sb.Append("--proxy ").Append(Q(proxy)).Append(" ");
            // Cookie 优先级（实测结论）：
            //   ① 同目录有 cookies.txt（浏览器扩展导出的 Netscape 格式）→ 一律用它：浏览器开着也能读、
            //      登录态最完整；这是唯一稳定能过 YouTube "Sign in to confirm you're not a bot" 的路。
            //   ② 没有文件才退回 --cookies-from-browser（Edge 157 的 App-Bound Encryption 多半解不开，
            //      而且 Edge 运行时 cookie 库被独占锁）。
            string cookiesFile = Path.Combine(Backend.ParentDir, "cookies.txt");
            bool haveCookieFile = false;
            try { haveCookieFile = File.Exists(cookiesFile) && new FileInfo(cookiesFile).Length > 500; }
            catch { }
            if (haveCookieFile) sb.Append("--cookies ").Append(Q(cookiesFile)).Append(" ");
            else if (useCookies) sb.Append("--cookies-from-browser ").Append(Q("edge:Profile 1")).Append(" ");
            // 有登录态就别再强制 tv_embedded（web 客户端拿到的格式更全）
            if (isYoutube && !useCookies && !haveCookieFile)
                sb.Append("--extractor-args ").Append(Q("youtube:player_client=tv_embedded")).Append(" ");
            // YouTube 专用：JS 运行时 + 远程挑战求解脚本（ejs）。
            // 实测不带这两样时，即使 cookie 过了 bot 门，播放接口也只回 storyboard，1080p 全消失；
            // 带上之后 web 客户端能拿到 1080p60 的 avc1/vp9/av01 全量格式。
            if (isYoutube)
            {
                string js = JsRuntimeArg();
                if (js.Length > 0) sb.Append(js);
                sb.Append("--remote-components ").Append(Q("ejs:github")).Append(" ");
                // googlevideo 会把单条连接限速（常见 200~800KB/s）：按 10MB 分块发 Range 请求，
                // 等于把一条大文件拆成多段，配合 --concurrent-fragments 能显著抬高总吞吐。
                sb.Append("--http-chunk-size 10M ");
            }
            return sb.ToString();
        }

        ParseResult ParseSync(string url, bool useCookies)
        {
            // 带 watch?v= 的链接（即使尾缀 &list=…&index=…）只解析当前这个视频：
            // 新版 yt-dlp 对 watch+list 混合链接默认走播放列表，必须显式 --no-playlist；
            // 纯播放列表/频道链接才用 --flat-playlist 快速列清单（--flat-playlist 隐含 --yes-playlist）。
            bool isWatch = url.IndexOf("watch?", StringComparison.OrdinalIgnoreCase) >= 0;
            string pl = isWatch ? "--no-playlist " : "--flat-playlist ";
            string outp = null;
            Exception firstEx = null;
            for (int attemptNo = 0; attemptNo < 2; attemptNo++)
            {
                bool cookiesNow = attemptNo == 0 ? useCookies : false;
                try
                {
                    outp = RunParse(url, cookiesNow, pl);
                    break;
                }
                catch (Exception ex)
                {
                    if (!cookiesNow) throw;
                    firstEx = ex;
                }
            }
            if (outp == null) throw firstEx;

            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> root;
            try { root = (Dictionary<string, object>)js.DeserializeObject(outp); }
            catch { throw new Exception("解析结果不是合法 JSON"); }

            ParseResult r = new ParseResult();
            r.SourceUrl = url;
            if (firstEx != null) r.Note = "Edge Cookie 读取失败（" + firstEx.Message + "），已改为无 Cookie 解析";
            object typeObj;
            if (root.TryGetValue("_type", out typeObj) && typeObj != null && typeObj.ToString() == "playlist")
            {
                r.IsPlaylist = true;
                r.Title = GetStr(root, "title");
                object entObj;
                if (root.TryGetValue("entries", out entObj) && entObj is object[])
                {
                    object[] entries = (object[])entObj;
                    foreach (object eo in entries)
                    {
                        Dictionary<string, object> en = eo as Dictionary<string, object>;
                        if (en == null) continue;
                        string id = GetStr(en, "id");
                        if (id.Length == 0) continue;
                        VideoItem vi = new VideoItem();
                        vi.Id = id;
                        vi.Title = GetStr(en, "title");
                        if (vi.Title.Length == 0) vi.Title = id;
                        vi.Uploader = GetStr(en, "uploader");
                        if (vi.Uploader.Length == 0) vi.Uploader = GetStr(en, "channel");
                        double dur = GetDouble(en, "duration");
                        vi.DurationText = dur > 0 ? FmtDur(dur) : "--:--";
                        r.Items.Add(vi);
                    }
                }
            }
            else
            {
                r.IsPlaylist = false;
                r.VideoId = GetStr(root, "id");
                r.Title = GetStr(root, "title");
                r.Uploader = GetStr(root, "uploader");
                double dur = GetDouble(root, "duration");
                r.DurationText = dur > 0 ? FmtDur(dur) : "--:--";
                double vc = GetDouble(root, "view_count");
                r.ViewCount = vc > 0 ? vc.ToString("N0") : "—";
                object fo;
                int maxH = 0; double maxFps = 0; int maxW = 0;
                if (root.TryGetValue("formats", out fo) && fo is object[])
                {
                    foreach (object f in (object[])fo)
                    {
                        Dictionary<string, object> fd = f as Dictionary<string, object>;
                        if (fd == null) continue;
                        string vcodec = GetStr(fd, "vcodec");
                        if (vcodec == "none") continue;
                        int h = (int)GetDouble(fd, "height");
                        int w = (int)GetDouble(fd, "width");
                        double fps = GetDouble(fd, "fps");
                        if (h > maxH || (h == maxH && fps > maxFps)) { maxH = h; maxFps = fps; maxW = w; }
                    }
                }
                r.MaxH = maxH;
                r.MaxW = maxW;
                r.MaxRes = maxH > 0 ? string.Format("最高画质 {0}×{1}@{2:0}fps", maxW, maxH, maxFps) : "";
            }
            return r;
        }

        Task<ParseResult> ParseAsync(string url, bool useCookies)
        {
            return Task.Run<ParseResult>(delegate { return ParseSync(url, useCookies); });
        }

        // yt-dlp（Python/PyInstaller）子进程的环境准备：
        //  · PYTHONUNBUFFERED=1  → 管道下不再 4~8KB 块缓冲，PROG| 进度行能实时到达（波形图才动）
        //  · PYTHONIOENCODING/PYTHONUTF8 → 否则 Python 按系统代码页(cp936)写字节，而本程序按 UTF-8 解码，
        //    日志里就是"一串乱码"；设成 utf-8 后中日文标题、[youtube] 提示都能正常显示。
        // 对 exe 后端（PyInstaller 打包的 Python）同样有效，所以两种后端都设。
        static void PrepareChildEnv()
        {
            Environment.SetEnvironmentVariable("PYTHONUNBUFFERED", "1");
            Environment.SetEnvironmentVariable("PYTHONIOENCODING", "utf-8");
            Environment.SetEnvironmentVariable("PYTHONUTF8", "1");
            if (Backend.Kind == BackendKind.Python)
                Environment.SetEnvironmentVariable("PYTHONPATH", Backend.PyLib);
        }

        string RunParse(string url, bool useCookies, string pl)
        {
            ProcessStartInfo psi = new ProcessStartInfo(Backend.FileName,
                Backend.PrefixArgs + CommonArgs(useCookies, IsYoutube(url), url) + "-J " + pl + Q(url));
            psi.UseShellExecute = false;
            Backend.PrepTmp(psi);
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.WorkingDirectory = Backend.AppDir;
            PrepareChildEnv();
            string outp, errp;
            using (Process p = Process.Start(psi))
            {
                // 必须并发读两个流：先前是 ReadToEnd(stdout) 之后才 ReadToEnd(stderr)，
                // 一旦 yt-dlp 往 stderr 写超过管道缓冲区（[youtube] 提示、重试警告等），
                // 它会卡在写 stderr 上再也不结束 → 我们等的 stdout 永远不到 EOF → 死等 90 秒。
                // 用 BaseStream + StreamText 逐行判定编码，避免日文/中文标题变成 U+FFFD。
                Stream outStream = p.StandardOutput.BaseStream;
                Stream errStream = p.StandardError.BaseStream;
                Task<string> outTask = Task.Factory.StartNew<string>(delegate { return StreamText.ReadAll(outStream); });
                Task<string> errTask = Task.Factory.StartNew<string>(delegate { return StreamText.ReadAll(errStream); });
                if (!p.WaitForExit(90000)) { try { p.Kill(); } catch { } throw new Exception("解析超时（90 秒）——检查代理/网络是否可用"); }
                outp = outTask.Result;
                errp = errTask.Result;
                if (p.ExitCode != 0) throw new Exception(ShortMsg(errp));
            }
            return outp;
        }

        static string ShortMsg(string s)
        {
            if (s == null) return "";
            string t = s.Trim();
            int nl = t.IndexOf('\n');
            if (nl > 0) t = t.Substring(0, nl);
            if (t.Length > 160) t = t.Substring(0, 160);
            return t.Replace('\r', ' ');
        }

        static string GetStr(Dictionary<string, object> d, string key)
        {
            object o;
            if (d.TryGetValue(key, out o) && o != null) return o.ToString();
            return "";
        }

        static double GetDouble(Dictionary<string, object> d, string key)
        {
            object o;
            if (d.TryGetValue(key, out o) && o != null)
            {
                try { return Convert.ToDouble(o); } catch { }
            }
            return 0;
        }

        void ShowPreview(ParseResult r)
        {
            parse = r;
            if (r.Note.Length > 0) Log(r.Note);
            picThumb.Image = null;
            if (r.IsPlaylist)
            {
                picThumb.Visible = false;
                lblInfo.Visible = false;
                lvList.Visible = true;
                lblHint.Visible = false;
                btnSelAll.Visible = true;
                lvList.BeginUpdate();
                lvList.Items.Clear();
                int i = 1;
                foreach (VideoItem vi in r.Items)
                {
                    ListViewItem it = new ListViewItem(i.ToString());
                    it.SubItems.Add(vi.Title);
                    it.SubItems.Add(vi.DurationText);
                    it.SubItems.Add(vi.Uploader);
                    it.Checked = true;
                    lvList.Items.Add(it);
                    i++;
                }
                lvList.EndUpdate();
                lblStatus.Text = "检测到播放列表：" + r.Items.Count + " 个视频，勾选要下载的，默认全选"
                    + "（同时最多开 " + ParallelCount() + " 个，可在「最大并行下载」里调）";
                Log("播放列表：" + (r.Title.Length > 0 ? r.Title : "无标题") + "（" + r.Items.Count + " 项）");
            }
            else
            {
                lvList.Visible = false;
                btnSelAll.Visible = false;
                picThumb.Visible = true;
                lblHint.Visible = false;
                lblInfo.Visible = true;
                lblInfo.Text = "标题：" + r.Title + "\r\n作者：" + r.Uploader
                    + "\r\n时长：" + r.DurationText + "   播放量：" + r.ViewCount
                    + "\r\n" + (r.MaxRes.Length > 0 ? r.MaxRes : "");
                lblStatus.Text = "检测到单个视频：" + r.Title + "（「最大并行下载」只对播放列表生效）";
                Log("单视频：" + r.Title + "（" + r.DurationText + "）");
                FetchThumbnail(r.VideoId, r.SourceUrl);
            }
        }

        void FetchThumbnail(string videoId, string sourceUrl)
        {
            if (videoId.Length == 0) return;
            try
            {
                string tmp = Path.Combine(Backend.AppDir, "thumb_tmp");
                foreach (string old in Directory.GetFiles(Backend.AppDir, "thumb_tmp.*")) { try { File.Delete(old); } catch { } }
                // 直接用原始链接取封面：YouTube 可以从 id 拼，B 站必须用原链接（b23.tv 短链也一样）
                string baseUrl = (sourceUrl != null && sourceUrl.Length > 0)
                    ? sourceUrl
                    : ("https://www.youtube.com/watch?v=" + videoId);
                ProcessStartInfo psi = new ProcessStartInfo(Backend.FileName,
                    Backend.PrefixArgs + CommonArgs(false, IsYoutube(baseUrl), baseUrl) + "--skip-download --write-thumbnail --no-playlist -o " + Q(tmp + ".%(ext)s") + " " + Q(baseUrl));
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                psi.WorkingDirectory = Backend.AppDir;
                Backend.PrepTmp(psi); // 火绒会拦 %TEMP% 下的 PyInstaller 解压
                PrepareChildEnv();   // 缩略图子进程同样要 UTF-8，否则日志里又冒出乱码
                using (Process p = Process.Start(psi))
                {
                    Stream so = p.StandardOutput.BaseStream;
                    Stream se = p.StandardError.BaseStream;
                    Task<string> tOut = Task.Factory.StartNew<string>(delegate { return StreamText.ReadAll(so); });
                    Task<string> tErr = Task.Factory.StartNew<string>(delegate { return StreamText.ReadAll(se); });
                    if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } return; }
                    try { tOut.Wait(2000); tErr.Wait(2000); } catch { }
                }
                string found = null;
                foreach (string f in Directory.GetFiles(Backend.AppDir, "thumb_tmp.*"))
                {
                    if (f.EndsWith(".jpg") || f.EndsWith(".jpeg") || f.EndsWith(".png") || f.EndsWith(".webp")) { found = f; break; }
                }
                if (found == null) return;
                string finalPath = found;
                if (found.EndsWith(".webp") && Backend.HasFfmpeg)
                {
                    string jpgPath = found.Substring(0, found.Length - 5) + ".jpg";
                    ProcessStartInfo fc = new ProcessStartInfo(Backend.FfmpegPath, "-y -loglevel error -i " + Q(found) + " " + Q(jpgPath));
                    fc.UseShellExecute = false;
                    fc.CreateNoWindow = true;
                    using (Process fp = Process.Start(fc))
                    {
                        fp.WaitForExit(30000);
                        if (File.Exists(jpgPath)) finalPath = jpgPath;
                    }
                }
                Image img = Image.FromFile(finalPath);
                Image oldImg = picThumb.Image;
                picThumb.Image = img;
                if (oldImg != null) oldImg.Dispose();
            }
            catch (Exception ex)
            {
                Log("缩略图获取失败（不影响下载）: " + ex.Message);
            }
        }

        int WantedHeight()
        {
            switch (cmbFormat.SelectedIndex)
            {
                case 1: return 2160;
                case 2: return 1440;
                case 3: return 1080;
                case 4: return 720;
                case 5: return 480;
                case 6: return 360;
                case 11: return 1080;   // 兼容 H.264 档实际封顶 1080p
                default: return 0;
            }
        }

        static string VideoFormat(int maxH, bool ff)
        {
            string h = "[height<=" + maxH + "]";
            if (ff)
                return "bv*" + h + "[vcodec^=avc1]+ba[ext=m4a]/bv*" + h + "[vcodec^=vp9]+ba/bv*" + h + "+ba[ext=m4a]/bv*" + h + "+ba/b" + h + "/b";
            return "b" + h + "[ext=mp4]/b" + h + "/b";
        }

        string PickFormat()
        {
            bool ff = Backend.HasFfmpeg;
            switch (cmbFormat.SelectedIndex)
            {
                case 1: return VideoFormat(2160, ff);
                case 2: return VideoFormat(1440, ff);
                case 3: return VideoFormat(1080, ff);
                case 4: return VideoFormat(720, ff);
                case 5: return VideoFormat(480, ff);
                case 6: return VideoFormat(360, ff);
                case 7: return "ba[ext=m4a]/ba/b";
                // ── 原画系列：不限高度，优先 https 直链（m3u8 那批被限速且分辨率矮一截）──
                case 8: return ff ? "bv*[protocol^=https]+ba[protocol^=https]/bv*+ba/b" : VideoFormat(1080, false);
                case 9: return ff ? "bv*[vcodec^=av01][protocol^=https]+ba[protocol^=https]/bv*[vcodec^=av01]+ba/bv*+ba/b" : VideoFormat(1080, false);
                case 10: return ff ? "bv*[dynamic_range^=HDR][protocol^=https]+ba[protocol^=https]/bv*[protocol^=https]+ba[protocol^=https]/bv*+ba/b" : VideoFormat(1080, false);
                case 11: return VideoFormat(1080, ff);
                case 12: return "ba[acodec=opus][protocol^=https]/ba[acodec=opus]/ba/b";
                default: return VideoFormat(2160, ff);
            }
        }

        string BuildArgs(string url, bool useCookies, string playlistItems, bool playlistMode)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("--newline --no-colors ");
            // 关键：--print 会隐含 --quiet，而 --quiet 会把进度行全部吞掉——
            // 没有 --no-quiet 时 yt-dlp 的 stdout 里根本不会出现 PROG| 行（实测 exit 0 但 stdout 只有 FILE|）。
            sb.Append("--no-quiet ");
            sb.Append(CommonArgs(useCookies, IsYoutube(url), url));
            // 提速三件套：
            //   --concurrent-fragments 16  DASH/HLS 分片并发拉（默认 1，原来给 4 仍吃不满带宽）
            //   --buffer-size 8M           单连接读缓冲放大，减少小包往返
            //   --throttled-rate 100K      带宽被服务器主动掐到 100K/s 以下时断开重连换 CDN
            // 并发预算：单视频吃满 16 分片；播放列表并行 N 条时按 N 摊薄，避免 16×N 条连接
            // 把 googlevideo 触发限速/判机器人（N=3 时就是 48 条并发连接，实测开始掉速）。
            int frags = !playlistMode ? 16 : (parallelMax <= 2 ? 16 : (parallelMax == 3 ? 12 : 8));
            sb.Append("--concurrent-fragments ").Append(frags).Append(" ");
            // 重试节奏改成指数退避（1s→2→4→8…上限 20s），比固定 1s 连打更不容易被风控盯上。
            sb.Append("--retry-sleep ").Append(Q("exp=1:20")).Append(" ");
            sb.Append("--buffer-size 8M --throttled-rate 100K --retries 10 --fragment-retries 10 --socket-timeout 30 --progress-delta 1 ");
            sb.Append("--progress-template ").Append(Q("download:PROG|%(progress._percent_str)s|%(progress.downloaded_bytes)s|%(progress._total_bytes_str)s|%(progress._eta_str)s|%(progress._elapsed_str)s")).Append(" ");
            sb.Append("--print ").Append(Q("after_move:FILE|%(filepath)s")).Append(" ");
            string cls = chkClassify.Checked ? "%(uploader)s\\%(upload_date>%Y-%m)s\\" : "";
            // 注意：yt-dlp 模板含 ">"（%(upload_date>%Y-%m)s 的 strftime 语法），
            // 不能走 Path.Combine——.NET 会把 ">" 当成非法路径字符抛异常。直接字符串拼接。
            string dirPart = txtDir.Text.EndsWith("\\") ? txtDir.Text : txtDir.Text + "\\";
            // 单个视频和播放列表用同一套命名：作者\年-月\标题 [id].扩展名
            // （以前列表模式前面还加了 "001 - " 序号，导致两种模式的目录/文件名看起来不一样，已去掉）
            string outTpl = dirPart + cls + "%(title)s [%(id)s].%(ext)s";
            sb.Append("-o ").Append(Q(outTpl)).Append(" ");
            // 长标题保护：作者\年月\标题 叠起来容易顶穿 Windows 260 字符上限，直接让文件名截到 180。
            sb.Append("--trim-filenames 180 ");
            sb.Append("-f ").Append(Q(PickFormat())).Append(" ");
            // MKV 容器：纯音频档没流可合，跳过
            bool audioOnly = cmbFormat.SelectedIndex == 7 || cmbFormat.SelectedIndex == 12;
            if (chkMkv.Checked && Backend.HasFfmpeg && !audioOnly) sb.Append("--merge-output-format mkv ");
            if (playlistMode)
            {
                if (playlistItems.Length > 0) sb.Append("--playlist-items ").Append(Q(playlistItems)).Append(" ");
                sb.Append("--lazy-playlist ");
                // 播放列表逐条下载时，请求太密集会被 YouTube 判机器人：实测连下 2 个之后，
                // 剩下 97 个全被 "Sign in to confirm you're not a bot" 拦掉。宁慢勿断。
                sb.Append("--sleep-requests 1.5 --sleep-interval 4 --max-sleep-interval 12 ");
            }
            else
            {
                sb.Append("--no-playlist ");
            }
            sb.Append(Q(url));
            return sb.ToString();
        }

        internal ParseResult CheckParse(string url) { return ParseSync(url, false); }

        internal string CheckArgs(string url)
        {
            // 让 --check 也能看到"列表模式"的真实参数（--playlist-items / --lazy-playlist / 节流）
            bool pl = url.IndexOf("playlist?", StringComparison.OrdinalIgnoreCase) >= 0
                   || url.IndexOf("/playlist", StringComparison.OrdinalIgnoreCase) >= 0;
            return Backend.FileName + " " + Backend.PrefixArgs + BuildArgs(url, false, "", pl);
        }

        async void BtnParseClick(object sender, EventArgs e)
        {
            if (running) return;
            string url = txtUrl.Text.Trim();
            if (url.Length < 8 || !url.StartsWith("http"))
            {
                MessageBox.Show(this, "请先粘贴一个链接。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!Backend.Init())
            {
                MessageBox.Show(this, "找不到可用的下载引擎。\r\n请确认 tools\\yt-dlp.exe 存在，或本机装有 Python + yt-dlp。", "缺少引擎", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            lblStatus.Text = "正在解析链接…";
            Log("解析: " + url);
            try
            {
                ParseResult r = await ParseAsync(url, false);
                parsedUrl = url;
                ShowPreview(r);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "解析失败";
                Log("解析失败: " + ex.Message);
            }
        }

        async void BtnStartClick(object sender, EventArgs e)
        {
            if (running) return;
            string url = txtUrl.Text.Trim();
            if (url.Length < 8 || !url.StartsWith("http"))
            {
                MessageBox.Show(this, "请先粘贴一个视频链接。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { Directory.CreateDirectory(txtDir.Text); }
            catch { MessageBox.Show(this, "保存目录无法创建：" + txtDir.Text, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }

            if (!Backend.Init())
            {
                MessageBox.Show(this, "找不到可用的下载引擎。\r\n请确认 tools\\yt-dlp.exe 存在，或本机装有 Python + yt-dlp。", "缺少引擎", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            int qIdx = cmbFormat.SelectedIndex;
            if (((qIdx >= 0 && qIdx <= 3) || (qIdx >= 8 && qIdx <= 11)) && !Backend.HasFfmpeg)
            {
                MessageBox.Show(this, "高清画质需要 ffmpeg 合成音画，但 tools\\ffmpeg.exe 未检测到。\r\n请选 720p 及以下单文件画质，或先安装 ffmpeg。", "缺少 ffmpeg", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (url != parsedUrl)
            {
                lblStatus.Text = "正在解析链接…";
                Log("解析: " + url);
                try
                {
                    ParseResult r = await ParseAsync(url, false);
                    parsedUrl = url;
                    ShowPreview(r);
                }
                catch (Exception ex)
                {
                    lblStatus.Text = "解析失败";
                    Log("解析失败: " + ex.Message);
                    return;
                }
            }

            DownloadHistory.BeginSession(txtDir.Text);
            Log("本地下载历史库: " + DownloadHistory.Count + " 条");
            if (parse != null && !parse.IsPlaylist && parse.VideoId.Length > 0)
            {
                string existing = DownloadHistory.FindExisting(parse.VideoId, parse.Title);
                if (existing != null)
                {
                    Log("本地已有该视频 [" + parse.VideoId + "]，已跳过: " + existing);
                    lblStatus.Text = "已下载过，已跳过";
                    return;
                }
            }

            int wanted = WantedHeight();
            if (parse != null && !parse.IsPlaylist && wanted >= 1080 && parse.MaxH > 0 && parse.MaxH < wanted)
            {
                DialogResult cr = MessageBox.Show(this,
                    "这个视频没有 " + wanted + "p 源，最高只有 " + parse.MaxH + "p。\r\n是否按最高可用画质下载？",
                    "画质提醒", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (cr != DialogResult.Yes) return;
            }

            cancelled = false;
            attempt = 0;
            netRetry = 0;
            currentUrl = url;
            lock (slotLock) { slots.Clear(); itemQueue.Clear(); }
            itemsTotal = 0;
            itemsDone = 0;
            parallelRunning = false;

            bool plMode = parse != null && parse.IsPlaylist;
            if (plMode)
            {
                List<string> all = SelectedIndices();
                if (all.Count == 0) return;
                int par = ParallelCount();
                if (par > 1 && all.Count > 1)
                {
                    StartPlaylistParallel(url, 0, all, par);
                    return;
                }
                fileTotal = all.Count;
            }
            StartYtdlp(url, 0, null);
        }

        int ParallelCount()
        {
            int v = cmbParallel.SelectedIndex + 1;
            if (v < 1) v = 1;
            if (v > 9) v = 9;
            return v;
        }

        List<string> FilterDownloadedPlaylist(List<string> picks)
        {
            List<string> keep = new List<string>();
            int skipped = 0;
            foreach (string pick in picks)
            {
                int idx;
                if (parse != null && parse.IsPlaylist && int.TryParse(pick, out idx) && idx >= 1 && idx <= parse.Items.Count)
                {
                    VideoItem vi = parse.Items[idx - 1];
                    string existing = DownloadHistory.FindExisting(vi.Id, vi.Title);
                    if (existing != null)
                    {
                        skipped++;
                        Log("跳过已下载 [" + vi.Id + "] " + existing);
                        continue;
                    }
                }
                keep.Add(pick);
            }
            if (skipped > 0) Log("历史库/本地文件 [ID] 命中，跳过 " + skipped + " 个已下载视频。");
            return keep;
        }

        // ── 并行调度：队列里取条目 → 起进程；进程退出补下一个；队列空且都在跑完了就收尾 ──
        void StartPlaylistParallel(string url, int mode, List<string> items, int parallel)
        {
            items = FilterDownloadedPlaylist(items);
            if (items.Count == 0)
            {
                Log("所选播放列表条目都已下载过，无需重复下载。");
                lblStatus.Text = "已跳过：全部已下载";
                return;
            }
            parallelMax = parallel;
            itemsTotal = items.Count;
            itemsDone = 0;
            lastMode = mode;
            cancelled = false;
            attempt = 0;
            okCount = 0;
            failCount = 0;
            lastBytes = -1;
            fileTotal = items.Count;
            fileIndex = 0;
            currentUrl = url;
            lock (slotLock)
            {
                slots.Clear();
                itemQueue.Clear();
                itemQueue.AddRange(items);
                retriedItems.Clear();
            }
            parallelRunning = true;
            running = true;
            chart.Clear();
            btnStart.Enabled = false;
            btnCancel.Enabled = true;
            btnPause.Enabled = true;
            stopArmed = false;
            btnCancel.Text = "终止任务";
            paused = false;
            btnPause.Text = "暂停任务";
            btnParse.Enabled = false;
            bar.Value = 0;
            lastProgAt = DateTime.UtcNow;
            stallNotified = false;
            botHintShown = false;
            watchdog.Start();
            Log("并行下载：共 " + itemsTotal + " 项，最多同时 " + parallelMax + " 个"
                + (mode == 1 ? "（带 Edge Cookie）" : "（无 Cookie）"));
            Log("Cookie: " + CookieState());
            PumpParallel();
        }

        void PumpParallel()
        {
            if (cancelled)
            {
                if (SlotCount() == 0) FinishParallel(true);
                return;
            }
            while (SlotCount() < parallelMax && itemQueue.Count > 0)
            {
                string item = itemQueue[0];
                itemQueue.RemoveAt(0);
                if (!StartOne(item, lastMode))
                {
                    itemsDone++;   // 起不来就当失败跳过
                    failCount++;
                }
            }
            if (SlotCount() == 0 && itemQueue.Count == 0) FinishParallel(false);
        }

        int SlotCount() { lock (slotLock) { return slots.Count; } }

        bool StartOne(string item, int mode)
        {
            bool useCookies = false;   // cookie 一律由目录里的 cookies.txt 决定
            lastUseCookies = useCookies;
            ProcessStartInfo psi = new ProcessStartInfo(Backend.FileName,
                Backend.PrefixArgs + BuildArgs(currentUrl, useCookies, item, true));
            psi.UseShellExecute = false;
            Backend.PrepTmp(psi);
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.WorkingDirectory = Backend.AppDir;
            PrepareChildEnv();

            Slot s = new Slot();
            s.Item = item;
            s.P = new Process();
            s.P.StartInfo = psi;
            s.P.EnableRaisingEvents = true;
            s.P.Exited += delegate(object o, EventArgs e) { OnSlotExit(s); };
            try
            {
                s.P.Start();
                Stream so = s.P.StandardOutput.BaseStream;
                Stream se = s.P.StandardError.BaseStream;
                ThreadPool.QueueUserWorkItem(delegate { StreamText.Pump(so, delegate(string ln) { OnSlotData(s, ln); }); });
                ThreadPool.QueueUserWorkItem(delegate { StreamText.Pump(se, delegate(string ln) { OnSlotData(s, ln); }); });
            }
            catch (Exception ex)
            {
                Log("启动失败（第 " + item + " 项）: " + ex.Message);
                return false;
            }
            lock (slotLock) slots.Add(s);
            Log("  起 #" + item + "（并行 " + SlotCount() + "/" + parallelMax + "）");
            return true;
        }

        void OnSlotData(Slot s, string line)
        {
            if (line == null) return;
            try
            {
                if (line.StartsWith("PROG|"))
                {
                    string[] parts = line.Split('|');
                    string pct = parts.Length > 1 ? parts[1].Replace("%", "").Trim() : "";
                    string bstr = parts.Length > 2 ? parts[2].Trim() : "";
                    string eta = parts.Length > 4 ? parts[4].Trim() : "";
                    string el = parts.Length > 5 ? parts[5].Trim() : "";
                    long bytes = 0;
                    long.TryParse(bstr, out bytes);
                    DateTime now = DateTime.UtcNow;
                    if (s.LastBytes >= 0 && bytes > s.LastBytes)
                    {
                        double dt = (now - s.LastT).TotalSeconds;
                        if (dt >= 0.25)
                        {
                            chart.AddSample((bytes - s.LastBytes) / dt);
                            s.LastBytes = bytes;
                            s.LastT = now;
                        }
                    }
                    else if (s.LastBytes < 0)
                    {
                        s.LastBytes = bytes;
                        s.LastT = now;
                    }
                    chart.EtaText = eta;
                    chart.ElapsedText = el;
                    lastProgAt = DateTime.UtcNow;
                    stallNotified = false;
                    string status = "并行 " + SlotCount() + "/" + parallelMax + " · 完成 " + itemsDone
                        + "/" + itemsTotal + " · 当前 " + chart.CurrentMib.ToString("0.0") + " MiB/s"
                        + (el.Length > 0 ? " · 实际耗时 " + el : "")
                        + (eta.Length > 0 && eta != "NA" ? " · 预计剩余下载时间 " + eta : "");
                    BeginInvoke(new Action<string>(delegate(string t) { lblStatus.Text = t; }), status);
                    return;
                }
                if (line.StartsWith("FILE|"))
                {
                    okCount++;
                    string path = line.Substring(5).Trim();
                    lastDir = Path.GetDirectoryName(path);
                    DownloadHistory.RecordFile(path, parse, currentUrl);
                    BeginInvoke(new Action<string>(Log), "完成(" + okCount + "): " + path);
                    return;
                }
                if (line.StartsWith("ERROR") || line.Contains("ERROR:"))
                {
                    failCount++;
                    lastErrLine = line;
                    s.ErrLine = line;
                    BeginInvoke(new Action<string>(Log), "[#" + s.Item + "] " + line);
                    if (!s.BotHinted && (line.IndexOf("not a bot", StringComparison.OrdinalIgnoreCase) >= 0
                                         || line.IndexOf("Sign in to confirm", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        s.BotHinted = true;
                        if (!botHintShown)
                        {
                            botHintShown = true;
                            BeginInvoke(new Action<string>(Log),
                                "⚠ YouTube 把本机判成机器人了（并发太多或出口 IP 被限）→ 把「最大并行下载」调小、勾 Edge Cookie 重试、或换节点。");
                        }
                    }
                }
            }
            catch { }
        }

        void OnSlotExit(Slot s)
        {
            int code = -1;
            try { code = s.P.ExitCode; } catch { }
            lock (slotLock) slots.Remove(s);
            itemsDone++;
            // 失败自动重试一轮：只补跑网络类错误，bot / 私享 / 版权这类重试也是白费时间
            bool requeued = false;
            if (code != 0 && !cancelled && !stopArmed && !FatalError(s.ErrLine))
            {
                lock (slotLock)
                {
                    if (retriedItems.Add(s.Item))
                    {
                        requeued = true;
                        itemQueue.Add(s.Item);
                        itemsTotal++;   // 重试也算一项，进度比例才不会提前跳到 100%
                    }
                }
            }
            bool rq = requeued;
            BeginInvoke(new Action(delegate
            {
                int pctDone = itemsTotal > 0 ? Math.Min(100, itemsDone * 100 / itemsTotal) : 0;
                bar.Value = pctDone;
                lblStatus.Text = "并行 " + SlotCount() + "/" + parallelMax + " · 完成 " + itemsDone + "/" + itemsTotal
                    + " · 成功 " + okCount + " 失败 " + failCount;
                if (code != 0) Log("[#" + s.Item + "] 结束，退出码 " + code);
                if (rq) Log("[#" + s.Item + "] 已重新排队，自动重试一次");
                PumpParallel();
            }));
        }

        void FinishParallel(bool byCancel)
        {
            parallelRunning = false;
            running = false;
            if (paused) SetPaused(false);
            watchdog.Stop();
            btnStart.Enabled = true;
            btnCancel.Enabled = false;
            btnPause.Enabled = false;
            btnPause.Text = "暂停任务";
            btnParse.Enabled = true;
            btnCancel.Text = "终止任务";
            if (byCancel)
            {
                lblStatus.Text = "已终止（完成 " + okCount + " 个）";
                return;
            }
            if (stopArmed)
            {
                stopArmed = false;
                bar.Value = 100;
                lblStatus.Text = "已按请求终止（成功 " + okCount + " 个，失败 " + failCount + " 个）";
                Log("并行下载：在跑的条目已完成，按请求终止");
                return;
            }
            bar.Value = 100;
            lblStatus.Text = (failCount == 0 ? "处理结束" : "处理结束（有失败）") + "：成功 " + okCount + " 个，失败 " + failCount + " 个";
            Log("并行下载结束：成功 " + okCount + " 个，失败 " + failCount + " 个");
        }

        // 勾选的条目序号（1 起）
        List<string> SelectedIndices()
        {
            List<string> picks = new List<string>();
            for (int i = 0; i < lvList.Items.Count; i++)
            {
                if (lvList.Items[i].Checked) picks.Add((i + 1).ToString());
            }
            if (picks.Count == 0)
                MessageBox.Show(this, "没有勾选任何视频。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return picks;
        }

        // 启动时报告一下 cookie 的状态：只有游客 cookie 的话 YouTube 依旧会判 bot，提前提醒比事后猜好。
        internal static string CookieState()
        {
            try
            {
                string f = Path.Combine(Backend.ParentDir, "cookies.txt");
                if (!File.Exists(f)) return "无 cookies.txt";
                string all = File.ReadAllText(f);
                bool login = all.IndexOf("SAPISID", StringComparison.OrdinalIgnoreCase) >= 0
                          || all.IndexOf("__Secure-1PSID", StringComparison.OrdinalIgnoreCase) >= 0
                          || all.IndexOf("__Secure-3PSID", StringComparison.OrdinalIgnoreCase) >= 0;
                return login ? "cookies.txt（含登录态 ✓）" : "cookies.txt（仅游客 cookie，YouTube 仍可能判 bot）";
            }
            catch { return "cookies.txt（读取失败）"; }
        }

        void StartYtdlp(string url, int mode, string forcedItems)
        {
            if (running) return;
            attempt++;
            lastSerialMode = mode;
            lastSerialItems = forcedItems;
            bool useCookies = false;   // cookie 一律由目录里的 cookies.txt 决定
            lastUseCookies = useCookies;
            lastErrLine = "";
            Log("引擎: " + Backend.Kind + " / " + Backend.Version + (Backend.HasFfmpeg ? " / ffmpeg 可用" : " / 无 ffmpeg（仅单文件画质）"));
            Log("Cookie: " + CookieState());

            bool playlistMode = parse != null && parse.IsPlaylist;
            string playlistItems = "";
            if (playlistMode)
            {
                if (forcedItems != null)
                {
                    playlistItems = forcedItems;
                    if (fileTotal <= 0) fileTotal = 1;
                }
                else
                {
                    List<string> picks = FilterDownloadedPlaylist(SelectedIndices());
                    if (picks.Count == 0)
                    {
                        Log("所选播放列表条目都已下载过，无需重复下载。");
                        lblStatus.Text = "已跳过：全部已下载";
                        return;
                    }
                    fileTotal = picks.Count;
                    playlistItems = string.Join(",", picks.ToArray());
                }
            }
            else
            {
                fileTotal = 1;
            }

            ProcessStartInfo psi = new ProcessStartInfo(Backend.FileName, Backend.PrefixArgs + BuildArgs(url, useCookies, playlistItems, playlistMode));
            psi.UseShellExecute = false;
            Backend.PrepTmp(psi);
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.WorkingDirectory = Backend.AppDir;
            PrepareChildEnv();

            try
            {
                proc = new Process();
                proc.StartInfo = psi;
                proc.EnableRaisingEvents = true;
                proc.Exited += OnExited;
                proc.Start();
                Stream so = proc.StandardOutput.BaseStream;
                Stream se = proc.StandardError.BaseStream;
                ThreadPool.QueueUserWorkItem(delegate { StreamText.Pump(so, OnData); });
                ThreadPool.QueueUserWorkItem(delegate { StreamText.Pump(se, OnData); });
            }
            catch (Exception ex)
            {
                Log("启动失败: " + ex.Message);
                proc = null;
                return;
            }

            running = true;
            okCount = 0; failCount = 0;
            fileIndex = 0;
            lastBytes = -1;
            chart.Clear();
            btnStart.Enabled = false;
            btnCancel.Enabled = true;
            btnPause.Enabled = true;
            stopArmed = false;
            btnCancel.Text = "终止任务";
            paused = false;
            btnPause.Text = "暂停任务";
            btnParse.Enabled = false;
            bar.Value = 0;
            lblStatus.Text = "正在下载…";
            lastProgAt = DateTime.UtcNow;
            stallNotified = false;
            botHintShown = false;
            watchdog.Start();
            Log("开始: " + url + (useCookies ? "（带 Edge Cookie）" : "（无 Cookie）") + (playlistMode ? "（播放列表 " + fileTotal + " 项）" : ""));
        }

        void OnData(string line)
        {
            if (line == null) return;
            try
            {
                StreamLog("RAW " + (line.Length > 90 ? line.Substring(0, 90) : line));
                if (line.StartsWith("PROG|"))
                {
                    string[] parts = line.Split('|');
                    string pct = parts.Length > 1 ? parts[1].Replace("%", "").Trim() : "";
                    string bstr = parts.Length > 2 ? parts[2].Trim() : "";
                    string tstr = parts.Length > 3 ? parts[3].Trim() : "";
                    string eta = parts.Length > 4 ? parts[4].Trim() : "";
                    string el = parts.Length > 5 ? parts[5].Trim() : "";
                    int v = bar.Value;
                    double d;
                    if (double.TryParse(pct, out d) && d >= 0 && d <= 100) v = (int)d;
                    long bytes = 0, total = 0;
                    long.TryParse(bstr, out bytes);
                    long.TryParse(tstr, out total);
                    DateTime now = DateTime.UtcNow;
                    if (lastBytes >= 0 && bytes > lastBytes)
                    {
                        double dt = (now - lastT).TotalSeconds;
                        if (dt >= 0.2)
                        {
                            double spd = (bytes - lastBytes) / dt;
                            chart.AddSample(spd);
                            lastBytes = bytes;
                            lastT = now;
                        }
                    }
                    else if (lastBytes < 0)
                    {
                        lastBytes = bytes;
                        lastT = now;
                    }
                    chart.EtaText = eta;
                    chart.ElapsedText = el;
                    chart.SubText = fileIndex + "/" + fileTotal;
                    double cur = chart.CurrentMib;
                    lastProgAt = DateTime.UtcNow;
                    stallNotified = false;
                    StreamLog("  -> pct=" + pct + " bytes=" + bytes + " lastBytes=" + lastBytes + " samples=" + chart.SampleCount + " cur=" + cur.ToString("0.0"));
                    string status = "下载中 " + pct + "%   当前 " + cur.ToString("0.0") + " MiB/s"
                        + (el.Length > 0 ? "   实际耗时 " + el : "")
                        + "   预计剩余下载时间 " + (eta.Length > 0 ? eta : "未知");
                    if (fileTotal > 1) status += "   （第 " + fileIndex + "/" + fileTotal + " 个）";
                    BeginInvoke(new Action<string>(s => { bar.Value = Math.Min(100, Math.Max(0, v)); lblStatus.Text = s; }), status);
                    return;
                }
                if (line.StartsWith("FILE|"))
                {
                    fileIndex++;
                    string path = line.Substring(5).Trim();
                    lastDir = Path.GetDirectoryName(path);
                    okCount++;
                    DownloadHistory.RecordFile(path, parse, currentUrl);
                    BeginInvoke(new Action<string>(Log), "完成(" + fileIndex + "/" + fileTotal + "): " + path);
                    return;
                }
                if (line.StartsWith("[youtube]") && line.IndexOf("Extracting") < 0) { BeginInvoke(new Action<string>(Log), line); return; }
                if (line.StartsWith("Downloading item") || line.StartsWith("[info]") || line.StartsWith("[Merger]"))
                {
                    BeginInvoke(new Action<string>(Log), line);
                    return;
                }
                if (line.StartsWith("[download] Destination"))
                {
                    BeginInvoke(new Action<string>(Log), line.Substring(0, Math.Min(line.Length, 160)) + "…");
                    return;
                }
                if (line.StartsWith("ERROR") || line.Contains("ERROR:"))
                {
                    failCount++;
                    lastErrLine = line;
                    BeginInvoke(new Action<string>(Log), line);
                    if (!botHintShown && (line.IndexOf("not a bot", StringComparison.OrdinalIgnoreCase) >= 0
                                          || line.IndexOf("Sign in to confirm", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        botHintShown = true;
                        BeginInvoke(new Action<string>(Log),
                            "⚠ YouTube 把本机判成机器人了（连下太多会临时封这个出口 IP）。"
                            + "办法：① 勾「Edge Cookie」后重试（Edge 必须完全关闭）；② 换代理节点；③ 过几分钟再来。"
                            + "本条之后的条目会自动跳过，不会卡住。");
                    }
                }
            }
            catch { }
        }

        void OnExited(object sender, EventArgs e)
        {
            int code = -1;
            try { code = proc.ExitCode; } catch { }
            BeginInvoke(new Action<int>(Done), code);
        }

        void Done(int code)
        {
            running = false;
            if (paused) SetPaused(false);
            watchdog.Stop();
            btnStart.Enabled = true;
            btnCancel.Enabled = false;
            btnPause.Enabled = false;
            btnPause.Text = "暂停任务";
            btnParse.Enabled = true;
            if (code == 0)
            {
                bar.Value = 100;
                if (stopArmed)
                {
                    stopArmed = false;
                    lblStatus.Text = "已按请求在当前视频合并完成后终止 ✓（" + okCount + " 个文件）";
                    Log("当前视频已完成，按请求终止");
                }
                else
                {
                    lblStatus.Text = "下载完成 ✓（" + okCount + " 个文件）";
                    Log("下载完成（" + okCount + " 个文件）");
                }
                return;
            }
            if (!cancelled && !stopArmed && IsYoutube(currentUrl) && attempt < 2)
            {
                bar.Value = 0;
                if (lastUseCookies)
                {
                    lblStatus.Text = "Cookie 读取失败，自动改为无 Cookie 重试…";
                    Log("Cookie 读取失败（退出码 " + code + "），改为无 Cookie 重试");
                    BeginInvoke(new Action(delegate { StartYtdlp(currentUrl, 2, null); }));
                }
                else
                {
                    lblStatus.Text = "首次尝试失败，自动带 Edge Cookie 重试…";
                    Log("首次尝试失败（退出码 " + code + "），自动带 Edge Cookie 重试（需 Edge 已完全退出）");
                    BeginInvoke(new Action(RetryWithCookies));
                }
                return;
            }
            // 兜底：网络类错误（超时 / 连接重置 / 分片 5xx）自动补跑一轮
            if (!cancelled && !stopArmed && netRetry < 1 && !FatalError(lastErrLine))
            {
                netRetry++;
                bar.Value = 0;
                lblStatus.Text = "失败（退出码 " + code + "），自动重试一次…";
                Log("失败（退出码 " + code + "），自动重试一次（仅网络类错误）");
                BeginInvoke(new Action(delegate { StartYtdlp(currentUrl, lastSerialMode, lastSerialItems); }));
                return;
            }
            bar.Value = 0;
            lblStatus.Text = "下载失败或已取消（退出码 " + code + "）";
            Log("进程结束，退出码 " + code);
            if (IsYoutube(currentUrl))
                Log("提示：YouTube 高清需读 Edge 登录态——请完全退出 Edge（含托盘）后勾选「使用 Edge 的 Cookie」再试。");
        }

        void RetryWithCookies()
        {
            if (running) return;
            StartYtdlp(currentUrl, 1, null);
        }

        // 一次就够的硬错误：这些再试也只是白烧时间
        static bool FatalError(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            string l = line.ToLowerInvariant();
            return l.Contains("sign in to confirm") || l.Contains("not a bot")
                || l.Contains("private video") || l.Contains("members-only") || l.Contains("members only")
                || l.Contains("video unavailable") || l.Contains("copyright")
                || l.Contains("has been removed") || l.Contains("unsupported url")
                || l.Contains("requested format is not available");
        }

        // 一键更新引擎：exe 后端走 yt-dlp -U（自我替换），Python 后端走 pip 升级
        void BtnUpdateClick(object sender, EventArgs e)
        {
            if (running) { Log("正在下载中，等这一轮跑完再更新引擎"); return; }
            if (Backend.Kind == BackendKind.None) { Log("还没找到可用引擎，先确认 tools\\yt-dlp.exe 存在"); return; }
            btnUpdate.Enabled = false;
            btnUpdate.Text = "更新中…";
            Log("开始更新引擎（当前 " + Backend.Version + "）…");
            System.Threading.Thread th = new System.Threading.Thread(delegate()
            {
                string outText = "", errText = "";
                bool ok = false;
                try
                {
                    ProcessStartInfo psi;
                    if (Backend.Kind == BackendKind.Exe)
                    {
                        psi = new ProcessStartInfo(Backend.ExePath, "-U");
                    }
                    else
                    {
                        psi = new ProcessStartInfo(Backend.PythonPath, "-m pip install --upgrade yt-dlp");
                        Environment.SetEnvironmentVariable("PYTHONPATH", Backend.PyLib);
                        Environment.SetEnvironmentVariable("PYTHONUTF8", "1");
                    }
                    psi.UseShellExecute = false;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    psi.CreateNoWindow = true;
                    psi.StandardOutputEncoding = Encoding.UTF8;
                    psi.StandardErrorEncoding = Encoding.UTF8;
                    psi.WorkingDirectory = Backend.AppDir;
                    Backend.PrepTmp(psi);
                    using (Process p = Process.Start(psi))
                    {
                        outText = p.StandardOutput.ReadToEnd();
                        errText = p.StandardError.ReadToEnd();
                        if (!p.WaitForExit(180000)) { try { p.Kill(); } catch { } errText = "更新超时（180 秒）"; }
                        else ok = p.ExitCode == 0;
                    }
                }
                catch (Exception ex) { errText = ex.Message; }
                string tail = (outText + " " + errText).Trim();
                if (tail.Length > 600) tail = tail.Substring(tail.Length - 600);
                BeginInvoke(new Action(delegate
                {
                    btnUpdate.Text = "更新引擎";
                    btnUpdate.Enabled = true;
                    if (ok)
                    {
                        Backend.Init();
                        Log("引擎更新完成 → " + Backend.Version);
                        if (tail.Length > 0) Log(tail.Replace("\r", " ").Replace("\n", " "));
                        lblStatus.Text = "引擎已更新：" + Backend.Version;
                    }
                    else
                    {
                        Log("引擎更新失败：" + (tail.Length > 0 ? tail.Replace("\r", " ").Replace("\n", " ") : "退出码非 0"));
                        lblStatus.Text = "引擎更新失败（看日志）";
                    }
                }));
            });
            th.IsBackground = true;
            th.Start();
        }

        void BtnCancelClick(object sender, EventArgs e)
        {
            // 两段式：第一次点＝"当前这个视频（含合并）跑完再停"；第二次点＝立刻终止。
            if (running && !stopArmed)
            {
                stopArmed = true;
                lock (slotLock) itemQueue.Clear();   // 不再取队列里的新条目
                btnCancel.Text = "立即终止";
                int active = 0;
                lock (slotLock) { foreach (Slot s in slots) if (s.P != null && !s.P.HasExited) active++; }
                if (parallelRunning)
                {
                    lblStatus.Text = "已安排终止：等在跑的 " + active + " 个视频合并完成后停止（再点一次「立即终止」立刻杀掉）";
                    Log("已安排终止：不再启动新条目，等在跑的 " + active + " 个跑完");
                }
                else
                {
                    lblStatus.Text = "已安排终止：当前视频合并完成后停止（再点一次「立即终止」立刻杀掉）";
                    Log("已安排终止：等当前视频跑完");
                }
                return;
            }

            cancelled = true;
            stopArmed = false;
            lock (slotLock) itemQueue.Clear();
            if (paused) SetPaused(false);   // 先解挂起再杀，避免留下挂死的进程
            KillProcess();
            if (!parallelRunning) lblStatus.Text = "已终止";
            Log("用户立即终止（已下载的部分保留，下次会自动续传）");
            btnPause.Enabled = false;
            btnCancel.Text = "终止任务";
        }

        // 暂停/继续：把正在跑的 yt-dlp（串行那个 + 并行槽位里全部）挂起或恢复。
        // 挂起期间不写盘、不占带宽，进程还在；点「取消任务」会先恢复再杀掉。
        void BtnPauseClick(object sender, EventArgs e)
        {
            SetPaused(!paused);
        }

        void SetPaused(bool p)
        {
            List<Process> all = new List<Process>();
            lock (slotLock)
            {
                foreach (Slot s in slots) if (s.P != null) all.Add(s.P);
            }
            if (proc != null) all.Add(proc);

            int affected = 0;
            foreach (Process pr in all)
            {
                try
                {
                    if (pr == null || pr.HasExited) continue;
                    int rc = p ? NtSuspendProcess(pr.Handle) : NtResumeProcess(pr.Handle);
                    if (rc == 0) affected++;
                    else Log("暂停/恢复失败 rc=" + rc + " pid=" + pr.Id);
                }
                catch (Exception ex) { Log("暂停/恢复异常: " + ex.Message); }
            }

            paused = p;
            btnPause.Text = p ? "继续任务" : "暂停任务";
            if (p)
            {
                lblStatus.Text = affected == 0 ? "暂停请求未获确认（请查看日志）" : "暂停请求已发出（确认 " + affected + " 个进程，其他状态请查看日志）";
                Log("已暂停：挂起 " + affected + " 个进程");
            }
            else
            {
                lblStatus.Text = affected == 0 ? "恢复请求未获确认（请查看日志）" : "恢复请求已发出（确认 " + affected + " 个进程，其他状态请查看日志）";
                Log("已继续：恢复 " + affected + " 个进程");
            }
        }

        void KillProcess()
        {
            List<Process> all = new List<Process>();
            lock (slotLock)
            {
                foreach (Slot s in slots) if (s.P != null) all.Add(s.P);
            }
            if (proc != null) all.Add(proc);
            foreach (Process p in all)
            {
                try
                {
                    if (p != null && !p.HasExited)
                    {
                        ProcessStartInfo k = new ProcessStartInfo("taskkill", "/T /F /PID " + p.Id);
                        k.UseShellExecute = false;
                        k.CreateNoWindow = true;
                        Process.Start(k);
                    }
                }
                catch { }
            }
        }
    }

    // ── 内置登录窗口 ──
    // WebView2（Edge 内核）内嵌浏览器完成 YouTube / B 站登录：
    // 用户登录后点「完成」，程序从 CookieManager 抓全量 Cookie（含 .google.com 的
    // SID 家族与 .youtube.com / .bilibili.com 的登录态），与旧 cookies.txt 合并写回。
    // User Data Folder 独立持久化：登录态会记住，下次打开点「完成」就能刷新 Cookie。
    class LoginForm : Form
    {
        public bool SavedOk;
        public string SiteName;

        WebView2 wv;
        Label lblState;
        Button btnDone;
        string site;
        string targetUrl;
        string profileDir;
        string[] cookieUrls;
        string[] mustHave;

        static readonly string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0";

        public LoginForm(string site, string profileDir)
        {
            this.site = site;
            this.profileDir = profileDir;
            if (site == "bilibili")
            {
                SiteName = "哔哩哔哩";
                targetUrl = "https://passport.bilibili.com/login";
                cookieUrls = new string[] { "https://www.bilibili.com", "https://passport.bilibili.com" };
                mustHave = new string[] { "SESSDATA" };
            }
            else
            {
                SiteName = "YouTube";
                targetUrl = "https://www.youtube.com/";
                cookieUrls = new string[] { "https://www.youtube.com", "https://accounts.google.com" };
                mustHave = new string[] { "SID", "__Secure-1PSID" };
            }

            Text = SiteName + " 登录 — 视界下载器";
            ClientSize = new Size(900, 660);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.FromArgb(22, 28, 40);
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(640, 480);
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Panel top = new Panel();
            top.Dock = DockStyle.Top;
            top.Height = 44;
            top.BackColor = Color.FromArgb(16, 20, 30);

            lblState = new Label();
            lblState.SetBounds(12, 10, 560, 24);
            lblState.Text = "在窗口里完成登录后，点右上「完成并保存 Cookie」";
            lblState.ForeColor = Color.FromArgb(255, 179, 71);
            lblState.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            top.Controls.Add(lblState);

            btnDone = new Button();
            btnDone.SetBounds(672, 8, 216, 28);
            btnDone.Text = "完成并保存 Cookie";
            btnDone.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            btnDone.FlatStyle = FlatStyle.Flat;
            btnDone.BackColor = Color.FromArgb(66, 110, 255);
            btnDone.ForeColor = Color.White;
            btnDone.FlatAppearance.BorderSize = 0;
            btnDone.Click += BtnDoneClick;
            top.Resize += delegate
            {
                btnDone.Left = Math.Max(300, top.Width - btnDone.Width - 12);
                lblState.Width = Math.Max(120, btnDone.Left - 20);
            };
            top.Controls.Add(btnDone);

            wv = new WebView2();
            wv.Dock = DockStyle.Fill;
            wv.DefaultBackgroundColor = Color.White;
            wv.NavigationStarting += delegate { lblState.Text = "正在加载…"; lblState.ForeColor = Color.FromArgb(160, 175, 200); };
            wv.NavigationCompleted += delegate
            {
                lblState.Text = "登录完成后，点右上「完成并保存 Cookie」";
                lblState.ForeColor = Color.FromArgb(53, 224, 161);
                Program.FileLog("LOGIN-NAV " + SiteName + " completed");
            };

            Controls.Add(wv);
            Controls.Add(top);

            Load += delegate { BeginInvoke((MethodInvoker)delegate { InitWebView(); }); };
        }

        async void InitWebView()
        {
            try
            {
                var env = await CoreWebView2Environment.CreateAsync(null, profileDir);
                await wv.EnsureCoreWebView2Async(env);
                wv.CoreWebView2.Settings.UserAgent = UA;
                wv.CoreWebView2.Settings.AreDevToolsEnabled = false;
                wv.CoreWebView2.Settings.IsStatusBarEnabled = false;
                wv.Source = new Uri(targetUrl);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                lblState.Text = "缺 WebView2 运行时，正在打开安装页…";
                lblState.ForeColor = Color.FromArgb(255, 120, 100);
                Program.FileLog("LOGIN-INIT-FAIL runtime-not-found");
                try { System.Diagnostics.Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/"); } catch { }
            }
            catch (Exception ex)
            {
                lblState.Text = "登录窗口初始化失败：" + ex.Message;
                lblState.ForeColor = Color.FromArgb(255, 120, 100);
                Program.FileLog("LOGIN-INIT-FAIL " + ex.Message);
            }
        }

        async void BtnDoneClick(object sender, EventArgs e)
        {
            if (wv == null || wv.CoreWebView2 == null) return;
            btnDone.Enabled = false;
            lblState.Text = "正在导出 Cookie…";
            lblState.ForeColor = Color.FromArgb(160, 175, 200);
            try
            {
                List<string> fresh = new List<string>();
                for (int i = 0; i < cookieUrls.Length; i++)
                {
                    var list = await wv.CoreWebView2.CookieManager.GetCookiesAsync(cookieUrls[i]);
                    for (int j = 0; j < list.Count; j++)
                    {
                        CoreWebView2Cookie c = list[j];
                        if (c == null || c.Name == null || c.Value == null) continue;
                        fresh.Add(NetscapeLine(c));
                    }
                }
                Dictionary<string, string> merged = MergeExisting(fresh);
                if (!CheckLogin(merged))
                {
                    lblState.Text = "没抓到 " + SiteName + " 的登录 Cookie，请先在页面里完成登录再点完成";
                    lblState.ForeColor = Color.FromArgb(255, 179, 71);
                    btnDone.Enabled = true;
                    return;
                }
                WriteCookies(merged);
                SavedOk = true;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                lblState.Text = "导出失败：" + ex.Message;
                lblState.ForeColor = Color.FromArgb(255, 120, 100);
                btnDone.Enabled = true;
            }
        }

        string NetscapeLine(CoreWebView2Cookie c)
        {
            string domain = c.Domain.StartsWith(".") ? c.Domain : "." + c.Domain;
            string flag = domain.StartsWith(".") ? "TRUE" : "FALSE";
            string secure = c.IsSecure ? "TRUE" : "FALSE";
            long exp = 0;
            if (!c.IsSession && c.Expires > DateTime.MinValue)
            {
                DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                exp = (long)(c.Expires.ToUniversalTime() - epoch).TotalSeconds;
                if (exp < 0) exp = 0;
            }
            return domain + "\t" + flag + "\t" + c.Path + "\t" + secure + "\t" + exp + "\t" + c.Name + "\t" + c.Value;
        }

        // 老 cookies.txt（手工导出的）不能丢：油管登录导出的要与 B 站的合并共存。
        Dictionary<string, string> MergeExisting(List<string> fresh)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            string f = Path.Combine(Backend.ParentDir, "cookies.txt");
            try
            {
                if (File.Exists(f))
                {
                    foreach (string raw in File.ReadAllLines(f))
                    {
                        string s = raw.Trim();
                        if (s.Length == 0 || s.StartsWith("#")) continue;
                        string[] p = s.Split('\t');
                        if (p.Length < 7) continue;
                        string key = p[0] + "\t" + p[2] + "\t" + p[5];
                        if (!map.ContainsKey(key)) map[key] = raw;
                    }
                }
            }
            catch { }
            foreach (string s in fresh)
            {
                string[] p = s.Split('\t');
                if (p.Length < 7) continue;
                string key = p[0] + "\t" + p[2] + "\t" + p[5];
                map[key] = s;
            }
            return map;
        }

        bool CheckLogin(Dictionary<string, string> merged)
        {
            foreach (KeyValuePair<string, string> kv in merged)
            {
                string[] p = kv.Value.Split('\t');
                if (p.Length < 7) continue;
                for (int i = 0; i < mustHave.Length; i++)
                    if (p[5] == mustHave[i] && p[6].Length > 0) return true;
            }
            return false;
        }

        void WriteCookies(Dictionary<string, string> merged)
        {
            string f = Path.Combine(Backend.ParentDir, "cookies.txt");
            StringBuilder b = new StringBuilder();
            b.AppendLine("# Netscape HTTP Cookie File");
            b.AppendLine("# 视界下载器内置登录导出（" + SiteName + "） " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            foreach (KeyValuePair<string, string> kv in merged) b.AppendLine(kv.Value);
            File.WriteAllText(f, b.ToString(), new UTF8Encoding(false));
        }
    }

    internal static class Program
    {
        // 统一的"打开文件夹"实现：三种方式依次尝试，每一步都写日志，便于定位到底是哪一步被卡。
        // 说明：界面日志框里的内容不会落盘，所以关键链路额外写一份 app.log（FileLog）。
        internal static void FileLog(string s)
        {
            try
            {
                File.AppendAllText(Path.Combine(Backend.AppDir, "app.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch { }
        }
        //  ① 对目录本身 ShellExecute（走资源管理器关联）
        //  ② explorer.exe 全路径 + 参数（PATH 解析在受限进程里可能失败，所以用绝对路径）
        //  ③ cmd /c start 兜底
        internal static bool OpenFolder(string d, Action<string> log)
        {
            if (log == null) log = delegate(string s) { };
            try
            {
                log("open folder: [" + d + "] exists=" + Directory.Exists(d));
                if (!Directory.Exists(d))
                {
                    try { Directory.CreateDirectory(d); log("open folder: 已创建 " + d); }
                    catch (Exception ex) { log("open folder: 创建失败 " + ex.Message); }
                }
                try { Process.Start(d); log("open folder: ok(ShellExecute)"); return true; }
                catch (Exception ex) { log("open folder: ShellExecute 失败 -> " + ex.Message); }
                try
                {
                    string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                    ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(win, "explorer.exe"), "\"" + d + "\"");
                    psi.UseShellExecute = true;
                    Process p = Process.Start(psi);
                    // Process.Start 不抛异常 ≠ 成功。受限环境里拉起的 explorer.exe 常见两种死法：
                    //  · 当场退出，code 0xc0000142（-1073741502，DLL 初始化失败）
                    //  · 活着但一个窗口都没有，只有系统弹的"应用程序错误"框
                    // 判据：等 2.5 秒，然后「已退出 → 看退出码」或「还活着 → 必须有自己的主窗口」。
                    if (p == null)
                    {
                        log("open folder: explorer.exe 未返回进程句柄");
                    }
                    else if (p.WaitForExit(2500))
                    {
                        int ec = 0;
                        try { ec = p.ExitCode; } catch { }
                        // 退出码 0/1 都算成功：explorer 有时把请求转交给已运行的实例后自己退出
                        if (ec == 0 || ec == 1) { log("open folder: ok(explorer.exe 转交现有实例, code=" + ec + ")"); return true; }
                        log("open folder: explorer.exe 立即退出 code=" + ec + "（-1073741502=0xc0000142 DLL 初始化失败）");
                    }
                    else
                    {
                        p.Refresh();
                        if (p.MainWindowHandle != IntPtr.Zero) { log("open folder: ok(explorer.exe, 新窗口已就绪)"); return true; }
                        log("open folder: explorer.exe 存活但没有窗口（受限环境常见）");
                        try { p.Kill(); } catch { }
                    }
                }
                catch (Exception ex) { log("open folder: explorer.exe 失败 -> " + ex.Message); }
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c start \"\" \"" + d + "\"");
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    Process.Start(psi);
                    log("open folder: ok(cmd start)");
                    return true;
                }
                catch (Exception ex) { log("open folder: cmd start 失败 -> " + ex.Message); }
                log("open folder: 三种方式全部失败，已放弃");
                return false;
            }
            catch (Exception ex)
            {
                log("open folder: 未知异常 -> " + ex.Message);
                return false;
            }
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--logintest")
            {
                // 无人值守自测：弹出登录窗，20 秒后自动关闭。导航完成会写 app.log。
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                FileLog("LOGINTEST start");
                string profile = Path.Combine(Backend.ParentDir, "wv2profile");
                LoginForm f = new LoginForm("youtube", profile);
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = 20000;
                t.Tick += delegate { try { f.Close(); } catch { } };
                t.Start();
                Application.Run(f);
                return;
            }
            if (args.Length > 0 && args[0] == "--mkhelp")
            {
                try { Backend.Init(); } catch { }
                string f = MainForm.EnsureCookieHelpFile();
                Environment.Exit(File.Exists(f) ? 0 : 1);
                return;
            }
            if (args.Length > 0 && args[0] == "--selftest")
            {
                StringBuilder sb = new StringBuilder();
                bool ok = Backend.Init();
                sb.AppendLine("backend_ok=" + ok);
                sb.AppendLine("kind=" + Backend.Kind);
                sb.AppendLine("file=" + Backend.FileName);
                sb.AppendLine("version=" + Backend.Version);
                sb.AppendLine("ffmpeg=" + Backend.HasFfmpeg);
                sb.AppendLine("pylib=" + Backend.PyLib);
                sb.AppendLine("pylib_exists=" + Directory.Exists(Backend.PyLib));
                sb.AppendLine("--- diag ---");
                sb.Append(Backend.Diag.ToString());
                File.WriteAllText(Path.Combine(Backend.AppDir, "selftest.log"), sb.ToString(), new UTF8Encoding(false));
                Environment.Exit(ok ? 0 : 2);
                return;
            }
            if (args.Length > 0 && args[0] == "--enctest")
            {
                // 无人值守验证日志解码：分别用 UTF-8 与 cp936 编码同一段日文/中文，
                // 两路都过 StreamText.ReadAll，结果应完全一致且等于原文。
                StringBuilder eb = new StringBuilder();
                string sample = "なぃとめあ - めあちゃんASMR -\r\n【耳舐め】テスト 中文\r\nPROG| 10.0%|1048576| 1.00MiB|00:10\r\n";
                try
                {
                    byte[] u8 = Encoding.UTF8.GetBytes(sample);
                    byte[] gb = Encoding.GetEncoding(936).GetBytes(sample);
                    string backU8 = StreamText.ReadAll(new MemoryStream(u8));
                    string backGb = StreamText.ReadAll(new MemoryStream(gb));
                    bool okU8 = backU8 == sample;
                    bool okGb = backGb == sample;
                    eb.AppendLine("utf8_bytes=" + u8.Length + " gb_bytes=" + gb.Length);
                    eb.AppendLine("utf8_roundtrip=" + okU8);
                    eb.AppendLine("gb_roundtrip=" + okGb);
                    eb.AppendLine("gb_decoded_head=" + backGb.Substring(0, Math.Min(40, backGb.Length)).Replace("\r", "").Replace("\n", " ⏎ "));
                    eb.AppendLine("result=" + (okU8 && okGb));
                }
                catch (Exception ex)
                {
                    eb.AppendLine("ERROR: " + ex.Message);
                }
                try
                {
                    File.WriteAllText(Path.Combine(Backend.AppDir, "enctest.log"), eb.ToString(), new UTF8Encoding(false));
                }
                catch { }
                try
                {
                    Console.OutputEncoding = Encoding.UTF8;
                    Console.Write(eb.ToString());
                }
                catch { }
                Environment.Exit(0);
                return;
            }
            if (args.Length > 0 && args[0].StartsWith("--opendir="))
            {
                // 无人值守验证"打开文件夹"链路：结果同时写控制台与 opendir.log
                StringBuilder ob = new StringBuilder();
                Backend.Init();
                string dir = args[0].Substring("--opendir=".Length).Trim().Trim('"');
                bool ok = OpenFolder(dir, delegate(string s) { ob.AppendLine(s); });
                ob.AppendLine("result=" + ok);
                try
                {
                    File.WriteAllText(Path.Combine(Backend.AppDir, "opendir.log"), ob.ToString(), new UTF8Encoding(false));
                }
                catch { }
                try
                {
                    Console.OutputEncoding = Encoding.UTF8;
                    Console.Write(ob.ToString());
                }
                catch { /* winexe 没有控制台句柄，写不进去就算了，结果在 opendir.log 里 */ }
                Environment.Exit(ok ? 0 : 3);
                return;
            }
            if (args.Length > 0 && args[0].StartsWith("--partest="))
            {
                // 无人值守验证"并行调度"（不联网、不起进程）：模拟 N 个条目、最多 M 个同时跑
                StringBuilder bb = new StringBuilder();
                int n = 0, m = 3;
                try
                {
                    string spec = args[0].Substring("--partest=".Length).Trim();
                    string[] sp = spec.Split(',');
                    n = int.Parse(sp[0]);
                    if (sp.Length > 1) m = int.Parse(sp[1]);
                }
                catch { }
                if (n < 0) n = 0;
                if (m < 1) m = 1;
                if (m > 9) m = 9;
                List<string> queue = new List<string>();
                for (int i = 1; i <= n; i++) queue.Add(i.ToString());
                List<string> running = new List<string>();
                int done = 0, maxSeen = 0, rounds = 0;
                while (queue.Count > 0 || running.Count > 0)
                {
                    while (running.Count < m && queue.Count > 0)
                    {
                        running.Add(queue[0]);
                        queue.RemoveAt(0);
                        bb.AppendLine("start  #" + running[running.Count - 1] + "  (running=" + running.Count + ")");
                    }
                    if (running.Count > maxSeen) maxSeen = running.Count;
                    if (running.Count == 0) break;
                    // 让最早起来的那个"先下完"
                    bb.AppendLine("finish #" + running[0]);
                    running.RemoveAt(0);
                    done++;
                    rounds++;
                }
                bb.AppendLine("items=" + n + " parallel=" + m + " done=" + done
                    + " maxConcurrency=" + maxSeen + " rounds=" + rounds);
                try
                {
                    File.WriteAllText(Path.Combine(Backend.AppDir, "partest.log"), bb.ToString(), new UTF8Encoding(false));
                }
                catch { }
                return;
            }
            if (args.Length > 1 && args[0] == "--check")
            {
                // 无人值守自检：走和界面完全相同的解析/参数构建路径，结果写 check.log
                StringBuilder cb = new StringBuilder();
                cb.AppendLine("backend_ok=" + Backend.Init());
                cb.AppendLine("url=" + args[1]);
                try
                {
                    using (MainForm f = new MainForm())
                    {
                        ParseResult r = f.CheckParse(args[1]);
                        cb.AppendLine("type=" + (r.IsPlaylist ? ("playlist(" + r.Items.Count + ")") : "video"));
                        cb.AppendLine("title=" + r.Title);
                        cb.AppendLine("uploader=" + r.Uploader);
                        cb.AppendLine("duration=" + r.DurationText);
                        cb.AppendLine("maxres=" + r.MaxRes + " maxH=" + r.MaxH);
                        cb.AppendLine("videoId=" + r.VideoId);
                        cb.AppendLine("note=" + r.Note);
                        cb.AppendLine("--- download args ---");
                        cb.AppendLine(f.CheckArgs(args[1]));
                    }
                }
                catch (Exception ex) { cb.AppendLine("ERROR: " + ex.Message); }
                File.WriteAllText(Path.Combine(Backend.AppDir, "check.log"), cb.ToString(), new UTF8Encoding(false));
                Environment.Exit(0);
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                try { File.AppendAllText(Path.Combine(Backend.AppDir, "app.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  UI ERROR: " + e.Exception.ToString() + Environment.NewLine); } catch { }
                MessageBox.Show(e.Exception.Message, "出错了", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                try { File.AppendAllText(Path.Combine(Backend.AppDir, "app.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  FATAL: " + (e.ExceptionObject == null ? "?" : e.ExceptionObject.ToString()) + Environment.NewLine); } catch { }
            };
            try
            {
                File.AppendAllText(Path.Combine(Backend.AppDir, "app.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  GUI start  args=" + (args.Length == 0 ? "(none)" : string.Join(" ", args)) + Environment.NewLine);
            }
            catch { }
            Application.Run(new MainForm());
        }
    }
}
