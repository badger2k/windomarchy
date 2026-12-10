// StatusWidgets: network and sound icons at the right end of every komorebi-bar (like Omarchy's waybar).
//   - network: Wi-Fi signal bars, Ethernet plug, or a crossed-out icon when offline; click = network panel
//   - sound:   speaker with volume level; click = sound panel, right-click = mute, scroll = volume +-5
// Turned on and off in OmarchySettings (Bar page), stored in %LOCALAPPDATA%\OmarchyHelper\settings.json.
// The bars' right padding is widened so komorebi-bar's own widgets make room. Part of OmarchyHelper.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class StatusWidgets
{
    const float ItemNet = 24f, ItemVol = 66f, Spacing = 10f;      // logical px
    static Action<string> log = delegate { };
    static SynchronizationContext ui;
    static readonly Dictionary<int, WidgetForm> forms = new Dictionary<int, WidgetForm>();
    static bool showNet = true, showVol = true;
    static int volume = -1; static bool muted;
    static NetStatus net = new NetStatus();
    static Color Background, FgColour, DimColour, Alert;
    static FileSystemWatcher settingsWatcher;
    static string settingsExe;

    public static void Start(Action<string> logger)
    {
        log = logger;
        ui = SynchronizationContext.Current;
        settingsExe = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "OmarchySettings.exe");
        LoadSettings();
        LoadColours();
        WatchSettings();

        var fast = new System.Windows.Forms.Timer { Interval = 300 };
        fast.Tick += delegate { PollVolume(); Track(); };
        fast.Start();
        var slow = new System.Windows.Forms.Timer { Interval = 4000 };
        slow.Tick += delegate { PollNetwork(); LoadColours(); };
        slow.Start();
        PollNetwork();
    }

    static float Width { get { return (showNet ? ItemNet : 0) + (showVol ? ItemVol : 0) + ((showNet && showVol) ? Spacing : 0); } }

    static void LoadSettings()
    {
        var s = HelperSettings.Load();
        showNet = HelperSettings.Flag(s, "bar_network", true);
        showVol = HelperSettings.Flag(s, "bar_volume", true);
        WorkspaceStrip.SetVisible(HelperSettings.Flag(s, "bar_workspaces", true));
        ApplyBarPadding();
        foreach (var f in forms.Values) f.Invalidate();
    }

    static void WatchSettings()
    {
        string file = HelperSettings.FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        settingsWatcher = new FileSystemWatcher(Path.GetDirectoryName(file), Path.GetFileName(file));
        settingsWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
        FileSystemEventHandler changed = delegate { ui.Post(delegate { Thread.Sleep(100); LoadSettings(); }, null); };
        settingsWatcher.Changed += changed; settingsWatcher.Created += changed;
        settingsWatcher.Renamed += delegate { changed(null, null); };
        settingsWatcher.EnableRaisingEvents = true;
    }

    // Right padding = left padding + the room these widgets need. komorebi-bar reloads its config on change.
    static void ApplyBarPadding()
    {
        foreach (var cfg in HelperSettings.BarConfigs())
        {
            try
            {
                var bar = Json.ReadFile(cfg);
                if (bar == null) continue;
                object p = Json.Get(bar, "padding");
                double left = 10, top = 4, bottom = 4;
                if (p is int || p is decimal || p is double) { left = top = bottom = Json.Num(p, 10); }
                else if (p != null)
                {
                    var h = Json.Get(p, "horizontal"); var v = Json.Get(p, "vertical");
                    if (h != null) left = h is object[] ? Json.Num(((object[])h)[0], 10) : Json.Num(h, 10);
                    if (v != null) { top = v is object[] ? Json.Num(((object[])v)[0], 4) : Json.Num(v, 4); bottom = v is object[] ? Json.Num(((object[])v)[1], 4) : top; }
                    if (Json.Get(p, "left") != null) left = Json.Num(Json.Get(p, "left"), 10);
                    if (Json.Get(p, "top") != null) top = Json.Num(Json.Get(p, "top"), 4);
                    if (Json.Get(p, "bottom") != null) bottom = Json.Num(Json.Get(p, "bottom"), 4);
                }
                double right = left + (Width > 0 ? Width + 12 : 0);
                var want = new Dictionary<string, object> { { "left", left }, { "right", right }, { "top", top }, { "bottom", bottom } };
                if (Json.Write(p) == Json.Write(want)) continue;
                bar["padding"] = want;
                Json.WriteFile(cfg, bar);
                log("status widgets: bar padding right=" + right + " in " + Path.GetFileName(cfg));
            }
            catch (Exception e) { log("status widgets: padding: " + e.Message); }
        }
    }

    static void LoadColours()
    {
        try
        {
            string text = File.ReadAllText(Path.Combine(HelperSettings.ConfigHome, "komorebi.bar.json"));
            Func<string, string, Color> get = (key, fb) =>
            {
                var m = System.Text.RegularExpressions.Regex.Match(text, "\"" + key + "\"\\s*:\\s*\"(#[0-9a-fA-F]{6})\"");
                return ColorTranslator.FromHtml(m.Success ? m.Groups[1].Value : fb);
            };
            Color bg = get("base_01", "#232220"), tx = get("base_05", "#f0e4c5"), dim = get("base_03", "#6b655c"), al = get("base_08", "#c5564a");
            if (bg != Background || tx != FgColour || dim != DimColour || al != Alert)
            {
                Background = bg; FgColour = tx; DimColour = dim; Alert = al;
                foreach (var f in forms.Values) { f.BackColor = Background; f.Invalidate(); }
            }
        }
        catch { }
    }

    static void PollVolume()
    {
        if (!showVol) return;
        try
        {
            int v = Audio.GetVolume(Audio.Output); bool m = Audio.GetMute(Audio.Output);
            if (v != volume || m != muted) { volume = v; muted = m; foreach (var f in forms.Values) f.Invalidate(); }
        }
        catch { }
    }

    static int polling;
    static void PollNetwork()
    {
        if (!showNet || Interlocked.Exchange(ref polling, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                var n = Net.Status();
                ui.Post(delegate { net = n; foreach (var f in forms.Values) f.Invalidate(); }, null);
            }
            catch { }
            finally { polling = 0; }
        });
    }

    // one widget per bar (bars are found through the monitors in komorebi's state)
    static void Track()
    {
        var mons = WorkspaceStrip.Latest;
        var seen = new HashSet<int>();
        if (mons != null && (showNet || showVol))
            foreach (var m in mons)
            {
                seen.Add(m.Index);
                WidgetForm f;
                if (!forms.TryGetValue(m.Index, out f)) { f = new WidgetForm { BackColor = Background }; forms[m.Index] = f; }
                f.Track(m.Rect);
            }
        foreach (var idx in new List<int>(forms.Keys))
            if (!seen.Contains(idx)) { forms[idx].Close(); forms.Remove(idx); }
    }

    static void OpenPanel(string panel, Point anchor)
    {
        if (!File.Exists(settingsExe)) { log("status widgets: OmarchySettings.exe not found"); return; }
        Process.Start(new ProcessStartInfo(settingsExe, "--panel " + panel + " --anchor " + anchor.X + "," + anchor.Y) { UseShellExecute = false });
    }

    // ---------------------------------------------------------------- the widget window
    class WidgetForm : Form
    {
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

        IntPtr bar;
        Rectangle monitor;
        float scale = 1f;
        RectangleF netRect, volRect;

        public WidgetForm()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true; Text = "omarchy-status";
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.Style = unchecked((int)0x80000000); cp.ExStyle |= 0x80 | 0x08000000; return cp; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int v = 1; DwmSetWindowAttribute(Handle, 33, ref v, 4);
        }

        IntPtr FindBar()
        {
            IntPtr found = IntPtr.Zero;
            var pids = new HashSet<uint>();
            foreach (var p in Process.GetProcessesByName("komorebi-bar")) { pids.Add((uint)p.Id); p.Dispose(); }
            EnumWindows((h, l) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                var t = new StringBuilder(64); GetWindowText(h, t, 64);
                RECT r;
                if (t.ToString() == "komorebi-bar" && GetWindowRect(h, out r) && r.Left == monitor.Left && r.Top == monitor.Top) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public void Track(Rectangle mon)
        {
            if (mon != monitor) { monitor = mon; bar = IntPtr.Zero; }
            if (bar == IntPtr.Zero || !IsWindow(bar)) bar = FindBar();
            if (bar == IntPtr.Zero || !IsWindowVisible(bar)) { if (Visible) Hide(); return; }
            uint dpi = GetDpiForWindow(bar);
            float s = dpi == 0 ? 1f : dpi / 96f;
            if (Math.Abs(s - scale) > 0.01f) { scale = s; Invalidate(); }
            RECT br; GetWindowRect(bar, out br);
            int w = (int)Math.Ceiling(StatusWidgets.Width * scale);
            int h = br.Bottom - br.Top;
            int right = br.Right - (int)Math.Round(10 * scale);
            var bounds = new Rectangle(right - w, br.Top, w, h);
            if (Bounds != bounds) { Bounds = bounds; Invalidate(); }
            if (!Visible) Show();
            IntPtr above = GetWindow(bar, 3 /* GW_HWNDPREV */);
            if (above == Handle) return;
            long ex = above == IntPtr.Zero ? 0 : GetWindowLongPtr(above, -20).ToInt64();
            IntPtr after = (above == IntPtr.Zero || (ex & 0x8) != 0) ? IntPtr.Zero : above;
            SetWindowPos(Handle, after, 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = 0, H = Height;
            netRect = volRect = RectangleF.Empty;
            if (showNet)
            {
                netRect = new RectangleF(x, 0, ItemNet * scale, H);
                DrawNet(g, netRect);
                x += (ItemNet + Spacing) * scale;
            }
            if (showVol)
            {
                volRect = new RectangleF(x, 0, ItemVol * scale, H);
                DrawVolume(g, volRect);
            }
        }

        void DrawNet(Graphics g, RectangleF r)
        {
            float s = scale, cx = r.Left + r.Width / 2, by = r.Top + r.Height / 2 + 7 * s;
            if (net.Kind == "ethernet")
            {
                // wired network: one box on top, linked to two boxes below
                using (var b = new SolidBrush(FgColour))
                using (var pen = new Pen(FgColour, 1.6f * s))
                {
                    float top = r.Top + r.Height / 2 - 8 * s;
                    g.FillRectangle(b, cx - 3.5f * s, top, 7 * s, 5.5f * s);
                    g.DrawLine(pen, cx, top + 5.5f * s, cx, top + 9 * s);
                    g.DrawLine(pen, cx - 6 * s, top + 9 * s, cx + 6 * s, top + 9 * s);
                    g.DrawLine(pen, cx - 6 * s, top + 9 * s, cx - 6 * s, top + 11 * s);
                    g.DrawLine(pen, cx + 6 * s, top + 9 * s, cx + 6 * s, top + 11 * s);
                    g.FillRectangle(b, cx - 9.5f * s, top + 11 * s, 7 * s, 5.5f * s);
                    g.FillRectangle(b, cx + 2.5f * s, top + 11 * s, 7 * s, 5.5f * s);
                }
                return;
            }
            int level = net.Kind == "wifi" ? (net.Signal >= 75 ? 4 : net.Signal >= 50 ? 3 : net.Signal >= 25 ? 2 : 1) : 0;
            for (int i = 1; i <= 3; i++)
            {
                float rad = (4 + i * 4) * s;
                using (var pen = new Pen(i < level ? FgColour : DimColour, 2.2f * s))
                    g.DrawArc(pen, cx - rad, by - rad, rad * 2, rad * 2, 225, 90);
            }
            using (var b = new SolidBrush(level >= 1 ? FgColour : DimColour)) g.FillEllipse(b, cx - 2.2f * s, by - 2.2f * s, 4.4f * s, 4.4f * s);
            if (net.Kind == "none")
                using (var pen = new Pen(Alert, 2f * s)) g.DrawLine(pen, cx - 8 * s, by - 15 * s, cx + 8 * s, by + 1 * s);
        }

        void DrawVolume(Graphics g, RectangleF r)
        {
            float s = scale, x0 = r.Left + 2 * s, cy = r.Top + r.Height / 2;
            Color c = muted || volume < 0 ? DimColour : FgColour;
            using (var b = new SolidBrush(c))
            {
                g.FillRectangle(b, x0, cy - 3.5f * s, 4 * s, 7 * s);
                g.FillPolygon(b, new[] { new PointF(x0 + 3.5f * s, cy - 3.5f * s), new PointF(x0 + 9 * s, cy - 8 * s), new PointF(x0 + 9 * s, cy + 8 * s), new PointF(x0 + 3.5f * s, cy + 3.5f * s) });
            }
            if (muted)
                using (var pen = new Pen(Alert, 2f * s)) { g.DrawLine(pen, x0 + 12 * s, cy - 4 * s, x0 + 19 * s, cy + 4 * s); g.DrawLine(pen, x0 + 19 * s, cy - 4 * s, x0 + 12 * s, cy + 4 * s); }
            else
            {
                int waves = volume <= 0 ? 0 : volume < 34 ? 1 : volume < 67 ? 2 : 3;
                for (int i = 1; i <= 3; i++)
                    using (var pen = new Pen(i <= waves ? FgColour : DimColour, 1.8f * s))
                    {
                        float rad = (1.5f + i * 3f) * s;
                        g.DrawArc(pen, x0 + 8 * s - rad, cy - rad, rad * 2, rad * 2, -50, 100);
                    }
            }
            string label = volume < 0 ? "--" : volume + "%";
            using (var font = new Font("JetBrainsMono NF", 13f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, label, font, Rectangle.Round(new RectangleF(x0 + 25 * s, r.Top, r.Width - 27 * s, r.Height)), c,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        Point AnchorPoint() { return new Point(Right, Bottom); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (netRect.Contains(e.Location) && e.Button == MouseButtons.Left) OpenPanel("network", AnchorPoint());
            else if (volRect.Contains(e.Location))
            {
                if (e.Button == MouseButtons.Left) OpenPanel("audio", AnchorPoint());
                else if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Middle)
                {
                    try { Audio.SetMute(Audio.Output, !Audio.GetMute(Audio.Output)); PollVolume(); } catch { }
                }
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!volRect.Contains(e.Location) || volume < 0) return;
            try { Audio.SetVolume(Audio.Output, volume + (e.Delta > 0 ? 5 : -5)); PollVolume(); } catch { }
        }
    }
}
