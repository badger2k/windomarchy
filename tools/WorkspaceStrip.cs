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
    // Colours follow the bar's theme (BarTheme): focused = accent box, occupied = base_02 box, empty = dim text.
    public const int AlwaysVisible = 5;
    const float CellW = 24f, CellH = 20f, Gap = 4f, BarHeight = 30f;
    public static float LeftPad = 10f;          // logical px from the bar's left edge (StatusWidgets: after the launcher)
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
    public static event Action StateChanged;                // UI thread
    static bool showStrip = true, enabled;

    // Show or hide the strip at runtime (Windomarchy Settings, Bar page); no effect when started with --no-workspaces.
    public static void SetVisible(bool visible)
    {
        if (!enabled) return;
        if (visible != showStrip)
        {
            showStrip = visible;
            if (!visible) { foreach (var s in strips.Values) s.Close(); strips.Clear(); }
        }
        if (visible && Latest != null) Publish(Latest);   // also moves the strips when LeftPad changed
    }

    static SynchronizationContext ui;
    static readonly Dictionary<int, StripForm> strips = new Dictionary<int, StripForm>();
    static Action<string> log = delegate { };
    static Func<string, string> komorebic;

    public static void Start(Func<string, string> runKomorebic, Action<string> logger, bool show)
    {
        showStrip = show;
        enabled = show;
        komorebic = runKomorebic;
        if (logger != null) log = logger;
        ui = SynchronizationContext.Current;
        var t = new Thread(PipeLoop) { IsBackground = true, Name = "komorebi-pipe" };
        t.Start();
    }

    // ---------------------------------------------------------------- komorebi event stream
    // Every notification carries the whole state. Many events (focus changes inside a workspace, title
    // changes, ...) leave it unchanged, so the state text is compared before it is parsed.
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
                    string last = null;
                    using (var reader = new StreamReader(server, new UTF8Encoding(false)))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.Length == 0) continue;
                            int at = line.IndexOf("\"state\":", StringComparison.Ordinal);
                            string state = at < 0 ? line : line.Substring(at);
                            if (state == last) continue;
                            last = state;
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
    class StripForm : BarOverlay
    {
        MonitorState state;
        readonly List<int> shown = new List<int>();

        public StripForm() : base("omarchy-workspaces") { }

        public void SetState(MonitorState m)
        {
            state = m;
            shown.Clear();
            for (int i = 0; i < m.Names.Count; i++)
                if (i < AlwaysVisible || i == m.Focused || m.Occupied[i]) shown.Add(i);
            SetMonitor(m.Rect);
            Invalidate();
        }

        protected override Rectangle Place(Rectangle bar)
        {
            if (state == null) return Rectangle.Empty;
            int w = (int)Math.Ceiling(shown.Count * (CellW + Gap) * DpiScale);
            int h = (int)Math.Round(Math.Min(BarHeight * DpiScale, bar.Height));
            return new Rectangle(bar.Left + (int)(LeftPad * DpiScale), bar.Top, w, h);
        }

        RectangleF Cell(int slot)
        {
            float x = slot * (CellW + Gap) * DpiScale;
            float y = (Height - CellH * DpiScale) / 2f;
            return new RectangleF(x, y, CellW * DpiScale, CellH * DpiScale);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (state == null) return;
            var g = e.Graphics;
            g.Clear(BarTheme.Background);
            var font = BarTheme.Font(DpiScale);
            for (int slot = 0; slot < shown.Count; slot++)
            {
                int i = shown[slot];
                var cell = Rectangle.Round(Cell(slot));
                bool focused = i == state.Focused, occupied = state.Occupied[i];
                Color text = BarTheme.Dim;
                if (focused) { using (var b = new SolidBrush(BarTheme.Accent)) g.FillRectangle(b, cell); text = BarTheme.AccentText; }
                else if (occupied) { using (var b = new SolidBrush(BarTheme.Box)) g.FillRectangle(b, cell); text = BarTheme.Text; }
                TextRenderer.DrawText(g, state.Names[i], font, cell, text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (state == null || e.Button != MouseButtons.Left) return;
            for (int slot = 0; slot < shown.Count; slot++)
            {
                var cell = Cell(slot);
                if (e.X < cell.Left || e.X >= cell.Right) continue;             // whole bar height is clickable
                string args = "focus-monitor-workspace " + state.Index + " " + shown[slot];
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { komorebic(args); }
                    catch (Exception ex) { log("workspace strip: click failed: " + ex.Message); }
                });
                return;
            }
        }
    }
}
