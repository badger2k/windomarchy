// LauncherFocus: Flow Launcher opened with Win+Space gets the keyboard focus.
//
// Win+Space is a window manager shortcut that starts Flow.Launcher.exe, which tells the running copy to show
// its search box. Flow Launcher did not get the key press itself, and Windows only lets the process that got
// the last input take the foreground, so now and then the box appears without focus and typing goes to the
// window behind it. When the box appears without focus, the helper presses the unassigned mask key itself
// (so it got the last input and may hand the foreground on) and gives the foreground to Flow Launcher.
// Part of OmarchyHelper; OnShow is called for every EVENT_OBJECT_SHOW of a top-level window.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class LauncherFocus
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    static Action<string> log = delegate { };
    static readonly HashSet<Timer> timers = new HashSet<Timer>();

    public static void Start(Action<string> logger) { log = logger ?? delegate { }; }

    // Flow Launcher's search box: WPF window "Flow.Launcher" of the Flow.Launcher process
    static bool IsLauncher(IntPtr h)
    {
        var c = new StringBuilder(128);
        if (GetClassName(h, c, c.Capacity) == 0 || !c.ToString().StartsWith("HwndWrapper[Flow.Launcher;", StringComparison.Ordinal)) return false;
        var t = new StringBuilder(64);
        GetWindowText(h, t, t.Capacity);
        return t.ToString() == "Flow.Launcher";
    }

    public static void OnShow(IntPtr h)
    {
        if (!IsLauncher(h)) return;
        Later(h, 80, 0);                                         // give Flow Launcher the chance to take it itself
    }

    static void Later(IntPtr h, int ms, int attempt)
    {
        Timer t = null;
        t = new Timer(delegate
        {
            lock (timers) timers.Remove(t);
            t.Dispose();
            try { Check(h, attempt); } catch (Exception e) { log("launcher focus: " + e.Message); }
        }, null, Timeout.Infinite, Timeout.Infinite);
        lock (timers) timers.Add(t);
        t.Change(ms, Timeout.Infinite);
    }

    static void Check(IntPtr h, int attempt)
    {
        if (!IsWindowVisible(h) || GetForegroundWindow() == h) return;
        WinKeyMask.TapMaskKey();
        if (!SetForegroundWindow(h))
        {
            // last resort: share the input state with the foreground window's thread for the call
            uint me = GetCurrentThreadId(), other = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
            bool attached = other != 0 && other != me && AttachThreadInput(me, other, true);
            SetForegroundWindow(h);
            if (attached) AttachThreadInput(me, other, false);
        }
        bool ok = GetForegroundWindow() == h;
        log("launcher focus: Flow Launcher had no focus, " + (ok ? "handed it over" : "still refused"));
        if (!ok && attempt < 2) Later(h, 150, attempt + 1);
    }
}
