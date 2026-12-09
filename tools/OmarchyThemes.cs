// OmarchyThemes: the theme picker (Win+Ctrl+Shift+Space, like Omarchy's theme menu).
//
// Lists the themes from themes.json with a colour preview. Type to filter, Up/Down to choose,
// Enter or click to apply (runs Set-OmarchyTheme.ps1), Esc to close.
// Build: csc /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll OmarchyThemes.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

class ThemeInfo
{
    public string Slug, Title;
    public bool Light;
    public Color Bg, Fg, Accent;
    public Color[] Swatches;
}

class Picker : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);

    readonly List<ThemeInfo> themes;
    List<ThemeInfo> shown;
    readonly string current, dir;
    string filter = "";
    int sel, top;
    readonly Color bg, bgAlt, sel_, fg, muted, accent, border;
    Font font, small;
    float s = 1f;
    const int Rows = 12, RowH = 34, W = 520, HeaderH = 44, Pad = 2;
    bool applying;

    static Color Hex(string h) { return ColorTranslator.FromHtml(h); }

    public Picker(List<ThemeInfo> themes, string current, string dir, Dictionary<string, string> ui)
    {
        this.themes = themes; this.current = current; this.dir = dir;
        Func<string, string, Color> c = (k, d) => { string v; return Hex(ui.TryGetValue(k, out v) ? v : d); };
        bg = c("base_00", "#1c1b19"); bgAlt = c("base_01", "#232220"); sel_ = c("base_02", "#45413a");
        muted = c("base_03", "#6b655c"); fg = c("base_05", "#f0e4c5"); accent = c("base_0d", "#d4bd99");
        border = accent;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = bg;
        Text = "Omarchy themes";
        Filter();
        sel = Math.Max(0, shown.FindIndex(t => t.Slug == current));
        EnsureVisible();
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; }     // WS_EX_TOOLWINDOW: komorebi leaves it alone
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int v = 1; DwmSetWindowAttribute(Handle, 33, ref v, 4);                  // square corners
        s = DeviceDpi / 96f;
        font = new Font("JetBrainsMono NF", 14f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        small = new Font("JetBrainsMono NF", 12f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;          // open on the cursor's monitor
        int w = (int)(W * s), h = (int)((HeaderH + Rows * RowH + 8) * s);
        Bounds = new Rectangle(screen.Left + (screen.Width - w) / 2, screen.Top + (screen.Height - h) / 3, w, h);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // a process started by a hotkey daemon may not take focus on its own
        IntPtr fgw = GetForegroundWindow();
        uint other = GetWindowThreadProcessId(fgw, IntPtr.Zero), me = GetCurrentThreadId();
        if (other != me) AttachThreadInput(me, other, true);
        SetForegroundWindow(Handle); Activate(); Focus();
        if (other != me) AttachThreadInput(me, other, false);
    }

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if (!applying) Close(); }

    void Filter()
    {
        string f = filter.ToLowerInvariant();
        shown = themes.Where(t => f.Length == 0 || t.Title.ToLowerInvariant().Contains(f) || t.Slug.Contains(f)).ToList();
        if (sel >= shown.Count) sel = Math.Max(0, shown.Count - 1);
    }

    void EnsureVisible()
    {
        if (sel < top) top = sel;
        if (sel >= top + Rows) top = sel - Rows + 1;
        top = Math.Max(0, Math.Min(top, Math.Max(0, shown.Count - Rows)));
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.Enter: Apply(); return true;
            case Keys.Up: case Keys.Shift | Keys.Tab: MoveSel(-1); return true;
            case Keys.Down: case Keys.Tab: MoveSel(1); return true;
            case Keys.PageUp: MoveSel(-Rows); return true;
            case Keys.PageDown: MoveSel(Rows); return true;
            case Keys.Home: sel = 0; EnsureVisible(); Invalidate(); return true;
            case Keys.End: sel = Math.Max(0, shown.Count - 1); EnsureVisible(); Invalidate(); return true;
            case Keys.Back:
                if (filter.Length > 0) { filter = filter.Substring(0, filter.Length - 1); Filter(); sel = 0; top = 0; Invalidate(); }
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (char.IsLetterOrDigit(e.KeyChar) || e.KeyChar == ' ' || e.KeyChar == '-')
        {
            filter += e.KeyChar; Filter(); sel = 0; top = 0; Invalidate(); e.Handled = true;
        }
    }

    void MoveSel(int d)
    {
        if (shown.Count == 0) return;
        sel = Math.Max(0, Math.Min(shown.Count - 1, sel + d));
        EnsureVisible(); Invalidate();
    }

    int RowAt(Point p)
    {
        int y = p.Y - (int)(HeaderH * s);
        if (y < 0) return -1;
        int i = top + (int)(y / (RowH * s));
        return i < shown.Count ? i : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = RowAt(e.Location);
        if (i >= 0 && i != sel) { sel = i; Invalidate(); }
    }

    protected override void OnMouseClick(MouseEventArgs e) { if (RowAt(e.Location) >= 0) Apply(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        top = Math.Max(0, Math.Min(Math.Max(0, shown.Count - Rows), top - Math.Sign(e.Delta) * 3));
        sel = Math.Max(top, Math.Min(top + Rows - 1, sel));
        Invalidate();
    }

    void Apply()
    {
        if (shown.Count == 0 || applying) return;
        applying = true;
        var t = shown[sel];
        string script = Path.Combine(dir, "Set-OmarchyTheme.ps1");
        string pwsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"PowerShell\7\pwsh.exe");
        if (!File.Exists(pwsh)) pwsh = "pwsh.exe";
        var psi = new ProcessStartInfo(pwsh, "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -Theme " + t.Slug)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        try { Process.Start(psi); } catch (Exception ex) { MessageBox.Show(ex.Message, "Omarchy themes"); }
        Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(bg);
        int w = ClientSize.Width;
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;

        // header: prompt + filter
        var header = new Rectangle((int)(16 * s), 0, w - (int)(32 * s), (int)(HeaderH * s));
        string prompt = filter.Length == 0 ? "Theme" : filter;
        TextRenderer.DrawText(g, prompt, font, header, filter.Length == 0 ? muted : fg, flags);
        string count = shown.Count + "/" + themes.Count;
        TextRenderer.DrawText(g, count, small, header, muted, flags | TextFormatFlags.Right);
        using (var p = new Pen(sel_, Math.Max(1, s))) g.DrawLine(p, header.Left, header.Bottom - 1, header.Right, header.Bottom - 1);

        for (int r = 0; r < Rows && top + r < shown.Count; r++)
        {
            int i = top + r;
            var t = shown[i];
            var row = new Rectangle((int)(8 * s), (int)((HeaderH + 4 + r * RowH) * s), w - (int)(16 * s), (int)((RowH - 2) * s));
            if (i == sel) using (var b = new SolidBrush(sel_)) g.FillRectangle(b, row);
            if (t.Slug == current) using (var b = new SolidBrush(accent)) g.FillRectangle(b, row.Left, row.Top, Math.Max(3, (int)(3 * s)), row.Height);

            var text = new Rectangle(row.Left + (int)(14 * s), row.Top, row.Width / 2, row.Height);
            TextRenderer.DrawText(g, t.Title, font, text, i == sel ? fg : Blend(fg, bg, 0.2), flags);
            if (t.Light)
            {
                int tw = TextRenderer.MeasureText(g, t.Title, font, text.Size, flags).Width;
                TextRenderer.DrawText(g, "light", small, new Rectangle(text.Left + tw + (int)(10 * s), text.Top, (int)(60 * s), text.Height), muted, flags);
            }

            // preview: the theme's background with its colours on it
            int sw = (int)(16 * s), gap = (int)(4 * s), n = t.Swatches.Length;
            int pw = n * sw + (n - 1) * gap + (int)(12 * s);
            var prev = new Rectangle(row.Right - pw - (int)(8 * s), row.Top + (int)(5 * s), pw, row.Height - (int)(10 * s));
            using (var b = new SolidBrush(t.Bg)) g.FillRectangle(b, prev);
            using (var p = new Pen(Blend(t.Bg, t.Fg, 0.25))) g.DrawRectangle(p, prev);
            for (int k = 0; k < n; k++)
                using (var b = new SolidBrush(t.Swatches[k]))
                    g.FillRectangle(b, prev.Left + (int)(6 * s) + k * (sw + gap), prev.Top + (prev.Height - sw) / 2, sw, sw);
        }
        using (var p = new Pen(border, Math.Max(2, 2 * s))) g.DrawRectangle(p, 1, 1, w - 2, ClientSize.Height - 2);
    }

    static Color Blend(Color a, Color b, double t)
    {
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    // ------------------------------------------------------------------ entry
    [STAThread]
    static void Main()
    {
        bool created;
        using (var mutex = new Mutex(true, @"Local\OmarchyThemes.Picker", out created))
        {
            if (!created) return;                                              // already open
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string themesFile = File.Exists(Path.Combine(dir, "themes.json")) ? Path.Combine(dir, "themes.json")
                              : Path.Combine(dir, @"..\themes\themes.json");
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = (Dictionary<string, object>)json.DeserializeObject(File.ReadAllText(themesFile));
            var list = new List<ThemeInfo>();
            foreach (var kv in (Dictionary<string, object>)root["themes"])
            {
                var t = (Dictionary<string, object>)kv.Value;
                var c = (Dictionary<string, object>)t["colors"];
                Func<string, Color> col = k => Hex((string)c[k]);
                object light;
                list.Add(new ThemeInfo
                {
                    Slug = kv.Key, Title = (string)t["title"],
                    Light = t.TryGetValue("light", out light) && light is bool && (bool)light,
                    Bg = col("background"), Fg = col("foreground"), Accent = col("accent"),
                    Swatches = new[] { col("foreground"), col("accent"), col("color1"), col("color2"), col("color3"), col("color4"), col("color5"), col("color6") }
                });
            }
            list.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));

            string current = "";
            string state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"OmarchyTheme\current.json");
            if (File.Exists(state))
            {
                var m = Regex.Match(File.ReadAllText(state), "\"theme\"\\s*:\\s*\"([^\"]+)\"");
                if (m.Success) current = m.Groups[1].Value;
            }

            // the picker wears the current theme: read it from the bar's colours
            var ui = new Dictionary<string, string>();
            string bar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "komorebi.bar.json");
            if (File.Exists(bar))
                foreach (Match m in Regex.Matches(File.ReadAllText(bar), "\"(base_0[0-9a-f])\"\\s*:\\s*\"(#[0-9a-fA-F]{6})\""))
                    ui[m.Groups[1].Value] = m.Groups[2].Value;

            Application.Run(new Picker(list, current, dir, ui));
        }
    }
}
