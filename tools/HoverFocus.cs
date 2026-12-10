// HoverFocus: keeps Windows' own focus follows mouse ("Activate a window by hovering over it") switched on
// when that is the chosen mode. Something at sign-in (komorebi starting, most likely) switches it off again,
// so it is checked every few seconds (one cheap SystemParametersInfo call). Mode comes from settings.json
// "focus_follows_mouse": "windows" (default), "masir" or "off"; Windomarchy Settings (Windows page) writes it.
// Part of OmarchyHelper.
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class HoverFocus
{
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint ui, ref int pv, uint winIni);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint ui, IntPtr pv, uint winIni);
    const uint GET = 0x1000, SET = 0x1001, SET_ZORDER = 0x100D, SET_TIMEOUT = 0x2003, SAVE = 0x1 | 0x2;

    static Action<string> log = delegate { };
    static string mode = "windows";
    static Timer timer;

    public static void Start(Action<string> logger)
    {
        log = logger;
        timer = new Timer { Interval = 3000 };
        timer.Tick += delegate { Check(); };
        LoadSettings();
    }

    public static string Mode(System.Collections.Generic.Dictionary<string, object> s)
    {
        var m = Json.Get(s, "focus_follows_mouse") as string;
        return m == "masir" || m == "off" ? m : "windows";
    }

    // settings.json changed (OmarchyHelper watches it) or at start
    public static void LoadSettings()
    {
        if (timer == null) return;
        try { mode = Mode(HelperSettings.Load()); } catch { }
        timer.Enabled = mode == "windows";                 // nothing to watch in the other modes
        Check();
    }

    static void Check()
    {
        if (mode != "windows") return;
        try
        {
            int on = 0;
            SystemParametersInfo(GET, 0, ref on, 0);
            if (on != 0) return;
            SystemParametersInfo(SET, 0, new IntPtr(1), SAVE);
            SystemParametersInfo(SET_ZORDER, 0, IntPtr.Zero, SAVE);       // focus only, never bring to front
            SystemParametersInfo(SET_TIMEOUT, 0, new IntPtr(150), SAVE);   // crossing the gaps does nothing
            log("hover focus: was off, switched Windows' focus follows mouse back on");
        }
        catch { }
    }
}
