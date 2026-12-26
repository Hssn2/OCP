using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

public class Display
{
    public string Name;
    public int Brightness; // percent, as read by Displays.Read
    public Action<int> Set;
    public Func<int> Get; // only for the built-in screen: asking a monitor again and again is too slow
}

public static class Displays
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }
    delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitor(IntPtr monitor);
    [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr monitor, uint value);

    [DllImport("user32.dll")] static extern int SetDisplayConfig(int paths, IntPtr path, int modes, IntPtr mode, int flags);
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(int flags, out int paths, out int modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(int flags, ref int paths, byte[] path, ref int modes, byte[] mode, out int topology);

    // Same choices as Win+P: 1 = PC screen only, 2 = duplicate, 4 = extend, 8 = second screen only.
    public static int Projection
    {
        get
        {
            const int savedForThisSetup = 4, pathSize = 72, modeSize = 64;
            int paths, modes, topology;
            Check(GetDisplayConfigBufferSizes(savedForThisSetup, out paths, out modes));
            Check(QueryDisplayConfig(savedForThisSetup, ref paths, new byte[paths * pathSize], ref modes, new byte[modes * modeSize], out topology));
            return topology;
        }
        set { Check(SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, value | 0x80)); }
    }

    // Only asks Windows whether the change would work (a second screen is connected); changes nothing.
    public static bool CanProject(int topology) { return SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, topology | 0x40) == 0; }

    static void Check(int error) { if (error != 0) throw new System.ComponentModel.Win32Exception(error); }

    static readonly object Gate = new object();
    static readonly List<IntPtr> open = new List<IntPtr>();

    // Slow (about 0.1 s per monitor): call off the UI thread.
    // shortcut: an external monitor with DDC/CI switched off is left out, list it as unsupported if that confuses anyone.
    public static List<Display> Read()
    {
        lock (Gate)
        {
            foreach (var handle in open) DestroyPhysicalMonitor(handle);
            open.Clear();
            return External().Concat(BuiltIn()).ToList();
        }
    }

    static List<Display> External()
    {
        var screens = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, dc, r, d) => { screens.Add(m); return true; }, IntPtr.Zero);
        var result = new List<Display>();
        foreach (var screen in screens)
        {
            uint count;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(screen, out count)) continue;
            var monitors = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(screen, count, monitors)) continue;
            foreach (var monitor in monitors)
            {
                var handle = monitor.Handle;
                open.Add(handle);
                uint min, current, max;
                // Monitors miss a request now and then.
                if (!GetMonitorBrightness(handle, out min, out current, out max) && !GetMonitorBrightness(handle, out min, out current, out max)) continue;
                if (max <= min) continue;
                result.Add(new Display
                {
                    Name = monitor.Description,
                    Brightness = (int)Math.Round((current - min) * 100.0 / (max - min)),
                    Set = percent =>
                    {
                        uint value = min + (uint)Math.Round(percent * (max - min) / 100.0);
                        lock (Gate)
                            if (!SetMonitorBrightness(handle, value) && !SetMonitorBrightness(handle, value))
                                throw new IOException(Lang.T("{0} parlaklık komutuna yanıt vermedi.", monitor.Description));
                    }
                });
            }
        }
        return result;
    }

    static List<Display> BuiltIn()
    {
        try
        {
            return Wmi("SELECT * FROM WmiMonitorBrightness WHERE Active = TRUE").Select(m => new Display
            {
                Name = Lang.T("Dizüstü ekranı"),
                Brightness = (byte)m["CurrentBrightness"],
                Get = () => (byte)Wmi("SELECT * FROM WmiMonitorBrightness WHERE Active = TRUE")
                    .First(now => (string)now["InstanceName"] == (string)m["InstanceName"])["CurrentBrightness"],
                Set = percent =>
                {
                    foreach (var methods in Wmi("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE"))
                        if ((string)methods["InstanceName"] == (string)m["InstanceName"])
                            methods.InvokeMethod("WmiSetBrightness", new object[] { 0u, (byte)percent });
                }
            }).ToList();
        }
        // Windows reports "not supported" when there is no built-in screen, or its lid is closed.
        catch (ManagementException) { return new List<Display>(); }
    }

    static List<ManagementObject> Wmi(string query)
    {
        using (var search = new ManagementObjectSearcher(@"root\wmi", query))
        using (var found = search.Get())
            return found.Cast<ManagementObject>().ToList();
    }
}

// Windows' own Night light. It has no API; this edits the registry data that its Settings page uses.
// Layout: header, "2A 06" + unix time, "2A 2B 0E" + body length, body, three zeros. Windows reacts only to a newer time.
public static class NightLight
{
    const string Root = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\";
    const string State = Root + @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";
    const string Settings = Root + @"default$windows.data.bluelightreduction.settings\windows.data.bluelightreduction.settings";
    const int Coldest = 6500, Warmest = 1200, DefaultStrength = 48;

    public static bool On
    {
        get { return IsOn(Body(Load(State))); }
        set { Save(State, WithOn(Body(Load(State)), value)); }
    }

    public static int Strength // percent, as in Windows Settings
    {
        get { return StrengthOf(Body(Load(Settings))); }
        set
        {
            var body = WithStrength(Body(Load(Settings)), value);
            // While the light is on, Windows leaves the screen as it is until it sees the preview that its own slider sends.
            if (On) Save(Settings, WithPreview(body));
            Save(Settings, body);
        }
    }

    public static bool IsOn(byte[] body) { return body[4] == 0x10 && body[5] == 0; }

    public static byte[] WithOn(byte[] body, bool on)
    {
        if (IsOn(body) == on) return body;
        return on ? Splice(body, 4, 0, 0x10, 0) : Splice(body, 4, 2);
    }

    // Field "CF 28" holds the colour temperature as a varint of twice the kelvins; it is missing until first changed.
    public static int StrengthOf(byte[] body)
    {
        int at = Find(body, 0xCF, 0x28);
        if (at < 0) return DefaultStrength;
        int kelvin = (body[at + 2] & 0x7F | body[at + 3] << 7) / 2;
        return Math.Max(0, Math.Min(100, (int)Math.Round((Coldest - kelvin) * 100.0 / (Coldest - Warmest))));
    }

    public static byte[] WithStrength(byte[] body, int percent)
    {
        int twice = 2 * (Coldest - (Coldest - Warmest) * percent / 100);
        var field = new byte[] { 0xCF, 0x28, (byte)(twice & 0x7F | 0x80), (byte)(twice >> 7) };
        int end = body.Length - 4;
        if (end > 4 && body[end] == 0xC2 && body[end + 1] == 0x46) body = Splice(body, end, 3); // a preview that was cut short
        int at = Find(body, 0xCF, 0x28);
        if (at >= 0) return Splice(body, at, 4, field);
        at = Find(body, 0xCA, 0x32);
        if (at < 0) throw Unknown();
        return Splice(body, at, 0, field);
    }

    // Field "C2 46" = 1, always the last one. Left on, it would light the screen even with night light off.
    public static byte[] WithPreview(byte[] body) { return Splice(body, body.Length - 1, 0, 0xC2, 0x46, 1); }

    public static byte[] Body(byte[] data)
    {
        if (data.Length < 24 || data[15] != 0x2A || data[16] != 0x2B || data[17] != 0x0E || data[18] > 0x7F
            || data.Length != 19 + data[18] + 3 || data[19] != 0x43 || data[20] != 0x42) throw Unknown();
        return data.Skip(19).Take(data[18]).ToArray();
    }

    public static byte[] Wrap(byte[] body, long unixTime)
    {
        var data = new List<byte> { 0x43, 0x42, 1, 0, 0x0A, 2, 1, 0, 0x2A, 6 };
        for (int i = 0; i < 5; i++) data.Add((byte)(unixTime >> 7 * i & 0x7F | (i < 4 ? 0x80u : 0u)));
        data.AddRange(new byte[] { 0x2A, 0x2B, 0x0E, (byte)body.Length });
        data.AddRange(body);
        data.AddRange(new byte[3]);
        return data.ToArray();
    }

    public static long TimeOf(byte[] data)
    {
        long time = 0;
        for (int i = 0; i < 5; i++) time |= (long)(data[10 + i] & 0x7F) << 7 * i;
        return time;
    }

    // Windows ignores a second change within the same second, so the time always moves on.
    // shortcut: a long drag runs up to a minute ahead of the clock, write less often if Windows' own slider then misses a change.
    public static long Next(long last, long now) { return Math.Max(last + 1, now); }

    static byte[] Load(string key)
    {
        var data = Registry.GetValue(key, "Data", null) as byte[];
        if (data == null) throw new IOException(Lang.T("Gece ışığı bu Windows'ta bulunamadı."));
        return data;
    }

    static void Save(string key, byte[] body)
    {
        Registry.SetValue(key, "Data", Wrap(body, Next(TimeOf(Load(key)), DateTimeOffset.UtcNow.ToUnixTimeSeconds())), RegistryValueKind.Binary);
    }

    static Exception Unknown() { return new InvalidDataException(Lang.T("Windows'un gece ışığı ayarı tanınmadı, değiştirilmedi.")); }

    static int Find(byte[] body, byte a, byte b)
    {
        for (int i = 4; i + 1 < body.Length; i++) if (body[i] == a && body[i + 1] == b) return i;
        return -1;
    }

    static byte[] Splice(byte[] body, int at, int remove, params byte[] insert)
    {
        return body.Take(at).Concat(insert).Concat(body.Skip(at + remove)).ToArray();
    }
}
