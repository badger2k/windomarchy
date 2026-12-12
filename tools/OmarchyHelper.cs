// OmarchyHelper: small headless helper for the omarchy-komorebi desktop (Windows 11).
//
//  1. Square corners: sets DWMWCP_DONOTROUND on every top-level window.
//  2. Spawn at cursor: when a new app window first appears on a different monitor
//     than the mouse cursor, it is moved to the cursor's monitor (like Hyprland),
//     so komorebi tiles it there.
//     Then the new window gets the focus and the cursor jumps to it (Settings > Windows, "focus_new_windows").
//  3. Workspace strip on the bar (see WorkspaceStrip.cs).
//  4. The Windows key alone no longer opens Start (see WinKeyMask.cs).
//
//  5. Tiles app windows komorebi missed because they got their title bar late.
//  6. Keeps komorebi-bar running: tray bar on the Windows main display, restarts after crashes (see BarManager.cs).
//  7. CPU, network and sound widgets on the bar (see StatusWidgets.cs); settings come from OmarchySettings.
//  8. Scrolling layout: windows scrolled out of view stay off the neighbouring monitor (see ScrollingViewport.cs).
//  9. Optionally hides the mouse pointer while the mouse is idle (see CursorHider.cs; off by default).
// 10. Keeps Windows' own focus follows mouse on when that is the chosen mode (see HoverFocus.cs).
// 11. Flow Launcher opened with Win+Space always gets the keyboard focus (see LauncherFocus.cs).
//
// Flags: --no-square-corners   --no-spawn-at-cursor   --no-workspaces   --keep-start-menu-key   --no-auto-manage   --no-bar-manager   --no-status   --no-scroll-clip   --log
// Build: csc /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Core.dll /r:System.Management.dll /lib:<Framework64\v4.0.30319\WPF> /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:WindowsBase.dll OmarchyHelper.cs WorkspaceStrip.cs WinKeyMask.cs BarManager.cs StatusWidgets.cs ScrollingViewport.cs CursorHider.cs HoverFocus.cs BarOverlay.cs LauncherFocus.cs Json.cs SystemApis.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

static class OmarchyHelper
{
    // ---------------------------------------------------------------- Win32
    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_DONOTROUND = 1;
    const uint EVENT_OBJECT_CREATE = 0x8000, EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003;
    const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B, EVENT_SYSTEM_FOREGROUND = 0x0003;
    const uint WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;
    const int OBJID_WINDOW = 0, OBJID_CURSOR = -9, GWL_STYLE = -16, GWL_EXSTYLE = -20;
    const uint GA_ROOT = 2, GW_OWNER = 4, MONITOR_DEFAULTTONEAREST = 2;
    const long WS_CAPTION = 0x00C00000L, WS_CHILD = 0x40000000L, WS_EX_TOOLWINDOW = 0x00000080L, WS_EX_NOACTIVATE = 0x08000000L;
    const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    const int SW_SHOWNORMAL = 1, SW_MAXIMIZE = 3;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT val, int size);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetTickCount();
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);

    // ---------------------------------------------------------------- state
    static bool squareCorners = true, spawnAtCursor = true, workspaces = true, maskWinKey = true, autoManage = true, barManager = true, statusWidgets = true, scrollClip = true;
    static volatile bool focusNew = true;                 // settings.json "focus_new_windows": focus + cursor to new windows
    static void LoadFocusNew() { focusNew = HelperSettings.Flag(HelperSettings.Load(), "focus_new_windows", true); }
    static string logPath;                                // --log: write decisions to %TEMP%\OmarchyHelper.log
    static void Log(string s) { if (logPath != null) try { System.IO.File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff ") + s + Environment.NewLine); } catch { } }
    static readonly HashSet<IntPtr> seen = new HashSet<IntPtr>();
    static readonly WinEventProc hookProc = OnEvent;      // keep delegates alive
    static FileWatch settingsWatch;
    static readonly EnumProc enumProc = (h, l) => { if (IsWindowVisible(h)) seen.Add(h); if (squareCorners) Square(h); return true; };

    // Processes whose windows are never moved (shell surfaces, the WM itself, the launcher).
    static readonly HashSet<string> skipProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "komorebi", "komorebi-bar", "whkd", "masir", "Flow.Launcher", "ShellExperienceHost", "StartMenuExperienceHost",
        "SearchHost", "TextInputHost", "LockApp", "Widgets", "ShellHost"
    };
    static readonly HashSet<string> skipClasses = new HashSet<string>(StringComparer.Ordinal) {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "#32768", "tooltips_class32",
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow"
    };

    static void Square(IntPtr h)
    {
        int v = DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref v, 4);
    }

    // Fast process-name lookup (no System.Diagnostics.Process): speed matters, because
    // the window has to be moved before komorebi handles the same Show event.
    static readonly Dictionary<uint, string> processPaths = new Dictionary<uint, string>();
    static string ProcessName(IntPtr h) { return Path.GetFileNameWithoutExtension(ProcessPath(h)); }

    // Games are left alone (no moving): fullscreen games break when moved or resized.
    static readonly System.Text.RegularExpressions.Regex gamePath = new System.Text.RegularExpressions.Regex(
        @"\\(steamapps\\common|Epic Games|GOG Games|GOG Galaxy\\Games|XboxGames|Riot Games|EA Games|Ubisoft Game Launcher\\games|Rockstar Games|Moonlight Game Streaming)\\",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static bool IsGame(IntPtr h) { return gamePath.IsMatch(ProcessPath(h)); }

    static string ProcessPath(IntPtr h)
    {
        uint pid; GetWindowThreadProcessId(h, out pid);
        string name;
        if (processPaths.TryGetValue(pid, out name)) return name;
        name = "";
        IntPtr hp = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (hp != IntPtr.Zero)
        {
            var sb = new StringBuilder(1024); int size = sb.Capacity;
            if (QueryFullProcessImageName(hp, 0, sb, ref size)) name = sb.ToString();
            CloseHandle(hp);
        }
        if (processPaths.Count > 512) processPaths.Clear();
        processPaths[pid] = name;
        return name;
    }

    static string ClassName(IntPtr h)
    {
        var sb = new StringBuilder(256); GetClassName(h, sb, sb.Capacity); return sb.ToString();
    }

    // A normal, unowned app window with a title bar (visible, or about to be shown).
    static bool IsAppWindow(IntPtr h) { return IsWindowVisible(h) && IsAppWindowShape(h); }

    static bool IsAppWindowShape(IntPtr h)
    {
        if (IsIconic(h)) return false;
        if (GetWindow(h, GW_OWNER) != IntPtr.Zero) return false;                 // dialogs stay with their owner
        long style = GetWindowLongPtr(h, GWL_STYLE).ToInt64();
        long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        if ((style & WS_CHILD) != 0 || (style & WS_CAPTION) != WS_CAPTION) return false;
        if ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0) return false;
        if (skipClasses.Contains(ClassName(h))) return false;
        return !skipProcesses.Contains(ProcessName(h)) && !IsGame(h);
    }

    // Returns true if the window was moved.
    static bool MoveToCursorMonitor(IntPtr h, bool tellKomorebi)
    {
        POINT cursor; if (!GetCursorPos(out cursor)) return false;
        IntPtr target = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
        IntPtr source = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
        if (target == source) return false;

        var src = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
        var dst = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
        if (!GetMonitorInfo(source, ref src) || !GetMonitorInfo(target, ref dst)) return false;
        RECT r; if (!GetWindowRect(h, out r)) return false;

        bool maximized = IsZoomed(h);
        if (maximized) ShowWindow(h, SW_SHOWNORMAL);
        if (maximized && !GetWindowRect(h, out r)) return false;

        RECT work = dst.rcWork;
        int w = Math.Min(r.Right - r.Left, work.Right - work.Left);
        int hgt = Math.Min(r.Bottom - r.Top, work.Bottom - work.Top);
        // keep the window's relative position, clamped into the target work area
        double fx = (double)(r.Left - src.rcWork.Left) / Math.Max(1, (src.rcWork.Right - src.rcWork.Left) - (r.Right - r.Left));
        double fy = (double)(r.Top - src.rcWork.Top) / Math.Max(1, (src.rcWork.Bottom - src.rcWork.Top) - (r.Bottom - r.Top));
        fx = Math.Max(0, Math.Min(1, fx)); fy = Math.Max(0, Math.Min(1, fy));
        int x = work.Left + (int)Math.Round(fx * ((work.Right - work.Left) - w));
        int y = work.Top + (int)Math.Round(fy * ((work.Bottom - work.Top) - hgt));

        SetWindowPos(h, IntPtr.Zero, x, y, w, hgt, SWP_NOZORDER | SWP_NOACTIVATE);
        if (maximized) ShowWindow(h, SW_MAXIMIZE);
        if (tellKomorebi) EnsureKomorebiMonitor(h, target);
        return true;
    }

    // ---------------------------------------------------------------- komorebi
    // komorebi tiles a new window on the monitor it is on when komorebi handles the Show
    // event. Both of us react to the same event, so if komorebi got there first the window
    // is tiled on the old monitor: ask komorebi to move it (it is the focused window then).
    static readonly string komorebic = FindKomorebic();

    static string FindKomorebic()
    {
        var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"komorebi\bin\komorebic.exe");
        if (File.Exists(p)) return p;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try { var c = Path.Combine(dir.Trim(), "komorebic.exe"); if (File.Exists(c)) return c; } catch { }
        }
        return null;
    }

    // ------------------------------------------------------------------ tile windows komorebi missed
    // komorebi decides once, when a window appears, whether to tile it. Apps that show their window first
    // and only then give it a normal title bar (Grayjay and other CEF/Electron apps) are skipped for good.
    // If an app window stays in front for a second without komorebi managing it, ask komorebi to look again
    // ("komorebic manage" re-runs komorebi's own checks, so its ignore and float rules still apply).
    // Each window is tried once, and never if komorebi managed it before (so "unmanage" sticks).
    static readonly HashSet<long> everManaged = new HashSet<long>(), manageTried = new HashSet<long>();
    static IntPtr manageCandidate;
    static int manageCandidateSince;

    // Checked when the foreground window changes; the timer only runs while a candidate waits out its second.
    static bool autoManageOn;
    static System.Windows.Forms.Timer manageTimer;

    static void StartAutoManage()
    {
        autoManageOn = true;
        WorkspaceStrip.StateChanged += delegate { var m = WorkspaceStrip.ManagedHwnds; if (m != null) everManaged.UnionWith(m); };
        manageTimer = new System.Windows.Forms.Timer { Interval = 250 };
        manageTimer.Tick += delegate { CheckUnmanagedForeground(); };
        CheckUnmanagedForeground();
    }

    static void CheckUnmanagedForeground()
    {
        if (!autoManageOn) return;
        var managed = WorkspaceStrip.ManagedHwnds;
        IntPtr fg = GetForegroundWindow();
        long id = fg.ToInt64();
        if (managed == null || fg == IntPtr.Zero || managed.Contains(id) || everManaged.Contains(id) || manageTried.Contains(id)
            || !IsWindowVisible(fg) || IsCloaked(fg) || !IsAppWindowShape(fg))
        { manageCandidate = IntPtr.Zero; manageTimer.Stop(); return; }
        manageTimer.Start();
        if (fg != manageCandidate) { manageCandidate = fg; manageCandidateSince = Environment.TickCount; return; }
        if (unchecked(Environment.TickCount - manageCandidateSince) < 1000) return;
        manageTried.Add(id);
        manageCandidate = IntPtr.Zero;
        manageTimer.Stop();
        Log(string.Format("not tiled by komorebi, asking it to manage {0} class={1} proc={2}", fg, ClassName(fg), ProcessName(fg)));
        // "manage" adds the window to komorebi's focused monitor, which need not be the one the window is on
        // (it was sent to the main monitor from the others): move it back there.
        int home = KomorebiMonitorOf(fg);
        ThreadPool.QueueUserWorkItem(delegate
        {
            if (GetForegroundWindow() != fg) return;
            RunKomorebic("manage");
            if (home < 0) return;
            Thread.Sleep(150);
            string focused = RunKomorebic("query focused-monitor-index").Trim();
            if (focused == home.ToString() || GetForegroundWindow() != fg) return;
            RunKomorebic("move-to-monitor " + home);
            Log("  managed window " + fg + " landed on monitor " + focused + ", moved back to " + home);
        });
    }

    // A new app window gets the focus and the cursor jumps to its middle, so it can be used (and typed into) at
    // once. Waits until komorebi (and the spawn-at-cursor move) has tiled it; a window komorebi sent to a hidden
    // workspace (cloaked) is left alone.
    static readonly HashSet<System.Threading.Timer> focusTimers = new HashSet<System.Threading.Timer>();

    static void FocusNewLater(IntPtr hwnd, int attempt = 0)
    {
        System.Threading.Timer t = null;
        t = new System.Threading.Timer(delegate
        {
            lock (focusTimers) focusTimers.Remove(t);
            t.Dispose();
            try { FocusNew(hwnd, attempt); } catch (Exception e) { Log("focus new: " + e.Message); }
        }, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        lock (focusTimers) focusTimers.Add(t);
        t.Change(attempt == 0 ? 400 : 300, System.Threading.Timeout.Infinite);
    }

    static void FocusNew(IntPtr hwnd, int attempt)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return;
        POINT c;
        if (spawnAtCursor && attempt < 3 && GetCursorPos(out c) &&
            MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) != MonitorFromPoint(c, MONITOR_DEFAULTTONEAREST))
        {
            FocusNewLater(hwnd, attempt + 1);                         // still being moved to the cursor's monitor
            return;
        }
        if (GetForegroundWindow() != hwnd && !SetForegroundWindow(hwnd)) Log("focus new: Windows refused the focus for " + hwnd);
        RECT r;                                                       // the visible frame, without the invisible resize border
        if (DwmGetWindowAttribute(hwnd, 9, out r, Marshal.SizeOf(typeof(RECT))) != 0 && !GetWindowRect(hwnd, out r)) return;
        if (r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0) return;
        POINT p;
        if (GetCursorPos(out p) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom) return;   // already on it
        SetCursorPos((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
        Log("focus new: cursor moved to " + hwnd + " " + ProcessName(hwnd));
    }

    static bool IsCloaked(IntPtr h)
    {
        int cloaked;
        return DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0;   // DWMWA_CLOAKED
    }

    // ---------------------------------------------------------------- focus the cursor's empty workspace
    // komorebi puts windows that appear by uncloaking (Chrome, Brave, Edge, ...) on its *focused* monitor,
    // not on the monitor they are on. An empty workspace has no window to take focus, so when the mouse
    // is over one, komorebi's focus stays on the other monitor and new windows open there. Keep komorebi's
    // focus on the cursor's monitor whenever the workspace under the cursor is empty. Only reacts when the
    // cursor changes monitor or that workspace changes, so switching monitors by keyboard still works.
    static int cursorFocusKey = -1;
    static int cursorFocusIssued, cursorFocusIdx = -1;

    // komorebi's focused monitor := the monitor under the cursor (no-op if it already is)
    static void FocusCursorMonitor(string why)
    {
        var monitors = WorkspaceStrip.Latest;
        if (monitors == null) return;
        POINT p; if (!GetCursorPos(out p)) return;
        foreach (var m in monitors)
        {
            if (!m.Rect.Contains(p.X, p.Y)) continue;
            if (m.IsFocusedMonitor) return;
            if (m.Index == cursorFocusIdx && unchecked(Environment.TickCount - cursorFocusIssued) < 500) return;   // already asked
            cursorFocusIdx = m.Index; cursorFocusIssued = Environment.TickCount;
            int idx = m.Index;
            ThreadPool.QueueUserWorkItem(delegate { RunKomorebic("focus-monitor " + idx); });
            Log(why + ": komorebi focus-monitor " + idx);
            return;
        }
    }

    // Runs on every mouse move (cursor events from the WinEvent hook, no polling) and on every komorebi state
    // change, so it stays allocation-free: only the monitor / workspace / empty triple is compared.
    static bool cursorFocus;
    static void StartCursorFocus()
    {
        cursorFocus = true;
        WorkspaceStrip.StateChanged += EvaluateCursorFocus;
    }

    static void EvaluateCursorFocus()
    {
        var monitors = WorkspaceStrip.Latest;
        if (monitors == null) return;
        POINT p; if (!GetCursorPos(out p)) return;
        WorkspaceStrip.MonitorState m = null;
        foreach (var x in monitors) if (x.Rect.Contains(p.X, p.Y)) { m = x; break; }
        if (m == null || m.Focused >= m.Occupied.Count) return;
        bool empty = !m.Occupied[m.Focused];
        int key = (m.Index << 16) | (m.Focused << 1) | (empty ? 1 : 0);
        if (key == cursorFocusKey) return;
        cursorFocusKey = key;
        if (!empty) return;
        FocusCursorMonitor("cursor on empty workspace " + (m.Focused + 1) + " of monitor " + m.Index);
    }

    // ------------------------------------------------------------------ German weekday on the bar
    // komorebi-bar formats dates with chrono, which only knows English day names, so the bar's Date
    // format holds the German weekday as literal text ("Donnerstag, %d.%m.%Y ..."). Rewrite it
    // whenever the day changes; the bar reloads its config by itself.
    static DateTime weekdayDate = DateTime.MinValue;
    static System.Windows.Forms.Timer weekdayTimer;

    static void StartWeekday()
    {
        UpdateWeekday();
        weekdayTimer = new System.Windows.Forms.Timer();          // fires just after midnight (re-armed each time)
        weekdayTimer.Tick += delegate { if (DateTime.Today != weekdayDate) UpdateWeekday(); ArmWeekday(); };
        Microsoft.Win32.SystemEvents.TimeChanged += delegate { UpdateWeekday(); ArmWeekday(); };
        Microsoft.Win32.SystemEvents.PowerModeChanged += delegate { if (DateTime.Today != weekdayDate) UpdateWeekday(); ArmWeekday(); };
        ArmWeekday();
    }

    static void ArmWeekday()
    {
        weekdayTimer.Stop();
        double ms = (DateTime.Today.AddDays(1) - DateTime.Now).TotalMilliseconds + 2000;
        weekdayTimer.Interval = (int)Math.Max(1000, Math.Min(ms, 3600000));      // at most an hour (clock drift)
        weekdayTimer.Start();
    }

    static void UpdateWeekday()
    {
        weekdayDate = DateTime.Today;
        string day = System.Globalization.CultureInfo.GetCultureInfo("de-DE").DateTimeFormat.GetDayName(DateTime.Today.DayOfWeek);
        string home = Environment.GetEnvironmentVariable("KOMOREBI_CONFIG_HOME");
        if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            foreach (var file in Directory.GetFiles(home, "komorebi.bar*.json"))
            {
                string text = File.ReadAllText(file);
                string updated = System.Text.RegularExpressions.Regex.Replace(text,
                    "(\"Custom\"\\s*:\\s*\")[^\"%]*(, %d\\.%m\\.%Y)", "${1}" + day + "${2}");
                if (updated != text) { File.WriteAllText(file, updated, new UTF8Encoding(false)); Log("weekday: " + day + " -> " + Path.GetFileName(file)); }
            }
        }
        catch (Exception e) { Log("weekday: " + e.Message); }
    }

    public static string RunKomorebic(string args)
    {
        var psi = new ProcessStartInfo(komorebic, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using (var p = Process.Start(psi))
        {
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            return output;
        }
    }

    // komorebi lists monitors in its own index order; "id" is the HMONITOR.
    // komorebi's index of a monitor, from komorebi's own state (the order of "monitor-information" is not
    // komorebi's numbering, which on three or more monitors sent windows to the wrong one)
    static int KomorebiMonitorIndex(IntPtr hmonitor)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
        var monitors = WorkspaceStrip.Latest;
        if (monitors == null || !GetMonitorInfo(hmonitor, ref info)) return -1;
        var r = info.rcMonitor;
        int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
        foreach (var m in monitors) if (m.Rect.Contains(cx, cy)) return m.Index;
        return -1;
    }

    // komorebi's index of the monitor a window is on
    static int KomorebiMonitorOf(IntPtr hwnd) { return KomorebiMonitorIndex(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)); }

    static void EnsureKomorebiMonitor(IntPtr hwnd, IntPtr targetMonitor)
    {
        if (komorebic == null) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Thread.Sleep(150);                                                     // let komorebi finish tiling
                int idx = KomorebiMonitorIndex(targetMonitor);
                if (idx < 0) { Log("  komorebi monitor index not found"); return; }
                string focused = RunKomorebic("query focused-monitor-index").Trim();
                if (focused == idx.ToString()) { Log("  " + hwnd + ": komorebi tiled it on the right monitor (no flicker)"); return; }
                if (GetForegroundWindow() != hwnd) { Log("  not foreground, leaving it to komorebi"); return; }
                RunKomorebic("move-to-monitor " + idx);
                Log("  " + hwnd + ": komorebi was faster, corrected with move-to-monitor " + idx);
            }
            catch (Exception e) { Log("  komorebi error: " + e.Message); }
        });
    }

    // The one global WinEvent hook of the helper. Mouse moves arrive here too (OBJID_CURSOR), which replaces
    // polling the cursor position for the cursor-focus and idle-cursor features.
    static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject == OBJID_CURSOR)
        {
            if (ev != EVENT_OBJECT_LOCATIONCHANGE) return;
            if (cursorFocus) EvaluateCursorFocus();
            CursorHider.Moved();
            return;
        }
        if (hwnd == IntPtr.Zero || idObject != OBJID_WINDOW || idChild != 0) return;
        if (scrollClip && (ev == EVENT_OBJECT_LOCATIONCHANGE || ev == EVENT_OBJECT_SHOW)) ScrollingViewport.OnWindowEvent(hwnd);
        if (ev == EVENT_SYSTEM_FOREGROUND) { CheckUnmanagedForeground(); return; }
        if (ev == EVENT_OBJECT_DESTROY) { seen.Remove(hwnd); return; }
        if (ev == EVENT_OBJECT_CREATE && GetAncestor(hwnd, GA_ROOT) == hwnd)
        {
            ProcessName(hwnd);                                                       // warm the cache early
            // A new app window is coming: komorebi files windows that appear by uncloaking (Chromium,
            // Firefox) on its *focused* monitor, so focus the cursor's monitor now, ~60-110 ms before
            // the window becomes visible.
            RECT cr;
            if (spawnAtCursor && GetWindowRect(hwnd, out cr) && cr.Right - cr.Left >= 200 && cr.Bottom - cr.Top >= 150 && IsAppWindowShape(hwnd))
                FocusCursorMonitor("new window " + ProcessName(hwnd));
        }

        // Before it is shown: apps create/position windows while hidden. Moving the window
        // now means it is already on the cursor's monitor when it appears, so komorebi tiles
        // it there directly and nothing flickers on the other monitor.
        if (ev == EVENT_OBJECT_LOCATIONCHANGE)
        {
            if (!spawnAtCursor || IsWindowVisible(hwnd) || GetAncestor(hwnd, GA_ROOT) != hwnd) return;
            RECT r;                                                                   // skip invisible helper/message windows
            if (!GetWindowRect(hwnd, out r) || r.Right - r.Left < 200 || r.Bottom - r.Top < 150) return;
            if (!IsAppWindowShape(hwnd)) return;
            FocusCursorMonitor("new window " + ProcessName(hwnd));
            if (MoveToCursorMonitor(hwnd, false))
                Log(string.Format("pre-show move {0} class={1} proc={2}", hwnd, ClassName(hwnd), ProcessName(hwnd)));
            return;
        }
        if (ev == EVENT_OBJECT_CREATE) return;
        if (ev == EVENT_OBJECT_HIDE) { seen.Remove(hwnd); return; }                // hidden + re-shown = new spawn
        if (GetAncestor(hwnd, GA_ROOT) != hwnd) return;                            // top-level only
        if (ev == EVENT_OBJECT_SHOW) LauncherFocus.OnShow(hwnd);
        if (squareCorners) Square(hwnd);
        if (ev != EVENT_OBJECT_SHOW || !(spawnAtCursor || focusNew)) return;
        if (!IsWindowVisible(hwnd) || !seen.Add(hwnd)) return;                      // first time visible only
        if (!IsAppWindow(hwnd)) return;
        if (focusNew) FocusNewLater(hwnd);
        if (!spawnAtCursor) return;
        bool moved = MoveToCursorMonitor(hwnd, true);
        if (logPath != null) Log(string.Format("show {0} class={1} proc={2} {3}", hwnd, ClassName(hwnd), ProcessName(hwnd), moved ? "was on the wrong monitor at show time (late move)" : "already on the cursor monitor"));
    }

    [STAThread]
    static void Main(string[] args)
    {
        foreach (var a in args)
        {
            if (a == "--no-square-corners") squareCorners = false;
            if (a == "--no-spawn-at-cursor") spawnAtCursor = false;
            if (a == "--no-auto-manage") autoManage = false;
            if (a == "--no-bar-manager") barManager = false;
            if (a == "--no-status") statusWidgets = false;
            if (a == "--no-scroll-clip") scrollClip = false;
            if (a == "--no-workspaces") workspaces = false;
            if (a == "--keep-start-menu-key") maskWinKey = false;
            if (a == "--log") logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OmarchyHelper.log");
        }
        bool created;
        using (var m = new Mutex(true, @"Local\OmarchyHelper.SingleInstance", out created))
        {
            if (!created) return;
            SetProcessDpiAwarenessContext(new IntPtr(-4));                         // per-monitor v2: real pixels
            EnumWindows(enumProc, IntPtr.Zero);                                    // existing windows: square, never moved
            SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_HIDE, IntPtr.Zero, hookProc, 0, 0,
                            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, hookProc, 0, 0,
                            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, hookProc, 0, 0,
                            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            // WinForms message loop: pumps the WinEvent hooks and the workspace strip windows
            System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Forms.WindowsFormsSynchronizationContext());
            if ((workspaces || spawnAtCursor || autoManage || barManager || statusWidgets || scrollClip) && komorebic != null) WorkspaceStrip.Start(RunKomorebic, Log, workspaces);   // komorebi state feed
            if (spawnAtCursor && komorebic != null) StartCursorFocus();
            if (autoManage && komorebic != null) StartAutoManage();
            if (barManager && komorebic != null) BarManager.Start(komorebic, Log);
            if ((workspaces || statusWidgets) && komorebic != null) BarTheme.Start();
            if (statusWidgets && komorebic != null) StatusWidgets.Start(Log);
            if (scrollClip && komorebic != null) ScrollingViewport.Start();
            CursorHider.Start();                                      // does nothing until turned on in the settings
            HoverFocus.Start(Log);
            LauncherFocus.Start(Log);                                 // Flow Launcher opened with Win+Space gets the keyboard
            StartWeekday();
            // one watcher for settings.json (written by Winomarchy Settings)
            LoadFocusNew();
            settingsWatch = new FileWatch(HelperSettings.FilePath, System.Threading.SynchronizationContext.Current, delegate
            {
                LoadFocusNew();
                if (statusWidgets && komorebic != null) StatusWidgets.LoadSettings();
                CursorHider.LoadSettings();
                HoverFocus.LoadSettings();
            });
            if (maskWinKey && !WinKeyMask.Start()) Log("win key mask: hook failed");
            System.Windows.Forms.Application.Run();
        }
    }
}
