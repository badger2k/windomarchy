// BarManager: keeps komorebi-bar running on the right monitors. Part of OmarchyHelper (disable with --no-bar-manager).
//
//  - The bar with the system tray always sits on the monitor Windows calls the main display; the other
//    bar configs get the remaining monitors in order. komorebi numbers monitors by detection order, which
//    changes when a display is switched off or added (e.g. Sunshine/Moonlight streaming with only one
//    display active), so the "index" in each bar config is rewritten to match.
//  - Starts only as many bars as there are monitors (komorebi-bar exits when its monitor index does not
//    exist), restarts bars whose monitor changed, and restarts bars that crashed (komorebi-bar can crash in
//    the graphics driver when displays change). Gives up on a config after 5 starts in 2 minutes.
//  - Keeps the bars out of the Windows taskbar.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

static class BarManager
{
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList { void HrInit(); void AddTab(IntPtr h); void DeleteTab(IntPtr h); void ActivateTab(IntPtr h); void SetActiveAlt(IntPtr h); }
    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")] class TaskbarList { }

    const int GWL_EXSTYLE = -20;
    const long WS_EX_NOACTIVATE = 0x08000000;
    const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;

    static string barExe, configHome;
    static Action<string> log;
    static volatile int[] barPids = new int[0];
    static readonly Dictionary<string, int> missingTicks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, List<int>> starts = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
    static string lastLayout = "";
    static int stableTicks;
    static readonly Dictionary<string, int> hungTicks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);
    static readonly HashSet<string> restartRequests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    // komorebi-bar hot-reloads its widgets but keeps its padding until it restarts
    public static void RequestRestart(string cfg) { lock (restartRequests) restartRequests.Add(Normalize(cfg)); }
    static ITaskbarList taskbar;

    public static void Start(string komorebicPath, Action<string> logger)
    {
        log = logger;
        barExe = Path.Combine(Path.GetDirectoryName(komorebicPath), "komorebi-bar.exe");
        if (!File.Exists(barExe)) { log("bars: komorebi-bar.exe not found"); return; }
        configHome = Environment.GetEnvironmentVariable("KOMOREBI_CONFIG_HOME");
        if (string.IsNullOrEmpty(configHome)) configHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var t = new System.Windows.Forms.Timer { Interval = 3000 };      // UI thread (STA) for the taskbar COM object
        t.Tick += delegate { HideFromTaskbar(); };
        t.Start();
        var th = new Thread(Loop) { IsBackground = true, Name = "bars" };
        th.Start();
    }

    static void Loop()
    {
        Thread.Sleep(12000);          // at sign-in "komorebic start --bar" starts the bars itself
        while (true)
        {
            try { Tick(); } catch (Exception e) { log("bars: " + e.Message); }
            Thread.Sleep(3000);
        }
    }

    // ------------------------------------------------------------------ monitor assignment
    static void Tick()
    {
        var komorebi = Process.GetProcessesByName("komorebi");
        foreach (var p in komorebi) p.Dispose();
        if (komorebi.Length == 0) { barPids = new int[0]; return; }
        var mons = WorkspaceStrip.Latest;
        if (mons == null || mons.Count == 0) return;

        Rectangle prim = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        int primIdx = 0;
        foreach (var m in mons) if (m.Rect.Contains(prim.X + prim.Width / 2, prim.Y + prim.Height / 2)) { primIdx = m.Index; break; }

        // wait until the display layout has been the same for three ticks (~9 s): with several monitors
        // they wake from sleep / lock one after the other, and bars stopped or moved for a passing state
        // would restart again and again
        string layout = primIdx + "|" + string.Join(";", mons.Select(m => m.Index + ":" + m.Rect));
        if (layout != lastLayout) { if (lastLayout != "") log("bars: display layout changed: " + layout); lastLayout = layout; stableTicks = 0; return; }
        if (stableTicks < 2) { stableTicks++; return; }

        var configs = BarConfigs();
        if (configs.Count == 0) return;
        var order = new List<string>(configs);
        var tray = configs.FirstOrDefault(c => File.ReadAllText(c).Contains("\"Systray\""));
        if (tray != null) { order.Remove(tray); order.Insert(0, tray); }
        var monitorOrder = new List<int> { primIdx };
        monitorOrder.AddRange(mons.Select(m => m.Index).Where(i => i != primIdx).OrderBy(i => i));

        var want = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < order.Count && i < monitorOrder.Count; i++) want[order[i]] = monitorOrder[i];

        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (restartRequests)
        {
            foreach (var cfg in configs) if (restartRequests.Contains(Normalize(cfg))) { changed.Add(cfg); log("bars: restarting " + Path.GetFileName(cfg) + " (padding changed)"); }
            restartRequests.Clear();
        }
        foreach (var kv in want)
            if (SetMonitorIndex(kv.Key, kv.Value)) { changed.Add(kv.Key); log("bars: " + Path.GetFileName(kv.Key) + " -> monitor " + kv.Value); }

        var running = RunningBars(configs);
        barPids = running.Values.SelectMany(p => p).ToArray();
        foreach (var cfg in configs)
        {
            List<int> pids;
            bool isRunning = running.TryGetValue(cfg, out pids) && pids.Count > 0;
            if (!want.ContainsKey(cfg))
            {
                if (isRunning) { log("bars: no monitor for " + Path.GetFileName(cfg) + ", stopping it"); Kill(pids); }
                continue;
            }
            // komorebi-bar sometimes hangs in the graphics driver when displays change: restart it after ~12 s
            if (isRunning && !changed.Contains(cfg))
            {
                int hung; hungTicks.TryGetValue(cfg, out hung);
                hung = Hung(pids) ? hung + 1 : 0;
                hungTicks[cfg] = hung;
                if (hung >= 4) { log("bars: " + Path.GetFileName(cfg) + " is not responding, restarting it"); changed.Add(cfg); hungTicks[cfg] = 0; }
            }
            if (isRunning && changed.Contains(cfg)) { Kill(pids); isRunning = false; missingTicks[cfg] = 1; }
            if (isRunning) { missingTicks[cfg] = 0; continue; }

            int miss; missingTicks.TryGetValue(cfg, out miss);
            missingTicks[cfg] = ++miss;
            if (miss < 2) continue;                    // missing for two ticks in a row (or just stopped by us)
            if (!MayStart(cfg)) continue;
            log("bars: starting " + Path.GetFileName(cfg) + " on monitor " + want[cfg]);
            Process.Start(new ProcessStartInfo(barExe, "--config \"" + cfg + "\"") { UseShellExecute = false, CreateNoWindow = true });
            missingTicks[cfg] = -2;                    // give it a few seconds to show up
        }
    }

    static bool MayStart(string cfg)
    {
        List<int> s;
        if (!starts.TryGetValue(cfg, out s)) starts[cfg] = s = new List<int>();
        int now = Environment.TickCount;
        s.RemoveAll(t => unchecked(now - t) > 120000);
        if (s.Count >= 5) { if (s.Count == 5) { log("bars: " + Path.GetFileName(cfg) + " keeps crashing, giving up for 2 minutes"); s.Add(now); } return false; }
        s.Add(now);
        return true;
    }

    static void Kill(List<int> pids)
    {
        foreach (var pid in pids) { try { using (var p = Process.GetProcessById(pid)) { p.Kill(); p.WaitForExit(3000); } } catch { } }
    }

    // bar config paths from komorebi.json's bar_configurations (default: komorebi.bar.json)
    static List<string> BarConfigs()
    {
        var result = new List<string>();
        string kjson = Path.Combine(configHome, "komorebi.json");
        if (File.Exists(kjson))
        {
            var m = Regex.Match(File.ReadAllText(kjson), "\"bar_configurations\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
            if (m.Success)
                foreach (Match s in Regex.Matches(m.Groups[1].Value, "\"((?:[^\"\\\\]|\\\\.)*)\""))
                    result.Add(Normalize(Regex.Unescape(s.Groups[1].Value)));
        }
        if (result.Count == 0) result.Add(Normalize(Path.Combine(configHome, "komorebi.bar.json")));
        return result.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string Normalize(string p)
    {
        p = Regex.Replace(p, @"\$Env:(\w+)", m => Environment.GetEnvironmentVariable(m.Groups[1].Value) ?? "", RegexOptions.IgnoreCase);
        p = Environment.ExpandEnvironmentVariables(p);
        try { return Path.GetFullPath(p); } catch { return p; }
    }

    static readonly Regex monitorIndex = new Regex("(\"monitor\"\\s*:\\s*\\{[^{}]*?\"index\"\\s*:\\s*)(\\d+)|(\"monitor\"\\s*:\\s*)(\\d+)", RegexOptions.Singleline);

    // returns true if the file was changed
    static bool SetMonitorIndex(string cfg, int idx)
    {
        string text = File.ReadAllText(cfg);
        var m = monitorIndex.Match(text);
        if (!m.Success) return false;
        var g = m.Groups[2].Success ? m.Groups[2] : m.Groups[4];
        if (g.Value == idx.ToString()) return false;
        text = text.Substring(0, g.Index) + idx + text.Substring(g.Index + g.Length);
        File.WriteAllText(cfg, text, new UTF8Encoding(false));
        return true;
    }

    static bool Hung(List<int> pids)
    {
        foreach (var pid in pids)
            try { using (var p = Process.GetProcessById(pid)) { var h = p.MainWindowHandle; if (h != IntPtr.Zero && IsHungAppWindow(h)) return true; } }
            catch { }
        return false;
    }

    // running komorebi-bar processes by config path. A process's command line never changes, so it is only
    // asked for (WMI, which is slow) once per new process.
    static readonly Dictionary<int, string> configOfPid = new Dictionary<int, string>();

    static Dictionary<string, List<int>> RunningBars(List<string> configs)
    {
        var result = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var alive = new HashSet<int>();
        bool unknown = false;
        foreach (var p in Process.GetProcessesByName("komorebi-bar")) { alive.Add(p.Id); if (!configOfPid.ContainsKey(p.Id)) unknown = true; p.Dispose(); }
        foreach (var pid in configOfPid.Keys.ToList()) if (!alive.Contains(pid)) configOfPid.Remove(pid);
        if (unknown)
            using (var q = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'komorebi-bar.exe'"))
            foreach (ManagementObject o in q.Get())
            {
                int pid = Convert.ToInt32(o["ProcessId"]);
                if (!alive.Contains(pid) || configOfPid.ContainsKey(pid)) continue;
                string cmd = (o["CommandLine"] as string) ?? "";
                var m = Regex.Match(cmd, "(?:--config|-c)\\s+(?:\"([^\"]+)\"|(\\S+))");
                configOfPid[pid] = m.Success ? Normalize(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
                                             : Normalize(Path.Combine(configHome, "komorebi.bar.json"));
            }
        foreach (var kv in configOfPid)
        {
            List<int> l;
            if (!result.TryGetValue(kv.Value, out l)) result[kv.Value] = l = new List<int>();
            l.Add(kv.Key);
        }
        return result;
    }

    // ------------------------------------------------------------------ taskbar
    // komorebi-bar asks not to get a taskbar button, but the taskbar sometimes shows one anyway (e.g. after
    // Explorer restarts). Tool windows never get one.
    static void HideFromTaskbar()
    {
        var pids = new HashSet<int>(barPids);
        if (pids.Count == 0) return;
        EnumWindows((h, l) =>
        {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (!pids.Contains((int)pid) || !IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) return true;
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            bool taskbarOk = (ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0;
            if (taskbarOk && (ex & WS_EX_NOACTIVATE) != 0) return true;
            // no-activate: clicking or hovering the bar (Windows' focus-follows-mouse) never takes focus from the windows
            SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr((ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW));
            if (taskbarOk) return true;
            try
            {
                if (taskbar == null) { taskbar = (ITaskbarList)new TaskbarList(); taskbar.HrInit(); }
                taskbar.DeleteTab(h);
            }
            catch { taskbar = null; }
            log("bars: removed taskbar button of bar window " + h);
            return true;
        }, IntPtr.Zero);
    }
}
