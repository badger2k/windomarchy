// ScrollingViewport: komorebi's Scrolling layout parks the columns that are scrolled out of view next to the
// monitor, which on a multi-monitor setup is on top of the neighbouring display. This clips every window on a
// Scrolling workspace (and komorebi's border around it) to its own monitor with a window region, so only the
// part inside the monitor is drawn.
// komorebi keeps managing the windows as usual; regions are removed again when a window leaves the layout
// and when OmarchyHelper exits. Part of OmarchyHelper (turn off with --no-scroll-clip).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

static class ScrollingViewport
{
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref uint val, int size);
    const int DWMWA_BORDER_COLOR = 34;
    const uint COLOR_NONE = 0xFFFFFFFE, COLOR_DEFAULT = 0xFFFFFFFF;

    // Windows 11 draws a 1 px outline around windows outside any region: hide it while a window is clipped
    static void Outline(long h, bool show) { uint c = show ? COLOR_DEFAULT : COLOR_NONE; DwmSetWindowAttribute(new IntPtr(h), DWMWA_BORDER_COLOR, ref c, 4); }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B, EVENT_OBJECT_SHOW = 0x8002, WINEVENT_OUTOFCONTEXT = 0;

    static Action<string> log = delegate { };
    static readonly Dictionary<long, Rectangle> monitorOf = new Dictionary<long, Rectangle>();   // window -> its monitor
    static readonly Dictionary<long, Rectangle> applied = new Dictionary<long, Rectangle>();     // window -> visible part (window coords)
    static readonly Dictionary<long, bool> isBorder = new Dictionary<long, bool>();               // komorebi border window?
    static WinEventProc proc;                                                                    // kept alive for the hook

    public static void Start(Action<string> logger)
    {
        log = logger;
        WorkspaceStrip.StateChanged += Update;
        proc = OnEvent;
        SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        Application.ApplicationExit += delegate { ClearAll(); };
        AppDomain.CurrentDomain.ProcessExit += delegate { ClearAll(); };
        Update();
    }

    // komorebi state changed (UI thread): which windows are on Scrolling workspaces now
    static void Update()
    {
        var mons = WorkspaceStrip.Latest;
        var want = new Dictionary<long, Rectangle>();
        if (mons != null)
            foreach (var m in mons)
                foreach (var h in m.ScrollingHwnds) want[h] = m.Rect;

        foreach (var h in new List<long>(monitorOf.Keys))
            if (!want.ContainsKey(h)) { monitorOf.Remove(h); Clear(h); }
        foreach (var kv in want)
        {
            monitorOf[kv.Key] = kv.Value;
            Apply(kv.Key);
        }
        foreach (var b in BorderWindows()) ApplyBorder(b);
    }

    static List<long> BorderWindows()
    {
        var list = new List<long>();
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName("komorebi")) { pids.Add((uint)p.Id); p.Dispose(); }
        if (pids.Count == 0) return list;
        EnumWindows((h, l) =>
        {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pids.Contains(pid) && IsBorder(h.ToInt64())) list.Add(h.ToInt64());
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static bool IsBorder(long h)
    {
        bool b;
        if (isBorder.TryGetValue(h, out b)) return b;
        var c = new StringBuilder(64);
        GetClassName(new IntPtr(h), c, 64);
        b = c.ToString().StartsWith("komoborder");
        if (isBorder.Count > 2000) isBorder.Clear();
        isBorder[h] = b;
        return b;
    }

    // a border belongs to the tracked window whose rectangle it surrounds (a few px either way)
    static void ApplyBorder(long b)
    {
        RECT br;
        if (!GetWindowRect(new IntPtr(b), out br)) return;
        foreach (var kv in monitorOf)
        {
            RECT wr;
            if (!GetWindowRect(new IntPtr(kv.Key), out wr)) continue;
            int cx = (br.Left + br.Right) / 2 - (wr.Left + wr.Right) / 2, cy = (br.Top + br.Bottom) / 2 - (wr.Top + wr.Bottom) / 2;
            int dw = (br.Right - br.Left) - (wr.Right - wr.Left), dh = (br.Bottom - br.Top) - (wr.Bottom - wr.Top);
            if (Math.Abs(cx) <= 12 && Math.Abs(cy) <= 12 && Math.Abs(dw) <= 30 && Math.Abs(dh) <= 30) { Apply(b, kv.Value); return; }
        }
        Clear(b);
    }

    static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero) return;        // the window itself, not the caret or cursor
        long h = hwnd.ToInt64();
        if (monitorOf.ContainsKey(h)) Apply(h);
        else if ((monitorOf.Count > 0 || applied.ContainsKey(h)) && IsBorder(h)) ApplyBorder(h);
    }

    static void Apply(long h) { Apply(h, monitorOf[h]); }

    static void Apply(long h, Rectangle mon)
    {
        var hwnd = new IntPtr(h);
        RECT r;
        if (!IsWindow(hwnd) || !GetWindowRect(hwnd, out r)) { monitorOf.Remove(h); applied.Remove(h); return; }
        var win = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        var visible = Rectangle.Intersect(win, mon);
        if (visible == win) { Clear(h); return; }                 // fully on its monitor: no region
        var local = visible.Width <= 0 || visible.Height <= 0
            ? Rectangle.Empty
            : new Rectangle(visible.X - win.X, visible.Y - win.Y, visible.Width, visible.Height);
        Rectangle last;
        if (applied.TryGetValue(h, out last) && last == local) return;
        var rgn = CreateRectRgn(local.Left, local.Top, local.Right, local.Bottom);
        if (SetWindowRgn(hwnd, rgn, true) != 0)                    // the system owns the region now
        {
            if (!applied.ContainsKey(h)) Outline(h, false);
            applied[h] = local;
        }
    }

    static void Clear(long h)
    {
        if (!applied.ContainsKey(h)) return;
        applied.Remove(h);
        SetWindowRgn(new IntPtr(h), IntPtr.Zero, true);
        Outline(h, true);
    }

    static void ClearAll()
    {
        foreach (var h in new List<long>(applied.Keys)) Clear(h);
    }
}
