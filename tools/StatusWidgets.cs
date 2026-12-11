// StatusWidgets: the widgets OmarchyHelper draws on komorebi-bar (like Omarchy's waybar).
//   launcher  app grid at the far left; click = Flow Launcher
//   cpu       gauge whose needle shows the load, plus the percentage; click = Task Manager
//   network   Wi-Fi signal, Ethernet, or a crossed-out icon when offline; click = network panel
//   sound     speaker with volume level; click = sound panel, right-click = mute, scroll = volume +-5
// CPU, network and sound sit among komorebi-bar's own widgets, in the order chosen in Windomarchy
// Settings (Bar page): each has a placeholder widget in the bar config (BarSlots in Json.cs) and is drawn
// over it (Slots in BarOverlay.cs). Missing placeholders are added at the right end of the bar.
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
    const float ItemLauncher = 22f, ItemNet = 22f, Edge = 10f;   // logical px
    static Action<string> log = delegate { };
    static SynchronizationContext ui;
    static readonly Dictionary<string, SlotForm> slots = new Dictionary<string, SlotForm>();     // "monitor:id"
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
        Slots.Start();
        Slots.Changed += Track;
        BarOverlay.Ticked += FollowBars;
        LoadSettings();
        // the bar configs: placeholders added or resized when the font changes
        foreach (var cfg in HelperSettings.BarConfigs())
            barWatches.Add(new FileWatch(cfg, ui, delegate { ApplyBarLayout(false); Slots.Refresh(); }));

        try
        {
            sound = new Audio.Watcher();
            sound.Changed += delegate { ui.Post(delegate { Repaint("sound"); }, null); };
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

    static readonly List<FileWatch> barWatches = new List<FileWatch>();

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
        ApplyBarLayout(true);
        Track();
    }

    static void Repaint(string id) { foreach (var f in slots.Values) if (f.Id == id) f.Invalidate(); }

    // ---------------------------------------------------------------- the bar configs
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

    // Every bar config gets a placeholder for each widget (new ones at the right end, switched on or off as in
    // settings.json), sized for the bar's font. When our CPU gauge is on, komorebi-bar's own CPU widget is off.
    // Earlier versions kept the widgets at the right end by widening the bars' right padding and margin:
    // that is undone once (settings.json "bar_layout": 2), with a bar restart since padding needs one.
    static void ApplyBarLayout(bool migrate)
    {
        var s = HelperSettings.Load();
        migrate = migrate && Json.Int(Json.Get(s, "bar_layout"), 0) < 2;
        foreach (var cfg in HelperSettings.BarConfigs())
        {
            try
            {
                var bar = Json.ReadFile(cfg);
                if (bar == null) continue;
                double font = Json.Num(Json.Get(bar, "font_size"), 12.5);
                bool changed = false, restart = false, ourCpu = false;
                var have = new HashSet<string>();
                foreach (var side in new[] { "left_widgets", "center_widgets", "right_widgets" })
                {
                    var keep = new List<object>();
                    foreach (var w in Json.List(Json.Get(bar, side)))
                    {
                        string id = BarSlots.IdOf(w);
                        bool placeholder = BarSlots.LooksLikePlaceholder(w);
                        if (placeholder && (id == null || have.Contains(id))) { changed = true; continue; }   // broken or a second one
                        keep.Add(w);
                        if (!placeholder) continue;
                        have.Add(id);
                        var date = Json.Obj(Json.Get(w, "Date"));
                        var format = Json.Obj(Json.Get(date, "format"));
                        string want = BarSlots.Text(id, font);
                        if (format != null && (format["Custom"] as string) != want) { format["Custom"] = want; changed = true; }
                        if (id == "cpu" && Json.Bool(Json.Get(date, "enable"), true)) ourCpu = true;
                    }
                    if (bar.ContainsKey(side)) bar[side] = keep;
                }
                var right = Json.List(Json.Get(bar, "right_widgets"));
                foreach (var id in BarSlots.Ids)
                {
                    if (have.Contains(id)) continue;
                    bool on = HelperSettings.Flag(s, BarSlots.Key(id), true);
                    right.Add(BarSlots.Entry(id, font, on));
                    if (id == "cpu" && on) ourCpu = true;
                    changed = true;
                }
                bar["right_widgets"] = right;
                if (ourCpu)
                    foreach (var side in new[] { "left_widgets", "center_widgets", "right_widgets" })
                        foreach (var w in Json.List(Json.Get(bar, side)))
                        {
                            var c = Json.Obj(Json.Get(w, "Cpu"));
                            if (c != null && Json.Bool(Json.Get(c, "enable"), false)) { c["enable"] = false; changed = true; }
                        }
                if (migrate)
                {
                    object p = Json.Get(bar, "padding"), mg = Json.Get(bar, "margin");
                    var pad = Sides(p, 10, 10, 10, 10);
                    var mar = Sides(mg, 0, 0, 0, 0);
                    if (pad[1] != pad[0]) { bar["padding"] = Individual(pad[0], pad[0], pad[2], pad[3]); restart = true; }
                    if (mg != null && mar[1] != 0) { bar["margin"] = Individual(mar[0], 0, mar[2], mar[3]); restart = true; }
                }
                if (!changed && !restart) continue;
                Json.WriteFile(cfg, bar);
                if (restart) BarManager.RequestRestart(cfg);
                log("status widgets: updated " + Path.GetFileName(cfg) + (restart ? " (bar restarts: padding)" : ""));
            }
            catch (Exception e) { log("status widgets: bar layout: " + e.Message); }
        }
        if (migrate) { s["bar_layout"] = 2; try { HelperSettings.Save(s); } catch { } }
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
        if (v != cpu) { cpu = v; Repaint("cpu"); }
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
                    if (changed) Repaint("network");
                }, null);
            }
            catch { }
            finally { polling = 0; }
        });
    }

    // ---------------------------------------------------------------- the windows: per bar a launcher and one per slot
    static void Track()
    {
        var mons = WorkspaceStrip.Latest;
        var seen = new HashSet<string>();
        var seenMon = new HashSet<int>();
        if (mons != null)
            foreach (var m in mons)
            {
                seenMon.Add(m.Index);
                Sync(launchers, m.Index, m, showLauncher, () => new LauncherForm());
                foreach (var id in BarSlots.Ids)
                {
                    string key = m.Index + ":" + id;
                    seen.Add(key);
                    string cid = id;
                    Sync(slots, key, m, true, () => new SlotForm(cid));
                }
            }
        foreach (var k in new List<string>(slots.Keys)) if (!seen.Contains(k)) { slots[k].Close(); slots.Remove(k); }
        foreach (var k in new List<int>(launchers.Keys)) if (!seenMon.Contains(k)) { launchers[k].Close(); launchers.Remove(k); }
        FollowBars();
    }

    // tell the slot finder which bar windows there are (they change when a bar restarts)
    static void FollowBars()
    {
        var mons = WorkspaceStrip.Latest;
        var list = new List<IntPtr>();
        if (mons != null)
            foreach (var m in mons) { var b = Bars.For(m.Rect); if (b != IntPtr.Zero) list.Add(b); }
        Slots.SetBars(list);
    }

    static void Sync<K, T>(Dictionary<K, T> forms, K key, WorkspaceStrip.MonitorState m, bool wanted, Func<T> create) where T : BarOverlay
    {
        T f;
        bool have = forms.TryGetValue(key, out f);
        if (!wanted) { if (have) { f.Close(); forms.Remove(key); } return; }
        if (!have) forms[key] = f = create();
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

    // ---------------------------------------------------------------- cpu, network or sound, over its placeholder
    sealed class SlotForm : BarOverlay
    {
        public readonly string Id;
        RectangleF item;

        public SlotForm(string id) : base("omarchy-" + id) { Id = id; }

        const int CpuChars = 3, VolChars = 4;                          // "42%", "100%" (as BarSlots.Widths)
        int digit = 8;

        // the number, right-aligned in its field; a longer one ("100%" on the CPU) runs on to the right
        void DrawField(Graphics g, string text, float left, int chars, Color c)
        {
            int tw = LabelWidth(g, text);
            float x = Math.Max(left, left + chars * digit - tw);
            DrawLabel(g, text, new RectangleF(x, 0, tw + 2, Height), c);
        }

        // measured on the window's own surface (without one, TextRenderer adds several px)
        int LabelWidth(Graphics g, string text)
        {
            return TextRenderer.MeasureText(g, text, BarTheme.Font(DpiScale), Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        }

        protected override Rectangle Place(Rectangle bar)
        {
            var r = Slots.Get(Bar, Id);
            if (r.IsEmpty) return Rectangle.Empty;
            // a little into the (empty) widget spacing on both sides: covers the placeholder's glyphs completely
            // and leaves room for a 4-character reading like "100%"
            int pad = (int)Math.Round(6 * DpiScale);
            return new Rectangle(r.Left - pad, bar.Top, r.Width + 2 * pad, bar.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // a fixed width whatever the reading (the number is right-aligned in a field of CpuChars / VolChars
            // characters), centred on the placeholder: the gaps to the neighbours never change
            float s = DpiScale, w, lead = 0;
            digit = LabelWidth(g, "0");
            if (Id == "cpu") w = 22 * s + CpuChars * digit;
            else if (Id == "network") w = ItemNet * s;
            else { w = 25 * s + VolChars * digit; lead = 2 * s; }     // the speaker starts 2 px into its box
            item = new RectangleF((Width - w) / 2f - lead, 0, w + lead, Height);
            if (Id == "cpu") DrawCpu(g, item);
            else if (Id == "network") DrawNet(g, item);
            else DrawVolume(g, item);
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
            DrawField(g, cpu < 0 ? "--" : cpu + "%", r.Left + 22 * s, CpuChars, hot);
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
            DrawField(g, volume < 0 ? "--" : volume + "%", x0 + 25 * s, VolChars, c);
        }

        Point AnchorPoint() { return new Point(Right, Bottom); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (Id == "cpu" && e.Button == MouseButtons.Left) Launch("taskmgr.exe");
            else if (Id == "network" && e.Button == MouseButtons.Left) OpenPanel("network", AnchorPoint());
            else if (Id == "sound")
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
            if (Id != "sound" || volume < 0) return;
            try { Audio.SetVolume(Audio.Output, volume + (e.Delta > 0 ? 5 : -5)); } catch { }
        }
    }
}
