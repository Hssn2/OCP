using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

public class Shortcut
{
    public int Modifiers; // as in ModifierKeys and RegisterHotKey: 1 Alt, 2 Ctrl, 4 Shift, 8 Win
    public int Key;       // virtual key code; 4, 5 and 6 are the middle, back and forward mouse buttons
    public bool On;
    public string Target;

    public string Id { get { return Modifiers + "-" + Key; } }
    public bool IsMouse { get { return Key >= 4 && Key <= 6; } }
}

// Opens a site, program, file or folder, runs a script or plays a sound when a key combination or mouse button is pressed anywhere in Windows.
public static class Shortcuts
{
    const string Path = @"Software\OCP\Shortcuts"; // value name: Shortcut.Id, data: "1 target" or "0 target"

    // Raised on the listening thread.
    public static event Action<string> Pressed;

    // Combinations that Windows refused because another program has them.
    public static readonly HashSet<string> Busy = new HashSet<string>();

    static Dispatcher listener;
    static readonly Dictionary<int, string> hotkeys = new Dictionary<int, string>();
    static readonly HookProc hookProc = OnMouse; // kept here so that it is not collected while Windows uses it
    static List<Shortcut> buttons = new List<Shortcut>();
    static IntPtr hook;
    static int swallowed;

    public static List<Shortcut> All()
    {
        var all = new List<Shortcut>();
        using (var key = Registry.CurrentUser.OpenSubKey(Path))
        {
            if (key == null) return all;
            foreach (var id in key.GetValueNames())
            {
                var data = key.GetValue(id) as string;
                var parts = id.Split('-');
                int modifiers, code;
                if (data == null || data.Length < 3 || parts.Length != 2 || !int.TryParse(parts[0], out modifiers) || !int.TryParse(parts[1], out code)) continue;
                all.Add(new Shortcut { Modifiers = modifiers, Key = code, On = data[0] == '1', Target = data.Substring(2) });
            }
        }
        return all;
    }

    public static void Save(Shortcut shortcut)
    {
        Registry.SetValue(@"HKEY_CURRENT_USER\" + Path, shortcut.Id, (shortcut.On ? "1 " : "0 ") + shortcut.Target);
        Listen(true);
    }

    public static void Remove(Shortcut shortcut)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Path, true)) if (key != null) key.DeleteValue(shortcut.Id, false);
        Listen(true);
    }

    // Has its own thread: a mouse hook on the panel's thread would make the pointer stutter whenever the panel is busy.
    public static void Listen(bool on)
    {
        if (listener == null)
        {
            var ready = new ManualResetEvent(false);
            var thread = new Thread(() =>
            {
                listener = Dispatcher.CurrentDispatcher;
                ComponentDispatcher.ThreadFilterMessage += OnHotkey;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.WaitOne();
        }
        listener.Invoke(new Action(() => Register(on ? All().Where(s => s.On).ToList() : new List<Shortcut>())));
    }

    static void Register(List<Shortcut> wanted)
    {
        const int noRepeat = 0x4000;
        foreach (var id in hotkeys.Keys) UnregisterHotKey(IntPtr.Zero, id);
        hotkeys.Clear();
        Busy.Clear();
        foreach (var shortcut in wanted.Where(s => !s.IsMouse))
        {
            int id = hotkeys.Count + 1;
            if (RegisterHotKey(IntPtr.Zero, id, shortcut.Modifiers | noRepeat, shortcut.Key)) hotkeys[id] = shortcut.Target;
            else Busy.Add(shortcut.Id);
        }
        buttons = wanted.Where(s => s.IsMouse).ToList();
        if (buttons.Count > 0 && hook == IntPtr.Zero)
        {
            hook = SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0); // WH_MOUSE_LL
            if (hook == IntPtr.Zero) foreach (var button in buttons) Busy.Add(button.Id);
        }
        else if (buttons.Count == 0 && hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }
    }

    static void OnHotkey(ref MSG message, ref bool handled)
    {
        string target;
        if (message.message == 0x0312 && hotkeys.TryGetValue(message.wParam.ToInt32(), out target)) Raise(target);
    }

    static IntPtr OnMouse(int code, IntPtr message, ref MouseEvent data)
    {
        int kind = message.ToInt32(), button = 0;
        if (kind == 0x0207 || kind == 0x0208) button = 4;                          // middle, down or up
        else if (kind == 0x020B || kind == 0x020C) button = 4 + (data.Data >> 16); // back 5, forward 6
        if (code >= 0 && button != 0)
        {
            if ((kind == 0x0208 || kind == 0x020C) && swallowed == button) { swallowed = 0; return (IntPtr)1; }
            if (kind == 0x0207 || kind == 0x020B)
            {
                int modifiers = (Down(0x12) ? 1 : 0) | (Down(0x11) ? 2 : 0) | (Down(0x10) ? 4 : 0) | (Down(0x5B) || Down(0x5C) ? 8 : 0);
                var match = buttons.Find(s => s.Key == button && s.Modifiers == modifiers);
                if (match != null)
                {
                    swallowed = button;
                    Raise(match.Target);
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, ref data);
    }

    static bool Down(int key) { return GetAsyncKeyState(key) < 0; }

    static void Raise(string target) { if (Pressed != null) Pressed(target); }

    // Call on the panel's thread, the sound player belongs to it.
    public static void Open(string target)
    {
        if (Regex.IsMatch(target, @"\.(mp3|wav|m4a|aac|wma|flac)$", RegexOptions.IgnoreCase) && File.Exists(target)) Play(target);
        else using (Process.Start(Command(target))) { }
    }

    public static ProcessStartInfo Command(string target)
    {
        // Windows itself opens a .ps1 in Notepad instead of running it.
        if (target.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
            return new ProcessStartInfo(Environment.SystemDirectory + @"\WindowsPowerShell\v1.0\powershell.exe", "-ExecutionPolicy Bypass -File \"" + target + "\"")
            {
                UseShellExecute = true,
                WorkingDirectory = new FileInfo(target).DirectoryName
            };
        return new ProcessStartInfo(target) { UseShellExecute = true };
    }

    // Raised on the panel's thread when a sound turns out to be unplayable.
    public static event Action<string, Exception> PlayFailed;

    static MediaPlayer player;
    static string playing;

    // Without a window, so the same shortcut also stops it.
    static void Play(string file)
    {
        if (player == null)
        {
            player = new MediaPlayer { Volume = 1 };
            player.MediaEnded += (s, e) => playing = null;
            player.MediaFailed += (s, e) =>
            {
                var failed = playing;
                playing = null;
                if (PlayFailed != null) PlayFailed(failed, e.ErrorException);
            };
        }
        bool stop = playing == file;
        player.Close();
        playing = null;
        if (stop) return;
        player.Open(new Uri(file));
        player.Play();
        playing = file;
    }

    // "youtube.com" would be looked for as a file, so sites get their https:// here.
    public static string Target(string typed)
    {
        typed = typed.Trim().Trim('"');
        if (typed == "") throw new ArgumentException(Lang.T("Ne açılacağını yaz ya da dosya seç: site, program, script, ses, video, klasör."));
        bool program = Regex.IsMatch(typed, @"\.(exe|lnk|bat|cmd|msc|cpl)$", RegexOptions.IgnoreCase);
        bool site = Regex.IsMatch(typed, @"^(localhost|[\w-]+(\.[\w-]+)+)(:\d+)?([/?#].*)?$");
        return site && !program && !File.Exists(typed) ? (typed.StartsWith("localhost") ? "http://" : "https://") + typed : typed;
    }

    // Why a combination cannot be used, or null: a shortcut must never take away a key that is needed for typing.
    public static string Problem(int modifiers, int key)
    {
        if (new Shortcut { Key = key }.IsMouse) return null;
        bool special = key >= 0x70 && key <= 0x87 || key >= 0xA6 && key <= 0xB7 || key == 0x2C || key == 0x13 || key == 0x91; // F1..F24, media, PrtSc, Pause, ScrLk
        if ((modifiers & ~4) == 0 && !special) return Lang.T("Bu tuş yazı yazarken lazım. Ctrl ya da Alt ile birlikte bas.");
        if ((modifiers & 3) == 3 && Types(modifiers, key)) return Lang.T("{0} AltGr ile karakter yazıyor, başka bir tuş seç.", Name(modifiers, key));
        return null;
    }

    static bool Types(int modifiers, int key)
    {
        const uint keepState = 4;
        var pressed = new byte[256];
        if ((modifiers & 1) != 0) pressed[0x12] = 0x80;
        if ((modifiers & 2) != 0) pressed[0x11] = 0x80;
        if ((modifiers & 4) != 0) pressed[0x10] = 0x80;
        var text = new StringBuilder(8);
        int length = ToUnicodeEx((uint)key, MapVirtualKey((uint)key, 0), pressed, text, text.Capacity, keepState, GetKeyboardLayout(0));
        return length < 0 || length > 0 && text[0] >= ' ';
    }

    static readonly Dictionary<int, string> Names = new Dictionary<int, string>
    {
        { 4, Lang.T("Orta tuş") }, { 5, Lang.T("Mouse geri") }, { 6, Lang.T("Mouse ileri") }, { 0x20, Lang.T("Boşluk") }, { 0x0D, "Enter" }, { 0x2C, "PrtSc" },
        { 0xA6, Lang.T("Geri") }, { 0xA7, Lang.T("İleri") }, { 0xA8, Lang.T("Yenile") }, { 0xA9, Lang.T("Durdur") }, { 0xAA, Lang.T("Ara") }, { 0xAB, Lang.T("Sık kullanılanlar") }, { 0xAC, Lang.T("Ana sayfa") },
        { 0xAD, Lang.T("Ses kapat") }, { 0xAE, Lang.T("Ses kıs") }, { 0xAF, Lang.T("Ses aç") }, { 0xB0, Lang.T("Sonraki parça") }, { 0xB1, Lang.T("Önceki parça") }, { 0xB2, Lang.T("Medya durdur") },
        { 0xB3, Lang.T("Oynat/Duraklat") }, { 0xB4, Lang.T("Posta") }, { 0xB5, Lang.T("Medya") }, { 0xB6, Lang.T("Bilgisayar") }, { 0xB7, Lang.T("Hesap makinesi") }
    };

    public static string Name(int modifiers, int key)
    {
        string name;
        if (!Names.TryGetValue(key, out name))
        {
            bool numberPad = key >= 0x60 && key <= 0x6F;
            char letter = (char)(MapVirtualKey((uint)key, 2) & 0x7FFF);
            name = letter > ' ' && !numberPad ? letter.ToString() : KeyInterop.KeyFromVirtualKey(key).ToString();
        }
        return ((modifiers & 8) != 0 ? "Win + " : "") + ((modifiers & 2) != 0 ? "Ctrl + " : "")
            + ((modifiers & 1) != 0 ? "Alt + " : "") + ((modifiers & 4) != 0 ? "Shift + " : "") + name;
    }

    delegate IntPtr HookProc(int code, IntPtr message, ref MouseEvent data);

    [StructLayout(LayoutKind.Sequential)]
    struct MouseEvent { public int X, Y, Data, Flags, Time; public IntPtr Extra; }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, int modifiers, int key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int kind, HookProc proc, IntPtr module, int thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, ref MouseEvent data);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint kind);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(int thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int ToUnicodeEx(uint key, uint scan, byte[] state, StringBuilder text, int size, uint flags, IntPtr layout);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
}
