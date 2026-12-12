// OmarchySettings: one place to set up the desktop, in the spirit of the Omarchy menu.
//
//   OmarchySettings.exe                      main window (Win+Alt+Space)
//   OmarchySettings.exe --page keybindings   open on a page (bar, windows, workspaces, keybindings,
//                                            sound, network, themes, system)
//   OmarchySettings.exe --panel audio        small panel under the bar (Win+Ctrl+A, click on the volume)
//   OmarchySettings.exe --panel network      (Win+Ctrl+W, click on the network icon)
//
// Every change is applied immediately: the komorebi-bar configs (hot-reloaded by the bar), komorebi.json plus the
// matching komorebic command for the running session, the whkd keybindings (whkd is restarted), and the settings
// of OmarchyHelper's own widgets. Colours follow the current theme (komorebi.bar.json).
//
// Build: csc /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll
//        /r:System.Core.dll OmarchySettings.cs Json.cs SystemApis.cs
// C# 5 / .NET Framework 4, ASCII only.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// ====================================================================== entry point
static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref COPYDATASTRUCT c);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [StructLayout(LayoutKind.Sequential)] public struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }
    public const int WM_COPYDATA = 0x4A;
    public const string MainTitle = "Winomarchy Settings", PanelTitle = "Winomarchy Panel";

    [STAThread]
    static void Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        string page = null, panel = null; Point? anchor = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--page" && i + 1 < args.Length) page = args[++i].ToLowerInvariant();
            else if (args[i] == "--panel" && i + 1 < args.Length) panel = args[++i].ToLowerInvariant();
            else if (args[i] == "--anchor" && i + 1 < args.Length)
            {
                var p = args[++i].Split(',');
                int x, y;
                if (p.Length == 2 && int.TryParse(p[0], out x) && int.TryParse(p[1], out y)) anchor = new Point(x, y);
            }
        }
        string message = panel != null ? "panel " + panel + " " + (anchor.HasValue ? anchor.Value.X + "," + anchor.Value.Y : "") : "page " + (page ?? "");
        bool created;
        using (var mutex = new Mutex(true, panel != null ? "Local\\OmarchySettings.Panel" : "Local\\OmarchySettings.Main", out created))
        {
            if (!created)
            {
                IntPtr other = FindWindow(null, panel != null ? PanelTitle : MainTitle);
                if (other != IntPtr.Zero) Send(other, message);
                return;
            }
            Application.EnableVisualStyles();
            Theme.Load();
            if (panel != null) Application.Run(new PanelForm(panel, anchor));
            else Application.Run(new MainForm(page));
        }
    }

    static void Send(IntPtr h, string text)
    {
        byte[] b = Encoding.Unicode.GetBytes(text + "\0");
        IntPtr mem = Marshal.AllocHGlobal(b.Length);
        try
        {
            Marshal.Copy(b, 0, mem, b.Length);
            var c = new COPYDATASTRUCT { dwData = IntPtr.Zero, cbData = b.Length, lpData = mem };
            SetForegroundWindow(h);
            SendMessage(h, WM_COPYDATA, IntPtr.Zero, ref c);
        }
        finally { Marshal.FreeHGlobal(mem); }
    }

    public static string ReadCopyData(ref Message m)
    {
        var c = (COPYDATASTRUCT)Marshal.PtrToStructure(m.LParam, typeof(COPYDATASTRUCT));
        return Marshal.PtrToStringUni(c.lpData).TrimEnd('\0');
    }
}

// ====================================================================== theme
static class Theme
{
    public static Color Bg, Panel, Line, Muted, Sub, Fg, Bright, Accent, AccentText, Red, Green;
    public static float S = 1f;
    public static string FontName = "JetBrainsMono NF";
    public static event Action Changed;
    static FileSystemWatcher watcher;

    public static void Load()
    {
        string text = "";
        try { text = File.ReadAllText(Path.Combine(HelperSettings.ConfigHome, "komorebi.bar.json")); } catch { }
        Func<string, string, Color> get = (key, fb) =>
        {
            var m = Regex.Match(text, "\"" + key + "\"\\s*:\\s*\"(#[0-9a-fA-F]{6})\"");
            return ColorTranslator.FromHtml(m.Success ? m.Groups[1].Value : fb);
        };
        Bg = get("base_00", "#1c1b19"); Panel = get("base_01", "#232220"); Line = get("base_02", "#45413a");
        Muted = get("base_03", "#6b655c"); Sub = get("base_04", "#a89984"); Fg = get("base_05", "#f0e4c5");
        Bright = get("base_07", "#fff8e8"); Accent = get("base_0d", "#d4bd99"); AccentText = Bg;
        Red = get("base_08", "#c5564a"); Green = get("base_0b", "#c2a571");
        using (var f = new Font(FontName, 10f)) if (f.Name != FontName) FontName = "Consolas";
        if (watcher == null)
        {
            try
            {
                watcher = new FileSystemWatcher(HelperSettings.ConfigHome, "komorebi.bar.json");
                watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size;
                watcher.Changed += delegate
                {
                    Thread.Sleep(200);
                    var forms = Application.OpenForms;
                    if (forms.Count == 0) return;
                    forms[0].BeginInvoke((Action)delegate { Load(); var c = Changed; if (c != null) c(); foreach (Form f in Application.OpenForms) InvalidateAll(f); });
                };
                watcher.EnableRaisingEvents = true;
            }
            catch { }
        }
    }

    static void InvalidateAll(Control c)
    {
        c.BackColor = c is Form ? Bg : c.BackColor;
        c.Invalidate();
        foreach (Control k in c.Controls) InvalidateAll(k);
    }

    public static int Px(float v) { return (int)Math.Round(v * S); }
    public static Font Font(float px) { return new Font(FontName, px * S, FontStyle.Regular, GraphicsUnit.Pixel); }
    public static Font Bold(float px) { return new Font(FontName, px * S, FontStyle.Bold, GraphicsUnit.Pixel); }

    public static void Text(Graphics g, string s, Font f, Rectangle r, Color c, TextFormatFlags extra)
    {
        TextRenderer.DrawText(g, s, f, r, c, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | extra);
    }

    public static Size Measure(string s, Font f)
    {
        return TextRenderer.MeasureText(s, f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }
}

// ====================================================================== system access
static class Sys
{
    public static string Komorebic
    {
        get
        {
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"komorebi\bin\komorebic.exe");
            return File.Exists(p) ? p : "komorebic.exe";
        }
    }

    public static string Run(string exe, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                return o;
            }
        }
        catch (Exception e) { return "error: " + e.Message; }
    }

    public static string K(string args) { return Run(Komorebic, args); }

    public static void KAsync(params string[] commands)
    {
        ThreadPool.QueueUserWorkItem(delegate { foreach (var c in commands) K(c); });
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    public static string KomorebiJson { get { return Path.Combine(HelperSettings.ConfigHome, "komorebi.json"); } }

    public static string Whkdrc
    {
        get
        {
            string home = Environment.GetEnvironmentVariable("WHKD_CONFIG_HOME");
            if (string.IsNullOrEmpty(home)) home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(home, "whkdrc");
        }
    }

    public static string HelperDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmarchyHelper"); } }
    public static string ThemeDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmarchyTheme"); } }

    public static void RestartWhkd()
    {
        string exe = null;
        foreach (var p in Process.GetProcessesByName("whkd"))
        {
            try { exe = exe ?? p.MainModule.FileName; p.Kill(); p.WaitForExit(3000); } catch { }
            p.Dispose();
        }
        if (exe == null)
        {
            string guess = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"whkd\bin\whkd.exe");
            exe = File.Exists(guess) ? guess : "whkd.exe";
        }
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden }); } catch { }
    }

    // monitors as komorebi sees them: index, size, Windows main display
    public class Monitor { public int Index; public Rectangle Rect; public string Name; public bool Primary; public int Workspaces; }

    public static List<Monitor> Monitors()
    {
        var result = new List<Monitor>();
        try
        {
            var st = Json.Parse(K("state"));
            var mons = Json.List(Json.Get(Json.Get(st, "monitors"), "elements"));
            var prim = Screen.PrimaryScreen.Bounds;
            for (int i = 0; i < mons.Count; i++)
            {
                var size = Json.Get(mons[i], "size");
                var r = new Rectangle(Json.Int(Json.Get(size, "left"), 0), Json.Int(Json.Get(size, "top"), 0), Json.Int(Json.Get(size, "right"), 0), Json.Int(Json.Get(size, "bottom"), 0));
                result.Add(new Monitor
                {
                    Index = i, Rect = r, Name = (Json.Get(mons[i], "name") as string) ?? ("Monitor " + (i + 1)),
                    Primary = r.Contains(prim.X + prim.Width / 2, prim.Y + prim.Height / 2),
                    Workspaces = Json.List(Json.Get(Json.Get(mons[i], "workspaces"), "elements")).Count
                });
            }
        }
        catch { }
        return result;
    }
}

// ====================================================================== controls
class Ctl : Control
{
    public Ctl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
    }
    protected bool Hot;
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hot = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected void FocusRing(Graphics g)
    {
        if (!Focused) return;
        using (var p = new Pen(Theme.Accent, 1)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
    }
}

class Toggle : Ctl
{
    bool on;
    public event Action<bool> Changed;
    public Toggle() { Size = new Size(Theme.Px(44), Theme.Px(24)); TabStop = true; Cursor = Cursors.Hand; }
    public bool Checked { get { return on; } set { if (on != value) { on = value; Invalidate(); } } }
    void Flip() { if (!Enabled) return; on = !on; Invalidate(); if (Changed != null) Changed(on); }
    protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Flip(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Flip(); e.Handled = true; } }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(BackColor);
        int pad = Theme.Px(3);
        var track = new Rectangle(0, 0, Width - 1, Height - 1);
        Color fill = !Enabled ? Theme.Line : on ? Theme.Accent : Theme.Line;
        using (var b = new SolidBrush(fill)) g.FillRectangle(b, track);
        if (Focused || Hot) using (var p = new Pen(Theme.Sub)) g.DrawRectangle(p, track);
        int k = Height - pad * 2;
        var knob = new Rectangle(on ? Width - pad - k : pad, pad, k, k);
        using (var b = new SolidBrush(on ? Theme.AccentText : (Enabled ? Theme.Sub : Theme.Muted))) g.FillRectangle(b, knob);
    }
}

class Slider : Ctl
{
    public int Min, Max = 100, Step = 1, Value;
    public string Suffix = "";
    public Func<int, string> Format;           // label text (default: value + suffix)
    public event Action<int> ValueChanged;     // while dragging
    public event Action<int> Committed;        // mouse released / key pressed
    bool drag;
    public Slider() { Size = new Size(Theme.Px(300), Theme.Px(24)); TabStop = true; Cursor = Cursors.Hand; }
    int LabelW { get { return Theme.Px(64); } }
    Rectangle Track { get { return new Rectangle(Theme.Px(2), Height / 2 - Theme.Px(3), Width - LabelW - Theme.Px(12), Theme.Px(6)); } }
    void SetFromX(int x)
    {
        var t = Track;
        double f = Math.Max(0, Math.Min(1, (x - t.Left) / (double)Math.Max(1, t.Width)));
        int v = Min + (int)Math.Round(f * (Max - Min) / Step) * Step;
        Set(v, false);
    }
    public void Set(int v, bool commit)
    {
        v = Math.Max(Min, Math.Min(Max, v));
        if (v != Value) { Value = v; Invalidate(); if (ValueChanged != null) ValueChanged(v); }
        if (commit && Committed != null) Committed(Value);
    }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left || !Enabled) return; Focus(); drag = true; SetFromX(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag) SetFromX(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (!drag) return; drag = false; Set(Value, true); }
    public bool Dragging { get { return drag; } }
    protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int big = Math.Max(Step, (Max - Min) / 10);
        if (e.KeyCode == Keys.Left) Set(Value - Step, true);
        else if (e.KeyCode == Keys.Right) Set(Value + Step, true);
        else if (e.KeyCode == Keys.PageDown) Set(Value - big, true);
        else if (e.KeyCode == Keys.PageUp) Set(Value + big, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(BackColor);
        var t = Track;
        using (var b = new SolidBrush(Theme.Line)) g.FillRectangle(b, t);
        int x = t.Left + (int)Math.Round((Value - Min) / (double)Math.Max(1, Max - Min) * t.Width);
        using (var b = new SolidBrush(Enabled ? Theme.Accent : Theme.Muted)) g.FillRectangle(b, t.Left, t.Top, x - t.Left, t.Height);
        int k = Theme.Px(14);
        using (var b = new SolidBrush(Focused || Hot || drag ? Theme.Bright : Theme.Fg)) g.FillRectangle(b, x - k / 2, Height / 2 - k / 2, k, k);
        using (var f = Theme.Font(13))
            Theme.Text(g, Format != null ? Format(Value) : Value + Suffix, f, new Rectangle(Width - LabelW, 0, LabelW, Height), Enabled ? Theme.Fg : Theme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
    }
}

class Chooser : Ctl
{
    public string[] Options = new string[0];
    int index;
    public event Action<int> Changed;
    public Chooser() { Size = new Size(Theme.Px(220), Theme.Px(26)); TabStop = true; Cursor = Cursors.Hand; }
    public int Index { get { return index; } set { index = Math.Max(0, Math.Min(Options.Length - 1, value)); Invalidate(); } }
    void Move(int d)
    {
        if (!Enabled || Options.Length == 0) return;
        index = (index + d + Options.Length) % Options.Length; Invalidate();
        if (Changed != null) Changed(index);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e); Focus();
        if (e.Button == MouseButtons.Left) Move(e.X < Width / 3 ? -1 : 1);
        else if (e.Button == MouseButtons.Right) Move(-1);
    }
    protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Left) Move(-1);
        else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) Move(1);
    }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(BackColor);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, r);
        using (var p = new Pen(Focused || Hot ? Theme.Sub : Theme.Line)) g.DrawRectangle(p, r);
        Color c = Enabled ? Theme.Fg : Theme.Muted;
        using (var f = Theme.Font(13))
        {
            Theme.Text(g, "\u2039", f, new Rectangle(Theme.Px(8), 0, Theme.Px(16), Height), Enabled ? Theme.Sub : Theme.Line, TextFormatFlags.VerticalCenter);
            Theme.Text(g, "\u203A", f, new Rectangle(Width - Theme.Px(20), 0, Theme.Px(16), Height), Enabled ? Theme.Sub : Theme.Line, TextFormatFlags.VerticalCenter);
            Theme.Text(g, Options.Length > 0 ? Options[index] : "", f, new Rectangle(Theme.Px(22), 0, Width - Theme.Px(44), Height), c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}

class Btn : Ctl
{
    public bool Primary;
    public event Action Pressed;
    public Btn(string text, bool primary)
    {
        Text = text; Primary = primary; TabStop = true; Cursor = Cursors.Hand;
        using (var f = Theme.Font(13)) Size = new Size(Theme.Measure(text, f).Width + Theme.Px(28), Theme.Px(30));
    }
    void Fire() { if (Enabled && Pressed != null) Pressed(); }
    protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Fire(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) Fire(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(BackColor);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        Color fill = Primary ? (Hot || Focused ? Theme.Bright : Theme.Accent) : (Hot || Focused ? Theme.Line : Theme.Panel);
        if (!Enabled) fill = Theme.Panel;
        using (var b = new SolidBrush(fill)) g.FillRectangle(b, r);
        if (!Primary) using (var p = new Pen(Theme.Line)) g.DrawRectangle(p, r);
        using (var f = Theme.Font(13))
            Theme.Text(g, Text, f, r, !Enabled ? Theme.Muted : Primary ? Theme.AccentText : Theme.Fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

// themed single-line text box
class Input : Panel
{
    public readonly TextBox Box;
    public Input(int width, bool password)
    {
        Size = new Size(width, Theme.Px(30));
        BackColor = Theme.Line;
        Padding = new Padding(1);
        Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Panel, ForeColor = Theme.Fg, Font = Theme.Font(13), UseSystemPasswordChar = password };
        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(Theme.Px(8), Theme.Px(7), Theme.Px(8), 0) };
        Box.Dock = DockStyle.Fill;
        inner.Controls.Add(Box);
        Controls.Add(inner);
    }
    public override string Text { get { return Box.Text; } set { Box.Text = value; } }
}

// owner-drawn list with keyboard + wheel scrolling
class ItemList : Ctl
{
    public int RowHeight = Theme.Px(34);
    public int Count;
    public Action<Graphics, int, Rectangle, bool> DrawItem;
    public event Action<int> Activated;            // double click / Enter
    public event Action<int> SelectionChanged;
    public event Action<int, MouseEventArgs> ItemClicked;
    public string Empty = "";
    int top, sel = -1, hot = -1;
    public ItemList() { TabStop = true; }
    public int Selected { get { return sel; } set { sel = Count == 0 ? -1 : Math.Max(-1, Math.Min(Count - 1, value)); Reveal(); Invalidate(); } }
    int Visible { get { return Math.Max(1, Height / RowHeight); } }
    void Reveal()
    {
        if (sel < 0) return;
        if (sel < top) top = sel;
        if (sel >= top + Visible) top = sel - Visible + 1;
        ClampTop();
    }
    void ClampTop() { top = Math.Max(0, Math.Min(top, Count - Visible)); }
    public void Reset(int count) { Count = count; if (sel >= count) sel = count - 1; ClampTop(); Invalidate(); }
    int HitRow(int y) { int i = top + y / RowHeight; return i >= 0 && i < Count ? i : -1; }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = HitRow(e.Y); if (h != hot) { hot = h; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { hot = -1; base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e); Focus();
        int i = HitRow(e.Y);
        if (i < 0) return;
        sel = i; Invalidate();
        if (SelectionChanged != null) SelectionChanged(i);
        if (ItemClicked != null) ItemClicked(i, e);
    }
    protected override void OnDoubleClick(EventArgs e) { base.OnDoubleClick(e); if (sel >= 0 && Activated != null) Activated(sel); }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); top -= Math.Sign(e.Delta) * 3; ClampTop(); Invalidate(); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || k == Keys.Enter || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int old = sel;
        if (e.KeyCode == Keys.Down) sel = Math.Min(Count - 1, sel + 1);
        else if (e.KeyCode == Keys.Up) sel = Math.Max(0, sel - 1);
        else if (e.KeyCode == Keys.PageDown) sel = Math.Min(Count - 1, sel + Visible);
        else if (e.KeyCode == Keys.PageUp) sel = Math.Max(0, sel - Visible);
        else if (e.KeyCode == Keys.Home) sel = 0;
        else if (e.KeyCode == Keys.End) sel = Count - 1;
        else if (e.KeyCode == Keys.Enter && sel >= 0 && Activated != null) { Activated(sel); return; }
        if (sel != old) { Reveal(); Invalidate(); if (SelectionChanged != null) SelectionChanged(sel); }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(BackColor);
        if (Count == 0)
        {
            using (var f = Theme.Font(13)) Theme.Text(g, Empty, f, new Rectangle(Theme.Px(12), 0, Width, RowHeight), Theme.Muted, TextFormatFlags.VerticalCenter);
            return;
        }
        for (int i = top; i < Count && (i - top) * RowHeight < Height; i++)
        {
            var r = new Rectangle(0, (i - top) * RowHeight, Width - Theme.Px(8), RowHeight);
            bool selected = i == sel;
            if (selected) using (var b = new SolidBrush(Theme.Line)) g.FillRectangle(b, r);
            else if (i == hot) using (var b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, r);
            if (selected) using (var b = new SolidBrush(Focused ? Theme.Accent : Theme.Sub)) g.FillRectangle(b, r.Left, r.Top, Theme.Px(3), r.Height);
            if (DrawItem != null) DrawItem(g, i, r, selected);
        }
        if (Count > Visible)
        {
            int th = Math.Max(Theme.Px(20), Height * Visible / Count);
            int ty = (Height - th) * top / Math.Max(1, Count - Visible);
            using (var b = new SolidBrush(Theme.Line)) g.FillRectangle(b, Width - Theme.Px(4), ty, Theme.Px(3), th);
        }
    }
}

// vertical stack of rows inside a wheel-scrollable area
class Stack : Panel
{
    readonly Panel inner;
    readonly List<Tuple<Control, int>> items = new List<Tuple<Control, int>>();
    int offset, y;
    public Stack()
    {
        DoubleBuffered = true; BackColor = Theme.Bg;
        inner = new Panel { BackColor = Theme.Bg, Location = Point.Empty };
        Controls.Add(inner);
    }
    public int ContentWidth { get { return Width - Theme.Px(14); } }
    protected override void OnResize(EventArgs e) { base.OnResize(e); inner.Width = ContentWidth; foreach (Control c in inner.Controls) if (Stretch(c)) c.Width = inner.Width; Clamp(); }
    static bool Stretch(Control c) { return c is Row || c is Heading || c is ItemList || (c is Note && c.Tag == null); }
    public void Clear() { foreach (Control c in inner.Controls.Cast<Control>().ToList()) c.Dispose(); inner.Controls.Clear(); items.Clear(); y = 0; offset = 0; inner.Top = 0; inner.Height = 0; }

    // lay the rows out again (after a row changed height or was shown / hidden)
    public void Restack()
    {
        y = 0;
        foreach (var it in items)
        {
            if (!it.Item1.Visible) continue;
            it.Item1.Top = y;
            y += it.Item1.Height + it.Item2;
        }
        inner.Height = y;
        Clamp();
        if (ContentChanged != null) ContentChanged();
    }
    public event System.Action ContentChanged;
    public int ContentHeight { get { return inner.Height; } }
    public T Add<T>(T c, int gapAfter) where T : Control
    {
        c.Location = new Point(0, y);
        if (Stretch(c)) c.Width = ContentWidth;
        inner.Controls.Add(c);
        items.Add(Tuple.Create((Control)c, gapAfter));
        y += c.Height + gapAfter;
        inner.Height = y;
        return c;
    }
    public void Space(int px) { Add(new Panel { Height = Theme.Px(px), Width = 1, BackColor = Theme.Bg }, 0); }
    void Clamp()
    {
        int max = Math.Max(0, inner.Height - Height);
        offset = Math.Max(0, Math.Min(offset, max));
        inner.Top = -offset;
        Invalidate();
    }
    public void ScrollBy(int delta) { offset -= delta; Clamp(); }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); ScrollBy(e.Delta / 120 * Theme.Px(60)); }
    public void Reveal(Control c)
    {
        int top = c.Top + offset - inner.Top - offset;   // c.Top is relative to inner
        if (c.Top < offset) offset = c.Top; else if (c.Bottom > offset + Height) offset = c.Bottom - Height;
        Clamp();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (inner.Height <= Height) return;
        int th = Math.Max(Theme.Px(24), Height * Height / inner.Height);
        int ty = (Height - th) * offset / Math.Max(1, inner.Height - Height);
        using (var b = new SolidBrush(Theme.Line)) e.Graphics.FillRectangle(b, Width - Theme.Px(4), ty, Theme.Px(3), th);
    }
}

class Heading : Ctl
{
    public string Hint;
    public Heading(string text, string hint) { Text = text; Hint = hint; Height = Theme.Px(hint == null ? 34 : 50); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(BackColor);
        using (var f = Theme.Bold(13)) Theme.Text(g, Text.ToUpperInvariant(), f, new Rectangle(0, Theme.Px(10), Width, Theme.Px(20)), Theme.Accent, TextFormatFlags.Left);
        if (Hint != null) using (var f = Theme.Font(12)) Theme.Text(g, Hint, f, new Rectangle(0, Theme.Px(30), Width, Theme.Px(18)), Theme.Muted, TextFormatFlags.Left);
    }
}

// label (+ hint) on the left, controls on the right
class Row : Ctl
{
    public string Hint;
    readonly List<Control> right = new List<Control>();
    public Row(string label, string hint, params Control[] controls)
    {
        Text = label; Hint = hint;
        Height = Theme.Px(hint == null ? 42 : 52);
        foreach (var c in controls) { right.Add(c); Controls.Add(c); }
        Layout();
    }
    void Layout()
    {
        int x = Width - Theme.Px(4);
        for (int i = right.Count - 1; i >= 0; i--)
        {
            var c = right[i];
            x -= c.Width;
            c.Location = new Point(x, (Height - c.Height) / 2);
            x -= Theme.Px(8);
        }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Layout(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(BackColor);
        int textW = Math.Max(10, (right.Count > 0 ? right[0].Left : Width) - Theme.Px(12));
        using (var f = Theme.Font(14))
            Theme.Text(g, Text, f, new Rectangle(0, Hint == null ? 0 : Theme.Px(7), textW, Hint == null ? Height : Theme.Px(22)), Enabled ? Theme.Fg : Theme.Muted, Hint == null ? TextFormatFlags.VerticalCenter : TextFormatFlags.Left);
        if (Hint != null) using (var f = Theme.Font(12)) Theme.Text(g, Hint, f, new Rectangle(0, Theme.Px(29), textW, Theme.Px(18)), Theme.Muted, TextFormatFlags.Left);
        using (var p = new Pen(Theme.Panel)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
    }
}

// a line of plain text (status messages, notes)
class Note : Ctl
{
    public Color Colour = Theme.Sub;
    public Note(string text, int lines) { Text = text; Height = Theme.Px(20 * lines + 4); }
    public void Set(string text, Color c) { Text = text; Colour = c; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(BackColor);
        using (var f = Theme.Font(13))
            TextRenderer.DrawText(g, Text, f, new Rectangle(0, 0, Width, Height), Colour, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
    }
}

// buttons in a line
class ButtonBar : Panel
{
    public ButtonBar(params Btn[] buttons)
    {
        BackColor = Theme.Bg; Height = Theme.Px(36);
        foreach (var b in buttons) Controls.Add(b);
        Relayout();
    }
    public void Relayout()
    {
        int x = 0;
        foreach (Control b in Controls) { if (!b.Visible && b.IsHandleCreated) continue; b.Location = new Point(x, Theme.Px(3)); x += b.Width + Theme.Px(8); }
        Width = Math.Max(10, x);
    }
}

// ====================================================================== pages
abstract class Page : Panel
{
    public string Title, Subtitle, Key;
    protected readonly Stack Body;
    public Stack Content { get { return Body; } }
    protected Page(string key, string title, string subtitle)
    {
        Key = key; Title = title; Subtitle = subtitle;
        BackColor = Theme.Bg; Dock = DockStyle.Fill;
        Body = new Stack { Dock = DockStyle.Fill };
        Controls.Add(Body);
    }
    public bool Built;
    public void EnsureBuilt() { if (Built) return; Built = true; Build(); }
    protected abstract void Build();
    public virtual void Shown() { }
    public virtual void Hidden() { }
    public static Action<string, bool> Status = delegate { };
    protected static void Say(string text) { Status(text, false); }
    protected static void Fail(string text) { Status(text, true); }
}

// ---------------------------------------------------------------------- bar
class BarPage : Page
{
    class Widget { public string Kind, Label, Hint, Pos; public bool On; public Dictionary<string, object> Settings; }
    static readonly string[] Positions = { "left", "center", "right" };
    static readonly string[] PosNames = { "Left", "Center", "Right" };

    List<Widget> widgets = new List<Widget>();
    Dictionary<string, object> helper;
    string trayConfig;
    System.Windows.Forms.Timer saveTimer;
    Slider height, font, spacing;
    int[] startLook = new int[3];

    public BarPage() : base("bar", "Bar", "What the bar shows, where, and how it looks. Changes appear on the bar right away.") { }

    static Dictionary<string, object> Defaults(string kind)
    {
        var d = new Dictionary<string, object>();
        switch (kind)
        {
            case "Komorebi":
                d["workspaces"] = new Dictionary<string, object> { { "enable", true }, { "hide_empty_workspaces", true } };
                d["layout"] = new Dictionary<string, object> { { "enable", true } };
                return d;
            case "Time": d["enable"] = true; d["format"] = new Dictionary<string, object> { { "Custom", "%H:%M" } }; d["label_prefix"] = "None"; return d;
            case "Date": d["enable"] = true; d["format"] = new Dictionary<string, object> { { "Custom", "%d.%m.%Y" } }; d["label_prefix"] = "None"; return d;
            case "Network": d["enable"] = true; d["show_activity"] = false; d["show_total_activity"] = false; d["label_prefix"] = "Icon"; return d;
            case "Media": case "Systray": d["enable"] = true; return d;
            default: d["enable"] = true; d["label_prefix"] = "Icon"; return d;
        }
    }

    static readonly string[][] Catalog =
    {
        new[] { "Time", "Clock", "center" },
        new[] { "Date", "Date", "center" },
        new[] { "Media", "Now playing", "center" },
        new[] { "Komorebi", "komorebi workspaces + layout", "left" },
        new[] { "Systray", "System tray", "right" },
        new[] { "Network", "Network usage (download / upload speed)", "right" },
        new[] { "Memory", "Memory usage", "right" },
        new[] { "Cpu", "CPU usage (komorebi-bar icon)", "right" },
        new[] { "Storage", "Disk usage", "right" },
        new[] { "Battery", "Battery", "right" },
        new[] { "Keyboard", "Keyboard layout", "right" },
        new[] { "Update", "komorebi update available", "right" },
        // drawn by OmarchyHelper over a placeholder (BarSlots), so they can go anywhere among the others
        new[] { "Omarchy:cpu", "CPU gauge (Winomarchy)", "right" },
        new[] { "Omarchy:network", "Network icon (Winomarchy)", "right" },
        new[] { "Omarchy:sound", "Sound (Winomarchy)", "right" },
    };

    static bool IsOurs(string kind) { return kind.StartsWith("Omarchy:"); }
    static string OurId(string kind) { return kind.Substring("Omarchy:".Length); }

    void Load()
    {
        widgets.Clear();
        var configs = HelperSettings.BarConfigs();
        trayConfig = configs.FirstOrDefault(c => File.ReadAllText(c).Contains("\"Systray\"")) ?? configs.FirstOrDefault();
        var bar = trayConfig == null ? new Dictionary<string, object>() : Json.ReadFile(trayConfig);
        foreach (var pos in Positions)
            foreach (var w in Json.List(Json.Get(bar, pos + "_widgets")))
            {
                var d = Json.Obj(w);
                if (d == null || d.Count != 1) continue;
                string kind = d.Keys.First();
                var settings = Json.Obj(d[kind]) ?? new Dictionary<string, object>();
                string ours = BarSlots.IdOf(w);
                if (ours != null) kind = "Omarchy:" + ours;
                else if (BarSlots.LooksLikePlaceholder(w)) continue;      // broken placeholder: OmarchyHelper removes it
                if (widgets.Any(x => x.Kind == kind)) continue;
                bool on = kind == "Komorebi" || Json.Bool(Json.Get(settings, "enable"), true);
                widgets.Add(new Widget { Kind = kind, Pos = pos, On = on, Settings = settings });
            }
        helper = HelperSettings.Load();
        foreach (var c in Catalog)
            if (!widgets.Any(x => x.Kind == c[0]))
                widgets.Add(new Widget { Kind = c[0], Pos = c[2], Settings = Defaults(c[0]),
                    On = IsOurs(c[0]) && HelperSettings.Flag(helper, BarSlots.Key(OurId(c[0])), true) });
        foreach (var w in widgets)
        {
            var c = Catalog.FirstOrDefault(x => x[0] == w.Kind);
            w.Label = c != null ? c[1] : w.Kind;
        }
        // keep the bar's order: left, center, right
        widgets = widgets.OrderBy(w => Array.IndexOf(Positions, w.Pos)).ThenBy(w => widgets.IndexOf(w)).ToList();
    }

    bool OurCpuOn { get { return widgets.Any(x => x.Kind == "Omarchy:cpu" && x.On); } }

    protected override void Build()
    {
        Load();
        saveTimer = new System.Windows.Forms.Timer { Interval = 300 };
        saveTimer.Tick += delegate { saveTimer.Stop(); Save(); };
        Render();
    }

    void Render()
    {
        Body.SuspendLayout();
        Body.Clear();
        Body.Add(new Heading("Omarchy widgets", "Drawn by OmarchyHelper on top of the bar"), 0);
        AddHelperToggle("Launcher", "App grid at the far left; click to open Flow Launcher", "bar_launcher");
        AddHelperToggle("Workspaces", "1-5 always, 6-10 when used; click to switch", "bar_workspaces");

        Body.Add(new Heading("Bar widgets", "Order with the arrows; position cycles Left / Center / Right"), 0);
        for (int i = 0; i < widgets.Count; i++) AddWidgetRow(widgets[i]);

        Body.Add(new Heading("Look", null), 0);
        var bar = trayConfig == null ? new Dictionary<string, object>() : Json.ReadFile(trayConfig);
        height = new Slider { Min = 20, Max = 48, Value = Json.Int(Json.Get(bar, "height"), 30), Suffix = " px" };
        font = new Slider { Min = 18, Max = 40, Value = (int)Math.Round(Json.Num(Json.Get(bar, "font_size"), 12.5) * 2) };
        font.Format = v => (v / 2.0).ToString(System.Globalization.CultureInfo.InvariantCulture) + " px";
        spacing = new Slider { Min = 4, Max = 32, Value = Json.Int(Json.Get(bar, "widget_spacing"), 14), Suffix = " px" };
        startLook = new[] { height.Value, font.Value, spacing.Value };
        foreach (var s in new[] { height, font, spacing }) s.Committed += delegate { Queue(); };
        Body.Add(new Row("Bar height", "Windows keep this much room at the top", height), 0);
        Body.Add(new Row("Font size", null, font), 0);
        Body.Add(new Row("Space between widgets", null, spacing), 0);
        Body.Space(20);
        Body.ResumeLayout();
    }

    void AddHelperToggle(string label, string hint, string key)
    {
        var t = new Toggle { Checked = HelperSettings.Flag(helper, key, true) };
        t.Changed += on =>
        {
            helper = HelperSettings.Load();
            helper[key] = on;
            try { HelperSettings.Save(helper); Say(label + (on ? " shown" : " hidden")); } catch (Exception e) { Fail(e.Message); }
        };
        Body.Add(new Row(label, hint, t), 0);
    }

    void AddWidgetRow(Widget w)
    {
        var t = new Toggle { Checked = w.On };
        var pos = new Chooser { Options = PosNames, Width = Theme.Px(110) };
        pos.Index = Array.IndexOf(Positions, w.Pos);
        var up = new Btn("\u2191", false) { Width = Theme.Px(30) };
        var down = new Btn("\u2193", false) { Width = Theme.Px(30) };
        t.Changed += on =>
        {
            w.On = on;
            // komorebi-bar's Network widget only shows an icon unless activity is switched on
            if (on && w.Kind == "Network") { w.Settings["show_activity"] = true; w.Settings["show_total_activity"] = false; }
            // komorebi-bar's CPU widget and the Winomarchy CPU gauge replace each other
            string other = w.Kind == "Cpu" ? "Omarchy:cpu" : w.Kind == "Omarchy:cpu" ? "Cpu" : null;
            var o = other == null ? null : widgets.FirstOrDefault(x => x.Kind == other);
            if (on && o != null && o.On) { o.On = false; Render(); }
            Queue();
        };
        pos.Changed += i =>
        {
            w.Pos = Positions[i];
            widgets.Remove(w);
            int last = widgets.FindLastIndex(x => Array.IndexOf(Positions, x.Pos) <= i);
            widgets.Insert(last + 1, w);
            Queue(); Render();
        };
        up.Pressed += delegate { MoveWidget(w, -1); };
        down.Pressed += delegate { MoveWidget(w, 1); };
        string where = w.Kind == "Systray" ? "Main display only; pick its icons on the Tray page"
                     : w.Kind == "Cpu" ? "komorebi-bar's icon; turning it on turns the Winomarchy CPU gauge off"
                     : w.Kind == "Omarchy:cpu" ? "Needle gauge; click for Task Manager"
                     : w.Kind == "Omarchy:network" ? "Wi-Fi / Ethernet icon; click for the network panel"
                     : w.Kind == "Omarchy:sound" ? "Volume; click for the sound panel, scroll to change, right-click to mute" : null;
        Body.Add(new Row(w.Label, where, pos, up, down, t), 0);
    }

    void MoveWidget(Widget w, int d)
    {
        // move within its position group; past the edge it moves to the next group
        int i = widgets.IndexOf(w), j = i + d;
        if (j < 0 || j >= widgets.Count) return;
        if (widgets[j].Pos != w.Pos) w.Pos = widgets[j].Pos;
        else { widgets[i] = widgets[j]; widgets[j] = w; }
        Queue(); Render();
    }

    void Queue() { saveTimer.Stop(); saveTimer.Start(); }

    // the Tray page edits the Systray settings directly: keep what is in the file
    static Dictionary<string, object> CurrentSystray(Dictionary<string, object> bar)
    {
        foreach (var side in Positions)
            foreach (var w in Json.List(Json.Get(bar, side + "_widgets")))
            {
                var s = Json.Obj(Json.Get(w, "Systray"));
                if (s != null) return s;
            }
        return null;
    }

    void Save()
    {
        try
        {
            foreach (var cfg in HelperSettings.BarConfigs())
            {
                var bar = Json.ReadFile(cfg);
                bool tray = string.Equals(cfg, trayConfig, StringComparison.OrdinalIgnoreCase);
                foreach (var pos in Positions)
                {
                    var list = new List<object>();
                    foreach (var w in widgets.Where(x => x.Pos == pos))
                    {
                        if (w.Kind == "Systray" && !tray) continue;
                        if (w.Kind == "Komorebi" && !w.On) continue;       // no "enable" switch for this one
                        if (IsOurs(w.Kind)) { list.Add(BarSlots.Entry(OurId(w.Kind), font.Value / 2.0, w.On)); continue; }
                        var s = new Dictionary<string, object>(w.Settings);
                        if (w.Kind != "Komorebi") s["enable"] = w.On;
                        if (w.Kind == "Cpu" && OurCpuOn) s["enable"] = false;
                        if (w.Kind == "Systray") { var cur = CurrentSystray(bar); if (cur != null) foreach (var kv in cur) if (kv.Key != "enable") s[kv.Key] = kv.Value; }
                        list.Add(new Dictionary<string, object> { { w.Kind, s } });
                    }
                    bar[pos + "_widgets"] = list;
                }
                if (height.Value != startLook[0])
                {
                    bar["height"] = height.Value;
                    var mon = Json.Obj(Json.Get(bar, "monitor"));
                    var off = mon == null ? null : Json.Obj(Json.Get(mon, "work_area_offset"));
                    if (off != null) off["top"] = height.Value;
                }
                if (font.Value != startLook[1]) bar["font_size"] = font.Value / 2.0;
                if (spacing.Value != startLook[2]) bar["widget_spacing"] = spacing.Value;
                Json.WriteFile(cfg, bar);
            }
            // OmarchyHelper keeps its own switches for these in step (it adds placeholders that are missing)
            var h = HelperSettings.Load();
            bool hChanged = false;
            foreach (var w in widgets.Where(x => IsOurs(x.Kind)))
            {
                string key = BarSlots.Key(OurId(w.Kind));
                if (HelperSettings.Flag(h, key, true) != w.On) { h[key] = w.On; hChanged = true; }
            }
            if (hChanged) HelperSettings.Save(h);
            Say("Bar updated");
        }
        catch (Exception e) { Fail("Could not save the bar: " + e.Message); }
    }
}

// ---------------------------------------------------------------------- tray
// Which icons komorebi-bar's system tray shows. Windows lists every app that ever put an icon in the tray under
// HKCU\Control Panel\NotifyIconSettings; komorebi-bar hides icons whose exe is in the Systray "hidden_icons" list.
class TrayPage : Page
{
    public TrayPage() : base("tray", "Tray", "Which icons the system tray on the bar shows (on the Windows main display).") { }

    class App { public string Exe, Name; public bool Running; }

    static readonly Dictionary<string, Environment.SpecialFolder> KnownFolders = new Dictionary<string, Environment.SpecialFolder>(StringComparer.OrdinalIgnoreCase)
    {
        { "{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.SpecialFolder.ProgramFiles },
        { "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.SpecialFolder.ProgramFilesX86 },
        { "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", Environment.SpecialFolder.System },
        { "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", Environment.SpecialFolder.SystemX86 },
        { "{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.SpecialFolder.Windows },
    };

    protected override void Build()
    {
        Body.SuspendLayout();
        Body.Clear();
        var cfgs = TrayConfigs();
        if (cfgs.Count == 0)
        {
            Body.Add(new Note("The system tray widget is turned off. Turn it on on the Bar page.", 1), 0);
            Body.ResumeLayout();
            return;
        }
        var hiddenGuids = new HashSet<string>(Json.List(Json.Get(Systray(Json.ReadFile(cfgs[0])), "hidden_icons")).Select(RuleGuid).Where(g => g != null));
        Body.Add(new Heading("Windows icons", "Windows' own icons, one by one (off: behind the \u203A arrow)"), 0);
        foreach (var w in WindowsIcons)
        {
            string label = w[0], guid = w[1];
            var t = new Toggle { Checked = !hiddenGuids.Contains(guid) };
            t.Changed += on => SetGuidHidden(guid, label, !on);
            Body.Add(new Row(label, null, t), 0);
        }

        var hidden = Hidden(cfgs[0]);
        Body.Add(new Heading("Apps", "Off moves all icons of the app behind the \u203A arrow in the tray. Apps that are not running are listed too"), 0);
        foreach (var a in Apps(hidden))
        {
            var t = new Toggle { Checked = !hidden.Contains(a.Exe) };
            string exe = a.Exe, name = a.Name;
            t.Changed += on => SetHidden(exe, name, !on);
            Body.Add(new Row(a.Name, a.Exe + (a.Running ? "" : "   (not running)"), t), 0);
        }
        Body.Space(20);
        Body.ResumeLayout();
    }

    // Windows' own tray icons all belong to explorer.exe, so hiding by exe would take all of them; komorebi-bar can
    // match one icon by its GUID instead. Sound and Bluetooth as seen on Windows 11 24H2+, network and battery are
    // the GUIDs Windows registers next to the sound one.
    static readonly string[][] WindowsIcons =
    {
        new[] { "Sound", "7820ae73-23e3-4229-82c1-e41cb67d5b9c" },
        new[] { "Network", "7820ae74-23e3-4229-82c1-e41cb67d5b9c" },
        new[] { "Battery", "7820ae75-23e3-4229-82c1-e41cb67d5b9c" },
        new[] { "Bluetooth", "6da68f06-00f1-4e6e-8158-7f1ffd4f9db9" },
    };

    // { "guid": { "value": "(?i)<guid>", "matching_strategy": "Regex" } }: any case, with or without braces
    static string RuleGuid(object rule)
    {
        var g = Json.Get(rule, "guid");
        string v = g as string ?? Json.Get(g, "value") as string;
        return v == null ? null : Regex.Replace(v, @"[^0-9A-Fa-f-]", "").ToLowerInvariant().Trim('-');
    }

    static List<string> TrayConfigs()
    {
        return HelperSettings.BarConfigs().Where(c => { try { return File.ReadAllText(c).Contains("\"Systray\""); } catch { return false; } }).ToList();
    }

    static Dictionary<string, object> Systray(Dictionary<string, object> bar)
    {
        foreach (var side in new[] { "left_widgets", "center_widgets", "right_widgets" })
            foreach (var w in Json.List(Json.Get(bar, side)))
            {
                var s = Json.Obj(Json.Get(w, "Systray"));
                if (s != null) return s;
            }
        return null;
    }

    static HashSet<string> Hidden(string cfg)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var s = Systray(Json.ReadFile(cfg));
        if (s != null) foreach (var rule in Json.List(Json.Get(s, "hidden_icons"))) { var e = rule as string; if (e != null) set.Add(e); }
        return set;
    }

    static List<App> Apps(HashSet<string> hidden)
    {
        var apps = new Dictionary<string, App>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using (var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
                if (root != null)
                    foreach (var id in root.GetSubKeyNames())
                        using (var k = root.OpenSubKey(id))
                        {
                            var path = k == null ? null : k.GetValue("ExecutablePath") as string;
                            if (string.IsNullOrEmpty(path)) continue;
                            var m = Regex.Match(path, @"^(\{[0-9A-Fa-f-]+\})(.*)$");
                            Environment.SpecialFolder f;
                            if (m.Success && KnownFolders.TryGetValue(m.Groups[1].Value, out f))
                                path = Environment.GetFolderPath(f) + m.Groups[2].Value;
                            string exe = Path.GetFileName(path);
                            if (string.IsNullOrEmpty(exe) || apps.ContainsKey(exe)) continue;
                            apps[exe] = new App { Exe = exe, Name = FriendlyName(exe, path) };
                        }
        }
        catch { }
        foreach (var h in hidden) if (!apps.ContainsKey(h)) apps[h] = new App { Exe = h, Name = Path.GetFileNameWithoutExtension(h) };
        foreach (var a in apps.Values) a.Running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(a.Exe)).Length > 0;
        return apps.Values.OrderByDescending(a => a.Running).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string FriendlyName(string exe, string path)
    {
        if (exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return "Windows (sound, network, Bluetooth, ...)";
        try
        {
            if (File.Exists(path))
            {
                var d = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(d)) return d.Trim();
            }
        }
        catch { }
        return Path.GetFileNameWithoutExtension(exe);
    }


    void SetGuidHidden(string guid, string name, bool hide)
    {
        try
        {
            foreach (var cfg in TrayConfigs())
            {
                var bar = Json.ReadFile(cfg);
                var s = Systray(bar);
                if (s == null) continue;
                var list = Json.List(Json.Get(s, "hidden_icons")).Where(r => RuleGuid(r) != guid).ToList();
                if (hide) list.Add(new Dictionary<string, object> { { "guid", new Dictionary<string, object> { { "value", "(?i)" + guid }, { "matching_strategy", "Regex" } } } });
                if (list.Count > 0) s["hidden_icons"] = list; else s.Remove("hidden_icons");
                Json.WriteFile(cfg, bar);
            }
            Say(name + (hide ? " hidden" : " shown"));
        }
        catch (Exception e) { Fail(e.Message); }
    }
    void SetHidden(string exe, string name, bool hide)
    {
        try
        {
            foreach (var cfg in TrayConfigs())
            {
                var bar = Json.ReadFile(cfg);
                var s = Systray(bar);
                if (s == null) continue;
                var list = Json.List(Json.Get(s, "hidden_icons")).Where(r => !(r is string && string.Equals((string)r, exe, StringComparison.OrdinalIgnoreCase))).ToList();
                if (hide) list.Add(exe);
                if (list.Count > 0) s["hidden_icons"] = list; else s.Remove("hidden_icons");
                Json.WriteFile(cfg, bar);
            }
            Say(name + (hide ? " hidden" : " shown"));
        }
        catch (Exception e) { Fail(e.Message); }
    }
}

// Windows' built-in focus follows mouse (Ease of Access: "Activate a window by hovering over it with the mouse")
static class NativeTracking
{
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint ui, ref int pv, uint winIni);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint ui, IntPtr pv, uint winIni);
    const uint GET = 0x1000, SET = 0x1001, SET_ZORDER = 0x100D, SET_TIMEOUT = 0x2003, SAVE = 0x1 | 0x2;
    public static bool Get() { int v = 0; SystemParametersInfo(GET, 0, ref v, 0); return v != 0; }
    public static void Set(bool on, int delayMs)
    {
        SystemParametersInfo(SET, 0, new IntPtr(on ? 1 : 0), SAVE);
        if (!on) return;
        SystemParametersInfo(SET_ZORDER, 0, IntPtr.Zero, SAVE);              // focus only, never bring to front
        SystemParametersInfo(SET_TIMEOUT, 0, new IntPtr(delayMs), SAVE);
    }
}

// ---------------------------------------------------------------------- windows
class WindowsPage : Page
{
    Dictionary<string, object> cfg;
    public WindowsPage() : base("windows", "Windows", "Gaps, borders and how focus follows the mouse.") { }

    protected override void Build()
    {
        cfg = Json.ReadFile(Sys.KomorebiJson);
        Body.Add(new Heading("Gaps", null), 0);
        var inner = new Slider { Min = 0, Max = 40, Value = Json.Int(Json.Get(cfg, "default_container_padding"), 10), Suffix = " px" };
        var outer = new Slider { Min = 0, Max = 60, Value = Json.Int(Json.Get(cfg, "default_workspace_padding"), 10), Suffix = " px" };
        inner.Committed += v => SetPadding("default_container_padding", "container-padding", v);
        outer.Committed += v => SetPadding("default_workspace_padding", "workspace-padding", v);
        Body.Add(new Row("Between windows", "Space between tiled windows", inner), 0);
        Body.Add(new Row("Screen edges", "Space between windows and the edge of the screen", outer), 0);

        Body.Add(new Heading("Borders", null), 0);
        var border = new Toggle { Checked = Json.Bool(Json.Get(cfg, "border"), true) };
        var width = new Slider { Min = 1, Max = 12, Value = Json.Int(Json.Get(cfg, "border_width"), 2), Suffix = " px" };
        border.Changed += on => { Set("border", on); Sys.KAsync("border " + (on ? "enable" : "disable")); Say("Borders " + (on ? "on" : "off")); };
        width.Committed += v => { Set("border_width", v); Sys.KAsync("border-width " + v); Say("Border width " + v + " px"); };
        Body.Add(new Row("Window border", "Colour comes from the theme", border), 0);
        Body.Add(new Row("Border width", null, width), 0);

        Body.Add(new Heading("Mouse and focus", null), 0);
        var mff = new Toggle { Checked = Json.Bool(Json.Get(cfg, "mouse_follows_focus"), false) };
        mff.Changed += on => { Set("mouse_follows_focus", on); Sys.KAsync("mouse-follows-focus " + (on ? "enable" : "disable")); Say("Mouse follows focus " + (on ? "on" : "off")); };
        Body.Add(new Row("Mouse follows focus", "Move the cursor to windows focused with the keyboard", mff), 0);
        var ffm = new Chooser { Options = new[] { "Off", "Windows", "masir" }, Width = Theme.Px(150) };
        var ffmMode = Json.Get(HelperSettings.Load(), "focus_follows_mouse") as string;   // default: Windows' own
        ffm.Index = ffmMode == "off" ? 0 : ffmMode == "masir" || (ffmMode == null && Process.GetProcessesByName("masir").Length > 0) ? 2 : 1;
        ffm.Changed += i => SetFocusFollowsMouse(i);
        Body.Add(new Row("Focus follows mouse", "Windows: built in, also for floating windows. masir: komorebi's, tiled windows only", ffm), 0);

        var helper = HelperSettings.Load();
        var jump = new Toggle { Checked = HelperSettings.Flag(helper, "focus_new_windows", true) };
        jump.Changed += on => { SetHelper("focus_new_windows", on); Say("Jump to new windows " + (on ? "on" : "off")); };
        Body.Add(new Row("Jump to new windows", "A newly opened window gets the focus and the cursor moves onto it", jump), 0);
        var hide =new Toggle { Checked = HelperSettings.Flag(helper, "hide_cursor", false) };
        var after = new Slider { Min = 1, Max = 30, Value = Math.Max(1, Math.Min(30, Json.Int(Json.Get(helper, "hide_cursor_seconds"), 3))), Suffix = " s" };
        hide.Changed += on => { SetHelper("hide_cursor", on); Say("Hide idle cursor " + (on ? "on" : "off")); };
        after.Committed += v => { SetHelper("hide_cursor_seconds", v); Say("Cursor hides after " + v + " s"); };
        Body.Add(new Row("Hide the cursor when idle", "The pointer disappears while the mouse is not moved and comes back on the next move", hide), 0);
        Body.Add(new Row("Hide after", null, after), 0);

        Body.Add(new Heading("Animations", null), 0);
        var anim = Json.Obj(Json.Get(cfg, "animation"));
        var an = new Toggle { Checked = anim != null && Json.Bool(Json.Get(anim, "enabled"), false) };
        an.Changed += on =>
        {
            cfg = Json.ReadFile(Sys.KomorebiJson);
            var a = Json.Obj(Json.Get(cfg, "animation")) ?? new Dictionary<string, object>();
            a["enabled"] = on; cfg["animation"] = a;
            Save(); Sys.KAsync("animation " + (on ? "enable" : "disable")); Say("Animations " + (on ? "on" : "off"));
        };
        Body.Add(new Row("Window movement animations", "komorebi animates windows into place (off avoids flicker)", an), 0);
    }

    void Set(string key, object value) { cfg = Json.ReadFile(Sys.KomorebiJson); cfg[key] = value; Save(); }
    void Save() { try { Json.WriteFile(Sys.KomorebiJson, cfg); } catch (Exception e) { Fail("Could not save komorebi.json: " + e.Message); } }

    void SetPadding(string key, string command, int v)
    {
        Set(key, v);       // komorebi reloads komorebi.json by itself and applies the new default to every workspace
        Say((command == "container-padding" ? "Gap between windows " : "Gap at screen edges ") + v + " px");
    }

    static void SetHelper(string key, object value)
    {
        try { var s = HelperSettings.Load(); s[key] = value; HelperSettings.Save(s); } catch (Exception e) { Fail(e.Message); }
    }

    void SetFocusFollowsMouse(int mode)
    {
        try
        {
            bool on = mode == 2;
            SetHelper("focus_follows_mouse", new[] { "off", "windows", "masir" }[mode]);   // OmarchyHelper keeps "windows" switched on
            // Windows' own "activate a window by hovering over it" (no raise, short delay so crossing gaps does nothing)
            NativeTracking.Set(mode == 1, 150);
            if (on && Process.GetProcessesByName("masir").Length == 0)
            {
                string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"masir\bin\masir.exe");
                Process.Start(new ProcessStartInfo(File.Exists(exe) ? exe : "masir.exe") { UseShellExecute = false, CreateNoWindow = true });
            }
            if (!on) foreach (var p in Process.GetProcessesByName("masir")) { p.Kill(); p.Dispose(); }
            // keep it that way after sign-in: the komorebi startup shortcut starts masir with --masir
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "komorebi.lnk");
            if (File.Exists(lnk))
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic sc = shell.CreateShortcut(lnk);
                string a = ((string)sc.Arguments).Replace(" --masir", "").Replace("--masir", "").Trim();
                sc.Arguments = on ? a + " --masir" : a;
                sc.Save();
            }
            Say("Focus follows mouse: " + new[] { "off", "Windows", "masir" }[mode]);
        }
        catch (Exception e) { Fail(e.Message); }
    }
}

// ---------------------------------------------------------------------- workspaces
class WorkspacesPage : Page
{
    static readonly string[] Layouts = { "BSP", "Columns", "Rows", "VerticalStack", "HorizontalStack", "UltrawideVerticalStack", "Grid", "RightMainVerticalStack", "Scrolling" };
    static readonly string[] LayoutNames = { "BSP (spiral)", "Columns", "Rows", "Vertical stack", "Horizontal stack", "Ultrawide stack", "Grid", "Right main stack", "Scrolling" };
    static readonly string[] Kebab = { "bsp", "columns", "rows", "vertical-stack", "horizontal-stack", "ultrawide-vertical-stack", "grid", "right-main-vertical-stack", "scrolling" };
    List<Sys.Monitor> monitors;
    int monitor;

    public WorkspacesPage() : base("workspaces", "Workspaces", "Tiling layout per workspace. Turn tiling off to keep a workspace floating; it is remembered.") { }

    protected override void Build()
    {
        monitors = Sys.Monitors();
        monitor = Math.Max(0, monitors.FindIndex(m => m.Primary));
        Render();
    }

    void Render()
    {
        Body.SuspendLayout();
        Body.Clear();
        if (monitors.Count == 0) { Body.Add(new Note("komorebi is not running.", 1), 0); Body.ResumeLayout(); return; }
        var pick = new Chooser { Width = Theme.Px(320), Options = monitors.Select(m => "Monitor " + (m.Index + 1) + "  " + m.Rect.Width + "x" + m.Rect.Height + (m.Primary ? "  (main)" : "")).ToArray() };
        pick.Index = monitor;
        pick.Changed += i => { monitor = i; Render(); };
        Body.Add(new Row("Monitor", "komorebi numbers monitors in detection order", pick), 0);
        Body.Space(6);

        var cfg = Json.ReadFile(Sys.KomorebiJson);
        var wsCfg = WorkspaceConfigs(cfg, monitor, false);
        int count = Math.Max(monitors[monitor].Workspaces, wsCfg.Count);
        for (int w = 0; w < count; w++)
        {
            var ws = w < wsCfg.Count ? Json.Obj(wsCfg[w]) : null;
            string layout = ws != null ? (Json.Get(ws, "layout") as string) ?? "BSP" : "BSP";
            bool tile = ws == null || Json.Bool(Json.Get(ws, "tile"), true);
            var lc = new Chooser { Options = LayoutNames, Width = Theme.Px(220) };
            lc.Index = Math.Max(0, Array.IndexOf(Layouts, layout));
            lc.Enabled = tile;
            var tt = new Toggle { Checked = tile };
            int wi = w;
            lc.Changed += i => SetLayout(wi, i);
            tt.Changed += on => { lc.Enabled = on; SetTiling(wi, on); };
            Body.Add(new Row("Workspace " + (w + 1), null, lc, tt), 0);
        }
        Body.Add(new Note("Right: tiling on / off. With tiling off, windows on that workspace float where you put them.", 2), 0);
        Body.ResumeLayout();
    }

    // monitors[m].workspaces in komorebi.json (created when needed)
    static List<object> WorkspaceConfigs(Dictionary<string, object> cfg, int m, bool create)
    {
        var mons = Json.List(Json.Get(cfg, "monitors"));
        while (create && mons.Count <= m) mons.Add(new Dictionary<string, object> { { "workspaces", new List<object>() } });
        cfg["monitors"] = mons;
        if (m >= mons.Count) return new List<object>();
        var mon = Json.Obj(mons[m]);
        var list = Json.List(Json.Get(mon, "workspaces"));
        mon["workspaces"] = list;
        return list;
    }

    Dictionary<string, object> Workspace(Dictionary<string, object> cfg, int w)
    {
        var list = WorkspaceConfigs(cfg, monitor, true);
        while (list.Count <= w) list.Add(new Dictionary<string, object> { { "name", (list.Count + 1).ToString() }, { "layout", "BSP" } });
        return Json.Obj(list[w]);
    }

    void SetLayout(int w, int i)
    {
        try
        {
            var cfg = Json.ReadFile(Sys.KomorebiJson);
            Workspace(cfg, w)["layout"] = Layouts[i];
            Json.WriteFile(Sys.KomorebiJson, cfg);
            Sys.KAsync("workspace-layout " + monitors[monitor].Index + " " + w + " " + Kebab[i]);
            Say("Workspace " + (w + 1) + ": " + LayoutNames[i]);
        }
        catch (Exception e) { Fail(e.Message); }
    }

    void SetTiling(int w, bool on)
    {
        try
        {
            var cfg = Json.ReadFile(Sys.KomorebiJson);
            Workspace(cfg, w)["tile"] = on;
            Json.WriteFile(Sys.KomorebiJson, cfg);
            Sys.KAsync("workspace-tiling " + monitors[monitor].Index + " " + w + " " + (on ? "enable" : "disable"));
            Say("Workspace " + (w + 1) + ": tiling " + (on ? "on" : "off"));
        }
        catch (Exception e) { Fail(e.Message); }
    }
}

// ---------------------------------------------------------------------- keybindings
class Binding
{
    public bool Win, Ctrl, Alt, Shift;
    public string Key = "";
    public string Command = "";
    public int Line = -1;           // line in whkdrc, -1 = new

    public string Combo
    {
        get
        {
            var p = new List<string>();
            if (Win) p.Add("win"); if (Ctrl) p.Add("ctrl"); if (Alt) p.Add("alt"); if (Shift) p.Add("shift");
            p.Add(Key);
            return string.Join(" + ", p);
        }
    }

    public string Pretty
    {
        get
        {
            var p = new List<string>();
            if (Win) p.Add("Win"); if (Ctrl) p.Add("Ctrl"); if (Alt) p.Add("Alt"); if (Shift) p.Add("Shift");
            p.Add(Keybinds.KeyName(Key));
            return string.Join(" + ", p);
        }
    }

    public static Binding Parse(string combo, string command)
    {
        var b = new Binding { Command = command.Trim() };
        foreach (var part in combo.Split('+').Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0))
        {
            if (part == "win" || part == "lwin" || part == "rwin") b.Win = true;
            else if (part == "ctrl" || part == "control" || part == "lctrl" || part == "rctrl") b.Ctrl = true;
            else if (part == "alt" || part == "lalt" || part == "ralt" || part == "menu") b.Alt = true;
            else if (part == "shift" || part == "lshift" || part == "rshift") b.Shift = true;
            else b.Key = part;
        }
        return b;
    }
}

static class Keybinds
{
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);

    public static readonly string[] Keys =
    {
        "a","b","c","d","e","f","g","h","i","j","k","l","m","n","o","p","q","r","s","t","u","v","w","x","y","z",
        "1","2","3","4","5","6","7","8","9","0",
        "return","space","tab","escape","back","delete","insert","home","end","prior","next",
        "left","right","up","down",
        "f1","f2","f3","f4","f5","f6","f7","f8","f9","f10","f11","f12",
        "oem_minus","oem_plus","oem_comma","oem_period","oem_1","oem_2","oem_3","oem_4","oem_5","oem_6","oem_7","oem_102",
        "snapshot","volume_up","volume_down","volume_mute","media_play_pause","media_next_track","media_prev_track",
        "numpad0","numpad1","numpad2","numpad3","numpad4","numpad5","numpad6","numpad7","numpad8","numpad9"
    };

    static readonly Dictionary<string, uint> OemVk = new Dictionary<string, uint>
    {
        { "oem_1", 0xBA }, { "oem_plus", 0xBB }, { "oem_comma", 0xBC }, { "oem_minus", 0xBD }, { "oem_period", 0xBE },
        { "oem_2", 0xBF }, { "oem_3", 0xC0 }, { "oem_4", 0xDB }, { "oem_5", 0xDC }, { "oem_6", 0xDD }, { "oem_7", 0xDE }, { "oem_102", 0xE2 }
    };

    public static string KeyName(string k)
    {
        uint vk;
        if (OemVk.TryGetValue(k, out vk))
        {
            uint ch = MapVirtualKey(vk, 2 /* MAPVK_VK_TO_CHAR */) & 0xFFFF;
            if (ch >= 32) return ((char)ch).ToString();
        }
        switch (k)
        {
            case "return": return "Enter";
            case "back": return "Backspace";
            case "prior": return "PgUp";
            case "next": return "PgDn";
            case "escape": return "Esc";
            case "snapshot": return "Print";
            case "left": return "Left";
            case "right": return "Right";
            case "up": return "Up";
            case "down": return "Down";
        }
        if (k.Length == 1) return k.ToUpperInvariant();
        return char.ToUpperInvariant(k[0]) + k.Substring(1).Replace('_', ' ');
    }

    // action catalog: group, name, command
    public class Action { public string Group, Name, Command; }
    static List<Action> catalog;

    const string Settings = "Start-Process \"$env:LOCALAPPDATA\\OmarchyHelper\\OmarchySettings.exe\"";
    const string Browser = "& \"$env:LOCALAPPDATA\\OmarchyHelper\\Open-DefaultBrowser.ps1\"";

    public static List<Action> Catalog
    {
        get
        {
            if (catalog != null) return catalog;
            var c = new List<Action>();
            Action<string, string, string> add = (g, n, cmd) => c.Add(new Action { Group = g, Name = n, Command = cmd });
            add("Apps", "Launcher", "Start-Process \"$env:LOCALAPPDATA\\FlowLauncher\\Flow.Launcher.exe\"");
            add("Apps", "Terminal", "Start-Process wt");
            add("Apps", "Web browser", Browser);
            add("Apps", "Web browser (private window)", Browser + " -Private");
            add("Apps", "File explorer", "Start-Process explorer");
            add("Apps", "Notepad", "Start-Process notepad");
            add("Omarchy", "Settings", Settings);
            add("Omarchy", "Sound panel", Settings + " -ArgumentList '--panel','audio'");
            add("Omarchy", "Network panel", Settings + " -ArgumentList '--panel','network'");
            add("Omarchy", "Keybindings", Settings + " -ArgumentList '--page','keybindings'");
            add("Omarchy", "Theme picker", "Start-Process \"$env:LOCALAPPDATA\\OmarchyTheme\\OmarchyThemes.exe\"");
            add("Omarchy", "Next wallpaper", "pwsh -NoProfile -ExecutionPolicy Bypass -File \"$env:LOCALAPPDATA\\OmarchyTheme\\Set-OmarchyTheme.ps1\" -NextBackground");
            add("Window", "Close window", "komorebic close");
            add("Window", "Minimize window", "komorebic minimize");
            add("Window", "Toggle floating", "komorebic toggle-float");
            add("Window", "Toggle maximize", "komorebic toggle-maximize");
            add("Window", "Toggle monocle (fullscreen tile)", "komorebic toggle-monocle");
            add("Window", "Promote to main", "komorebic promote");
            add("Window", "Flip layout horizontally", "komorebic flip-layout horizontal");
            add("Window", "Flip layout vertically", "komorebic flip-layout vertical");
            add("Window", "Retile", "komorebic retile");
            foreach (var d in new[] { "left", "right", "up", "down" })
            {
                add("Focus", "Focus " + d, "komorebic focus " + d);
                add("Move", "Swap window " + d, "komorebic move " + d);
                add("Stack", "Stack with window " + d, "komorebic stack " + d);
            }
            add("Stack", "Unstack", "komorebic unstack");
            add("Stack", "Next window in stack", "komorebic cycle-stack next");
            add("Stack", "Previous window in stack", "komorebic cycle-stack previous");
            add("Resize", "Wider", "komorebic resize-axis horizontal increase");
            add("Resize", "Narrower", "komorebic resize-axis horizontal decrease");
            add("Resize", "Taller", "komorebic resize-axis vertical increase");
            add("Resize", "Shorter", "komorebic resize-axis vertical decrease");
            for (int i = 0; i < 10; i++)
            {
                add("Workspace", "Go to workspace " + (i + 1), "komorebic focus-monitor-at-cursor; komorebic focus-workspace " + i);
                add("Workspace", "Move window to workspace " + (i + 1), "komorebic move-to-workspace " + i);
                add("Workspace", "Send window to workspace " + (i + 1) + " (stay)", "komorebic send-to-workspace " + i);
            }
            add("Workspace", "Next workspace", "komorebic focus-monitor-at-cursor; komorebic cycle-workspace next");
            add("Workspace", "Previous workspace", "komorebic focus-monitor-at-cursor; komorebic cycle-workspace previous");
            add("Workspace", "Last used workspace", "komorebic focus-last-workspace");
            add("Workspace", "Toggle tiling on this workspace", "komorebic toggle-tiling");
            add("Monitor", "Next monitor", "komorebic cycle-monitor next");
            add("Monitor", "Previous monitor", "komorebic cycle-monitor previous");
            add("Monitor", "Move window to next monitor", "komorebic cycle-move-to-monitor next");
            add("Monitor", "Move window to previous monitor", "komorebic cycle-move-to-monitor previous");
            add("Layout", "Next layout", "komorebic cycle-layout next");
            add("Layout", "Previous layout", "komorebic cycle-layout previous");
            foreach (var l in new[] { "bsp", "columns", "rows", "vertical-stack", "horizontal-stack", "ultrawide-vertical-stack", "grid", "right-main-vertical-stack", "scrolling" })
                add("Layout", "Layout: " + l, "komorebic change-layout " + l);
            add("komorebi", "Reload configuration", "komorebic reload-configuration");
            add("komorebi", "Pause / resume tiling", "komorebic toggle-pause");
            add("komorebi", "Restart hotkeys", "taskkill /f /im whkd.exe; Start-Process whkd -WindowStyle hidden");
            catalog = c;
            return c;
        }
    }

    static string Norm(string s) { return Regex.Replace(s.Trim(), @"\s+", " "); }

    public static string Describe(string command)
    {
        var a = Catalog.FirstOrDefault(x => Norm(x.Command) == Norm(command));
        if (a != null) return a.Name;
        var m = Regex.Match(command, "Start-Process\\s+\"?([^\"]+?)\"?\\s*$");
        if (m.Success) return "Open " + Path.GetFileNameWithoutExtension(m.Groups[1].Value);
        if (command.StartsWith("komorebic ")) return command.Substring(10);
        return command;
    }

    // ---- whkdrc file
    public static List<string> Lines = new List<string>();
    static readonly Regex bindingLine = new Regex(@"^\s*([A-Za-z0-9_]+(?:\s*\+\s*[A-Za-z0-9_]+)*)\s*:\s*(.+?)\s*$");

    public static List<Binding> Load()
    {
        Lines = File.Exists(Sys.Whkdrc) ? File.ReadAllLines(Sys.Whkdrc).ToList() : new List<string>();
        var result = new List<Binding>();
        for (int i = 0; i < Lines.Count; i++)
        {
            string l = Lines[i];
            if (l.TrimStart().StartsWith("#") || l.TrimStart().StartsWith(".")) continue;
            var m = bindingLine.Match(l);
            if (!m.Success) continue;
            var b = Binding.Parse(m.Groups[1].Value, m.Groups[2].Value);
            b.Line = i;
            result.Add(b);
        }
        return result;
    }

    static string Format(Binding b) { return b.Combo.PadRight(27) + " : " + b.Command; }

    // write all bindings back: edited lines in place, deleted ones removed, new ones appended
    public static void Save(List<Binding> bindings)
    {
        string bak = Sys.Whkdrc + ".bak";
        if (File.Exists(Sys.Whkdrc) && !File.Exists(bak)) File.Copy(Sys.Whkdrc, bak);
        var lines = new List<string>(Lines);
        var keep = new HashSet<int>(bindings.Where(b => b.Line >= 0).Select(b => b.Line));
        foreach (var b in bindings.Where(b => b.Line >= 0)) lines[b.Line] = Format(b);
        var output = new List<string>();
        for (int i = 0; i < lines.Count; i++)
        {
            bool isBinding = !lines[i].TrimStart().StartsWith("#") && !lines[i].TrimStart().StartsWith(".") && bindingLine.IsMatch(Lines[i]);
            if (isBinding && !keep.Contains(i)) continue;          // deleted
            output.Add(lines[i]);
        }
        var added = bindings.Where(b => b.Line < 0).ToList();
        if (added.Count > 0)
        {
            const string header = "# --- Added in Winomarchy Settings ------------------------------";
            if (!output.Any(l => l.StartsWith("# --- Added in ") && l.Contains("Settings"))) { output.Add(""); output.Add(header); }
            output.AddRange(added.Select(Format));
        }
        File.WriteAllText(Sys.Whkdrc, string.Join("\r\n", output) + "\r\n", new UTF8Encoding(false));
    }
}

class KeybindingsPage : Page
{
    List<Binding> all = new List<Binding>(), shown = new List<Binding>();
    ItemList list;
    Input search;
    public KeybindingsPage() : base("keybindings", "Keybindings", "Enter or double-click to change, Del to remove. Hotkeys restart by themselves.") { }

    protected override void Build()
    {
        search = new Input(Theme.Px(260), false);
        var add = new Btn("Add shortcut", true);
        var undo = new Btn("Restore original", false);
        add.Pressed += delegate { Edit(null); };
        undo.Pressed += delegate { RestoreOriginal(); };
        var bar = new Panel { BackColor = Theme.Bg, Height = Theme.Px(40), Dock = DockStyle.Top };
        search.Location = new Point(0, Theme.Px(4));
        add.Location = new Point(search.Right + Theme.Px(10), Theme.Px(4));
        undo.Location = new Point(add.Right + Theme.Px(8), Theme.Px(4));
        bar.Controls.AddRange(new Control[] { search, add, undo });
        search.Box.TextChanged += delegate { Filter(); };
        search.Box.KeyDown += (s, e) => { if (e.KeyCode == System.Windows.Forms.Keys.Down) { list.Focus(); if (list.Selected < 0) list.Selected = 0; e.Handled = true; } };

        list = new ItemList { Dock = DockStyle.Fill, RowHeight = Theme.Px(30), Empty = "No shortcuts match." };
        list.DrawItem = (g, i, r, sel) =>
        {
            var b = shown[i];
            using (var f = Theme.Font(13))
            {
                Theme.Text(g, b.Pretty, f, new Rectangle(r.Left + Theme.Px(12), r.Top, Theme.Px(250), r.Height), Theme.Accent, TextFormatFlags.VerticalCenter);
                Theme.Text(g, Keybinds.Describe(b.Command), f, new Rectangle(r.Left + Theme.Px(270), r.Top, r.Width - Theme.Px(280), r.Height), sel ? Theme.Bright : Theme.Fg, TextFormatFlags.VerticalCenter);
            }
        };
        list.Activated += i => Edit(shown[i]);
        list.KeyDown += (s, e) => { if (e.KeyCode == System.Windows.Forms.Keys.Delete && list.Selected >= 0) Delete(shown[list.Selected]); };

        Controls.Remove(Body);
        var holder = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        holder.Controls.Add(list);
        holder.Controls.Add(bar);
        Controls.Add(holder);
        Reload();
    }

    public override void Shown() { if (search != null) search.Box.Focus(); }

    void Reload()
    {
        try { all = Keybinds.Load(); } catch (Exception e) { Fail("Could not read whkdrc: " + e.Message); all = new List<Binding>(); }
        Filter();
    }

    void Filter()
    {
        string q = search.Text.Trim().ToLowerInvariant();
        shown = all.Where(b => q.Length == 0 || b.Pretty.ToLowerInvariant().Contains(q) || Keybinds.Describe(b.Command).ToLowerInvariant().Contains(q) || b.Command.ToLowerInvariant().Contains(q)).ToList();
        list.Reset(shown.Count);
    }

    void Commit(string message)
    {
        try
        {
            Keybinds.Save(all);
            ThreadPool.QueueUserWorkItem(delegate { Sys.RestartWhkd(); });
            Reload();
            Say(message);
        }
        catch (Exception e) { Fail("Could not save whkdrc: " + e.Message); }
    }

    void Edit(Binding b)
    {
        using (var dlg = new BindingDialog(b, all))
        {
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            var nb = dlg.Result;
            var clash = all.FirstOrDefault(x => x != b && x.Combo == nb.Combo);
            if (clash != null) all.Remove(clash);
            if (b == null) all.Add(nb);
            else { nb.Line = b.Line; all[all.IndexOf(b)] = nb; }
            Commit(nb.Pretty + " = " + Keybinds.Describe(nb.Command) + (clash != null ? " (replaced the old one)" : ""));
        }
    }

    void Delete(Binding b)
    {
        all.Remove(b);
        Commit("Removed " + b.Pretty);
    }

    void RestoreOriginal()
    {
        string bak = Sys.Whkdrc + ".bak";
        if (!File.Exists(bak)) { Say("Nothing changed yet"); return; }
        try { File.Copy(bak, Sys.Whkdrc, true); ThreadPool.QueueUserWorkItem(delegate { Sys.RestartWhkd(); }); Reload(); Say("Shortcuts restored to how they were before the first change"); }
        catch (Exception e) { Fail(e.Message); }
    }
}

class BindingDialog : Form
{
    public Binding Result;
    readonly Toggle win, ctrl, alt, shift;
    readonly Chooser key, group, action;
    readonly Input custom;
    readonly Note warning;
    readonly List<Binding> existing;
    readonly Binding original;
    List<Keybinds.Action> groupActions = new List<Keybinds.Action>();
    static readonly string Custom = "Run a command";
    static readonly string Program = "Open a program";

    public BindingDialog(Binding b, List<Binding> all)
    {
        existing = all; original = b;
        Text = "Shortcut"; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg; ShowInTaskbar = false; KeyPreview = true;
        Size = new Size(Theme.Px(640), Theme.Px(300));
        Padding = new Padding(Theme.Px(22));

        var stack = new Stack { Dock = DockStyle.Fill };
        Controls.Add(stack);
        stack.Add(new Heading(b == null ? "Add shortcut" : "Change shortcut", null), 0);

        win = new Toggle(); ctrl = new Toggle(); alt = new Toggle(); shift = new Toggle();
        key = new Chooser { Options = Keybinds.Keys.Select(Keybinds.KeyName).ToArray(), Width = Theme.Px(120) };
        var mods = new Panel { BackColor = Theme.Bg, Height = Theme.Px(26) };
        int x = 0;
        foreach (var pair in new[] { Tuple.Create("Win", win), Tuple.Create("Ctrl", ctrl), Tuple.Create("Alt", alt), Tuple.Create("Shift", shift) })
        {
            var lbl = new Note(pair.Item1, 1) { Width = Theme.Px(44), Location = new Point(x, Theme.Px(4)) };
            pair.Item2.Location = new Point(x + Theme.Px(44), 0);
            mods.Controls.Add(lbl); mods.Controls.Add(pair.Item2);
            x += Theme.Px(100);
            pair.Item2.Changed += delegate { Check(); };
        }
        mods.Width = x;
        stack.Add(new Row("Keys", null, mods, key), 0);

        var groups = Keybinds.Catalog.Select(a => a.Group).Distinct().ToList();
        groups.Add(Program); groups.Add(Custom);
        group = new Chooser { Options = groups.ToArray(), Width = Theme.Px(200) };
        action = new Chooser { Width = Theme.Px(300) };
        stack.Add(new Row("Action", null, group, action), 0);
        custom = new Input(Theme.Px(560), false);
        stack.Add(custom, Theme.Px(6));
        warning = new Note("", 2) { Width = Theme.Px(560) };
        warning.Colour = Theme.Red;
        stack.Add(warning, Theme.Px(4));

        var ok = new Btn("Save", true);
        var cancel = new Btn("Cancel", false);
        var browse = new Btn("Browse...", false);
        ok.Pressed += Save; cancel.Pressed += delegate { DialogResult = DialogResult.Cancel; };
        browse.Pressed += delegate
        {
            using (var d = new OpenFileDialog { Filter = "Programs|*.exe;*.lnk;*.bat;*.cmd;*.ps1|All files|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) { SelectGroup(Program); custom.Text = "Start-Process \"" + d.FileName + "\""; }
        };
        stack.Add(new ButtonBar(ok, cancel, browse), 0);

        key.Changed += delegate { Check(); };
        group.Changed += delegate { FillActions(); Check(); };
        action.Changed += delegate { custom.Text = groupActions.Count > 0 ? groupActions[action.Index].Command : custom.Text; Check(); };
        custom.Box.TextChanged += delegate { Check(); };

        // load the binding being edited
        var start = b ?? new Binding { Win = true, Key = "a", Command = "" };
        win.Checked = start.Win; ctrl.Checked = start.Ctrl; alt.Checked = start.Alt; shift.Checked = start.Shift;
        key.Index = Math.Max(0, Array.IndexOf(Keybinds.Keys, start.Key));
        var known = Keybinds.Catalog.FirstOrDefault(a => Regex.Replace(a.Command, @"\s+", " ") == Regex.Replace(start.Command, @"\s+", " "));
        if (known != null) { SelectGroup(known.Group); action.Index = groupActions.IndexOf(known); }
        else if (start.Command.StartsWith("Start-Process")) { SelectGroup(Program); }
        else if (start.Command.Length > 0) { SelectGroup(Custom); }
        else SelectGroup(groups[0]);
        custom.Text = start.Command.Length > 0 ? start.Command : (groupActions.Count > 0 ? groupActions[0].Command : "");
        Check();
    }

    void SelectGroup(string g) { group.Index = Math.Max(0, Array.IndexOf(group.Options, g)); FillActions(); }

    void FillActions()
    {
        string g = group.Options[group.Index];
        groupActions = Keybinds.Catalog.Where(a => a.Group == g).ToList();
        action.Options = groupActions.Count > 0 ? groupActions.Select(a => a.Name).ToArray() : new[] { g == Program ? "use Browse... or type below" : "type the command below" };
        action.Index = 0;
        action.Enabled = groupActions.Count > 0;
        if (groupActions.Count > 0) custom.Text = groupActions[0].Command;
    }

    Binding Current()
    {
        return new Binding { Win = win.Checked, Ctrl = ctrl.Checked, Alt = alt.Checked, Shift = shift.Checked, Key = Keybinds.Keys[key.Index], Command = custom.Text.Trim() };
    }

    bool Check()
    {
        var b = Current();
        string msg = "";
        if (!b.Win && !b.Ctrl && !b.Alt) msg = "Use at least one of Win, Ctrl or Alt, or the key stops working for typing.";
        else
        {
            var clash = existing.FirstOrDefault(x => x != original && x.Combo == b.Combo);
            if (clash != null) msg = b.Pretty + " is already used for \"" + Keybinds.Describe(clash.Command) + "\". Saving replaces it.";
        }
        if (b.Command.Length == 0) msg = "Choose an action or type a command.";
        warning.Set(msg, msg.Contains("replaces") ? Theme.Accent : Theme.Red);
        return b.Command.Length > 0 && (b.Win || b.Ctrl || b.Alt);
    }

    void Save()
    {
        if (!Check()) return;
        Result = Current();
        DialogResult = DialogResult.OK;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == System.Windows.Forms.Keys.Escape) DialogResult = DialogResult.Cancel;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var p = new Pen(Theme.Accent)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
    }
}

// ---------------------------------------------------------------------- sound
class AudioPage : Page
{
    Slider outVol, inVol;
    Toggle outMute, inMute;
    ItemList outList, inList;
    List<AudioDevice> outs = new List<AudioDevice>(), ins = new List<AudioDevice>();
    System.Windows.Forms.Timer poll;
    readonly bool compact;
    int tick;

    public AudioPage(bool compact) : base("sound", "Sound", "Output and input devices and their volume.") { this.compact = compact; }

    protected override void Build()
    {
        outVol = new Slider { Width = Theme.Px(compact ? 220 : 300), Suffix = "%" };
        inVol = new Slider { Width = Theme.Px(compact ? 220 : 300), Suffix = "%" };
        outMute = new Toggle(); inMute = new Toggle();
        outVol.ValueChanged += v => Safe(() => Audio.SetVolume(Audio.Output, v));
        inVol.ValueChanged += v => Safe(() => Audio.SetVolume(Audio.Input, v));
        outMute.Changed += on => Safe(() => Audio.SetMute(Audio.Output, on));
        inMute.Changed += on => Safe(() => Audio.SetMute(Audio.Input, on));
        outList = DeviceList(Audio.Output);
        inList = DeviceList(Audio.Input);

        Body.Add(new Heading("Output", null), 0);
        Body.Add(new Row(compact ? "Volume" : "Volume", null, outVol), 0);
        Body.Add(new Row("Mute", null, outMute), 0);
        Body.Add(outList, Theme.Px(4));
        Body.Add(new Heading("Input", null), 0);
        Body.Add(new Row("Volume", null, inVol), 0);
        Body.Add(new Row("Mute", null, inMute), 0);
        Body.Add(inList, Theme.Px(8));
        var mixer = new Btn("Volume mixer", false); mixer.Pressed += delegate { Sys.Open("ms-settings:apps-volume"); };
        var sound = new Btn("Sound settings", false); sound.Pressed += delegate { Sys.Open("ms-settings:sound"); };
        Body.Add(new ButtonBar(mixer, sound), 0);

        poll = new System.Windows.Forms.Timer { Interval = 400 };
        poll.Tick += delegate { Refresh(false); };
        Refresh(true);
    }

    ItemList DeviceList(int flow)
    {
        var l = new ItemList { RowHeight = Theme.Px(30), Height = Theme.Px(30) };
        l.DrawItem = (g, i, r, sel) =>
        {
            var d = (flow == Audio.Output ? outs : ins)[i];
            int dot = Theme.Px(10);
            var c = new Rectangle(r.Left + Theme.Px(12), r.Top + (r.Height - dot) / 2, dot, dot);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(Theme.Sub, 1.5f)) g.DrawEllipse(p, c);
            if (d.IsDefault) using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, Rectangle.Inflate(c, -Theme.Px(2), -Theme.Px(2)));
            g.SmoothingMode = SmoothingMode.None;
            using (var f = Theme.Font(13))
                Theme.Text(g, d.Name, f, new Rectangle(r.Left + Theme.Px(32), r.Top, r.Width - Theme.Px(40), r.Height), d.IsDefault ? Theme.Bright : Theme.Fg, TextFormatFlags.VerticalCenter);
        };
        l.ItemClicked += (i, e) => SetDefault(flow, i);
        l.Activated += i => SetDefault(flow, i);
        return l;
    }

    void SetDefault(int flow, int i)
    {
        var list = flow == Audio.Output ? outs : ins;
        if (i < 0 || i >= list.Count || list[i].IsDefault) return;
        Safe(() => Audio.SetDefault(list[i].Id));
        Say((flow == Audio.Output ? "Output: " : "Input: ") + list[i].Name);
        Refresh(true);
    }

    void Safe(System.Action a) { try { a(); } catch (Exception e) { Fail(e.Message); } }

    void Refresh(bool devices)
    {
        try
        {
            if (devices || ++tick % 5 == 0)
            {
                outs = Audio.Devices(Audio.Output); ins = Audio.Devices(Audio.Input);
                foreach (var pair in new[] { Tuple.Create(outList, outs.Count), Tuple.Create(inList, ins.Count) })
                {
                    int h = Math.Max(1, pair.Item2) * pair.Item1.RowHeight;
                    if (pair.Item1.Height != h) { pair.Item1.Height = h; Body.Restack(); }
                    pair.Item1.Empty = "No device";
                    pair.Item1.Reset(pair.Item2);
                }
            }
            int ov = Audio.GetVolume(Audio.Output), iv = Audio.GetVolume(Audio.Input);
            if (!outVol.Dragging && ov >= 0) { outVol.Value = ov; outVol.Invalidate(); }
            if (!inVol.Dragging && iv >= 0) { inVol.Value = iv; inVol.Invalidate(); }
            outVol.Enabled = ov >= 0; inVol.Enabled = iv >= 0;
            outMute.Checked = Audio.GetMute(Audio.Output); inMute.Checked = Audio.GetMute(Audio.Input);
        }
        catch { }
    }

    public override void Shown() { if (poll != null) { Refresh(true); poll.Start(); } }
    public override void Hidden() { if (poll != null) poll.Stop(); }
}

// ---------------------------------------------------------------------- network
class NetworkPage : Page
{
    Note status, wifiNote;
    ItemList list;
    List<WifiNetwork> nets = new List<WifiNetwork>();
    Panel connectBox;
    Input password;
    WifiNetwork pending;
    System.Windows.Forms.Timer poll;
    readonly bool compact;
    bool busy;
    Btn scan, disc;

    public NetworkPage(bool compact) : base("network", "Network", "Connection status and Wi-Fi networks.") { this.compact = compact; }

    protected override void Build()
    {
        status = new Note("", 2) { Width = Theme.Px(compact ? 330 : 640) };
        Body.Add(new Heading("Connection", null), 0);
        Body.Add(status, Theme.Px(4));
        Body.Add(new Heading("Wi-Fi", null), 0);
        wifiNote = new Note("", 2) { Width = Theme.Px(compact ? 330 : 640) };
        Body.Add(wifiNote, 0);
        list = new ItemList { RowHeight = Theme.Px(32), Height = Theme.Px(compact ? 230 : 300), Width = Theme.Px(compact ? 330 : 640), Empty = "" };
        list.DrawItem = DrawNetwork;
        list.Activated += i => Choose(nets[i]);
        list.ItemClicked += (i, e) => { if (e.Clicks == 1 && e.Button == MouseButtons.Left) Choose(nets[i]); };
        Body.Add(list, Theme.Px(6));

        connectBox = new Panel { BackColor = Theme.Bg, Height = Theme.Px(40), Width = Theme.Px(compact ? 330 : 640), Visible = false };
        password = new Input(Theme.Px(compact ? 200 : 300), true);
        var go = new Btn("Connect", true);
        password.Location = new Point(0, Theme.Px(4));
        go.Location = new Point(password.Right + Theme.Px(8), Theme.Px(4));
        go.Pressed += delegate { Connect(pending, password.Text); };
        password.Box.KeyDown += (s, e) => { if (e.KeyCode == System.Windows.Forms.Keys.Enter) { e.SuppressKeyPress = true; Connect(pending, password.Text); } };
        connectBox.Controls.Add(password); connectBox.Controls.Add(go);
        Body.Add(connectBox, Theme.Px(6));

        scan = new Btn("Scan", false); scan.Pressed += delegate { ThreadPool.QueueUserWorkItem(delegate { Wifi.Scan(); Thread.Sleep(3000); }); Say("Scanning..."); };
        disc = new Btn("Disconnect", false); disc.Pressed += delegate { ThreadPool.QueueUserWorkItem(delegate { Wifi.Disconnect(); }); Say("Disconnected"); };
        var settings = new Btn(compact ? "Settings" : "Network settings", false); settings.Pressed += delegate { Sys.Open("ms-settings:network"); };
        var bt = new Btn("Bluetooth", false); bt.Pressed += delegate { Sys.Open("ms-settings:bluetooth"); };
        Body.Add(new ButtonBar(scan, disc, settings, bt), 0);

        poll = new System.Windows.Forms.Timer { Interval = 4000 };
        poll.Tick += delegate { Refresh(); };
    }

    void DrawNetwork(Graphics g, int i, Rectangle r, bool sel)
    {
        var n = nets[i];
        int bars = n.Signal >= 75 ? 4 : n.Signal >= 50 ? 3 : n.Signal >= 25 ? 2 : 1;
        for (int b = 0; b < 4; b++)
        {
            int h = Theme.Px(4 + b * 3), w = Theme.Px(3);
            using (var br = new SolidBrush(b < bars ? Theme.Fg : Theme.Line))
                g.FillRectangle(br, r.Left + Theme.Px(12) + b * Theme.Px(5), r.Bottom - Theme.Px(9) - h, w, h);
        }
        using (var f = Theme.Font(13))
        {
            Theme.Text(g, n.Ssid, f, new Rectangle(r.Left + Theme.Px(42), r.Top, r.Width - Theme.Px(170), r.Height), n.Connected ? Theme.Accent : Theme.Fg, TextFormatFlags.VerticalCenter);
            string tag = n.Connected ? "connected" : n.HasProfile ? "saved" : n.Secured ? "secured" : "open";
            Theme.Text(g, tag, f, new Rectangle(r.Right - Theme.Px(120), r.Top, Theme.Px(110), r.Height), n.Connected ? Theme.Accent : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
        }
    }

    void Refresh()
    {
        if (busy) return;
        busy = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            NetStatus st = null; List<WifiNetwork> found = null; bool adapter = false; int err = 0;
            try { st = Net.Status(); adapter = Wifi.HasAdapter(); if (adapter) { found = Wifi.Networks(); err = Wifi.LastError; } else err = Wifi.LastError; }
            catch { }
            try
            {
                BeginInvoke((System.Action)delegate
                {
                    busy = false;
                    if (st != null)
                    {
                        string s = st.Kind == "none" ? "Not connected"
                                 : st.Kind == "wifi" ? "Wi-Fi: " + st.Name + "  (" + st.Signal + "%)"
                                 : "Ethernet: " + st.Name;
                        if (st.Address.Length > 0) s += "\nIP address " + st.Address;
                        status.Set(s, st.Kind == "none" ? Theme.Red : Theme.Fg);
                    }
                    if (list.Visible != adapter) { list.Visible = adapter; scan.Visible = disc.Visible = adapter; ((ButtonBar)scan.Parent).Relayout(); Body.Restack(); }
                    if (!adapter) { wifiNote.Set("No Wi-Fi adapter on this PC (or the WLAN service is off).", Theme.Muted); nets = new List<WifiNetwork>(); }
                    else if (err == Wifi.ERROR_ACCESS_DENIED) { wifiNote.Set("Windows only lists Wi-Fi networks to apps with location access. Turn on Settings > Privacy > Location > \"Let desktop apps access your location\".", Theme.Red); nets = new List<WifiNetwork>(); }
                    else { wifiNote.Set(found == null || found.Count == 0 ? "No networks found yet. Press Scan." : "Click a network to connect.", Theme.Muted); nets = found ?? new List<WifiNetwork>(); }
                    list.Reset(nets.Count);
                });
            }
            catch { busy = false; }
        });
    }

    void Choose(WifiNetwork n)
    {
        if (n.Connected) { Say("Already connected to " + n.Ssid); return; }
        if (n.HasProfile || !n.Secured) { Connect(n, null); return; }
        if (Wifi.IsEnterprise(n)) { Fail(n.Ssid + " needs a company login: connect once in the Windows Wi-Fi settings."); Sys.Open("ms-settings:network-wifi"); return; }
        pending = n;
        connectBox.Visible = true;
        password.Text = "";
        password.Box.Focus();
        Say("Password for " + n.Ssid);
    }

    void Connect(WifiNetwork n, string pw)
    {
        if (n == null) return;
        Say("Connecting to " + n.Ssid + "...");
        ThreadPool.QueueUserWorkItem(delegate
        {
            string err = Wifi.Connect(n, pw);
            BeginInvoke((System.Action)delegate
            {
                if (err != null) Fail(err);
                else { Say("Connecting to " + n.Ssid); connectBox.Visible = false; pending = null; }
                Refresh();
            });
        });
    }

    public override void Shown() { if (poll != null) { Refresh(); poll.Start(); } }
    public override void Hidden() { if (poll != null) poll.Stop(); }
}

// ---------------------------------------------------------------------- themes
class ThemesPage : Page
{
    class ThemeItem { public string Slug, Title; public bool Light; public List<Color> Colors = new List<Color>(); }
    List<ThemeItem> themes = new List<ThemeItem>();
    string current;
    ItemList list;

    public ThemesPage() : base("themes", "Themes", "Colours for komorebi, the bar, Windows Terminal, Flow Launcher, browsers and the wallpaper.") { }

    protected override void Build()
    {
        try
        {
            var root = Json.ReadFile(Path.Combine(Sys.ThemeDir, "themes.json"));
            var all = Json.Obj(Json.Get(root, "themes")) ?? root;
            foreach (var kv in all)
            {
                if (kv.Key.StartsWith("$") || kv.Key.StartsWith("_")) continue;
                var t = new ThemeItem { Slug = kv.Key, Title = (Json.Get(kv.Value, "title") as string) ?? kv.Key, Light = Json.Bool(Json.Get(kv.Value, "light"), false) };
                var cols = Json.Get(kv.Value, "colors");
                foreach (var k in new[] { "background", "foreground", "accent", "color1", "color2", "color3", "color4", "color5" })
                {
                    var c = Json.Get(cols, k) as string;
                    if (c != null) try { t.Colors.Add(ColorTranslator.FromHtml(c)); } catch { }
                }
                themes.Add(t);
            }
            var state = Json.ReadFile(Path.Combine(Sys.ThemeDir, "current.json"));
            current = Json.Get(state, "theme") as string;
        }
        catch (Exception e) { Fail("Could not read the themes: " + e.Message); }

        var next = new Btn("Next wallpaper", false);
        next.Pressed += delegate { RunTheme("-NextBackground"); Say("Next wallpaper"); };
        var picker = new Btn("Theme picker", false);
        picker.Pressed += delegate { Sys.Open(Path.Combine(Sys.ThemeDir, "OmarchyThemes.exe")); };
        var bar = new ButtonBar(next, picker) { Dock = DockStyle.Top };
        list = new ItemList { Dock = DockStyle.Fill, RowHeight = Theme.Px(36) };
        list.DrawItem = (g, i, r, sel) =>
        {
            var t = themes[i];
            using (var f = Theme.Font(14))
                Theme.Text(g, t.Title + (t.Slug == current ? "   (current)" : ""), f, new Rectangle(r.Left + Theme.Px(14), r.Top, Theme.Px(320), r.Height), t.Slug == current ? Theme.Accent : (sel ? Theme.Bright : Theme.Fg), TextFormatFlags.VerticalCenter);
            int sw = Theme.Px(18), x = r.Right - Theme.Px(12) - t.Colors.Count * (sw + Theme.Px(3));
            foreach (var c in t.Colors) { using (var b = new SolidBrush(c)) g.FillRectangle(b, x, r.Top + (r.Height - sw) / 2, sw, sw); x += sw + Theme.Px(3); }
        };
        list.Reset(themes.Count);
        list.Selected = themes.FindIndex(t => t.Slug == current);
        list.Activated += i => Apply(themes[i]);
        list.ItemClicked += (i, e) => { if (e.Clicks >= 1) Apply(themes[i]); };
        Controls.Remove(Body);
        var holder = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        holder.Controls.Add(list);
        holder.Controls.Add(new Panel { Dock = DockStyle.Top, Height = Theme.Px(8), BackColor = Theme.Bg });
        holder.Controls.Add(bar);
        Controls.Add(holder);
    }

    void Apply(ThemeItem t)
    {
        if (t.Slug == current) return;
        current = t.Slug;
        list.Invalidate();
        Say("Applying " + t.Title + "...");
        RunTheme("-Theme " + t.Slug);
    }

    static void RunTheme(string args)
    {
        string script = Path.Combine(Sys.ThemeDir, "Set-OmarchyTheme.ps1");
        ThreadPool.QueueUserWorkItem(delegate { Sys.Run("pwsh", "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" " + args); });
    }
}

// ---------------------------------------------------------------------- system
class SystemPage : Page
{
    public SystemPage() : base("system", "System", "Restart parts of the desktop and open the config files.") { }

    protected override void Build()
    {
        Body.Add(new Heading("komorebi", null), 0);
        AddAction("Reload configuration", "Re-read komorebi.json", "Reload", delegate { Sys.KAsync("reload-configuration"); Say("komorebi configuration reloaded"); });
        AddAction("Pause / resume tiling", "Stop or start arranging windows", "Toggle", delegate { Sys.KAsync("toggle-pause"); Say("Tiling paused / resumed"); });
        AddAction("Retile", "Put every window back into the layout", "Retile", delegate { Sys.KAsync("retile"); Say("Retiled"); });

        Body.Add(new Heading("Restart", null), 0);
        AddAction("Hotkeys (whkd)", null, "Restart", delegate { ThreadPool.QueueUserWorkItem(delegate { Sys.RestartWhkd(); }); Say("Hotkeys restarted"); });
        AddAction("Bars", "komorebi-bar on every monitor", "Restart", RestartBars);
        AddAction("OmarchyHelper", "Workspaces, bar widgets, window placement", "Restart", RestartHelper);

        Body.Add(new Heading("Files", null), 0);
        AddAction("Config folder", HelperSettings.ConfigHome, "Open", delegate { Sys.Open(HelperSettings.ConfigHome); });
        AddAction("komorebi.json", "Window manager settings", "Edit", delegate { Process.Start("notepad.exe", "\"" + Sys.KomorebiJson + "\""); });
        AddAction("whkdrc", "Keyboard shortcuts", "Edit", delegate { Process.Start("notepad.exe", "\"" + Sys.Whkdrc + "\""); });
        AddAction("Helper log", "Run OmarchyHelper with --log to fill it", "Open", delegate { Sys.Open(Path.Combine(Path.GetTempPath(), "OmarchyHelper.log")); });
    }

    void AddAction(string label, string hint, string button, System.Action a)
    {
        var b = new Btn(button, false) { Width = Theme.Px(110) };
        b.Pressed += a;
        Body.Add(new Row(label, hint, b), 0);
    }

    void RestartBars()
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            string exe = Path.Combine(Path.GetDirectoryName(Sys.Komorebic), "komorebi-bar.exe");
            foreach (var p in Process.GetProcessesByName("komorebi-bar")) { try { p.Kill(); p.WaitForExit(3000); } catch { } p.Dispose(); }
            // OmarchyHelper starts each bar on the right monitor by itself; starting them here as well races with it
            if (Process.GetProcessesByName("OmarchyHelper").Length > 0) return;
            Thread.Sleep(500);
            var configs = HelperSettings.BarConfigs();
            var mons = Sys.Monitors();
            for (int i = 0; i < configs.Count && i < Math.Max(1, mons.Count); i++)
                try { Process.Start(new ProcessStartInfo(exe, "--config \"" + configs[i] + "\"") { UseShellExecute = false, CreateNoWindow = true }); } catch { }
        });
        Say("Bars restarted");
    }

    void RestartHelper()
    {
        string exe = Path.Combine(Sys.HelperDir, "OmarchyHelper.exe");
        string args = "";
        foreach (var p in Process.GetProcessesByName("OmarchyHelper")) { try { p.Kill(); p.WaitForExit(3000); } catch { } p.Dispose(); }
        string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "OmarchyHelper.lnk");
        try
        {
            if (File.Exists(lnk))
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                args = (string)shell.CreateShortcut(lnk).Arguments;
            }
        }
        catch { }
        try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false }); Say("OmarchyHelper restarted"); } catch (Exception e) { Fail(e.Message); }
    }
}

// ====================================================================== windows
class Shell : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    protected Shell()
    {
        FormBorderStyle = FormBorderStyle.None; BackColor = Theme.Bg; KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true;
        Icon = SystemIcons.Application;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int v = 1; DwmSetWindowAttribute(Handle, 33, ref v, 4);    // square corners
    }

    protected void DragWith(Control c)
    {
        c.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var p = new Pen(Theme.Accent)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
    }

    protected static Rectangle CursorScreen()
    {
        return Screen.FromPoint(Cursor.Position).WorkingArea;
    }

    protected static float ScaleFor(Point p)
    {
        try
        {
            IntPtr mon = MonitorFromPoint(p, 2);
            uint dx, dy;
            if (GetDpiForMonitor(mon, 0, out dx, out dy) == 0) return dx / 96f;
        }
        catch { }
        return 1f;
    }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
}

class MainForm : Shell
{
    readonly List<Page> pages;
    readonly ItemList nav;
    readonly Panel content;
    readonly Ctl header, footer;
    string statusText = ""; bool statusError;
    System.Windows.Forms.Timer statusTimer;
    Page current;

    public MainForm(string start)
    {
        Theme.S = ScaleFor(Cursor.Position);
        Text = Program.MainTitle;
        var area = CursorScreen();
        Size = new Size(Math.Min(Theme.Px(1040), area.Width - 40), Math.Min(Theme.Px(720), area.Height - 40));
        StartPosition = FormStartPosition.Manual;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        Padding = new Padding(1);

        pages = new List<Page> { new BarPage(), new TrayPage(), new WindowsPage(), new WorkspacesPage(), new KeybindingsPage(), new AudioPage(false), new NetworkPage(false), new ThemesPage(), new SystemPage() };

        header = new Ctl { Dock = DockStyle.Top, Height = Theme.Px(54) };
        header.Paint += (s, e) =>
        {
            var g = e.Graphics;
            using (var f = Theme.Bold(16)) Theme.Text(g, "winomarchy", f, new Rectangle(Theme.Px(22), 0, Theme.Px(200), header.Height), Theme.Accent, TextFormatFlags.VerticalCenter);
            using (var f = Theme.Font(14)) Theme.Text(g, "settings", f, new Rectangle(Theme.Px(152), 0, Theme.Px(200), header.Height), Theme.Sub, TextFormatFlags.VerticalCenter);
            using (var f = Theme.Font(12)) Theme.Text(g, "Esc close   Ctrl+Tab next page", f, new Rectangle(header.Width - Theme.Px(320), 0, Theme.Px(260), header.Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            using (var f = Theme.Font(16)) Theme.Text(g, "x", f, new Rectangle(header.Width - Theme.Px(44), 0, Theme.Px(30), header.Height), Theme.Sub, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            using (var p = new Pen(Theme.Panel)) g.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
        };
        header.MouseUp += (s, e) => { if (e.X > header.Width - Theme.Px(50)) Close(); };
        DragWith(header);

        footer = new Ctl { Dock = DockStyle.Bottom, Height = Theme.Px(34) };
        footer.Paint += (s, e) =>
        {
            using (var p = new Pen(Theme.Panel)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
            using (var f = Theme.Font(13)) Theme.Text(e.Graphics, statusText, f, new Rectangle(Theme.Px(22), 0, footer.Width - Theme.Px(44), footer.Height), statusError ? Theme.Red : Theme.Sub, TextFormatFlags.VerticalCenter);
        };
        statusTimer = new System.Windows.Forms.Timer { Interval = 6000 };
        statusTimer.Tick += delegate { statusTimer.Stop(); statusText = ""; footer.Invalidate(); };
        Page.Status = (t, err) => { statusText = t; statusError = err; footer.Invalidate(); statusTimer.Stop(); statusTimer.Start(); };

        nav = new ItemList { Dock = DockStyle.Left, Width = Theme.Px(210), RowHeight = Theme.Px(40), BackColor = Theme.Panel };
        nav.DrawItem = (g, i, r, sel) =>
        {
            using (var f = Theme.Font(14))
                Theme.Text(g, pages[i].Title, f, new Rectangle(r.Left + Theme.Px(22), r.Top, r.Width - Theme.Px(30), r.Height), sel ? Theme.Bright : Theme.Fg, TextFormatFlags.VerticalCenter);
        };
        nav.Reset(pages.Count);
        nav.SelectionChanged += i => ShowPage(pages[i]);

        var titleBar = new Ctl { Dock = DockStyle.Top, Height = Theme.Px(74) };
        titleBar.Paint += (s, e) =>
        {
            if (current == null) return;
            using (var f = Theme.Bold(22)) Theme.Text(e.Graphics, current.Title, f, new Rectangle(0, Theme.Px(14), titleBar.Width, Theme.Px(30)), Theme.Bright, TextFormatFlags.Left);
            using (var f = Theme.Font(13)) Theme.Text(e.Graphics, current.Subtitle, f, new Rectangle(0, Theme.Px(46), titleBar.Width, Theme.Px(20)), Theme.Sub, TextFormatFlags.Left);
        };
        content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(Theme.Px(30), 0, Theme.Px(24), Theme.Px(10)) };
        var pageHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        content.Controls.Add(pageHost);
        content.Controls.Add(titleBar);
        content.Tag = pageHost;

        Controls.Add(content);
        Controls.Add(nav);
        Controls.Add(footer);
        Controls.Add(header);

        int idx = Math.Max(0, pages.FindIndex(p => p.Key == start || (start == "audio" && p.Key == "sound")));
        nav.Selected = idx;
        Load += delegate { ShowPage(pages[idx]); };
        Theme.Changed += delegate { foreach (var p in pages) p.Invalidate(true); };
    }

    void ShowPage(Page p)
    {
        if (current == p) return;
        var host = (Panel)content.Tag;
        if (current != null) { current.Hidden(); host.Controls.Remove(current); }
        current = p;
        Cursor = Cursors.WaitCursor;
        try { p.EnsureBuilt(); } catch (Exception e) { Page.Status("Could not open " + p.Title + ": " + e.Message, true); }
        Cursor = Cursors.Default;
        host.Controls.Add(p);
        content.Controls[1].Invalidate();
        p.Shown();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Program.WM_COPYDATA)
        {
            string msg = Program.ReadCopyData(ref m);
            string key = msg.StartsWith("page ") ? msg.Substring(5).Trim() : "";
            int i = pages.FindIndex(p => p.Key == key || (key == "audio" && p.Key == "sound"));
            if (i >= 0) nav.Selected = i;
            if (i >= 0) ShowPage(pages[i]);
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            return;
        }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
        {
            int d = (keyData & Keys.Shift) != 0 ? -1 : 1;
            int i = (pages.IndexOf(current) + d + pages.Count) % pages.Count;
            nav.Selected = i; ShowPage(pages[i]);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}

// small panel under the bar: sound or network
class PanelForm : Shell
{
    Page page;
    string kind;
    readonly Ctl footer;
    string statusText = "";

    public PanelForm(string kind, Point? anchor)
    {
        Text = Program.PanelTitle;
        TopMost = true; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        Point at = anchor ?? new Point(CursorScreen().Right - 8, CursorScreen().Top + 8);
        Theme.S = ScaleFor(at);
        Padding = new Padding(Theme.Px(16), Theme.Px(6), Theme.Px(10), 1);
        footer = new Ctl { Dock = DockStyle.Bottom, Height = Theme.Px(30) };
        footer.Paint += (s, e) =>
        {
            using (var f = Theme.Font(12))
            {
                Theme.Text(e.Graphics, statusText, f, new Rectangle(0, 0, footer.Width - Theme.Px(110), footer.Height), Theme.Sub, TextFormatFlags.VerticalCenter);
                Theme.Text(e.Graphics, "All settings", f, new Rectangle(footer.Width - Theme.Px(110), 0, Theme.Px(100), footer.Height), Theme.Accent, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            }
        };
        footer.MouseUp += (s, e) =>
        {
            if (e.X < footer.Width - Theme.Px(110)) return;
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--page " + (this.kind == "audio" ? "sound" : this.kind)) { UseShellExecute = false }); } catch { }
            Close();
        };
        footer.Cursor = Cursors.Hand;
        Controls.Add(footer);
        Page.Status = (t, err) => { statusText = t; footer.Invalidate(); };
        Switch(kind, at);
        Deactivate += delegate { Close(); };
    }

    void Switch(string k, Point at)
    {
        kind = k;
        if (page != null) { page.Hidden(); Controls.Remove(page); page.Dispose(); }
        page = k == "network" ? (Page)new NetworkPage(true) : new AudioPage(true);
        page.EnsureBuilt();
        Controls.Add(page);
        page.BringToFront();
        anchorAt = at;
        page.Content.ContentChanged += Fit;
        Fit();
        page.Shown();
    }

    Point anchorAt;
    void Fit()
    {
        var area = Screen.FromPoint(anchorAt).WorkingArea;
        int h = Math.Min(area.Height - Theme.Px(20), page.Content.ContentHeight + footer.Height + Padding.Vertical + Theme.Px(10));
        Size = new Size(Theme.Px(380), Math.Max(Theme.Px(160), h));
        Point at = anchorAt;
        int x = Math.Max(area.Left + 4, Math.Min(at.X - Width, area.Right - Width - 4));
        int y = Math.Max(area.Top + 4, Math.Min(at.Y + 6, area.Bottom - Height - 4));
        Location = new Point(x, y);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Program.WM_COPYDATA)
        {
            var parts = Program.ReadCopyData(ref m).Split(' ');
            string k = parts.Length > 1 ? parts[1] : "audio";
            if (k == kind) { Close(); return; }          // same panel again = toggle off
            Point at = Location;
            if (parts.Length > 2) { var xy = parts[2].Split(','); int x, y; if (xy.Length == 2 && int.TryParse(xy[0], out x) && int.TryParse(xy[1], out y)) at = new Point(x, y); }
            Switch(k, at);
            Activate();
            return;
        }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
