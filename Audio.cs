using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

public class AudioOutput
{
    public string Id, Name;
    public bool Enabled, Selected;
    public int Kind; // EndpointFormFactor: 1 speakers, 3 headphones, 4 microphone, 5 headset, 9 HDMI...
}

public class AudioApp
{
    public string Name, Path;
    public int Volume;
    public bool Muted;
}

// Volume of the default playback and recording device (Windows Core Audio).
public class Audio
{
    public static readonly Audio Speaker = new Audio(0), Microphone = new Audio(1);

    readonly int flow;
    Audio(int flow) { this.flow = flow; }

    public int Volume
    {
        get { float level; Open().GetMasterVolumeLevelScalar(out level); return (int)Math.Round(level * 100); }
        set { var none = Guid.Empty; Open().SetMasterVolumeLevelScalar(value / 100f, ref none); }
    }

    public bool Muted
    {
        get { bool muted; Open().GetMute(out muted); return muted; }
        set { var none = Guid.Empty; Open().SetMute(value, ref none); }
    }

    const int Active = 1, Disabled = 2;

    // Everything that can be used now, plus what is switched off in Windows. A TV shows up once HDMI is connected.
    public static List<AudioOutput> Outputs() { return Devices(0); }
    public static List<AudioOutput> Inputs() { return Devices(1); }

    static List<AudioOutput> Devices(int flow)
    {
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDeviceCollection found;
        devices.EnumAudioEndpoints(flow, Active | Disabled, out found);
        int count;
        found.GetCount(out count);
        var result = new List<AudioOutput>();
        for (int i = 0; i < count; i++)
        {
            IMMDevice device;
            found.Item(i, out device);
            var output = new AudioOutput { Name = Name(device), Kind = Kind(device) };
            int state;
            device.GetId(out output.Id);
            device.GetState(out state);
            output.Enabled = state == Active;
            result.Add(output);
        }
        if (result.Exists(o => o.Enabled))
        {
            IMMDevice current;
            string id;
            devices.GetDefaultAudioEndpoint(flow, 0, out current);
            current.GetId(out id);
            foreach (var output in result) output.Selected = output.Id == id;
        }
        return result;
    }

    // Windows has no public API for this; IPolicyConfig is what its own Sound page uses.
    public static void Select(AudioOutput output)
    {
        var policy = (IPolicyConfig)new PolicyConfigClient();
        if (!output.Enabled)
        {
            policy.SetEndpointVisibility(output.Id, true);
            for (int i = 0; !Outputs().Concat(Inputs()).Any(o => o.Id == output.Id && o.Enabled); i++)
            {
                if (i == 20) throw new IOException(Lang.T("{0} açılamadı.", output.Name));
                Thread.Sleep(100);
            }
        }
        for (int role = 0; role < 3; role++) policy.SetDefaultEndpoint(output.Id, role); // system, media, calls
    }

    // The Windows volume mixer: one entry per program that has opened the current output.
    public static List<AudioApp> Apps()
    {
        var apps = new List<AudioApp>();
        EachSession((name, path, volume) =>
        {
            if (apps.Exists(a => a.Name == name)) return; // a program may have several streams
            float level;
            bool muted;
            volume.GetMasterVolume(out level);
            volume.GetMute(out muted);
            apps.Add(new AudioApp { Name = name, Path = path, Volume = (int)Math.Round(level * 100), Muted = muted });
        });
        return apps.OrderBy(a => a.Name).ToList();
    }

    public static void SetAppVolume(string app, int percent)
    {
        var none = Guid.Empty;
        EachSession((name, path, volume) => { if (name == app) volume.SetMasterVolume(percent / 100f, ref none); });
    }

    public static void SetAppMuted(string app, bool muted)
    {
        var none = Guid.Empty;
        EachSession((name, path, volume) => { if (name == app) volume.SetMute(muted, ref none); });
    }

    static void EachSession(Action<string, string, ISimpleAudioVolume> visit)
    {
        IAudioSessionEnumerator sessions;
        ((IAudioSessionManager2)Speaker.Activate(typeof(IAudioSessionManager2))).GetSessionEnumerator(out sessions);
        int count;
        sessions.GetCount(out count);
        for (int i = 0; i < count; i++)
        {
            object found;
            sessions.GetSession(i, out found);
            var session = (IAudioSessionControl2)found;
            int state, id;
            session.GetState(out state);
            if (state == 2) continue; // expired
            string name, path = null;
            session.GetDisplayName(out name);
            session.GetProcessId(out id);
            if (session.IsSystemSoundsSession() == 0) name = Lang.T("Sistem sesleri");
            else
            {
                try
                {
                    using (var process = Process.GetProcessById(id))
                    {
                        string title = process.ProcessName;
                        try
                        {
                            path = process.MainModule.FileName;
                            var description = process.MainModule.FileVersionInfo.FileDescription;
                            if (!string.IsNullOrWhiteSpace(description)) title = description;
                        }
                        catch (Win32Exception) { } // runs as administrator: its process name has to do
                        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("@")) name = title;
                    }
                }
                catch (ArgumentException) { continue; } // the program has just closed
                catch (InvalidOperationException) { continue; }
            }
            visit(name, path, (ISimpleAudioVolume)found);
        }
    }

    static string Name(IMMDevice device)
    {
        return Property(device, "A45C254E-DF1C-4EFD-8020-67D146A850E0", 14, value => value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : Lang.T("Adsız aygıt"));
    }

    static int Kind(IMMDevice device)
    {
        return Property(device, "1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E", 0, value => value.Type == 19 ? (int)value.Pointer.ToInt64() : -1);
    }

    static T Property<T>(IMMDevice device, string set, int id, Func<PropVariant, T> read)
    {
        IPropertyStore store;
        device.OpenPropertyStore(0, out store);
        var key = new PropertyKey { Set = new Guid(set), Id = id };
        PropVariant value;
        store.GetValue(ref key, out value);
        try { return read(value); }
        finally { PropVariantClear(ref value); }
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);

    // Opened for every call, so it always follows the device that is the default now.
    IAudioEndpointVolume Open() { return (IAudioEndpointVolume)Activate(typeof(IAudioEndpointVolume)); }

    object Activate(Type type)
    {
        IMMDevice device;
        ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(flow, 0, out device);
        var id = type.GUID;
        object result;
        device.Activate(ref id, 23, IntPtr.Zero, out result);
        return result;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void OpenPropertyStore(int access, out IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        void GetCount(out int count);
        void Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out int count);
        void GetAt(int index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey { public Guid Set; public int Id; }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant { public short Type; short a, b, c; public IntPtr Pointer; IntPtr rest; }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] class PolicyConfigClient { }

    // Only the last two are used; the others hold their places in the COM table.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        void SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.Bool)] bool visible);
    }

    // The unused methods keep the order that COM needs, here and below.
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        void GetAudioSessionControl();
        void GetSimpleAudioVolume();
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        void GetState(out int state);
        void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetDisplayName();
        void GetIconPath();
        void SetIconPath();
        void GetGroupingParam();
        void SetGroupingParam();
        void RegisterAudioSessionNotification();
        void UnregisterAudioSessionNotification();
        void GetSessionIdentifier();
        void GetSessionInstanceIdentifier();
        void GetProcessId(out int id);
        [PreserveSig] int IsSystemSoundsSession(); // 0 = yes, 1 = no
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, ref Guid context);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out int count);
        void SetMasterVolumeLevel(float decibels, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float decibels);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(int channel, float decibels, ref Guid context);
        void SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
        void GetChannelVolumeLevel(int channel, out float decibels);
        void GetChannelVolumeLevelScalar(int channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
