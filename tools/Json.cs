// Json: read and pretty-print the komorebi / komorebi-bar config files (2-space indent, "key": value),
// keeping key order. Shared by OmarchyHelper and OmarchySettings. C# 5 / .NET Framework 4, ASCII only.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

public static class Json
{
    public static object Parse(string text)
    {
        var s = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 512 };
        return s.DeserializeObject(text);
    }

    public static Dictionary<string, object> ReadFile(string path)
    {
        return Parse(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
    }

    public static void WriteFile(string path, object value)
    {
        string text = Write(value) + "\n";
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }

    public static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }

    public static object Get(object o, string key)
    {
        var d = o as Dictionary<string, object>;
        object v;
        return d != null && d.TryGetValue(key, out v) ? v : null;
    }

    public static List<object> List(object o)
    {
        var l = new List<object>();
        var e = o as IEnumerable;
        if (e != null && !(o is string) && !(o is IDictionary)) foreach (var x in e) l.Add(x);
        return l;
    }

    public static int Int(object o, int fallback)
    {
        if (o == null) return fallback;
        try { return Convert.ToInt32(o, CultureInfo.InvariantCulture); } catch { return fallback; }
    }

    public static double Num(object o, double fallback)
    {
        if (o == null) return fallback;
        try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return fallback; }
    }

    public static bool Bool(object o, bool fallback) { return o is bool ? (bool)o : fallback; }

    public static string Write(object value)
    {
        var sb = new StringBuilder();
        WriteValue(sb, value, 0);
        return sb.ToString();
    }

    static void Indent(StringBuilder sb, int n) { sb.Append(' ', n * 2); }

    static void WriteValue(StringBuilder sb, object v, int depth)
    {
        if (v == null) { sb.Append("null"); return; }
        if (v is string) { WriteString(sb, (string)v); return; }
        if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
        if (v is int || v is long || v is short || v is byte || v is uint || v is ulong) { sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return; }
        if (v is decimal) { sb.Append(((decimal)v).ToString(CultureInfo.InvariantCulture)); return; }
        if (v is double || v is float)
        {
            double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            sb.Append(d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture));
            return;
        }
        var dict = v as IDictionary<string, object>;
        if (dict != null)
        {
            if (dict.Count == 0) { sb.Append("{}"); return; }
            sb.Append("{\n");
            int i = 0;
            foreach (var kv in dict)
            {
                Indent(sb, depth + 1);
                WriteString(sb, kv.Key);
                sb.Append(": ");
                WriteValue(sb, kv.Value, depth + 1);
                if (++i < dict.Count) sb.Append(',');
                sb.Append('\n');
            }
            Indent(sb, depth);
            sb.Append('}');
            return;
        }
        var list = v as IEnumerable;
        if (list != null)
        {
            var items = new List<object>();
            foreach (var x in list) items.Add(x);
            if (items.Count == 0) { sb.Append("[]"); return; }
            sb.Append("[\n");
            for (int i = 0; i < items.Count; i++)
            {
                Indent(sb, depth + 1);
                WriteValue(sb, items[i], depth + 1);
                if (i < items.Count - 1) sb.Append(',');
                sb.Append('\n');
            }
            Indent(sb, depth);
            sb.Append(']');
            return;
        }
        WriteString(sb, v.ToString());
    }

    static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}

// Settings for OmarchyHelper's own widgets (%LOCALAPPDATA%\OmarchyHelper\settings.json), written by OmarchySettings.
public static class HelperSettings
{
    public static string FilePath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmarchyHelper", "settings.json"); }
    }

    public static Dictionary<string, object> Load()
    {
        try { if (File.Exists(FilePath)) return Json.ReadFile(FilePath) ?? new Dictionary<string, object>(); }
        catch { }
        return new Dictionary<string, object>();
    }

    public static bool Flag(Dictionary<string, object> s, string key, bool fallback) { return Json.Bool(Json.Get(s, key), fallback); }

    public static void Save(Dictionary<string, object> s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
        Json.WriteFile(FilePath, s);
    }

    public static string ConfigHome
    {
        get
        {
            string home = Environment.GetEnvironmentVariable("KOMOREBI_CONFIG_HOME");
            return string.IsNullOrEmpty(home) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : home;
        }
    }

    // komorebi.bar*.json listed in komorebi.json's bar_configurations (fallback: komorebi.bar.json)
    public static List<string> BarConfigs()
    {
        var result = new List<string>();
        try
        {
            var k = Json.ReadFile(Path.Combine(ConfigHome, "komorebi.json"));
            foreach (var o in Json.List(Json.Get(k, "bar_configurations")))
            {
                string p = o as string;
                if (p == null) continue;
                p = System.Text.RegularExpressions.Regex.Replace(p, @"\$Env:(\w+)", m => Environment.GetEnvironmentVariable(m.Groups[1].Value) ?? "",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                p = Path.GetFullPath(Environment.ExpandEnvironmentVariables(p));
                if (File.Exists(p) && !result.Contains(p)) result.Add(p);
            }
        }
        catch { }
        if (result.Count == 0)
        {
            string d = Path.Combine(ConfigHome, "komorebi.bar.json");
            if (File.Exists(d)) result.Add(d);
        }
        return result;
    }
}

// OmarchyHelper's CPU, network and sound widgets have a place among komorebi-bar's own widgets: a
// placeholder Date widget reserves the room and OmarchyHelper draws the widget on top of it (found through
// UI Automation). The placeholder text is blank: U+2800 (blank Braille; komorebi-bar drops text that is only
// spaces and trims trailing ones) at both ends, spaces in between. The number of U+2800 tells the widgets
// apart; the spaces (finer steps) size the slot to the widget, so the gaps match komorebi-bar's own spacing.
// network is just two U+2800 (21.5 px); the others always have a space, which keeps them apart from the
// U+2800-only placeholders of earlier versions (told apart by length % 3).
public static class BarSlots
{
    public static readonly string[] Ids = { "cpu", "network", "sound" };
    static readonly double[] Widths = { 46, 22, 58 };            // logical px each widget draws ("42%", icon, "100%")
    static readonly int[] Marks = { 3, 2, 4 };                   // U+2800 characters per widget
    public const char Blank = '\u2800';

    // the placeholder text for a widget at the bar's font size (measured in komorebi-bar at 12.5 px:
    // U+2800 is 10.75 px wide, a space 7.5 px)
    public static string Text(string id, double fontSize)
    {
        int i = Array.IndexOf(Ids, id);
        double f = fontSize > 0 ? fontSize : 12.5;
        double rest = Widths[i] - Marks[i] * 0.86 * f;
        if (id == "network") return new string(Blank, 2);
        int spaces = Math.Max(1, (int)Math.Round(rest / (0.6 * f)));
        return Blank + new string(' ', spaces) + new string(Blank, Marks[i] - 1);
    }

    // the widget id of a placeholder text, or null
    public static string IdOfText(string s)
    {
        if (string.IsNullOrEmpty(s) || s[0] != Blank) return null;
        int marks = 0, spaces = 0;
        foreach (char c in s) { if (c == Blank) marks++; else if (c == ' ') spaces++; else return null; }
        if (spaces == 0) return marks == 2 ? "network" : marks >= 3 ? Ids[marks % 3] : null;   // >= 3: earlier versions
        if (s[s.Length - 1] != Blank) return null;
        int i = Array.IndexOf(Marks, marks);
        return i < 0 ? null : Ids[i];
    }

    // blank text made of U+2800 and spaces: a placeholder, possibly a broken or outdated one
    public static bool LooksLikePlaceholder(object entry)
    {
        var s = Json.Get(Json.Get(Json.Get(entry, "Date"), "format"), "Custom") as string;
        if (string.IsNullOrEmpty(s) || s.IndexOf(Blank) < 0) return false;
        foreach (char c in s) if (c != Blank && c != ' ') return false;
        return true;
    }

    // the widget id of a bar config entry ({"Date": {"format": {"Custom": "..."}}}), or null
    public static string IdOf(object entry)
    {
        var date = Json.Get(entry, "Date");
        return date == null ? null : IdOfText(Json.Get(Json.Get(date, "format"), "Custom") as string);
    }

    public static Dictionary<string, object> Entry(string id, double fontSize, bool enable)
    {
        return new Dictionary<string, object> { { "Date", new Dictionary<string, object> {
            { "enable", enable },
            { "format", new Dictionary<string, object> { { "Custom", Text(id, fontSize) } } },
            { "label_prefix", "None" } } } };
    }

    // settings.json key of the widget (kept in step with the bar configs)
    public static string Key(string id) { return id == "cpu" ? "bar_cpu" : id == "network" ? "bar_network" : "bar_volume"; }
}

// Calls back on the given context once a file has stopped changing for 200 ms (editors and our own writes
// often save in several steps). The folder must exist; it is created when missing.
public sealed class FileWatch : IDisposable
{
    readonly FileSystemWatcher watcher;
    readonly Timer debounce;

    public FileWatch(string path, SynchronizationContext context, Action changed)
    {
        string dir = Path.GetDirectoryName(path);
        Directory.CreateDirectory(dir);
        debounce = new Timer(delegate
        {
            if (context != null) context.Post(delegate { changed(); }, null); else changed();
        }, null, Timeout.Infinite, Timeout.Infinite);
        watcher = new FileSystemWatcher(dir, Path.GetFileName(path));
        watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
        FileSystemEventHandler h = delegate { debounce.Change(200, Timeout.Infinite); };
        watcher.Changed += h; watcher.Created += h; watcher.Deleted += h;
        watcher.Renamed += delegate { debounce.Change(200, Timeout.Infinite); };
        watcher.EnableRaisingEvents = true;
    }

    public void Dispose() { watcher.Dispose(); debounce.Dispose(); }
}
