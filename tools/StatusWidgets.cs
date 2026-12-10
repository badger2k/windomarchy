// StatusWidgets: the widgets OmarchyHelper draws on komorebi-bar (like Omarchy's waybar).
//   left end:   launcher (app grid); click = Flow Launcher
//   right end:  cpu      gauge whose needle shows the load, plus the percentage; click = Task Manager
//               network  Wi-Fi signal, Ethernet, or a crossed-out icon when offline; click = network panel
//               sound    speaker with volume level; click = sound panel, right-click = mute, scroll = volume +-5
// Turned on and off in Windomarchy Settings (Bar page): settings.json keys bar_launcher, bar_cpu, bar_network,
// bar_volume. The bars' right padding is widened so komorebi-bar's own widgets make room.
// Nothing polls fast: volume comes from Windows' change notifications, the network from address-change
// events (Wi-Fi signal every 15 s), the CPU load every 2 s. Part of OmarchyHelper.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class StatusWidgets
{
    const float ItemLauncher = 22f, ItemCpu = 62f, ItemNet = 24f, ItemVol = 66f, Spacing = 10f, Edge = 10f;   // logical px
    static Action<string> log = delegate { };
    static SynchronizationContext ui;
    static readonly Dictionary<int, RightForm> rights = new Dictionary<int, RightForm>();
    static readonly Dictionary<int, LauncherForm> launchers = new Dictionary<int, LauncherForm>();
    static bool showLauncher = true, showCpu = true, showNet = true, showVol = true;
    static int cpu = -1;
    static long lastIdle, lastTotal;
    static Audio.Watcher sound;
    static NetStatus net = new NetStatus();
    static string settingsExe;

    public static void Start(Action<string> logger)
    {
        log = logger;
        ui = SynchronizationContext.Current;
        settingsExe = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "OmarchySettings.exe");
        LoadSettings();

        try
        {
            sound = new Audio.Watcher();
            sound.Changed += delegate { ui.Post(delegate { Repaint(); }, null); };
        }
        catch (Exception e) { log("status widgets: sound: " + e.Message); }
        NetworkChange.NetworkAddressChanged += delegate { PollNetwork(); };
        NetworkChange.NetworkAvailabilityChanged += delegate { PollNetwork(); };

        var cpuTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        cpuTimer.Tick += delegate { PollCpu(); };
        cpuTimer.Start();
        var slow = new System.Windows.Forms.Timer { Interval = 15000 };
        slow.Tick += delegate
        {
            if (sound != null && showVol) sound.Refresh();          // follow a change of the default output device
            if (net.Kind == "wifi") PollNetwork();                    // signal strength
        };
        slow.Start();
        WorkspaceStrip.StateChanged += Track;
        PollNetwork(); PollCpu(); Track();
    }

    static float RightWidth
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

    // settings.json changed (OmarchyHelper watches it) or at start
    public static void LoadSettings()
    {
        var s = HelperSettings.Load();
        showLauncher = HelperSettings.Flag(s, "bar_launcher", true);
        showCpu = HelperSettings.Flag(s, "bar_cpu", true);
        showNet = HelperSettings.Flag(s, "bar_network", true);
        showVol = HelperSettings.Flag(s, "bar_volume", true);
        WorkspaceStrip.LeftPad = showLauncher ? Edge + ItemLauncher + 8 : Edge;   // the strip starts after the launcher
        WorkspaceStrip.SetVisible(HelperSettings.Flag(s, "bar_workspaces", true));
        ApplyBarPadding();
        Track();
        Repaint();
    }

    static void Repaint() { foreach (var f in rights.Values) f.Invalidate(); }

    // ---------------------------------------------------------------- room on the bar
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
                double need = pad[0] + (RightWidth > 0 ? RightWidth + 12 : 0);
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

    // ---------------------------------------------------------------- data
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    static void PollCpu()
    {
        if (!showCpu) { lastTotal = 0; return; }
        long idle, kernel, user;
        if (!GetSystemTimes(out idle, out kernel, out user)) return;
        long total = kernel + user;              // kernel time includes idle time
        long dt = total - lastTotal, di = idle - lastIdle;
        bool first = lastTotal == 0;
        lastIdle = idle; lastTotal = total;
        if (first || dt <= 0) return;
        int v = Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * (dt - di) / dt)));
        if (v != cpu) { cpu = v; Repaint(); }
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
                ui.Post(delegate
                {
                    bool changed = n.Kind != net.Kind || n.Signal != net.Signal;
                    net = n;
                    if (changed) Repaint();
                }, null);
            }
            catch { }
            finally { polling = 0; }
        });
    }

    // ---------------------------------------------------------------- one launcher and one right-hand form per bar
    static void Track()
    {
        var mons = WorkspaceStrip.Latest;
        var seen = new HashSet<int>();
        if (mons != null)
            foreach (var m in mons)
            {
                seen.Add(m.Index);
                Sync(rights, m, RightWidth > 0, () => new RightForm());
                Sync(launchers, m, showLauncher, () => new LauncherForm());
            }
        foreach (var idx in new List<int>(rights.Keys)) if (!seen.Contains(idx)) { rights[idx].Close(); rights.Remove(idx); }
        foreach (var idx in new List<int>(launchers.Keys)) if (!seen.Contains(idx)) { launchers[idx].Close(); launchers.Remove(idx); }
    }

    static void Sync<T>(Dictionary<int, T> forms, WorkspaceStrip.MonitorState m, bool wanted, Func<T> create) where T : BarOverlay
    {
        T f;
        bool have = forms.TryGetValue(m.Index, out f);
        if (!wanted) { if (have) { f.Close(); forms.Remove(m.Index); } return; }
        if (!have) forms[m.Index] = f = create();
        f.SetMonitor(m.Rect);
    }

    static void OpenPanel(string panel, Point anchor)
    {
        if (!File.Exists(settingsExe)) { log("status widgets: OmarchySettings.exe not found"); return; }
        Process.Start(new ProcessStartInfo(settingsExe, "--panel " + panel + " --anchor " + anchor.X + "," + anchor.Y) { UseShellExecute = false });
    }

    static void Launch(string file)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
        catch (Exception e) { log("status widgets: " + Path.GetFileName(file) + ": " + e.Message); }
    }

    // ---------------------------------------------------------------- launcher (left end)
    sealed class LauncherForm : BarOverlay
    {
        public LauncherForm() : base("omarchy-launcher") { }

        protected override Rectangle Place(Rectangle bar)
        {
            int size = (int)Math.Ceiling(ItemLauncher * DpiScale);
            return new Rectangle(bar.Left + (int)Math.Round(Edge * DpiScale), bar.Top, size, bar.Height);
        }

        // an app grid: four small rounded squares
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = DpiScale, cell = 6f * s, gap = 2.5f * s, total = cell * 2 + gap;
            float x0 = (Width - total) / 2f, y0 = (Height - total) / 2f;
            using (var b = new SolidBrush(hover ? BarTheme.Accent : BarTheme.Text))
                for (int i = 0; i < 4; i++)
                    using (var path = Rounded(new RectangleF(x0 + (i % 2) * (cell + gap), y0 + (i / 2) * (cell + gap), cell, cell), 1.6f * s))
                        g.FillPath(b, path);
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            var p = new GraphicsPath(); float d = rad * 2;
            p.AddArc(r.Left, r.Top, d, d, 180, 90); p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        bool hover;
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            // starting Flow Launcher again while it runs shows its search box
            Launch(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FlowLauncher\Flow.Launcher.exe"));
        }
    }

    // ---------------------------------------------------------------- cpu, network, sound (right end)
    sealed class RightForm : BarOverlay
    {
        RectangleF cpuRect, netRect, volRect;

        public RightForm() : base("omarchy-status") { }

        protected override Rectangle Place(Rectangle bar)
        {
            int edge = (int)Math.Round(Edge * DpiScale);                  // gap to the screen edge, painted by us
            int w = (int)Math.Ceiling(RightWidth * DpiScale) + edge;
            int right = Math.Max(bar.Right, Monitor.Right);             // a right margin makes the bar window narrower
            return new Rectangle(right - w, bar.Top, w, bar.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = 0, H = Height;
            cpuRect = netRect = volRect = RectangleF.Empty;
            if (showCpu) { cpuRect = new RectangleF(x, 0, ItemCpu * DpiScale, H); DrawCpu(g, cpuRect); x += (ItemCpu + Spacing) * DpiScale; }
            if (showNet) { netRect = new RectangleF(x, 0, ItemNet * DpiScale, H); DrawNet(g, netRect); x += (ItemNet + Spacing) * DpiScale; }
            if (showVol) { volRect = new RectangleF(x, 0, ItemVol * DpiScale, H); DrawVolume(g, volRect); }
        }

        // a gauge: arc from 7 to 5 o'clock, the part up to the load drawn bright, needle pointing at the load
        void DrawCpu(Graphics g, RectangleF r)
        {
            float s = DpiScale, cx = r.Left + 9 * s, cy = r.Top + r.Height / 2 + 2 * s, rad = 8 * s;
            int load = Math.Max(0, cpu);
            Color hot = cpu >= 90 ? BarTheme.Alert : BarTheme.Text;
            var box = new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2);
            using (var dim = new Pen(BarTheme.Dim, 2.2f * s)) g.DrawArc(dim, box, 135, 270);
            if (load > 0) using (var on = new Pen(hot, 2.2f * s)) g.DrawArc(on, box, 135, 270f * load / 100f);
            double a = (135 + 270.0 * load / 100.0) * Math.PI / 180.0;
            float len = rad - 2.5f * s;
            using (var needle = new Pen(hot, 1.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(needle, cx, cy, cx + (float)Math.Cos(a) * len, cy + (float)Math.Sin(a) * len);
            using (var b = new SolidBrush(hot)) g.FillEllipse(b, cx - 2f * s, cy - 2f * s, 4f * s, 4f * s);
            DrawLabel(g, cpu < 0 ? "--" : cpu + "%", new RectangleF(r.Left + 22 * s, r.Top, r.Width - 22 * s, r.Height), hot);
        }

        void DrawNet(Graphics g, RectangleF r)
        {
            float s = DpiScale, cx = r.Left + r.Width / 2, by = r.Top + r.Height / 2 + 7 * s;
            if (net.Kind == "ethernet")
            {
                // wired network: one box on top, linked to two boxes below
                using (var b = new SolidBrush(BarTheme.Text))
                using (var pen = new Pen(BarTheme.Text, 1.6f * s))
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
                using (var pen = new Pen(i < level ? BarTheme.Text : BarTheme.Dim, 2.2f * s))
                    g.DrawArc(pen, cx - rad, by - rad, rad * 2, rad * 2, 225, 90);
            }
            using (var b = new SolidBrush(level >= 1 ? BarTheme.Text : BarTheme.Dim)) g.FillEllipse(b, cx - 2.2f * s, by - 2.2f * s, 4.4f * s, 4.4f * s);
            if (net.Kind == "none")
                using (var pen = new Pen(BarTheme.Alert, 2f * s)) g.DrawLine(pen, cx - 8 * s, by - 15 * s, cx + 8 * s, by + 1 * s);
        }

        void DrawVolume(Graphics g, RectangleF r)
        {
            int volume = sound == null ? -1 : sound.Volume;
            bool muted = sound != null && sound.Muted;
            float s = DpiScale, x0 = r.Left + 2 * s, cy = r.Top + r.Height / 2;
            Color c = muted || volume < 0 ? BarTheme.Dim : BarTheme.Text;
            using (var b = new SolidBrush(c))
            {
                g.FillRectangle(b, x0, cy - 3.5f * s, 4 * s, 7 * s);
                g.FillPolygon(b, new[] { new PointF(x0 + 3.5f * s, cy - 3.5f * s), new PointF(x0 + 9 * s, cy - 8 * s), new PointF(x0 + 9 * s, cy + 8 * s), new PointF(x0 + 3.5f * s, cy + 3.5f * s) });
            }
            if (muted)
                using (var pen = new Pen(BarTheme.Alert, 2f * s)) { g.DrawLine(pen, x0 + 12 * s, cy - 4 * s, x0 + 19 * s, cy + 4 * s); g.DrawLine(pen, x0 + 19 * s, cy - 4 * s, x0 + 12 * s, cy + 4 * s); }
            else
            {
                int waves = volume <= 0 ? 0 : volume < 34 ? 1 : volume < 67 ? 2 : 3;
                for (int i = 1; i <= 3; i++)
                    using (var pen = new Pen(i <= waves ? BarTheme.Text : BarTheme.Dim, 1.8f * s))
                    {
                        float rad = (1.5f + i * 3f) * s;
                        g.DrawArc(pen, x0 + 8 * s - rad, cy - rad, rad * 2, rad * 2, -50, 100);
                    }
            }
            DrawLabel(g, volume < 0 ? "--" : volume + "%", new RectangleF(x0 + 25 * s, r.Top, r.Width - 27 * s, r.Height), c);
        }

        Point AnchorPoint() { return new Point(Right, Bottom); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (cpuRect.Contains(e.Location) && e.Button == MouseButtons.Left) Launch("taskmgr.exe");
            else if (netRect.Contains(e.Location) && e.Button == MouseButtons.Left) OpenPanel("network", AnchorPoint());
            else if (volRect.Contains(e.Location))
            {
                if (e.Button == MouseButtons.Left) OpenPanel("audio", AnchorPoint());
                else if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Middle)
                    try { Audio.SetMute(Audio.Output, !(sound != null && sound.Muted)); } catch { }
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int volume = sound == null ? -1 : sound.Volume;
            if (!volRect.Contains(e.Location) || volume < 0) return;
            try { Audio.SetVolume(Audio.Output, volume + (e.Delta > 0 ? 5 : -5)); } catch { }
        }
    }
}
