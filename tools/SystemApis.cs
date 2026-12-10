// SystemApis: sound devices and volume (Windows Core Audio), Wi-Fi (Native Wifi API) and the current
// network connection. Shared by OmarchyHelper (bar widgets) and OmarchySettings (panels).
// C# 5 / .NET Framework 4, ASCII only.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;

// ====================================================================== sound
public class AudioDevice
{
    public string Id, Name;
    public bool IsDefault;
}

public static class Audio
{
    public const int Output = 0, Input = 1;          // EDataFlow: eRender, eCapture

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigCo { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int prop, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int ch, float db, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(int ch, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(int ch, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(int ch, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    // Undocumented but stable since Windows 7: the only way to change the default device.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

    static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
    static PROPERTYKEY PKEY_Device_FriendlyName = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
    static Guid eventContext = Guid.Empty;

    static IMMDeviceEnumerator Enumerator() { return (IMMDeviceEnumerator)new MMDeviceEnumeratorCo(); }

    public static List<AudioDevice> Devices(int flow)
    {
        var result = new List<AudioDevice>();
        var en = Enumerator();
        string def = DefaultId(en, flow);
        IMMDeviceCollection col;
        if (en.EnumAudioEndpoints(flow, 1 /* DEVICE_STATE_ACTIVE */, out col) != 0) return result;
        int n; col.GetCount(out n);
        for (int i = 0; i < n; i++)
        {
            IMMDevice d;
            if (col.Item(i, out d) != 0) continue;
            string id; d.GetId(out id);
            result.Add(new AudioDevice { Id = id, Name = FriendlyName(d) ?? id, IsDefault = id == def });
            Marshal.ReleaseComObject(d);
        }
        Marshal.ReleaseComObject(col);
        Marshal.ReleaseComObject(en);
        return result;
    }

    static string DefaultId(IMMDeviceEnumerator en, int flow)
    {
        IMMDevice d;
        if (en.GetDefaultAudioEndpoint(flow, 1 /* eMultimedia */, out d) != 0) return null;
        string id; d.GetId(out id);
        Marshal.ReleaseComObject(d);
        return id;
    }

    static string FriendlyName(IMMDevice d)
    {
        IPropertyStore store;
        if (d.OpenPropertyStore(0 /* STGM_READ */, out store) != 0) return null;
        try
        {
            PROPVARIANT v;
            if (store.GetValue(ref PKEY_Device_FriendlyName, out v) != 0) return null;
            string s = v.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.p) : null;
            PropVariantClear(ref v);
            return s;
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    [Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolumeCallback { [PreserveSig] int OnNotify(IntPtr data); }

    // Follows the default output's volume and mute without polling: Windows calls back on every change.
    // Changed is raised on an audio thread (or the caller's, from Refresh). Call Refresh now and then to
    // follow a change of the default device; it does nothing when the default device is the same.
    public sealed class Watcher
    {
        public event Action Changed;
        public volatile int Volume = -1;
        public volatile bool Muted;
        IMMDeviceEnumerator en;
        IAudioEndpointVolume ep;
        string id;
        readonly Callback cb;

        public Watcher() { cb = new Callback(this); Refresh(); }

        public void Refresh()
        {
            IMMDevice d = null;
            try
            {
                if (en == null) en = Enumerator();
                string now = null;
                if (en.GetDefaultAudioEndpoint(Output, 1, out d) == 0) d.GetId(out now); else d = null;
                if (now == id && ep != null) return;
                Detach();
                id = now;
                if (d != null)
                {
                    object o; Guid iid = IID_IAudioEndpointVolume;
                    if (d.Activate(ref iid, 23, IntPtr.Zero, out o) == 0) { ep = (IAudioEndpointVolume)o; ep.RegisterControlChangeNotify(cb); }
                }
                Read();
            }
            catch { Detach(); Volume = -1; Raise(); }
            finally { if (d != null) Marshal.ReleaseComObject(d); }
        }

        void Read()
        {
            int v = -1; bool m = false;
            if (ep != null) { float f; if (ep.GetMasterVolumeLevelScalar(out f) == 0) v = (int)Math.Round(f * 100); ep.GetMute(out m); }
            Volume = v; Muted = m;
            Raise();
        }

        void Raise() { var c = Changed; if (c != null) c(); }

        void Detach()
        {
            if (ep == null) return;
            try { ep.UnregisterControlChangeNotify(cb); } catch { }
            Marshal.ReleaseComObject(ep);
            ep = null;
        }

        // AUDIO_VOLUME_NOTIFICATION_DATA: Guid context (16 bytes), BOOL muted, float master volume, ...
        sealed class Callback : IAudioEndpointVolumeCallback
        {
            readonly Watcher w;
            public Callback(Watcher w) { this.w = w; }
            public int OnNotify(IntPtr data)
            {
                if (data == IntPtr.Zero) return 0;
                w.Muted = Marshal.ReadInt32(data, 16) != 0;
                w.Volume = (int)Math.Round(BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(data, 20)), 0) * 100);
                w.Raise();
                return 0;
            }
        }
    }

    static IAudioEndpointVolume Endpoint(int flow)
    {
        var en = Enumerator();
        try
        {
            IMMDevice d;
            if (en.GetDefaultAudioEndpoint(flow, 1, out d) != 0) return null;
            object o; Guid iid = IID_IAudioEndpointVolume;
            int hr = d.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o);
            Marshal.ReleaseComObject(d);
            return hr == 0 ? (IAudioEndpointVolume)o : null;
        }
        finally { Marshal.ReleaseComObject(en); }
    }

    // volume 0..100, or -1 when there is no device
    public static int GetVolume(int flow)
    {
        var ep = Endpoint(flow);
        if (ep == null) return -1;
        try { float v; ep.GetMasterVolumeLevelScalar(out v); return (int)Math.Round(v * 100); }
        finally { Marshal.ReleaseComObject(ep); }
    }

    public static void SetVolume(int flow, int percent)
    {
        var ep = Endpoint(flow);
        if (ep == null) return;
        try { ep.SetMasterVolumeLevelScalar(Math.Max(0, Math.Min(100, percent)) / 100f, ref eventContext); }
        finally { Marshal.ReleaseComObject(ep); }
    }

    public static bool GetMute(int flow)
    {
        var ep = Endpoint(flow);
        if (ep == null) return false;
        try { bool m; ep.GetMute(out m); return m; }
        finally { Marshal.ReleaseComObject(ep); }
    }

    public static void SetMute(int flow, bool mute)
    {
        var ep = Endpoint(flow);
        if (ep == null) return;
        try { ep.SetMute(mute, ref eventContext); }
        finally { Marshal.ReleaseComObject(ep); }
    }

    public static void SetDefault(string id)
    {
        var pc = (IPolicyConfig)new PolicyConfigCo();
        try { for (int role = 0; role < 3; role++) pc.SetDefaultEndpoint(id, role); }   // console, multimedia, communications
        finally { Marshal.ReleaseComObject(pc); }
    }
}

// ====================================================================== Wi-Fi
public class WifiNetwork
{
    public string Ssid, Profile;
    public int Signal;               // 0..100
    public bool Secured, Connected, HasProfile, Connectable;
    public int Auth;                 // DOT11_AUTH_ALGORITHM
}

public static class Wifi
{
    [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern int WlanGetAvailableNetworkList(IntPtr handle, ref Guid iface, uint flags, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern int WlanScan(IntPtr handle, ref Guid iface, IntPtr ssid, IntPtr ie, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern int WlanDisconnect(IntPtr handle, ref Guid iface, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern int WlanConnect(IntPtr handle, ref Guid iface, ref WLAN_CONNECTION_PARAMETERS p, IntPtr reserved);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
    static extern int WlanSetProfile(IntPtr handle, ref Guid iface, uint flags, string xml, string security, bool overwrite, IntPtr reserved, out uint reason);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WLAN_CONNECTION_PARAMETERS
    {
        public int wlanConnectionMode;                 // 0 = wlan_connection_mode_profile
        [MarshalAs(UnmanagedType.LPWStr)] public string strProfile;
        public IntPtr pDot11Ssid, pDesiredBssidList;
        public int dot11BssType;                       // 1 = infrastructure
        public uint dwFlags;
    }

    public const int ERROR_ACCESS_DENIED = 5, ERROR_SERVICE_NOT_ACTIVE = 1062;

    // Status of the last call: 0 = ok, otherwise a Win32 error (5 = no location permission on Windows 11 24H2+,
    // 1062 = WLAN service not running / no Wi-Fi adapter).
    public static int LastError;

    static bool Open(out IntPtr h, out Guid iface)
    {
        iface = Guid.Empty; h = IntPtr.Zero;
        uint neg;
        LastError = WlanOpenHandle(2, IntPtr.Zero, out neg, out h);
        if (LastError != 0) return false;
        IntPtr list;
        LastError = WlanEnumInterfaces(h, IntPtr.Zero, out list);
        if (LastError != 0) { WlanCloseHandle(h, IntPtr.Zero); return false; }
        int n = Marshal.ReadInt32(list, 0);
        if (n > 0)
        {
            byte[] g = new byte[16];
            Marshal.Copy(IntPtr.Add(list, 8), g, 0, 16);
            iface = new Guid(g);
        }
        WlanFreeMemory(list);
        if (n == 0) { WlanCloseHandle(h, IntPtr.Zero); LastError = ERROR_SERVICE_NOT_ACTIVE; return false; }
        return true;
    }

    public static bool HasAdapter()
    {
        IntPtr h; Guid g;
        if (!Open(out h, out g)) return false;
        WlanCloseHandle(h, IntPtr.Zero);
        return true;
    }

    public static void Scan()
    {
        IntPtr h; Guid g;
        if (!Open(out h, out g)) return;
        WlanScan(h, ref g, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        WlanCloseHandle(h, IntPtr.Zero);
    }

    // Networks in range, strongest first, one entry per SSID (the connected / saved one wins).
    public static List<WifiNetwork> Networks()
    {
        var result = new List<WifiNetwork>();
        IntPtr h; Guid g;
        if (!Open(out h, out g)) return result;
        try
        {
            IntPtr list;
            LastError = WlanGetAvailableNetworkList(h, ref g, 0, IntPtr.Zero, out list);
            if (LastError != 0) return result;
            int n = Marshal.ReadInt32(list, 0);
            const int size = 628;
            for (int i = 0; i < n; i++)
            {
                IntPtr e = IntPtr.Add(list, 8 + i * size);
                int len = Marshal.ReadInt32(e, 512);
                byte[] ssid = new byte[Math.Max(0, Math.Min(32, len))];
                Marshal.Copy(IntPtr.Add(e, 516), ssid, 0, ssid.Length);
                int flags = Marshal.ReadInt32(e, 620);
                result.Add(new WifiNetwork
                {
                    Profile = Marshal.PtrToStringUni(e),
                    Ssid = Encoding.UTF8.GetString(ssid),
                    Connectable = Marshal.ReadInt32(e, 556) != 0,
                    Signal = Marshal.ReadInt32(e, 604),
                    Secured = Marshal.ReadInt32(e, 608) != 0,
                    Auth = Marshal.ReadInt32(e, 612),
                    Connected = (flags & 1) != 0,
                    HasProfile = (flags & 2) != 0
                });
            }
            WlanFreeMemory(list);
        }
        finally { WlanCloseHandle(h, IntPtr.Zero); }
        return result.Where(x => x.Ssid.Length > 0)
                     .GroupBy(x => x.Ssid)
                     .Select(gr => gr.OrderByDescending(x => x.Connected).ThenByDescending(x => x.HasProfile).ThenByDescending(x => x.Signal).First())
                     .OrderByDescending(x => x.Connected).ThenByDescending(x => x.Signal).ToList();
    }

    public static WifiNetwork Current()
    {
        return Networks().FirstOrDefault(x => x.Connected);
    }

    public static bool IsEnterprise(WifiNetwork n) { return n.Auth == 3 || n.Auth == 6 || n.Auth == 8 || n.Auth == 11; }

    // Connect to a network. password is needed only for a secured network without a saved profile.
    // Returns null on success, otherwise a message.
    public static string Connect(WifiNetwork n, string password)
    {
        IntPtr h; Guid g;
        if (!Open(out h, out g)) return "Wi-Fi is not available (error " + LastError + ").";
        try
        {
            string profile = n.Profile;
            if (!n.HasProfile || string.IsNullOrEmpty(profile))
            {
                if (IsEnterprise(n)) return "This is an enterprise network: connect once through the Windows Wi-Fi settings.";
                string auth, enc;
                switch (n.Auth)
                {
                    case 1: auth = "open"; enc = "none"; break;
                    case 4: auth = "WPAPSK"; enc = "TKIP"; break;
                    case 9: auth = "WPA3SAE"; enc = "AES"; break;
                    case 10: auth = "OWE"; enc = "AES"; break;
                    default: auth = "WPA2PSK"; enc = "AES"; break;
                }
                string name = SecurityElement.Escape(n.Ssid);
                var xml = new StringBuilder();
                xml.Append("<?xml version=\"1.0\"?><WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">");
                xml.Append("<name>" + name + "</name><SSIDConfig><SSID><name>" + name + "</name></SSID></SSIDConfig>");
                xml.Append("<connectionType>ESS</connectionType><connectionMode>auto</connectionMode><MSM><security>");
                xml.Append("<authEncryption><authentication>" + auth + "</authentication><encryption>" + enc + "</encryption><useOneX>false</useOneX></authEncryption>");
                if (auth != "open" && auth != "OWE")
                {
                    if (string.IsNullOrEmpty(password)) return "A password is needed.";
                    xml.Append("<sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>" + SecurityElement.Escape(password) + "</keyMaterial></sharedKey>");
                }
                xml.Append("</security></MSM></WLANProfile>");
                uint reason;
                int r = WlanSetProfile(h, ref g, 0, xml.ToString(), null, true, IntPtr.Zero, out reason);
                if (r != 0) return "Could not save the network (error " + r + ", reason " + reason + ").";
                profile = n.Ssid;
            }
            var p = new WLAN_CONNECTION_PARAMETERS { wlanConnectionMode = 0, strProfile = profile, dot11BssType = 1 };
            int c = WlanConnect(h, ref g, ref p, IntPtr.Zero);
            return c == 0 ? null : "Could not connect (error " + c + ").";
        }
        finally { WlanCloseHandle(h, IntPtr.Zero); }
    }

    public static void Disconnect()
    {
        IntPtr h; Guid g;
        if (!Open(out h, out g)) return;
        WlanDisconnect(h, ref g, IntPtr.Zero);
        WlanCloseHandle(h, IntPtr.Zero);
    }
}

// ====================================================================== connection summary
public class NetStatus
{
    public string Kind = "none";     // "wifi", "ethernet" or "none"
    public string Name = "";         // SSID or adapter name
    public int Signal;               // Wi-Fi only
    public string Address = "";
}

public static class Net
{
    // The adapter that carries the default route (has a gateway), Wi-Fi preferred for the signal level.
    public static NetStatus Status()
    {
        var s = new NetStatus();
        NetworkInterface best = null;
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties props;
            try { props = ni.GetIPProperties(); } catch { continue; }
            if (!props.GatewayAddresses.Any(gw => gw.Address != null && !gw.Address.ToString().StartsWith("0.") && gw.Address.ToString() != "::")) continue;
            if (best == null || ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) best = ni;
        }
        if (best == null) return s;
        s.Kind = best.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "wifi" : "ethernet";
        s.Name = best.Name;
        try
        {
            var a = best.GetIPProperties().UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            if (a != null) s.Address = a.Address.ToString();
        }
        catch { }
        if (s.Kind == "wifi")
        {
            var cur = Wifi.Current();
            if (cur != null) { s.Name = cur.Ssid; s.Signal = cur.Signal; }
            else s.Signal = 100;
        }
        return s;
    }
}
