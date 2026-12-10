// WorkspaceStrip: draws the workspace numbers on the left of every komorebi-bar.
//
// komorebi-bar can only "show all" or "hide empty" workspaces and draws empty and
// occupied workspaces alike, so this replaces its workspace widget:
//   - workspaces 1-5 are always shown
//   - 6-10 only while focused or while they hold windows
//   - focused = filled accent box, occupied = subtle box, empty = dim number
//   - click a number to switch to it
// State comes live from komorebi's named-pipe event stream (komorebic subscribe-pipe).
// Part of OmarchyHelper; compiled together with OmarchyHelper.cs (C# 5 / .NET Framework 4).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class WorkspaceStrip
{
    // ---------------------------------------------------------------- look
    public const int AlwaysVisible = 5;
    // Colours follow the bar's theme (komorebi.bar.json "colours"), reloaded when the file changes:
    // background = base_01 (the bar background; bar alpha must be 255), focused = base_0d (accent)
    // with base_00 text, occupied = base_02 box with base_05 text, empty = base_03 text.
    static Color Background = ColorTranslator.FromHtml("#232220");
    static Color FocusedBox = ColorTranslator.FromHtml("#d4bd99");
    static Color FocusedText = ColorTranslator.FromHtml("#1c1b19");
    static Color OccupiedBox = ColorTranslator.FromHtml("#45413a");
    static Color OccupiedText = ColorTranslator.FromHtml("#f0e4c5");
    static Color EmptyText = ColorTranslator.FromHtml("#6b655c");
    static FileSystemWatcher barWatcher;

    static string BarConfig()
    {
        string home = Environment.GetEnvironmentVariable("KOMOREBI_CONFIG_HOME");
        if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, "komorebi.bar.json");
    }

    static void LoadColours()
    {
        try
        {
            string text = File.ReadAllText(BarConfig());
            Func<string, Color, Color> get = (key, fallback) =>
            {
                var m = System.Text.RegularExpressions.Regex.Match(text, "\"" + key + "\"\\s*:\\s*\"(#[0-9a-fA-F]{6})\"");
                return m.Success ? ColorTranslator.FromHtml(m.Groups[1].Value) : fallback;
            };
            Background = get("base_01", Background);
            FocusedBox = get("base_0d", FocusedBox);
            FocusedText = get("base_00", FocusedText);
            OccupiedBox = get("base_02", OccupiedBox);
            OccupiedText = get("base_05", OccupiedText);
            EmptyText = get("base_03", EmptyText);
        }
        catch (Exception e) { log("workspace strip: colours: " + e.Message); }
    }

    static void WatchColours()
    {
        LoadColours();
        string file = BarConfig();
        if (!Directory.Exists(Path.GetDirectoryName(file))) return;
        barWatcher = new FileSystemWatcher(Path.GetDirectoryName(file), Path.GetFileName(file));
        barWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
        FileSystemEventHandler changed = delegate
        {
            ui.Post(delegate
            {
                System.Threading.Thread.Sleep(150);            // let the writer finish
                LoadColours();
                foreach (var s in strips.Values) { s.BackColor = Background; s.Invalidate(); }
            }, null);
        };
        barWatcher.Changed += changed;
        barWatcher.Created += changed;
        barWatcher.Renamed += delegate { changed(null, null); };
        barWatcher.EnableRaisingEvents = true;
    }
    const string FontFamily = "JetBrainsMono NF";
    const float FontPx = 13f, CellW = 24f, CellH = 20f, Gap = 4f, LeftPad = 10f, BarHeight = 30f;
    const string PipeName = "omarchy-workspace-strip";

    // ---------------------------------------------------------------- state
    public class MonitorState
    {
        public int Index;
        public Rectangle Rect;                    // physical pixels
        public int Focused;
        public List<string> Names = new List<string>();
        public List<bool> Occupied = new List<bool>();
        public bool IsFocusedMonitor;
        public List<long> ScrollingHwnds = new List<long>();   // windows on this monitor's workspaces with the Scrolling layout
    }

    // Latest komorebi state, also used by OmarchyHelper's cursor-focus logic (runs even without the strip).
    public static volatile List<MonitorState> Latest;
    public static volatile HashSet<long> ManagedHwnds;     // every window komorebi currently manages
    public static event Action StateChanged;
    static bool showStrip = true, enabled;

    // Show or hide the strip at runtime (OmarchySettings, Bar page); no effect when started with --no-workspaces.
    public static void SetVisible(bool visible)
    {
        if (!enabled || visible == showStrip) return;
        showStrip = visible;
        if (!visible) { foreach (var s in strips.Values) s.Close(); strips.Clear(); }
        else if (Latest != null) Publish(Latest);
    }

    static SynchronizationContext ui;
    static readonly Dictionary<int, StripForm> strips = new Dictionary<int, StripForm>();
    static Action<string> log = delegate { };
    static Func<string, string> komorebic;

    public static void Start(Func<string, string> runKomorebic, Action<string> logger, bool show)
    {
        showStrip = show;
        komorebic = runKomorebic;
        if (logger != null) log = logger;
        ui = SynchronizationContext.Current;
        WatchColours();
        var t = new Thread(PipeLoop) { IsBackground = true, Name = "komorebi-pipe" };
        t.Start();
        if (!show) return;
        enabled = true;
        var timer = new System.Windows.Forms.Timer { Interval = 250 };    // keep each strip just above its bar
        timer.Tick += delegate { foreach (var s in strips.Values) s.Track(); };
        timer.Start();
    }

    // ---------------------------------------------------------------- komorebi event stream
    static void PipeLoop()
    {
        var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
        while (true)
        {
            try
            {
                using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                                                              PipeOptions.Asynchronous, 1 << 20, 1 << 20))
                {
                    var wait = server.BeginWaitForConnection(null, null);
                    komorebic("subscribe-pipe " + PipeName);
                    if (!wait.AsyncWaitHandle.WaitOne(5000)) { Thread.Sleep(3000); continue; }   // komorebi not running yet
                    server.EndWaitForConnection(wait);
                    log("workspace strip: subscribed to komorebi");

                    Publish(ParseState(json.DeserializeObject(komorebic("state"))));
                    using (var reader = new StreamReader(server, new UTF8Encoding(false)))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.Length == 0) continue;
                            var n = json.DeserializeObject(line) as Dictionary<string, object>;
                            if (n != null && n.ContainsKey("state")) Publish(ParseState(n["state"]));
                        }
                    }
                }
            }
            catch (Exception e) { log("workspace strip: " + e.Message); }
            Thread.Sleep(2000);   // komorebi stopped or restarted: subscribe again
        }
    }

    static object Get(object o, string key)
    {
        var d = o as Dictionary<string, object>;
        object v;
        return d != null && d.TryGetValue(key, out v) ? v : null;
    }

    static int Int(object o) { return o == null ? 0 : Convert.ToInt32(o); }

    static int Count(object ringOrList)
    {
        if (ringOrList == null) return 0;
        var elements = Get(ringOrList, "elements");
        var list = (elements ?? ringOrList) as ICollection;
        return list == null ? 0 : list.Count;
    }

    static void CollectHwnds(object o, HashSet<long> into)
    {
        var d = o as IDictionary<string, object>;
        if (d != null)
        {
            object h;
            if (d.TryGetValue("hwnd", out h) && h != null) { try { into.Add(Convert.ToInt64(h)); } catch { } }
            foreach (var v in d.Values) CollectHwnds(v, into);
            return;
        }
        var a = o as object[];
        if (a != null) foreach (var v in a) CollectHwnds(v, into);
        var l = o as System.Collections.ArrayList;
        if (l != null) foreach (var v in l) CollectHwnds(v, into);
    }

    static List<MonitorState> ParseState(object state)
    {
        var result = new List<MonitorState>();
        var monitors = Get(Get(state, "monitors"), "elements") as object[];
        if (monitors == null) return result;
        int focusedMonitor = Int(Get(Get(state, "monitors"), "focused"));
        var hwnds = new HashSet<long>();
        CollectHwnds(monitors, hwnds);
        ManagedHwnds = hwnds;
        for (int i = 0; i < monitors.Length; i++)
        {
            var m = monitors[i];
            var size = Get(m, "size");
            var ms = new MonitorState
            {
                Index = i,
                Rect = new Rectangle(Int(Get(size, "left")), Int(Get(size, "top")), Int(Get(size, "right")), Int(Get(size, "bottom"))),
                Focused = Int(Get(Get(m, "workspaces"), "focused")),
                IsFocusedMonitor = i == focusedMonitor
            };
            var workspaces = Get(Get(m, "workspaces"), "elements") as object[] ?? new object[0];
            for (int w = 0; w < workspaces.Length; w++)
            {
                var ws = workspaces[w];
                bool occupied = Count(Get(ws, "containers")) > 0 || Get(ws, "monocle_container") != null
                             || Get(ws, "maximized_window") != null || Count(Get(ws, "floating_windows")) > 0;
                var name = Get(ws, "name") as string;
                ms.Names.Add(string.IsNullOrEmpty(name) ? (w + 1).ToString() : name);
                if (Get(Get(ws, "layout"), "Default") as string == "Scrolling")
                {
                    var wins = new HashSet<long>();
                    CollectHwnds(Get(ws, "containers"), wins);
                    ms.ScrollingHwnds.AddRange(wins);
                }
                ms.Occupied.Add(occupied);
            }
            result.Add(ms);
        }
        return result;
    }

    static void Publish(List<MonitorState> monitors)
    {
        Latest = monitors;
        ui.Post(delegate
        {
            var changed = StateChanged;
            if (changed != null) changed();
            if (!showStrip) return;
            var seen = new HashSet<int>();
            foreach (var m in monitors)
            {
                seen.Add(m.Index);
                StripForm f;
                if (!strips.TryGetValue(m.Index, out f)) { f = new StripForm(); strips[m.Index] = f; }
                f.SetState(m);
            }
            foreach (var idx in new List<int>(strips.Keys))
                if (!seen.Contains(idx)) { strips[idx].Close(); strips.Remove(idx); }
        }, null);
    }

    // ---------------------------------------------------------------- the strip window
    class StripForm : Form
    {
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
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
        const uint GW_HWNDPREV = 3, SWP_NOMOVE = 2, SWP_NOSIZE = 1, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
        static readonly IntPtr HWND_TOP = IntPtr.Zero;

        MonitorState state;
        readonly List<int> shown = new List<int>();
        IntPtr bar = IntPtr.Zero;
        float scale = 1f;

        public StripForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Background;
            DoubleBuffered = true;
            Text = "omarchy-workspaces";
        }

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

        public void SetState(MonitorState m)
        {
            state = m;
            shown.Clear();
            for (int i = 0; i < m.Names.Count; i++)
                if (i < AlwaysVisible || i == m.Focused || m.Occupied[i]) shown.Add(i);
            Track();
            Invalidate();
        }

        IntPtr FindBar()
        {
            // the komorebi-bar window whose top-left corner is this monitor's top-left corner
            IntPtr found = IntPtr.Zero;
            var pids = new HashSet<uint>();
            foreach (var p in Process.GetProcessesByName("komorebi-bar")) { pids.Add((uint)p.Id); p.Dispose(); }
            EnumWindows((h, l) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                var t = new StringBuilder(64); GetWindowText(h, t, 64);
                RECT r;
                if (t.ToString() == "komorebi-bar" && GetWindowRect(h, out r) && r.Left == state.Rect.Left && r.Top == state.Rect.Top)
                { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        // Follow the bar: same place, directly above it in z-order, hidden when the bar is.
        public void Track()
        {
            if (state == null) return;
            // re-check the bar every time: a restarting bar window can sit at another monitor's corner for a moment
            RECT cur;
            if (bar == IntPtr.Zero || !IsWindow(bar) || !GetWindowRect(bar, out cur) || cur.Left != state.Rect.Left || cur.Top != state.Rect.Top) bar = FindBar();
            if (bar == IntPtr.Zero || !IsWindowVisible(bar) || IsIconic(bar)) { if (Visible) Hide(); return; }

            uint dpi = GetDpiForWindow(bar);
            float s = dpi == 0 ? 1f : dpi / 96f;
            if (Math.Abs(s - scale) > 0.01f) { scale = s; Invalidate(); }
            RECT br; GetWindowRect(bar, out br);
            int w = (int)Math.Ceiling(shown.Count * (CellW + Gap) * scale);
            int h = (int)Math.Round(Math.Min(BarHeight * scale, br.Bottom - br.Top));
            var bounds = new Rectangle(br.Left + (int)(LeftPad * scale), br.Top, w, h);
            if (Bounds != bounds) Bounds = bounds;
            if (!Visible) Show();

            IntPtr above = GetWindow(bar, GW_HWNDPREV);
            if (above == Handle) return;                                         // already right above the bar
            long ex = above == IntPtr.Zero ? 0 : GetWindowLongPtr(above, -20).ToInt64();
            IntPtr insertAfter = (above == IntPtr.Zero || (ex & 0x8) != 0) ? HWND_TOP : above;   // never join the topmost band
            SetWindowPos(Handle, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        RectangleF Cell(int slot)
        {
            float x = slot * (CellW + Gap) * scale;
            float y = (Height - CellH * scale) / 2f;
            return new RectangleF(x, y, CellW * scale, CellH * scale);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (state == null) return;
            var g = e.Graphics;
            g.Clear(Background);
            using (var font = new Font(FontFamily, FontPx * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                for (int slot = 0; slot < shown.Count; slot++)
                {
                    int i = shown[slot];
                    var cell = Rectangle.Round(Cell(slot));
                    bool focused = i == state.Focused, occupied = state.Occupied[i];
                    Color text = EmptyText;
                    if (focused) { using (var b = new SolidBrush(FocusedBox)) g.FillRectangle(b, cell); text = FocusedText; }
                    else if (occupied) { using (var b = new SolidBrush(OccupiedBox)) g.FillRectangle(b, cell); text = OccupiedText; }
                    TextRenderer.DrawText(g, state.Names[i], font, cell, text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            log(string.Format("workspace strip: click at {0},{1} button={2}", e.X, e.Y, e.Button));
            if (state == null || e.Button != MouseButtons.Left) return;
            for (int slot = 0; slot < shown.Count; slot++)
            {
                var cell = Cell(slot);
                if (e.X < cell.Left || e.X >= cell.Right) continue;             // whole bar height is clickable
                string args = "focus-monitor-workspace " + state.Index + " " + shown[slot];
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { log("workspace strip: komorebic " + args + " -> " + komorebic(args).Trim()); }
                    catch (Exception ex) { log("workspace strip: click failed: " + ex.Message); }
                });
                return;
            }
        }
    }
}
