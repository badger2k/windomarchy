// StatusWidgets: CPU, network and sound at the right end of every komorebi-bar (like Omarchy's waybar).
//   - cpu:     gauge whose needle shows the load, plus the percentage; click = Task Manager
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
    const float ItemCpu = 62f, ItemNet = 24f, ItemVol = 66f, Spacing = 10f;      // logical px
    static Action<string> log = delegate { };
    static SynchronizationContext ui;
    static readonly Dictionary<int, WidgetForm> forms = new Dictionary<int, WidgetForm>();
    static bool showCpu = true, showNet = true, showVol = true;
    static int cpu = -1;
    static long lastIdle, lastTotal;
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
        var mid = new System.Windows.Forms.Timer { Interval = 2000 };
        mid.Tick += delegate { PollCpu(); };
        mid.Start();
        PollNetwork(); PollCpu();
    }

    static float Width
    {
        get
        {
            float w = 0; int n = 0;
            if (showCpu) { w += ItemCpu; n++; }
            if (showNet) { w += ItemNet; n++; }
            if (showVol) { w += ItemVol; n++; }
            return n == 0 ? 0 : w + (n - 1) * Spacing;
        }
    }
    static bool Any { get { return showCpu || showNet || showVol; } }

    static void LoadSettings()
    {
        var s = HelperSettings.Load();
        showCpu = HelperSettings.Flag(s, "bar_cpu", true);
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

    // Read a komorebi-bar spacing value (number, grouped or individual) as left, right, top, bottom.
    static double[] Sides(object p, double l, double r, double t, double b)
    {
        if (p is int || p is decimal || p is double) { double v = Json.Num(p, 0); return new[] { v, v, v, v }; }
        if (p == null) return new[] { l, r, t, b };
        var h = Json.Get(p, "horizontal"); var v2 = Json.Get(p, "vertical");
        if (h != null) { l = h is object[] ? Json.Num(((object[])h)[0], l) : Json.Num(h, l); r = h is object[] ? Json.Num(((object[])h)[1], r) : l; }
        if (v2 != null) { t = v2 is object[] ? Json.Num(((object[])v2)[0], t) : Json.Num(v2, t); b = v2 is object[] ? Json.Num(((object[])v2)[1], b) : t; }
        if (Json.Get(p, "left") != null) l = Json.Num(Json.Get(p, "left"), l);
        if (Json.Get(p, "right") != null) r = Json.Num(Json.Get(p, "right"), r);
        if (Json.Get(p, "top") != null) t = Json.Num(Json.Get(p, "top"), t);
        if (Json.Get(p, "bottom") != null) b = Json.Num(Json.Get(p, "bottom"), b);
        return new[] { l, r, t, b };
    }

    static Dictionary<string, object> Individual(double l, double r, double t, double b)
    {
        return new Dictionary<string, object> { { "left", l }, { "right", r }, { "top", t }, { "bottom", b } };
    }

    // Make room on the right of every bar for these widgets. komorebi-bar (egui) stores each side of its
    // padding and margin in a signed byte, so one of them holds at most 127 px: the rest goes into the margin.
    // Bars restart afterwards (BarManager), because komorebi-bar only reads padding when it starts.
    const double MaxSide = 127;
    static void ApplyBarPadding()
    {
        foreach (var cfg in HelperSettings.BarConfigs())
        {
            try
            {
                var bar = Json.ReadFile(cfg);
                if (bar == null) continue;
                object p = Json.Get(bar, "padding"), mg = Json.Get(bar, "margin");
                var pad = Sides(p, 10, 10, 10, 10);
                var mar = Sides(mg, 0, 0, 0, 0);
                double need = pad[0] + (Width > 0 ? Width + 12 : 0);
                double padRight = Math.Min(need, MaxSide), marRight = need - padRight;
                var wantPad = Individual(pad[0], padRight, pad[2], pad[3]);
                var wantMar = Individual(mar[0], marRight, mar[2], mar[3]);
                bool marEmpty = mg == null && marRight == 0;
                // our CPU gauge replaces komorebi-bar's own CPU widget
                bool cpuChanged = false;
                if (showCpu)
                    foreach (var side in new[] { "left_widgets", "center_widgets", "right_widgets" })
                        foreach (var w in Json.List(Json.Get(bar, side)))
                        {
                            var cfgCpu = Json.Obj(Json.Get(w, "Cpu"));
                            if (cfgCpu != null && Json.Bool(Json.Get(cfgCpu, "enable"), false)) { cfgCpu["enable"] = false; cpuChanged = true; }
                        }
                bool padChanged = Json.Write(p) != Json.Write(wantPad) || (!marEmpty && Json.Write(mg) != Json.Write(wantMar));
                if (!cpuChanged && !padChanged) continue;
                bar["padding"] = wantPad;
                if (!marEmpty) bar["margin"] = wantMar;
                Json.WriteFile(cfg, bar);
                if (padChanged) BarManager.RequestRestart(cfg);
                log("status widgets: bar padding right=" + padRight + " margin right=" + marRight + " in " + Path.GetFileName(cfg));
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

    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    static void PollCpu()
    {
        if (!showCpu) return;
        long idle, kernel, user;
        if (!GetSystemTimes(out idle, out kernel, out user)) return;
        long total = kernel + user;              // kernel time includes idle time
        long dt = total - lastTotal, di = idle - lastIdle;
        bool first = lastTotal == 0;
        lastIdle = idle; lastTotal = total;
        if (first || dt <= 0) return;
        int v = (int)Math.Round(100.0 * (dt - di) / dt);
        v = Math.Max(0, Math.Min(100, v));
        if (v != cpu) { cpu = v; foreach (var f in forms.Values) f.Invalidate(); }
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
        if (mons != null && Any)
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
        RectangleF cpuRect, netRect, volRect;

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
            RECT cur;      // re-check every time: a restarting bar can sit at another monitor's corner for a moment
            if (bar == IntPtr.Zero || !IsWindow(bar) || !GetWindowRect(bar, out cur) || cur.Left != monitor.Left || cur.Top != monitor.Top) bar = FindBar();
            if (bar == IntPtr.Zero || !IsWindowVisible(bar)) { if (Visible) Hide(); return; }
            uint dpi = GetDpiForWindow(bar);
            float s = dpi == 0 ? 1f : dpi / 96f;
            if (Math.Abs(s - scale) > 0.01f) { scale = s; Invalidate(); }
            RECT br; GetWindowRect(bar, out br);
            int edge = (int)Math.Round(10 * scale);      // gap to the screen edge, painted by us
            int w = (int)Math.Ceiling(StatusWidgets.Width * scale) + edge;
            int h = br.Bottom - br.Top;
            int barRight = Math.Max(br.Right, monitor.Right);   // a right margin makes the bar window narrower
            var bounds = new Rectangle(barRight - w, br.Top, w, h);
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
            cpuRect = netRect = volRect = RectangleF.Empty;
            if (showCpu)
            {
                cpuRect = new RectangleF(x, 0, ItemCpu * scale, H);
                DrawCpu(g, cpuRect);
                x += (ItemCpu + Spacing) * scale;
            }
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

        // a gauge: arc from 7 to 5 o'clock, the part up to the load drawn bright, needle pointing at the load
        void DrawCpu(Graphics g, RectangleF r)
        {
            float s = scale, cx = r.Left + 9 * s, cy = r.Top + r.Height / 2 + 2 * s, rad = 8 * s;
            int load = Math.Max(0, cpu);
            Color hot = cpu >= 90 ? Alert : FgColour;
            var box = new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2);
            using (var dim = new Pen(DimColour, 2.2f * s)) g.DrawArc(dim, box, 135, 270);
            if (load > 0) using (var on = new Pen(hot, 2.2f * s)) g.DrawArc(on, box, 135, 270f * load / 100f);
            double a = (135 + 270.0 * load / 100.0) * Math.PI / 180.0;
            float len = rad - 2.5f * s;
            using (var needle = new Pen(hot, 1.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(needle, cx, cy, cx + (float)Math.Cos(a) * len, cy + (float)Math.Sin(a) * len);
            using (var b = new SolidBrush(hot)) g.FillEllipse(b, cx - 2f * s, cy - 2f * s, 4f * s, 4f * s);
            string label = cpu < 0 ? "--" : cpu + "%";
            using (var font = new Font("JetBrainsMono NF", 13f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, label, font, Rectangle.Round(new RectangleF(r.Left + 22 * s, r.Top, r.Width - 22 * s, r.Height)), cpu >= 90 ? Alert : FgColour,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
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
            if (cpuRect.Contains(e.Location) && e.Button == MouseButtons.Left)
            {
                try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch (Exception ex) { log("status widgets: taskmgr: " + ex.Message); }
            }
            else if (netRect.Contains(e.Location) && e.Button == MouseButtons.Left) OpenPanel("network", AnchorPoint());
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
