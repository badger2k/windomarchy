// CursorHider: hides the mouse pointer after it has not moved for a while (like Hyprland's
// cursor:inactive_timeout) and shows it again on the next move or click. Off unless turned on in
// Windomarchy Settings (Windows page): settings.json keys "hide_cursor" (bool) and "hide_cursor_seconds".
// Mouse moves come from OmarchyHelper's WinEvent hook (Moved); the timer only runs while the feature is on.
// Hiding swaps the system cursors for an empty one; Windows' own cursor scheme is reloaded to show it again
// (also when OmarchyHelper exits, and at the next start if it ever exited while the cursor was hidden).
// Part of OmarchyHelper.
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class CursorHider
{
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern IntPtr CreateCursor(IntPtr inst, int x, int y, int w, int h, byte[] and, byte[] xor);
    [DllImport("user32.dll")] static extern bool SetSystemCursor(IntPtr cursor, uint id);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint ui, IntPtr pv, uint winIni);
    const uint SPI_SETCURSORS = 0x57;

    // every standard cursor: arrow, ibeam, wait, cross, up, size*, no, hand, app starting, help, pin, person
    static readonly uint[] Ids = { 32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651, 32671, 32672 };

    static bool enabled, hidden;
    static int seconds = 3, lastMove = Environment.TickCount;
    static Point hiddenAt, lastPos;
    static Timer timer;
    static readonly string marker = Path.Combine(Path.GetTempPath(), "OmarchyHelper.cursor-hidden");

    public static void Start()
    {
        if (File.Exists(marker)) Show();                 // left hidden by a previous run that was killed
        timer = new Timer { Interval = 250 };
        timer.Tick += delegate { Tick(); };
        Application.ApplicationExit += delegate { Show(); };
        AppDomain.CurrentDomain.ProcessExit += delegate { Show(); };
        LoadSettings();
    }

    // settings.json changed (OmarchyHelper watches it) or at start
    public static void LoadSettings()
    {
        if (timer == null) return;
        try
        {
            var s = HelperSettings.Load();
            enabled = HelperSettings.Flag(s, "hide_cursor", false);
            seconds = Math.Max(1, Math.Min(60, Json.Int(Json.Get(s, "hide_cursor_seconds"), 3)));
        }
        catch { enabled = false; }
        if (enabled) { lastMove = Environment.TickCount; timer.Start(); }
        else { timer.Stop(); Show(); }
    }

    // the mouse moved (UI thread)
    public static void Moved()
    {
        if (!enabled) return;
        lastMove = Environment.TickCount;
        if (hidden) Show();
    }

    static void Tick()
    {
        if (hidden)
        {
            // moves over OmarchyHelper's own windows are not reported by the hook, and clicks never are
            Point p;
            bool clicked = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;
            if (clicked || (GetCursorPos(out p) && p != hiddenAt)) { lastMove = Environment.TickCount; Show(); }
            return;
        }
        Point now;                                         // moves over our own bar widgets skip the hook
        if (GetCursorPos(out now) && now != lastPos) { lastPos = now; lastMove = Environment.TickCount; return; }
        if (unchecked(Environment.TickCount - lastMove) >= seconds * 1000) Hide();
    }

    static void Hide()
    {
        var and = new byte[32 * 4]; for (int i = 0; i < and.Length; i++) and[i] = 0xFF;   // fully transparent 32x32
        var xor = new byte[32 * 4];
        foreach (var id in Ids)
        {
            var c = CreateCursor(IntPtr.Zero, 0, 0, 32, 32, and, xor);           // SetSystemCursor takes ownership
            if (c != IntPtr.Zero) SetSystemCursor(c, id);
        }
        hidden = true;
        GetCursorPos(out hiddenAt);
        try { File.WriteAllText(marker, ""); } catch { }
    }

    static void Show()
    {
        if (!hidden && !File.Exists(marker)) return;
        SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0);   // reload the user's cursor scheme
        hidden = false;
        try { File.Delete(marker); } catch { }
    }
}
