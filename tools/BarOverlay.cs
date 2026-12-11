// BarOverlay: the shared base of everything OmarchyHelper draws on top of komorebi-bar (workspace strip,
// launcher, CPU / network / sound, and where those go: Slots). One place finds the bar windows, keeps the overlays just above them in
// z-order and reads the bar's theme colours. All overlays are tracked by one 1 s timer plus komorebi state
// changes, instead of a fast timer per feature. Part of OmarchyHelper.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// ---------------------------------------------------------------------- colours of the bar's theme
// komorebi.bar.json "colours" (base16): reloaded when the file changes.
static class BarTheme
{
    public static Color Background = ColorTranslator.FromHtml("#232220");   // base_01: the bar background
    public static Color Text = ColorTranslator.FromHtml("#f0e4c5");         // base_05
    public static Color Dim = ColorTranslator.FromHtml("#6b655c");          // base_03
    public static Color Box = ColorTranslator.FromHtml("#45413a");          // base_02: occupied workspace
    public static Color Accent = ColorTranslator.FromHtml("#d4bd99");       // base_0d: focused workspace
    public static Color AccentText = ColorTranslator.FromHtml("#1c1b19");   // base_00
    public static Color Alert = ColorTranslator.FromHtml("#c5564a");        // base_08
    public static event Action Changed;                                     // UI thread
    public const string FontFamily = "JetBrainsMono NF";

    static FileWatch watch;
    static readonly Dictionary<int, Font> fonts = new Dictionary<int, Font>();

    public static string ConfigFile { get { return Path.Combine(HelperSettings.ConfigHome, "komorebi.bar.json"); } }

    public static void Start()
    {
        Load();
        watch = new FileWatch(ConfigFile, SynchronizationContext.Current, delegate
        {
            if (!Load()) return;
            var c = Changed; if (c != null) c();
        });
    }

    // the 13 px label font at a DPI scale (cached: fonts are GDI objects)
    public static Font Font(float scale)
    {
        int key = (int)Math.Round(scale * 100);
        Font f;
        if (!fonts.TryGetValue(key, out f)) fonts[key] = f = new Font(FontFamily, 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        return f;
    }

    // true when a colour changed
    static bool Load()
    {
        try
        {
            string text = File.ReadAllText(ConfigFile);
            bool changed = false;
            Func<string, Color, Color> get = (key, old) =>
            {
                var m = Regex.Match(text, "\"" + key + "\"\\s*:\\s*\"(#[0-9a-fA-F]{6})\"");
                var c = m.Success ? ColorTranslator.FromHtml(m.Groups[1].Value) : old;
                if (c != old) changed = true;
                return c;
            };
            Background = get("base_01", Background); Text = get("base_05", Text); Dim = get("base_03", Dim);
            Box = get("base_02", Box); Accent = get("base_0d", Accent); AccentText = get("base_00", AccentText);
            Alert = get("base_08", Alert);
            return changed;
        }
        catch { return false; }
    }
}

// ---------------------------------------------------------------------- the bar windows
// The komorebi-bar window of a monitor is the one titled "komorebi-bar" whose top-left corner is at the
// monitor's top-left corner (a few px either way: on monitors with another scale factor komorebi-bar's
// rounding can be off by one). Cached; looked up again (one window enumeration for all overlays) when the
// cached window is gone or has moved, e.g. while a bar restarts.
static class Bars
{
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    static readonly Dictionary<Point, IntPtr> cache = new Dictionary<Point, IntPtr>();   // monitor corner -> bar
    static readonly List<IntPtr> found = new List<IntPtr>();
    static int lastScan;
    const int Slack = 4;

    static bool At(IntPtr h, Point corner)
    {
        RECT r;
        return IsWindow(h) && GetWindowRect(h, out r) && Math.Abs(r.Left - corner.X) <= Slack && Math.Abs(r.Top - corner.Y) <= Slack;
    }

    public static IntPtr For(Rectangle monitor)
    {
        var corner = monitor.Location;
        IntPtr h;
        if (cache.TryGetValue(corner, out h) && At(h, corner)) return h;
        cache.Remove(corner);
        if (unchecked(Environment.TickCount - lastScan) >= 500) Scan();               // not again right after a scan
        foreach (var b in found) if (At(b, corner)) { cache[corner] = b; return b; }
        return IntPtr.Zero;
    }

    static void Scan()
    {
        lastScan = Environment.TickCount;
        found.Clear();
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName("komorebi-bar")) { pids.Add((uint)p.Id); p.Dispose(); }
        if (pids.Count == 0) return;
        var title = new StringBuilder(32);
        EnumWindows((h, l) =>
        {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (!pids.Contains(pid)) return true;
            title.Length = 0;
            GetWindowText(h, title, 32);
            if (title.ToString() == "komorebi-bar") found.Add(h);
            return true;
        }, IntPtr.Zero);
    }
}

// ---------------------------------------------------------------------- one overlay window
abstract class BarOverlay : Form
{
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Bars.RECT r);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

    static readonly List<BarOverlay> all = new List<BarOverlay>();
    static System.Windows.Forms.Timer timer;
    public static event Action Ticked;    // every second, before the overlays follow their bars

    protected Rectangle Monitor;          // physical pixels
    protected float DpiScale = 1f;           // DPI scale of the bar
    protected IntPtr Bar;

    protected BarOverlay(string title)
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true; Text = title;
        BackColor = BarTheme.Background;
        all.Add(this);
        if (timer == null)
        {
            timer = new System.Windows.Forms.Timer { Interval = 1000 };       // keeps up with bar restarts and moves
            timer.Tick += delegate { var t = Ticked; if (t != null) t(); foreach (var o in all.ToArray()) o.Track(); };
            timer.Start();
            BarTheme.Changed += delegate { foreach (var o in all.ToArray()) { o.BackColor = BarTheme.Background; o.Invalidate(); } };
        }
    }

    protected override void Dispose(bool disposing) { all.Remove(this); base.Dispose(disposing); }
    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style = unchecked((int)0x80000000);                  // WS_POPUP
            cp.ExStyle |= 0x80 | 0x08000000;                        // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int v = 1; DwmSetWindowAttribute(Handle, 33, ref v, 4);    // square corners
    }

    // Where to sit on this bar (physical pixels), or Rectangle.Empty to hide.
    protected abstract Rectangle Place(Rectangle bar);

    public void SetMonitor(Rectangle monitor) { if (monitor != Monitor) { Monitor = monitor; Bar = IntPtr.Zero; } Track(); }

    // Follow the bar: same place, directly above it in z-order, hidden when the bar is.
    public void Track()
    {
        if (Monitor.IsEmpty) return;
        Bar = Bars.For(Monitor);
        Bars.RECT br;
        if (Bar == IntPtr.Zero || !IsWindowVisible(Bar) || IsIconic(Bar) || !GetWindowRect(Bar, out br)) { if (Visible) Hide(); return; }
        uint dpi = GetDpiForWindow(Bar);
        float s = dpi == 0 ? 1f : dpi / 96f;
        if (Math.Abs(s - DpiScale) > 0.01f) { DpiScale = s; Invalidate(); }
        var bounds = Place(Rectangle.FromLTRB(br.Left, br.Top, br.Right, br.Bottom));
        if (bounds.IsEmpty) { if (Visible) Hide(); return; }
        if (Bounds != bounds) { Bounds = bounds; Invalidate(); }
        if (!Visible) Show();
        IntPtr above = GetWindow(Bar, 3 /* GW_HWNDPREV */);
        if (above == Handle) return;                                                        // already right above the bar
        long ex = above == IntPtr.Zero ? 0 : GetWindowLongPtr(above, -20).ToInt64();
        IntPtr after = (above == IntPtr.Zero || (ex & 0x8) != 0) ? IntPtr.Zero : above;      // never join the topmost band
        SetWindowPos(Handle, after, 0, 0, 0, 0, 0x1 | 0x2 | 0x10);                           // NOSIZE | NOMOVE | NOACTIVATE
    }

    protected void DrawLabel(Graphics g, string text, RectangleF r, Color c)
    {
        TextRenderer.DrawText(g, text, BarTheme.Font(DpiScale), Rectangle.Round(r), c,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }
}

// ---------------------------------------------------------------------- where the status widgets go
// komorebi-bar (egui) publishes its widgets through UI Automation with their screen rectangles. The
// placeholders (BarSlots in Json.cs) are found there once a second, on a background thread so a busy
// bar never blocks the helper's windows. Coordinates are physical pixels (the helper is DPI aware).
static class Slots
{
    static readonly object gate = new object();
    static List<IntPtr> bars = new List<IntPtr>();
    static volatile Dictionary<IntPtr, Dictionary<string, Rectangle>> found = new Dictionary<IntPtr, Dictionary<string, Rectangle>>();
    static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static SynchronizationContext ui;
    public static event Action Changed;                                     // UI thread

    public static void Start()
    {
        if (ui != null) return;
        ui = SynchronizationContext.Current;
        var t = new Thread(Loop) { IsBackground = true, Name = "bar-slots", Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
    }

    // the bar windows to look at (UI thread)
    public static void SetBars(List<IntPtr> list)
    {
        lock (gate)
        {
            if (list.Count == bars.Count && !list.Except(bars).Any()) return;
            bars = list;
        }
        wake.Set();
    }

    public static void Refresh() { wake.Set(); }

    public static Rectangle Get(IntPtr bar, string id)
    {
        Dictionary<string, Rectangle> d; Rectangle r;
        return found.TryGetValue(bar, out d) && d.TryGetValue(id, out r) ? r : Rectangle.Empty;
    }

    public static bool Any(string id)
    {
        foreach (var d in found.Values) if (d.ContainsKey(id)) return true;
        return false;
    }

    static void Loop()
    {
        var cache = new System.Windows.Automation.CacheRequest();
        cache.Add(System.Windows.Automation.AutomationElement.NameProperty);
        cache.Add(System.Windows.Automation.AutomationElement.BoundingRectangleProperty);
        cache.AutomationElementMode = System.Windows.Automation.AutomationElementMode.None;   // values only, no live references
        var text = new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,
                                                                   System.Windows.Automation.ControlType.Text);
        var roots = new Dictionary<IntPtr, System.Windows.Automation.AutomationElement>();
        while (true)
        {
            wake.WaitOne(1000);
            List<IntPtr> list;
            lock (gate) list = bars;
            var next = new Dictionary<IntPtr, Dictionary<string, Rectangle>>();
            foreach (var h in list)
            {
                try
                {
                    System.Windows.Automation.AutomationElement root;
                    if (!roots.TryGetValue(h, out root)) roots[h] = root = System.Windows.Automation.AutomationElement.FromHandle(h);
                    System.Windows.Automation.AutomationElementCollection all;
                    using (cache.Activate()) all = root.FindAll(System.Windows.Automation.TreeScope.Descendants, text);
                    var d = new Dictionary<string, Rectangle>();
                    foreach (System.Windows.Automation.AutomationElement e in all)
                    {
                        string id = BarSlots.IdOfText(e.Cached.Name);
                        if (id == null) continue;
                        var r = e.Cached.BoundingRectangle;
                        if (r.IsEmpty || r.Width <= 0) continue;
                        d[id] = Rectangle.FromLTRB((int)Math.Floor(r.Left), (int)Math.Floor(r.Top), (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom));
                    }
                    next[h] = d;
                }
                catch { roots.Remove(h); }
            }
            foreach (var h in roots.Keys.ToList()) if (!list.Contains(h)) roots.Remove(h);
            if (Same(next, found)) continue;
            found = next;
            ui.Post(delegate { var c = Changed; if (c != null) c(); }, null);
        }
    }

    static bool Same(Dictionary<IntPtr, Dictionary<string, Rectangle>> a, Dictionary<IntPtr, Dictionary<string, Rectangle>> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var kv in a)
        {
            Dictionary<string, Rectangle> o;
            if (!b.TryGetValue(kv.Key, out o) || o.Count != kv.Value.Count) return false;
            foreach (var x in kv.Value) { Rectangle r; if (!o.TryGetValue(x.Key, out r) || r != x.Value) return false; }
        }
        return true;
    }
}
