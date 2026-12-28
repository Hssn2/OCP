using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Microsoft.Win32;
using Windows.Devices.Enumeration;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

// Razer's Bluetooth vendor protocol, written down in docs/protokoller.md.
public class RazerMouse : DpiMouse
{
    // shortcut: 14000 is the DeathAdder V2 X limit, make it per-model when another mouse is used.
    const int Max = 14000;
    public override int MaxDpi { get { return Max; } }
    public override int DpiStep { get { return 50; } }

    static readonly Guid Service = new Guid("52401523-F97C-7F90-0E7F-6C6F4E36DB1C");
    static readonly Guid Write = new Guid("52401524-F97C-7F90-0E7F-6C6F4E36DB1C");
    static readonly Guid Notify = new Guid("52401525-F97C-7F90-0E7F-6C6F4E36DB1C");
    static readonly byte[] GetStages = { 0x0B, 0x84, 0x01, 0x00 };
    static readonly byte[] SetStages = { 0x0B, 0x04, 0x01, 0x00 };
    static readonly byte[] GetBattery = { 0x05, 0x81, 0x00, 0x01 };
    static readonly SemaphoreSlim Gate = new SemaphoreSlim(1);
    static byte lastId = 0x30;

    public override Task<string> Name()
    {
        return Task.Run(() =>
        {
            using (var search = new ManagementObjectSearcher("SELECT Name FROM Win32_PointingDevice WHERE Name LIKE '%Razer%'"))
            using (var found = search.Get())
                return (found.Cast<ManagementObject>().Select(m => (string)m["Name"]).FirstOrDefault() ?? "Mouse").Replace("Razer ", ""); // the full name does not fit
        });
    }

    // Table layout: [active id][count] then per stage [id][x lo][x hi][y lo][y hi][0][marker].
    static Task<byte[]> ReadTable() { return Exchange(GetStages, new byte[0]); }

    // The raw level is 0..255; checked against the standard Bluetooth battery service (raw 30 = 11%).
    public override async Task<int?> Battery() { return (await Exchange(GetBattery, new byte[0]))[0] * 100 / 255; }

    public override async Task<int> Dpi() { return ActiveDpi(await ReadTable()); }

    public static int ActiveDpi(byte[] table)
    {
        int at = ActiveOffset(table);
        return table[at + 1] | table[at + 2] << 8;
    }

    // Changes only the active stage; the other stages stay as they are.
    public override async Task<int> SetDpi(int dpi)
    {
        await Exchange(SetStages, WithActiveDpi(await ReadTable(), dpi));
        return ActiveDpi(await ReadTable());
    }

    public static byte[] WithActiveDpi(byte[] table, int dpi)
    {
        if (dpi < MinDpi || dpi > Max) throw new ArgumentOutOfRangeException("dpi");
        int at = ActiveOffset(table), count = table[1];
        var result = new byte[38];
        Array.Copy(table, result, Math.Min(table.Length, 2 + count * 7));
        result[0] = table[at];
        result[at + 1] = result[at + 3] = (byte)dpi;
        result[at + 2] = result[at + 4] = (byte)(dpi >> 8);

        // The mouse wants all five stages; the hidden ones are not reported, so repeat the last with free ids.
        int last = 2 + (count - 1) * 7;
        byte id = Enumerable.Range(0, count).Max(i => table[2 + i * 7]);
        for (int i = count; i < 5; i++)
        {
            Array.Copy(result, last, result, 2 + i * 7, 7);
            result[2 + i * 7] = ++id;
        }
        return result;
    }

    static int ActiveOffset(byte[] table)
    {
        // The final marker byte is sometimes missing, hence the +1.
        if (table.Length < 2 || table[1] < 1 || table[1] > 5 || table.Length + 1 < 2 + table[1] * 7)
            throw new InvalidDataException(Lang.T("Mouse beklenmeyen bir DPI tablosu gönderdi."));
        for (int i = 0; i < table[1]; i++)
            if (table[2 + i * 7] == table[0]) return 2 + i * 7;
        throw new InvalidDataException(Lang.T("Mouse'un etkin DPI kademesi bulunamadı."));
    }

    // False for a paired mouse that is switched off or left elsewhere.
    public override async Task<bool> Connected()
    {
        foreach (var each in await DeviceInformation.FindAllAsync(GattDeviceService.GetDeviceSelectorFromUuid(Service)).AsTask())
        {
            using (var service = await GattDeviceService.FromIdAsync(each.Id).AsTask())
            {
                if (service == null) return true; // in use by another program, so it is there
                using (var device = await BluetoothLEDevice.FromIdAsync(service.Session.DeviceId.Id).AsTask())
                    if (device != null && device.ConnectionStatus == BluetoothConnectionStatus.Connected) return true;
            }
        }
        return false;
    }

    static async Task<byte[]> Exchange(byte[] key, byte[] payload)
    {
        await Gate.WaitAsync();
        try
        {
            var found = await DeviceInformation.FindAllAsync(GattDeviceService.GetDeviceSelectorFromUuid(Service)).AsTask();
            if (found.Count == 0) throw new IOException(Lang.T("Bluetooth ile bağlı Razer mouse bulunamadı."));
            var service = await GattDeviceService.FromIdAsync(found[0].Id).AsTask();
            // Null while another program (Razer Synapse) is talking to the mouse, usually for a moment.
            for (int i = 0; service == null && i < 5; i++)
            {
                await Task.Delay(400);
                service = await GattDeviceService.FromIdAsync(found[0].Id).AsTask();
            }
            if (service == null) throw new IOException(Lang.T("Mouse'u şu an başka bir program kullanıyor, tekrar dene."));
            using (service)
            {
                return await Exchange(await Characteristic(service, Write), await Characteristic(service, Notify), key, payload);
            }
        }
        finally { Gate.Release(); }
    }

    static async Task<GattCharacteristic> Characteristic(GattDeviceService service, Guid id)
    {
        var result = await service.GetCharacteristicsForUuidAsync(id).AsTask();
        if (result.Status != GattCommunicationStatus.Success || result.Characteristics.Count == 0)
            throw new IOException(Lang.T("Mouse yanıt vermiyor ({0}).", result.Status));
        return result.Characteristics[0];
    }

    static async Task<byte[]> Exchange(GattCharacteristic write, GattCharacteristic notify, byte[] key, byte[] payload)
    {
        byte id = ++lastId;
        byte[] header = null;
        var body = new List<byte>();
        var done = new TaskCompletionSource<bool>();
        Windows.Foundation.TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs> onData = (s, e) =>
        {
            var data = e.CharacteristicValue.ToArray();
            lock (body)
            {
                if (header != null) body.AddRange(data);
                else if (data.Length >= 8 && data[0] == id && (data[7] == 2 || data[7] == 3 || data[7] == 5)) header = data;
                else return;
                if (header[7] != 2 || body.Count >= header[1]) done.TrySetResult(header[7] == 2);
            }
        };
        notify.ValueChanged += onData;
        try
        {
            Check(await notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask());
            var head = new byte[] { id, (byte)payload.Length, 0, 0 }.Concat(key).ToArray();
            Check(await write.WriteValueAsync(head.AsBuffer(), GattWriteOption.WriteWithResponse).AsTask());
            for (int i = 0; i < payload.Length; i += 20)
                Check(await write.WriteValueAsync(payload.Skip(i).Take(20).ToArray().AsBuffer(), GattWriteOption.WriteWithResponse).AsTask());
            if (await Task.WhenAny(done.Task, Task.Delay(3000)) != done.Task) throw new IOException(Lang.T("Mouse zamanında yanıt vermedi."));
            if (!done.Task.Result) throw new IOException(Lang.T("Mouse komutu reddetti."));
            lock (body) return body.Take(header[1]).ToArray();
        }
        finally { notify.ValueChanged -= onData; }
    }

    static void Check(GattCommunicationStatus status)
    {
        if (status != GattCommunicationStatus.Success) throw new IOException(Lang.T("Mouse ile iletişim kurulamadı ({0}).", status));
    }
}

public static class WindowsMouse
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint flags);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, int[] value, uint flags);
    const uint SaveAndNotify = 3;

    public static int Speed // 1..20
    {
        get { return Forms.SystemInformation.MouseSpeed; }
        set { Check(SystemParametersInfo(0x71, 0, (IntPtr)value, SaveAndNotify)); }
    }

    public static int ScrollLines
    {
        get { return Forms.SystemInformation.MouseWheelScrollLines; }
        set { Set(0x69, (uint)value); }
    }

    public static int DoubleClickMs
    {
        get { return Forms.SystemInformation.DoubleClickTime; }
        set { Set(0x20, (uint)value); }
    }

    public static bool Acceleration
    {
        get { var v = new int[3]; Check(SystemParametersInfo(0x03, 0, v, 0)); return v[2] != 0; }
        set { Check(SystemParametersInfo(0x04, 0, value ? new[] { 6, 10, 1 } : new int[3], SaveAndNotify)); }
    }

    public static void Set(uint action, uint value) { Check(SystemParametersInfo(action, value, IntPtr.Zero, SaveAndNotify)); }

    static void Check(bool ok) { if (!ok) throw new System.ComponentModel.Win32Exception(); }
}

public class Popup
{
    public readonly Window Window;
    readonly TextBox dpiText;
    readonly Slider dpiSlider, speed, scroll, doubleClick, repeatSpeed, repeatDelay;
    public const string OwnKey = @"HKEY_CURRENT_USER\Software\OCP";
    readonly UniformGrid presets, projection;
    readonly StackPanel dpiPanel;
    readonly CheckBox acceleration, night;
    readonly StackPanel screens, nightPanel;
    readonly Slider nightStrength;
    readonly TextBlock status, mouseName;
    readonly Button shortcutKeys, updateNow;
    readonly Modules modules;
    public readonly Chat Chat;
    Settings settings;
    readonly TextBox shortcutTarget;
    Shortcut newShortcut;
    bool choosingKeys, pickingFile;
    DpiMouse mouse;
    int savedDpi, wantedDpi; // 0 when unknown
    bool loading;
    DateTime hiddenAt, editedAt, updateCheckedAt;
    Version newVersion, toldVersion;
    string shownTheme;
    readonly Dictionary<string, string> shownDevices = new Dictionary<string, string>();
    readonly Dictionary<string, Action<AudioApp>> shownApps = new Dictionary<string, Action<AudioApp>>();
    readonly Dictionary<Slider, Func<int>> liveScreens = new Dictionary<Slider, Func<int>>();
    readonly DispatcherTimer updates = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
    readonly DispatcherTimer watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer live = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };

    T Find<T>(string name) { return (T)Window.FindName(name); }

    public Popup()
    {
        Window = Lang.Load("Popup.xaml");
        dpiText = Find<TextBox>("DpiText");
        dpiSlider = Find<Slider>("DpiSlider");
        presets = Find<UniformGrid>("Presets");
        dpiPanel = Find<StackPanel>("DpiPanel");
        acceleration = Find<CheckBox>("Acceleration");
        status = Find<TextBlock>("Status");
        mouseName = Find<TextBlock>("MouseName");

        ApplyTheme(); // modules on the desktop show before the panel does
        modules = new Modules(Window);
        var meters = new Meters(Window, modules);
        Chat = new Chat(Window, modules, () =>
        {
            var dialog = new OpenFileDialog { Title = Lang.T("Hangi dosyalar gönderilsin?"), Multiselect = true };
            return ShowPicker(dialog) ? dialog.FileNames : new string[0];
        }, question =>
        {
            pickingFile = true; // the panel stays open behind the question too
            try { return Ask(question, Forms.MessageBoxButtons.YesNo, Forms.MessageBoxIcon.Question) == Forms.DialogResult.Yes; }
            finally { pickingFile = false; }
        }) { Open = () => { if (!Window.IsVisible) Toggle(); } };
        watch.Tick += async (s, e) =>
        {
            watch.Stop();
            ApplyTheme();
            modules.KeepPins();
            try { await meters.Sample(); } catch (Exception) { } // an adapter that just vanished, tried again at the next tick
            watch.Start();
        };
        watch.Start();
        Find<Button>("OpenSettings").Click += (s, e) => OpenSettings();

        updateNow = Find<Button>("UpdateNow");
        updateNow.Click += async (s, e) => await Try(CheckUpdate);
        Find<Button>("UpdateInstall").Click += async (s, e) => await InstallUpdate();
        ShowUpdate();
        updates.Tick += async (s, e) =>
        {
            if (!updateNow.IsEnabled || (DateTime.UtcNow - updateCheckedAt).TotalDays < 1) return;
            try { await CheckUpdate(); } catch (Exception) { } // offline: tried again at the next tick
        };
        updates.Start();

        // Logarithmic, so that everyday values are not squeezed into the first few pixels.
        OnSettled(dpiSlider, () => ShowDpiText(mouse.RoundDpi(DpiMouse.MinDpi * Math.Pow(2, dpiSlider.Value))), () => ApplyDpi(wantedDpi));
        dpiText.KeyDown += (s, e) => { if (e.Key == Key.Enter) CommitDpiText(); };
        dpiText.LostKeyboardFocus += (s, e) => CommitDpiText();
        foreach (Button preset in presets.Children)
        {
            int value = int.Parse((string)preset.Content);
            preset.Click += async (s, e) => { ShowDpi(mouse.RoundDpi(value)); await ApplyDpi(wantedDpi); };
        }

        speed = WindowsSlider("Speed", "", v => WindowsMouse.Speed = v);
        scroll = WindowsSlider("Scroll", "", v => WindowsMouse.ScrollLines = v);
        doubleClick = WindowsSlider("DoubleClick", " ms", v => WindowsMouse.DoubleClickMs = v);
        OnToggled(acceleration, on => WindowsMouse.Acceleration = on);
        repeatSpeed = WindowsSlider("RepeatSpeed", "", v => WindowsKeyboard.RepeatSpeed = v);
        repeatDelay = WindowsSlider("RepeatDelay", " ms", v => WindowsKeyboard.RepeatDelayMs = v);

        shortcutKeys = Find<Button>("ShortcutKeys");
        shortcutTarget = Find<TextBox>("ShortcutTarget");
        shortcutKeys.Click += async (s, e) => await Try(() => { ChooseKeys(true); return Task.FromResult(0); });
        Window.PreviewKeyDown += OnChooseKey;
        Window.PreviewMouseDown += OnChooseButton;
        Find<Button>("ShortcutPick").Click += (s, e) => PickTarget();
        Find<Button>("ShortcutAdd").Click += (s, e) => AddShortcut();
        shortcutTarget.KeyDown += (s, e) => { if (e.Key == Key.Enter) AddShortcut(); };
        ShowShortcuts();

        screens = Find<StackPanel>("Screens");
        nightPanel = Find<StackPanel>("NightPanel");
        night = Find<CheckBox>("Night");
        nightStrength = Find<Slider>("NightStrength");
        OnToggled(night, on => NightLight.On = on);
        OnMoved(nightStrength, Find<TextBlock>("NightStrengthText"), v => Task.Run(() => { NightLight.Strength = v; System.Threading.Thread.Sleep(150); }));
        foreach (var name in new[] { "Speaker", "Microphone" })
        {
            var audio = AudioFor(name);
            OnMoved(Find<Slider>(name), Find<TextBlock>(name + "Text"), v => { audio.Volume = v; return Task.FromResult(0); });
            OnToggled(Find<ToggleButton>(name + "Mute"), muted => audio.Muted = muted);
        }

        Find<Button>("VideoFly").Click += async (s, e) => await Try(FlyVideo);
        OnMoved(Find<Slider>("VideoSize"), Find<TextBlock>("VideoSizeText"), v => ChangeVideo("VideoSize", v, FlyingVideo.Resize));
        OnMoved(Find<Slider>("VideoOpacity"), Find<TextBlock>("VideoOpacityText"), v => ChangeVideo("VideoOpacity", v, FlyingVideo.Fade));
        var corners = Find<UniformGrid>("VideoCorners").Children;
        for (int i = 0; i < corners.Count; i++)
        {
            int corner = i;
            ((Button)corners[i]).Click += async (s, e) => await Try(async () =>
            {
                await ChangeVideo("VideoCorner", corner, FlyingVideo.Corner);
                await LoadVideo();
            });
        }
        Find<Button>("VideoKey").Click += (s, e) => ChooseVideoKey();

        Find<Button>("SoundSettings").Click += async (s, e) => await Try(() => { Process.Start("ms-settings:sound"); return Task.FromResult(0); });

        foreach (var name in new[] { "MouseSection", "KeyboardSection", "ShortcutSection", "ScreenSection", "SoundSection", "SystemSection", "NetworkSection", "ChatSection", "VideoSection" })
        {
            var section = Find<ToggleButton>(name);
            section.IsChecked = (Registry.GetValue(OwnKey, name, null) as int? ?? 1) != 0;
            RoutedEventHandler remember = (s, e) => Registry.SetValue(OwnKey, name, section.IsChecked == true ? 1 : 0);
            section.Checked += remember;
            section.Unchecked += remember;
        }
        projection = Find<UniformGrid>("Projection");
        for (int i = 0; i < projection.Children.Count; i++)
        {
            int topology = 1 << i;
            ((Button)projection.Children[i]).Click += async (s, e) => await Try(async () =>
            {
                await Task.Run(() => Displays.Projection = topology);
                await LoadScreens();
            });
        }

        live.Tick += async (s, e) =>
        {
            live.Stop();
            // Opening the panel has already reported lasting problems; a device that just vanished is gone by the next tick.
            try { await FollowWindows(); } catch (Exception) { }
            if (Window.IsVisible) live.Start();
        };
        Window.IsVisibleChanged += (s, e) => { if (Window.IsVisible) return; live.Stop(); ChooseKeys(false); };
        Window.Deactivated += (s, e) => { if (pickingFile || settings != null && settings.Window.IsVisible) return; hiddenAt = DateTime.UtcNow; Window.Hide(); };
        Window.KeyDown += (s, e) => { if (e.Key == Key.Escape) Window.Hide(); };
        Window.SizeChanged += (s, e) => Place();
    }

    // The panel stays open next to it, so that every change can be seen.
    public void OpenSettings()
    {
        if (settings == null)
        {
            settings = new Settings(modules, Window.Resources, ApplyTheme);
            settings.Window.Owner = Window;
            settings.Window.IsVisibleChanged += (s, e) => { if (!settings.Window.IsVisible && Window.IsVisible) Window.Activate(); };
        }
        var area = SystemParameters.WorkArea;
        settings.Window.Width = Math.Min(settings.Window.Width, area.Width - 24);
        settings.Window.Height = Math.Min(settings.Window.Height, area.Height - 24);
        double beside = Window.Left - settings.Window.Width - 12;
        settings.Window.Left = beside >= area.Left ? beside : area.Left + (area.Width - settings.Window.Width) / 2;
        settings.Window.Top = Math.Max(area.Top, area.Bottom - settings.Window.Height - 12);
        settings.Window.Show();
        settings.Window.Activate();
    }

    void Place()
    {
        var area = SystemParameters.WorkArea;
        Window.MaxHeight = area.Height - 24;
        Window.Left = area.Right - Window.ActualWidth - 12;
        Window.Top = area.Bottom - Window.ActualHeight - 12;
    }

    // While choosing, the existing shortcuts are off, so that pressing one shows its keys instead of running it.
    void ChooseKeys(bool on)
    {
        if (choosingKeys == on) return;
        choosingKeys = on;
        Shortcuts.Listen(!on);
        ShowNewShortcut();
    }

    void ShowNewShortcut()
    {
        shortcutKeys.Content = choosingKeys ? Lang.T("Şimdi tuşlara bas… (Esc: vazgeç)")
            : newShortcut == null ? Lang.T("Tuş seç") : Shortcuts.Name(newShortcut.Modifiers, newShortcut.Key);
        shortcutKeys.Tag = choosingKeys ? "selected" : null;
    }

    void OnChooseKey(object sender, KeyEventArgs e)
    {
        if (!choosingKeys) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.DeadCharProcessed ? e.DeadCharProcessedKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        var alone = new[] { Key.LeftCtrl, Key.RightCtrl, Key.LeftAlt, Key.RightAlt, Key.LeftShift, Key.RightShift, Key.LWin, Key.RWin, Key.None };
        if (e.IsRepeat || alone.Contains(key)) return;
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) ChooseKeys(false);
        else Choose(KeyInterop.VirtualKeyFromKey(key));
    }

    void OnChooseButton(object sender, MouseButtonEventArgs e)
    {
        if (!choosingKeys) return;
        if (e.ChangedButton == MouseButton.Left || e.ChangedButton == MouseButton.Right) { ChooseKeys(false); return; }
        e.Handled = true;
        Choose(e.ChangedButton == MouseButton.Middle ? 4 : e.ChangedButton == MouseButton.XButton1 ? 5 : 6);
    }

    async void Choose(int key)
    {
        await Try(() =>
        {
            int modifiers = (int)Keyboard.Modifiers;
            var problem = Shortcuts.Problem(modifiers, key);
            if (problem != null) throw new ArgumentException(problem);
            newShortcut = new Shortcut { Modifiers = modifiers, Key = key, On = true };
            ChooseKeys(false);
            shortcutTarget.Focus();
            return Task.FromResult(0);
        });
    }

    void PickTarget()
    {
        // A .lnk stays itself, because it can carry arguments for its program.
        var dialog = new OpenFileDialog { Title = Lang.T("Kısayol neyi açsın?"), DereferenceLinks = false };
        if (ShowPicker(dialog)) shortcutTarget.Text = dialog.FileName;
        shortcutTarget.Focus();
        shortcutTarget.CaretIndex = shortcutTarget.Text.Length;
    }

    // The panel must not close because the dialog has the focus. It may be closed already, when a module on the desktop asks.
    bool ShowPicker(OpenFileDialog dialog)
    {
        pickingFile = true;
        try { return (Window.IsVisible ? dialog.ShowDialog(Window) : dialog.ShowDialog()) == true; }
        finally { pickingFile = false; }
    }

    async void AddShortcut()
    {
        await Try(() =>
        {
            if (newShortcut == null) throw new ArgumentException(Lang.T("Önce \"Tuş seç\"e basıp tuşları seç."));
            newShortcut.Target = Shortcuts.Target(shortcutTarget.Text);
            var replaced = Shortcuts.All().Find(s => s.Id == newShortcut.Id);
            Shortcuts.Save(newShortcut);
            if (Shortcuts.Busy.Contains(newShortcut.Id))
            {
                if (replaced == null) Shortcuts.Remove(newShortcut); else Shortcuts.Save(replaced);
                throw new ArgumentException(Lang.T("{0} başka bir programda kullanılıyor, başka tuş seç.", Shortcuts.Name(newShortcut.Modifiers, newShortcut.Key)));
            }
            newShortcut = null;
            shortcutTarget.Text = "";
            ShowNewShortcut();
            ShowShortcuts();
            return Task.FromResult(0);
        });
    }

    void ShowShortcuts()
    {
        var list = Find<StackPanel>("ShortcutList");
        list.Children.Clear();
        foreach (var each in Shortcuts.All())
        {
            var shortcut = each;
            var name = Shortcuts.Name(shortcut.Modifiers, shortcut.Key);
            var target = new TextBlock { Text = shortcut.Target == FlyingVideo.Command ? Lang.T("Videoyu uçur / sayfasına döndür") : shortcut.Target, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            target.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var text = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            text.Children.Add(new TextBlock { Text = name });
            text.Children.Add(target);
            var box = new CheckBox { Content = text, IsChecked = shortcut.On, ToolTip = shortcut.Target };
            AutomationProperties.SetName(box, name + ", " + shortcut.Target);
            OnToggled(box, on =>
            {
                shortcut.On = on;
                Shortcuts.Save(shortcut);
                if (Shortcuts.Busy.Contains(shortcut.Id)) throw new IOException(Lang.T("{0} şu an başka bir programda kullanılıyor.", name));
            });
            var icon = Icon("\uE74D"); // delete
            icon.Margin = new Thickness(0);
            var remove = new Button { Content = icon, Width = 28, Margin = new Thickness(8, 0, 0, 0), ToolTip = Lang.T("Kısayolu sil") };
            AutomationProperties.SetName(remove, name + ", " + remove.ToolTip);
            remove.Click += async (s, e) => await Try(() => { Shortcuts.Remove(shortcut); ShowShortcuts(); return Task.FromResult(0); });
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(box);
            list.Children.Add(row);
        }
    }

    Slider WindowsSlider(string name, string unit, Action<int> apply)
    {
        var slider = Find<Slider>(name);
        var text = Find<TextBlock>(name + "Text");
        slider.ValueChanged += (s, e) => text.Text = (int)slider.Value + unit;
        OnSettled(slider, () => { }, () => Try(() => { apply((int)slider.Value); return Task.FromResult(0); }));
        return slider;
    }

    static Audio AudioFor(string name) { return name == "Speaker" ? Audio.Speaker : Audio.Microphone; }

    // Not Click: screen readers toggle a box without clicking it.
    void OnToggled(ToggleButton box, Action<bool> apply)
    {
        RoutedEventHandler toggled = async (s, e) =>
        {
            if (loading) return;
            editedAt = DateTime.UtcNow;
            await Try(() => { apply(box.IsChecked == true); return Task.FromResult(0); });
        };
        box.Checked += toggled;
        box.Unchecked += toggled;
    }

    // Applies while dragging. Monitors are slow, so values that arrive during a write are merged into the next one.
    void OnMoved(Slider slider, TextBlock text, Func<int, Task> apply)
    {
        bool busy = false, moved = false;
        slider.ValueChanged += async (s, e) =>
        {
            text.Text = Lang.Percent((int)slider.Value);
            if (loading) return;
            editedAt = DateTime.UtcNow;
            moved = true;
            if (busy) return;
            busy = true;
            while (moved)
            {
                moved = false;
                int value = (int)slider.Value;
                await Try(() => apply(value));
            }
            editedAt = DateTime.UtcNow;
            busy = false;
        };
    }

    // Waits for the button release: changing the pointer speed mid-drag makes the slider jump.
    void OnSettled(Slider slider, Action changed, Func<Task> settled)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        slider.ValueChanged += (s, e) =>
        {
            if (loading) return;
            editedAt = DateTime.UtcNow;
            changed();
            timer.Stop();
            timer.Start();
        };
        timer.Tick += async (s, e) =>
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed) return;
            timer.Stop();
            await settled();
        };
    }

    void ShowDpiText(int dpi)
    {
        wantedDpi = dpi;
        dpiText.Text = dpi == 0 ? "?" : dpi.ToString();
        foreach (Button preset in presets.Children) preset.Tag = (string)preset.Content == dpiText.Text ? "selected" : null;
    }

    void ShowDpi(int dpi)
    {
        ShowDpiText(dpi);
        if (dpi != 0) Load(() => dpiSlider.Value = Math.Log(dpi / (double)DpiMouse.MinDpi, 2));
    }

    void Load(Action set)
    {
        loading = true;
        try { set(); } finally { loading = false; }
    }

    async void CommitDpiText()
    {
        int typed;
        if (!int.TryParse(dpiText.Text, out typed)) { ShowDpi(wantedDpi); return; }
        if (typed == wantedDpi) return;
        ShowDpi(mouse.RoundDpi(typed));
        await ApplyDpi(wantedDpi);
    }

    async Task ApplyDpi(int dpi)
    {
        await Try(async () =>
        {
            savedDpi = await mouse.SetDpi(dpi);
            if (savedDpi != dpi) throw new IOException(Lang.T("Mouse {0} DPI'da kaldı.", savedDpi));
        });
        // Leave the panel alone if the user has picked another value meanwhile.
        if (wantedDpi == dpi && savedDpi != dpi) ShowDpi(savedDpi);
    }

    Task Try(Func<Task> action)
    {
        status.Text = "";
        status.Visibility = Visibility.Collapsed;
        return Attempt(action);
    }

    // Keeps earlier errors on screen, for sections that load side by side.
    async Task Attempt(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e)
        {
            status.Text += (status.Text == "" ? "" : "\n") + e.Message;
            status.Visibility = Visibility.Visible;
        }
    }

    public async void Toggle()
    {
        // Clicking the tray icon has already closed the popup through Deactivated.
        if (Window.IsVisible || (DateTime.UtcNow - hiddenAt).TotalMilliseconds < 300) { Window.Hide(); return; }
        LoadWindowsMouse();
        ApplyTheme();
        dpiPanel.IsEnabled = false;
        Window.Show();
        Place();
        Window.Activate();
        await Try(() => Task.WhenAll(Attempt(LoadMouse), Attempt(LoadKeyboard), Attempt(LoadScreens), Attempt(LoadNight), Attempt(LoadAudio), Attempt(LoadVideo)));
        if (Window.IsVisible) live.Start();
    }

    public event Action<string, string> UpdateFound; // title, text

    async Task CheckUpdate()
    {
        Find<TextBlock>("UpdateText").Text = Lang.T("Denetleniyor…");
        updateNow.IsEnabled = false;
        try
        {
            newVersion = await Update.Check();
            updateCheckedAt = DateTime.UtcNow;
        }
        finally { ShowUpdate(); }
        if (newVersion == null || newVersion.Equals(toldVersion)) return;
        toldVersion = newVersion;
        if (!Window.IsVisible && UpdateFound != null) UpdateFound(Lang.T("OCP {0} hazır", newVersion), Lang.T("Güncellemek için tıkla."));
    }

    // On top of other windows, because the panel is usually closed. "No" is the default, in case the user is typing just then.
    static Forms.DialogResult Ask(string text, Forms.MessageBoxButtons buttons, Forms.MessageBoxIcon icon)
    {
        using (var top = new Forms.Form { TopMost = true })
            return Forms.MessageBox.Show(top, text, "OCP", buttons, icon, buttons == Forms.MessageBoxButtons.YesNo ? Forms.MessageBoxDefaultButton.Button2 : Forms.MessageBoxDefaultButton.Button1);
    }

    void ShowUpdate()
    {
        var current = Update.Current.ToString(3);
        var hint = Lang.T("Güncellemeleri denetle (sende {0} var)", current);
        Find<TextBlock>("UpdateText").Text = newVersion != null || updateCheckedAt == default(DateTime) ? "" : Lang.T("{0} güncel", current);
        Find<Border>("UpdateBar").Visibility = newVersion != null ? Visibility.Visible : Visibility.Collapsed;
        Find<TextBlock>("UpdateTitle").Text = Lang.T("OCP {0} hazır", newVersion);
        Find<TextBlock>("UpdateAbout").Text = Lang.T("Sende {0} var. OCP yeniden açılır: ayarların kalır, sohbetler silinir.", current);
        updateNow.ToolTip = hint;
        AutomationProperties.SetName(updateNow, hint);
        updateNow.IsEnabled = true;
    }

    async Task InstallUpdate()
    {
        if (!updateNow.IsEnabled) return;
        var about = Find<TextBlock>("UpdateAbout");
        about.Text = Lang.T("İndiriliyor…");
        updateNow.IsEnabled = Find<Button>("UpdateInstall").IsEnabled = false;
        try { await Update.Install(newVersion); }
        catch (Exception e) { about.Text = Lang.T("Güncellenemedi: {0}", e.Message); }
        updateNow.IsEnabled = Find<Button>("UpdateInstall").IsEnabled = true;
    }

    // Never pull a slider away from the user, or back to a value that is still being written.
    bool Editing { get { return Mouse.LeftButton == MouseButtonState.Pressed || (DateTime.UtcNow - editedAt).TotalSeconds < 1; } }

    // Shows changes made elsewhere (Settings, volume keys, night light schedule...) while the panel is open.
    async Task FollowWindows()
    {
        if (Editing) return;
        ApplyTheme();
        LoadWindowsMouse();
        await LoadNight();
        await LoadAudio();
        await LoadVideo();
        LoadProjection();
        foreach (var screen in liveScreens.ToList())
        {
            int brightness = await Task.Run(screen.Value);
            if (Editing) return;
            Load(() => screen.Key.Value = brightness);
        }
    }

    void LoadWindowsMouse()
    {
        Load(() =>
        {
            speed.Value = WindowsMouse.Speed;
            scroll.Value = WindowsMouse.ScrollLines;
            doubleClick.Value = WindowsMouse.DoubleClickMs;
            acceleration.IsChecked = WindowsMouse.Acceleration;
            repeatSpeed.Value = WindowsKeyboard.RepeatSpeed;
            repeatDelay.Value = WindowsKeyboard.RepeatDelayMs;
        });
    }

    static int? VideoSetting(string name) { return Registry.GetValue(OwnKey, name, null) as int?; }

    public async Task FlyVideo()
    {
        await Task.Run(() =>
        {
            var flying = FlyingVideo.Find();
            if (flying != IntPtr.Zero) RememberVideo(flying);
            FlyingVideo.Toggle(PlaceVideo);
        });
        await LoadVideo();
    }

    // As it was when it went back to its page, also when the user had moved it by hand. At first that is up to the browser.
    static void PlaceVideo(IntPtr video)
    {
        int? size = VideoSetting("VideoSize"), corner = VideoSetting("VideoCorner"), opacity = VideoSetting("VideoOpacity");
        if (size != null) FlyingVideo.Resize(video, size.Value);
        if (corner >= 0) FlyingVideo.Corner(video, corner.Value);
        else FlyingVideo.MoveTo(video, Registry.GetValue(OwnKey, "VideoPlace", null) as string);
        if (opacity != null && opacity != 100) FlyingVideo.Fade(video, opacity.Value);
    }

    static void RememberVideo(IntPtr video)
    {
        Registry.SetValue(OwnKey, "VideoSize", FlyingVideo.Size(video));
        Registry.SetValue(OwnKey, "VideoCorner", FlyingVideo.CornerOf(video));
        Registry.SetValue(OwnKey, "VideoPlace", FlyingVideo.Place(video));
    }

    // Also without a video in the air: then it is for the next one.
    static Task ChangeVideo(string setting, int value, Action<IntPtr, int> change)
    {
        Registry.SetValue(OwnKey, setting, value);
        return Task.Run(() =>
        {
            var video = FlyingVideo.Find();
            if (video != IntPtr.Zero) change(video, value);
        });
    }

    async Task LoadVideo()
    {
        if (!modules.All.Find(m => m.Id == "Video").On) return;
        var video = await Task.Run(() => FlyingVideo.Find());
        bool flying = video != IntPtr.Zero;
        Find<TextBlock>("VideoFlyText").Text = flying ? Lang.T("Videoyu sayfasına döndür") : Lang.T("Videoyu uçur");
        Find<Button>("VideoFly").Tag = flying ? "selected" : null;
        int size = flying ? FlyingVideo.Size(video) : VideoSetting("VideoSize") ?? 25, opacity = flying ? FlyingVideo.Opacity(video) : VideoSetting("VideoOpacity") ?? 100;
        Load(() =>
        {
            Find<Slider>("VideoSize").Value = size;
            Find<Slider>("VideoOpacity").Value = opacity;
        });
        // Lit only while it really is there; before the flight it is where it will go.
        int? inCorner = flying ? FlyingVideo.CornerOf(video) : VideoSetting("VideoCorner");
        var corners = Find<UniformGrid>("VideoCorners").Children;
        for (int i = 0; i < corners.Count; i++) ((Button)corners[i]).Tag = inCorner == i ? "selected" : null;
    }

    // Fills in the shortcuts module; the user only presses the keys and "Ekle".
    void ChooseVideoKey()
    {
        var shortcuts = modules.All.Find(m => m.Id == "Shortcut");
        shortcuts.On = shortcuts.Items.Find(i => i.Id == "New").On = true;
        modules.Save();
        Find<ToggleButton>("ShortcutSection").IsChecked = true;
        shortcutTarget.Text = FlyingVideo.Command;
        shortcutKeys.BringIntoView();
        ChooseKeys(true);
    }

    async Task LoadMouse()
    {
        DpiMouse found = null;
        foreach (var brand in DpiMouse.Brands)
            if (found == null && await brand.Connected()) found = brand;
        dpiPanel.Visibility = found == null || found.MaxDpi == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (found == null)
        {
            ShowDevice("Mouse", await InputDevice.Mouse());
            return;
        }
        mouse = found;
        mouseName.Text = await mouse.Name();
        if (mouse.MaxDpi > 0)
        {
            Load(() => dpiSlider.Maximum = Math.Log(mouse.MaxDpi / (double)DpiMouse.MinDpi, 2));
            savedDpi = await mouse.Dpi();
            ShowDpi(savedDpi);
            dpiPanel.IsEnabled = true;
        }
        ShowBattery("Mouse", await mouse.Battery());
    }

    async Task LoadKeyboard()
    {
        ShowDevice("Keyboard", await InputDevice.Keyboard());
    }

    void ShowDevice(string section, InputDevice device)
    {
        Find<TextBlock>(section + "Name").Text = device != null ? device.Name : section == "Mouse" ? "Mouse" : Lang.T("Klavye");
        ShowBattery(section, device == null ? null : device.Battery);
    }

    void LoadProjection()
    {
        projection.Visibility = Displays.CanProject(4) ? Visibility.Visible : Visibility.Collapsed;
        int now = Displays.Projection;
        for (int i = 0; i < projection.Children.Count; i++)
            ((Button)projection.Children[i]).Tag = now == 1 << i ? "selected" : null;
    }

    TextBlock Icon(string glyph) { return new TextBlock { Text = glyph, Style = (Style)Window.FindResource("Icon") }; }

    async Task LoadScreens()
    {
        LoadProjection();
        var found = await Task.Run(() => Displays.Read());
        screens.Children.Clear();
        liveScreens.Clear();
        foreach (var each in found)
        {
            var display = each;
            var value = new TextBlock { Style = (Style)Window.FindResource("Value") };
            var row = new DockPanel();
            row.Children.Add(value);
            row.Children.Add(new TextBlock { Text = display.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            var slider = new Slider { Style = (Style)Window.FindResource("Percent") };
            var icon = Icon("\uE706"); // brightness
            icon.Width = 26;
            icon.Margin = new Thickness(0, 0, 10, 0);
            icon.TextAlignment = TextAlignment.Center;
            var control = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            control.Children.Add(icon);
            control.Children.Add(slider);
            AutomationProperties.SetName(slider, Lang.T("{0} parlaklığı", display.Name));
            OnMoved(slider, value, v => Task.Run(() => display.Set(v)));
            value.Text = Lang.Percent(0);
            Load(() => slider.Value = display.Brightness);
            screens.Children.Add(row);
            screens.Children.Add(control);
            if (display.Get != null) liveScreens[slider] = display.Get;
        }
    }

    Task LoadNight()
    {
        bool on = NightLight.On;
        int strength = NightLight.Strength;
        Load(() =>
        {
            night.IsChecked = on;
            nightStrength.Value = strength;
        });
        nightPanel.IsEnabled = true;
        return Task.FromResult(0);
    }

    async Task LoadAudio()
    {
        ShowDevices("Outputs", Audio.Outputs());
        ShowDevices("Inputs", Audio.Inputs());
        foreach (var name in new[] { "Speaker", "Microphone" })
        {
            var panel = Find<StackPanel>(name + "Panel");
            var text = Find<TextBlock>(name + "Text");
            try
            {
                int volume = AudioFor(name).Volume;
                bool muted = AudioFor(name).Muted;
                Load(() =>
                {
                    Find<Slider>(name).Value = volume;
                    Find<ToggleButton>(name + "Mute").IsChecked = muted;
                });
                text.Text = Lang.Percent(volume);
                panel.IsEnabled = true;
            }
            catch (COMException e)
            {
                panel.IsEnabled = false;
                if (e.ErrorCode != unchecked((int)0x80070490)) throw; // element not found
                text.Text = Lang.T("aygıt yok");
            }
        }
        if (Find<StackPanel>("SoundItemApps").Visibility == Visibility.Visible) await LoadApps();
    }

    async Task LoadApps()
    {
        var found = Find<StackPanel>("SpeakerPanel").IsEnabled ? await Task.Run(() => Audio.Apps()) : new List<AudioApp>();
        if (Editing && shownApps.Count > 0) return;
        if (!shownApps.Keys.SequenceEqual(found.Select(a => a.Name)))
        {
            var apps = Find<StackPanel>("Apps");
            apps.Children.Clear();
            shownApps.Clear();
            foreach (var app in found) AddApp(apps, app);
        }
        Load(() => { foreach (var app in found) shownApps[app.Name](app); });
    }

    void AddApp(StackPanel apps, AudioApp app)
    {
        var name = app.Name;
        var value = new TextBlock { Style = (Style)Window.FindResource("Value"), Text = Lang.Percent(0) };
        var title = new DockPanel();
        title.Children.Add(value);
        var picture = ProgramIcon(app.Path);
        title.Children.Add(picture == null ? (UIElement)Icon("\uE770")
            : new Image { Source = picture, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) });
        title.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });

        var mute = new ToggleButton { Content = "\uE767", Tag = "\uE74F", ToolTip = Lang.T("Sesi kapat / aç") };
        AutomationProperties.SetName(mute, Lang.T("{0} sesini kapat", name));
        OnToggled(mute, muted => Audio.SetAppMuted(name, muted));
        var slider = new Slider { Style = (Style)Window.FindResource("Percent") };
        AutomationProperties.SetName(slider, Lang.T("{0} sesi", name));
        OnMoved(slider, value, v => Task.Run(() => Audio.SetAppVolume(name, v)));
        var control = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        control.Children.Add(mute);
        control.Children.Add(slider);

        apps.Children.Add(title);
        apps.Children.Add(control);
        shownApps[name] = now => { slider.Value = now.Volume; mute.IsChecked = now.Muted; };
    }

    static ImageSource ProgramIcon(string path)
    {
        if (path == null) return null;
        try
        {
            using (var icon = Drawing.Icon.ExtractAssociatedIcon(path))
                return Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        catch (ArgumentException) { return null; } // a program on a network drive
        catch (IOException) { return null; }
    }

    static string DeviceIcon(int kind)
    {
        switch (kind)
        {
            case 3: return "\uE7F6"; // headphones
            case 5: return "\uE95B"; // headset
            case 4: return "\uE720"; // microphone
            case 9: return "\uE7F4"; // HDMI: TV or monitor
            default: return "\uE7F5"; // speakers
        }
    }

    void ShowDevices(string panel, List<AudioOutput> found)
    {
        // Rebuilding the buttons would drop the keyboard focus, so only when something changed.
        string now = string.Join("|", found.Select(o => o.Id + o.Name + o.Enabled + o.Selected));
        string shown;
        if (shownDevices.TryGetValue(panel, out shown) && shown == now) return;
        shownDevices[panel] = now;
        var outputs = Find<StackPanel>(panel);
        outputs.Children.Clear();
        foreach (var each in found)
        {
            var output = each;
            var name = output.Enabled ? output.Name : Lang.T("Kapalı: {0}", output.Name);
            var content = new DockPanel { Margin = new Thickness(8, 0, 8, 0) };
            content.Children.Add(Icon(DeviceIcon(output.Kind)));
            content.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
            var button = new Button
            {
                Content = content,
                Tag = output.Selected ? "selected" : null,
                ToolTip = output.Enabled ? name : Lang.T("Windows'ta devre dışı. Tıklayınca açılır ve seçilir."),
                Margin = new Thickness(3, 0, 3, 6)
            };
            AutomationProperties.SetName(button, name);
            button.Click += async (s, e) => await Try(async () =>
            {
                await Task.Run(() => Audio.Select(output));
                await LoadAudio();
            });
            outputs.Children.Add(button);
        }
    }

    void ShowBattery(string device, int? charge)
    {
        Find<StackPanel>(device + "Battery").Visibility = charge == null ? Visibility.Collapsed : Visibility.Visible;
        if (charge == null) return;
        int percent = charge.Value;
        var batteryFill = Find<Border>(device + "BatteryFill");
        Find<TextBlock>(device + "BatteryText").Text = Lang.Percent(percent);
        batteryFill.Width = 22 * percent / 100.0;
        batteryFill.SetResourceReference(Border.BackgroundProperty, percent <= 20 ? "Low" : "Accent");
    }

    public void ApplyTheme()
    {
        var colors = Theme.Now();
        var now = string.Join(",", colors.Values);
        if (shownTheme == now) return;
        shownTheme = now;
        foreach (var each in colors) Window.Resources[each.Key] = new SolidColorBrush(each.Value);
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] arguments)
    {
        bool first;
        using (new Mutex(true, "OCP", out first))
        {
            if (!first) return;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            // What the panel awaits while it is being made has to come back to this thread too; Run sets this only for what comes after.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            Lang.Use(Lang.For(Lang.Chosen, Lang.OfWindows));
            var popup = new Popup();
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(Lang.T("Çıkış"), null, (s, e) => app.Shutdown());
            using (var file = typeof(Program).Assembly.GetManifestResourceStream("OCP.ico"))
            using (var icon = new Drawing.Icon(file, Forms.SystemInformation.SmallIconSize))
            using (var tray = new Forms.NotifyIcon { Icon = icon, Text = "OCP – Office Control Panel", ContextMenuStrip = menu, Visible = true })
            {
                Action clicked = null; // what a click on the last balloon does
                tray.BalloonTipClicked += (s, e) => { if (clicked != null) clicked(); };
                Action<string, Exception> warn = (target, e) =>
                {
                    clicked = null;
                    tray.ShowBalloonTip(5000, Lang.T("Kısayol çalışmadı"), target + "\n" + e.Message, Forms.ToolTipIcon.Warning);
                };
                popup.Chat.Notify += (title, text) =>
                {
                    clicked = popup.Chat.OpenUnread;
                    tray.ShowBalloonTip(5000, title, text == "" ? " " : text, Forms.ToolTipIcon.None);
                };
                popup.UpdateFound += (title, text) =>
                {
                    clicked = () => { if (!popup.Window.IsVisible) popup.Toggle(); };
                    tray.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.Info);
                };
                Shortcuts.PlayFailed += warn;
                Shortcuts.Pressed += target => app.Dispatcher.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        if (target == FlyingVideo.Command) await popup.FlyVideo();
                        else Shortcuts.Open(target);
                    }
                    catch (Exception e) { warn(target == FlyingVideo.Command ? Lang.T("Uçan video") : target, e); }
                }));
                Shortcuts.Listen(true);
                tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) popup.Toggle(); };
                if (arguments.Contains("settings")) app.Dispatcher.BeginInvoke(new Action(() => { popup.Toggle(); popup.OpenSettings(); }), DispatcherPriority.ApplicationIdle);
                app.Run();
            }
        }
        if (!Update.Restart) return;
        Shortcuts.Listen(false); // the new process wants the same keys
        using (Process.Start(Update.Exe, Update.RestartWith)) { }
    }
}
