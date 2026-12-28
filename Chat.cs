using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

public class Waiting
{
    public string To, Text, Group, Number; // To: the id of the peer; Group is null when it is only for that one
    public bool Sending, Arrived;
    public Action<string> Show; // why it is still here; null when it has arrived
}

// Opens the talks. Kept as a slow hash, encrypted by Windows for this user, because people use one PIN for many things.
public class Pin
{
    public const string Wipe = "0000"; // typed instead of the PIN: deletes every talk and looks like a wrong PIN
    readonly string key;

    public Pin(string key) { this.key = key; }

    public static bool Good(string pin) { return Regex.IsMatch(pin, "^[0-9]{4,8}$") && pin != Wipe; }

    public bool Exists { get { return Registry.GetValue(key, "ChatPin", null) is byte[]; } }

    static byte[] Hash(string pin, byte[] salt) { using (var slow = new Rfc2898DeriveBytes(pin, salt, 50000)) return slow.GetBytes(32); }

    public void Set(string pin)
    {
        var salt = new byte[16];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(salt);
        Registry.SetValue(key, "ChatPin", ProtectedData.Protect(salt.Concat(Hash(pin, salt)).ToArray(), null, DataProtectionScope.CurrentUser));
        Registry.SetValue(key, "ChatPinWrong", 0);
    }

    public bool Is(string pin)
    {
        int wrong = Registry.GetValue(key, "ChatPinWrong", null) as int? ?? 0;
        bool right = false;
        try
        {
            var saved = ProtectedData.Unprotect((byte[])Registry.GetValue(key, "ChatPin", null), null, DataProtectionScope.CurrentUser);
            right = saved.Skip(16).SequenceEqual(Hash(pin, saved.Take(16).ToArray()));
        }
        catch (CryptographicException) { } // from another user: only starting over helps
        Registry.SetValue(key, "ChatPinWrong", right ? 0 : ++wrong);
        if (!right) Registry.SetValue(key, "ChatPinUntil", DateTime.UtcNow.AddSeconds(wrong < 5 ? 0 : Math.Min(LongestWait, 30 << Math.Min(wrong - 5, 5))).Ticks, RegistryValueKind.QWord);
        return right;
    }

    const int LongestWait = 900;

    // Seconds until the next try, after too many wrong ones.
    public int Wait
    {
        get
        {
            var until = Registry.GetValue(key, "ChatPinUntil", null) as long? ?? 0;
            return (int)Math.Max(0, Math.Min(LongestWait, Math.Ceiling((until - DateTime.UtcNow.Ticks) / (double)TimeSpan.TicksPerSecond)));
        }
    }

    public void Remove()
    {
        using (var saved = Registry.CurrentUser.CreateSubKey(key.Substring(key.IndexOf('\\') + 1)))
            foreach (var name in new[] { "ChatPin", "ChatPinWrong", "ChatPinUntil" }) saved.DeleteValue(name, false);
    }
}

// The Messages module. Nothing reaches the network until the user switches it on. The talks are only in memory, never on disk.
public class Chat
{
    const string Key = Popup.OwnKey + @"\Peers", AddressKey = Key + @"\At", GivenKey = Key + @"\Given", KeyName = "OCP chat"; // <id> = <name>, <last address>, <name given by the user>

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid folder, uint flags, IntPtr token, out IntPtr path);

    readonly Window window;
    readonly Module module;
    readonly Func<string[]> pickFiles;
    readonly Func<string, bool> sure;
    readonly StackPanel found, lines;
    readonly WrapPanel peers;
    readonly TextBox text;
    readonly TextBlock hint;
    readonly Dictionary<string, List<FrameworkElement>> talks = new Dictionary<string, List<FrameworkElement>>(); // by peer, gone when OCP closes
    readonly HashSet<string> unread = new HashSet<string>();
    readonly List<Action> moving = new List<Action>(); // show how far each open transfer is
    readonly DispatcherTimer progress = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
    readonly DispatcherTimer countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    readonly List<Waiting> outbox = new List<Waiting>();
    readonly Pin pin = new Pin(Popup.OwnKey);
    bool locked = true, entering, asking;
    Window unlockedIn; // the window that locks the talks when it is left
    DateTime pairingEnds;
    readonly HashSet<string> delivering = new HashSet<string>();
    readonly Dictionary<string, DateTime> notBefore = new Dictionary<string, DateTime>(); // when to try a peer again
    readonly Dictionary<string, string> addresses = new Dictionary<string, string>(); // as saved
    Lan lan;
    bool starting;
    Peer selected;
    Group group; // the open one, then "selected" is null
    string Current { get { return group != null ? group.Id : selected != null ? selected.Id : null; } }
    string editing; // the id of the group in the editor, null for a new one
    string savedGroups = "";
    readonly HashSet<string> joined = new HashSet<string>(); // groups seen before
    TaskCompletionSource<bool> codeAnswer;
    string shown;

    public event Action<string, string> Notify; // title, text
    public Action Open; // the panel

    T Find<T>(string name) { return (T)window.FindName(name); }

    public Chat(Window window, Modules modules, Func<string[]> pickFiles, Func<string, bool> sure)
    {
        this.window = window;
        this.pickFiles = () => Asking(pickFiles);
        this.sure = question => Asking(() => sure(question));
        module = modules.All.Find(m => m.Id == "Chat");
        found = Find<StackPanel>("ChatFound");
        lines = Find<StackPanel>("ChatLines");
        peers = Find<WrapPanel>("ChatPeers");
        text = Find<TextBox>("ChatText");
        hint = Find<TextBlock>("ChatHint");

        Find<Button>("ChatAdd").Click += (s, e) => { if (lan == null) return; lan.Pairing = !lan.Pairing; pairingEnds = DateTime.UtcNow.AddSeconds(Lan.AnswerSeconds); Show(); };
        Find<Button>("ChatYes").Click += (s, e) => AnswerCode(true);
        Find<Button>("ChatNo").Click += (s, e) => AnswerCode(false);
        Find<Button>("ChatSend").Click += (s, e) => SendText();
        Find<Button>("ChatFile").Click += (s, e) => { if (Current != null) SendFiles(this.pickFiles()); };
        Find<Button>("ChatForget").Click += (s, e) => Forget();
        text.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) SendText(); };
        Find<Button>("ChatLook").Click += (s, e) => Look();
        Find<TextBox>("ChatAddress").KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) Look(); };
        Find<Button>("ChatRename").Click += (s, e) => { if (group != null) EditGroup(group); else if (selected != null) AskName(false); };
        Find<Button>("ChatGivenSave").Click += (s, e) => Rename();
        Find<Button>("ChatGivenCancel").Click += (s, e) => Find<Border>("ChatNaming").Visibility = Visibility.Collapsed;
        Find<TextBox>("ChatGiven").KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) Rename(); };
        Find<Button>("ChatGroup").Click += (s, e) => EditGroup(null);
        Find<Button>("ChatGroupSave").Click += (s, e) => SaveGroup();
        Find<Button>("ChatGroupCancel").Click += (s, e) => Find<Border>("ChatGrouping").Visibility = Visibility.Collapsed;
        Find<TextBox>("ChatGroupName").KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) SaveGroup(); };
        Find<Button>("ChatUnlock").Click += (s, e) => EnterPin();
        Find<Button>("ChatPinForgot").Click += (s, e) => StartOver();
        foreach (var box in new[] { "ChatPin", "ChatPinAgain" }) Find<PasswordBox>(box).KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) EnterPin(); };
        window.IsVisibleChanged += (s, e) => { if (!window.IsVisible) Lock(); };
        SystemEvents.SessionSwitch += (s, e) => { if (e.Reason == SessionSwitchReason.SessionLock) OnScreen(Lock); };
        countdown.Tick += (s, e) => ShowLeft();
        // Version 1.1 kept waiting messages here.
        try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\OCP\waiting.dat")); }
        catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; }
        progress.Tick += (s, e) => { foreach (var show in moving.ToList()) show(); if (moving.Count == 0) progress.Stop(); };
        lines.IsVisibleChanged += (s, e) => MarkRead();
        modules.Changed += Switch;
        Switch();
    }

    // The window of the talks is left for a question of our own; that does not lock them.
    T Asking<T>(Func<T> ask)
    {
        asking = true;
        try { return ask(); }
        finally
        {
            asking = false;
            var host = Window.GetWindow(lines);
            if (host != null && host.IsVisible) host.Activate();
        }
    }

    async void Switch()
    {
        if (!module.On)
        {
            if (lan == null) return;
            lan.Dispose();
            lan = null;
            Show();
            return;
        }
        if (lan != null || starting) return;
        starting = true;
        string problem = null;
        Lan started = null;
        try
        {
            var known = Known();
            var saved = Registry.GetValue(Popup.OwnKey, "ChatCertificate", null) as byte[];
            var groups = Registry.GetValue(Popup.OwnKey, "Groups", null) as string[];
            var folder = Path.Combine(Downloads(), "OCP");
            started = await Task.Run(() => // making a key takes a moment, the first time
            {
                var me = Lan.Certificate(KeyName, saved);
                Registry.SetValue(Popup.OwnKey, "ChatCertificate", me.RawData);
                return new Lan(me, Environment.MachineName, known, IPAddress.Any, groups) { Folder = folder, CodeShown = ShowCode, FileOffered = OfferFile };
            });
            foreach (var peer in started.Everyone().Where(p => p.At == null)) peer.At = Address(Registry.GetValue(AddressKey, peer.Id, null) as string);
            joined.UnionWith(started.Groups().Select(g => g.Id));
            started.GroupTextCame += (from, to, words) => OnScreen(() => { Add(to.Id, Bubble(words, false, from.Called)); Tell(to.Id, Lang.T("Yeni mesajın var")); });
            started.TextCame += (from, words) => OnScreen(() => Came(from, words));
            started.PairingEnded += paired => OnScreen(() => EndPairing(paired));
            started.Changed += () => OnScreen(Show);
        }
        catch (Exception e) { problem = Lang.T("Mesajlaşma açılamadı: {0}", e.GetBaseException().Message); }
        starting = false;
        lan = started;
        Show();
        if (problem != null) Hint(problem);
        if (!module.On) Switch(); // switched off meanwhile
    }

    static List<Peer> Known()
    {
        using (var saved = Registry.CurrentUser.OpenSubKey(Key.Substring(Key.IndexOf('\\') + 1)))
            return saved == null ? new List<Peer>() : saved.GetValueNames().Select(id => new Peer { Id = id, Name = saved.GetValue(id) as string ?? "?", Given = Registry.GetValue(GivenKey, id, null) as string, Paired = true, At = Address(Registry.GetValue(AddressKey, id, null) as string) }).ToList();
    }

    // "192.168.1.20" or "192.168.1.20:47815"; null when it is something else.
    public static IPEndPoint Address(string text)
    {
        var part = Regex.Match((text ?? "").Trim(), @"^(\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3})(?::(\d{1,5}))?$");
        IPAddress address;
        int port = part.Groups[2].Success ? int.Parse(part.Groups[2].Value) : Lan.Port;
        return part.Success && IPAddress.TryParse(part.Groups[1].Value, out address) && port >= 1 && port <= 65535 ? new IPEndPoint(address, port) : null;
    }

    void Look()
    {
        var at = Address(Find<TextBox>("ChatAddress").Text);
        if (at == null) Hint(Lang.T("IP adresi 192.168.1.20 gibi olmalı."));
        else if (lan != null) lan.Look(at.Address);
    }

    static string Downloads()
    {
        IntPtr path;
        if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out path) != 0) return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        try { return Marshal.PtrToStringUni(path); } finally { Marshal.FreeCoTaskMem(path); }
    }

    void OnScreen(Action action) { window.Dispatcher.BeginInvoke(action); }

    void Hint(string words)
    {
        hint.Text = words;
        hint.Visibility = words == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- The lock ----

    void Lock()
    {
        if (unlockedIn != null) unlockedIn.Deactivated -= Left;
        unlockedIn = null;
        locked = true;
        Find<TextBlock>("ChatLockProblem").Text = "";
        Show();
    }

    void Left(object sender, EventArgs e) { if (!asking) Lock(); }

    void Unlock()
    {
        if (!Find<StackPanel>("ChatLock").IsVisible) return; // closed meanwhile
        locked = false;
        unlockedIn = Window.GetWindow(lines);
        if (unlockedIn == window) unlockedIn = null; // that one hides when it is left
        else unlockedIn.Deactivated += Left;
        Show();
        if (Current != null) text.Focus();
    }

    void ShowLock()
    {
        bool closed = locked && lan != null, fresh = !pin.Exists;
        Find<StackPanel>("ChatLock").Visibility = closed ? Visibility.Visible : Visibility.Collapsed;
        Find<StackPanel>("ChatOpen").Visibility = closed ? Visibility.Collapsed : Visibility.Visible;
        if (!closed) return;
        Find<TextBlock>("ChatLockTitle").Text = fresh ? Lang.T("PIN oluştur") : Lang.T("Sohbet kilitli");
        Find<TextBlock>("ChatLockText").Text = fresh ? Lang.T("Sohbet bu PIN ile açılır, panel kapanınca kilitlenir. 4–8 rakam seç.\n\nPIN yerine 0000 yazmak bütün sohbeti hemen siler.") : unread.Count > 0 ? Lang.T("Yeni mesajın var") : "";
        Find<StackPanel>("ChatPinNew").Visibility = fresh ? Visibility.Visible : Visibility.Collapsed;
        Find<Button>("ChatPinForgot").Visibility = fresh ? Visibility.Collapsed : Visibility.Visible;
        Find<Button>("ChatUnlock").Content = fresh ? Lang.T("Kaydet") : Lang.T("Aç");
    }

    async void EnterPin()
    {
        PasswordBox first = Find<PasswordBox>("ChatPin"), second = Find<PasswordBox>("ChatPinAgain");
        string typed = first.Password, again = second.Password, problem = "";
        if (entering || typed == "") return;
        if (!pin.Exists && again == "" && Pin.Good(typed)) { second.Focus(); return; }
        first.Clear();
        second.Clear();
        first.Focus();
        entering = true;
        Find<TextBlock>("ChatLockProblem").Text = "";
        if (!pin.Exists)
        {
            if (!Pin.Good(typed)) problem = Lang.T("PIN 4–8 rakam olmalı ve 0000 olamaz.");
            else if (typed != again) problem = Lang.T("İki PIN aynı değil.");
            else await Task.Run(() => pin.Set(typed));
        }
        else
        {
            if (typed == Pin.Wipe) Wipe();
            if (pin.Wait == 0 && !await Task.Run(() => pin.Is(typed))) problem = Lang.T("PIN yanlış.");
            if (pin.Wait > 0) problem = Lang.T("Çok fazla yanlış deneme. {0} saniye sonra yeniden dene.", pin.Wait);
        }
        entering = false;
        Find<TextBlock>("ChatLockProblem").Text = problem;
        if (problem == "") Unlock();
    }

    void Wipe()
    {
        outbox.Clear();
        talks.Clear();
        unread.Clear();
        lines.Children.Clear();
        text.Clear();
        Show();
    }

    // Without the pairings too, otherwise anybody could set a new PIN and write in the user's name.
    void StartOver()
    {
        if (!sure(Lang.T("Baştan başlansın mı?\n\nSohbetler, gruplar ve eşleşmeler silinir, yeni bir PIN oluşturursun."))) return;
        Wipe();
        if (lan != null) // else it could not start
        {
            lan.ForgetGroups();
            foreach (var peer in lan.Everyone()) Drop(peer);
        }
        Registry.SetValue(Popup.OwnKey, "Groups", new string[0], RegistryValueKind.MultiString);
        Registry.CurrentUser.DeleteSubKeyTree(Key.Substring(Key.IndexOf('\\') + 1), false);
        pin.Remove();
        Find<TextBlock>("ChatLockProblem").Text = "";
        Show();
    }

    // ---- Who is there ----

    void Show()
    {
        ShowLock();
        var all = lan == null ? new List<Peer>() : lan.Peers();
        var paired = all.Where(p => p.Paired).ToList();
        var groups = FollowGroups();
        if (group == null && (selected == null || !paired.Contains(selected))) Select(paired.FirstOrDefault(), paired.Count == 0 ? groups.FirstOrDefault() : null);
        foreach (var peer in lan == null ? new List<Peer>() : lan.Everyone())
        {
            string saved, at = peer.At == null ? null : peer.At.ToString();
            if (at != null && !(addresses.TryGetValue(peer.Id, out saved) && saved == at)) Registry.SetValue(AddressKey, peer.Id, addresses[peer.Id] = at);
            if (peer.Online) foreach (var place in outbox.Where(w => w.To == peer.Id).Select(w => w.Group).Distinct().ToList()) Deliver(peer, place);
        }
        bool pairing = lan != null && lan.Pairing, card = pairing || codeAnswer != null;
        Find<Border>("ChatPairing").Visibility = card ? Visibility.Visible : Visibility.Collapsed;
        Find<StackPanel>("ChatTalk").Visibility = Current == null || card ? Visibility.Collapsed : Visibility.Visible; // else the code is far down
        Find<ProgressBar>("ChatSearching").Visibility = codeAnswer == null ? Visibility.Visible : Visibility.Collapsed;
        if (lan != null) Find<TextBlock>("ChatMe").Text = Lang.T("Bu bilgisayar: {0}", Environment.MachineName) + "\n" + Lang.T("Kimlik: {0}", Lan.Short(lan.Id));
        ShowLeft();
        if (selected != null) Find<TextBlock>("ChatAbout").Text = State(selected) + " · " + Lang.T("Kimlik: {0}", Lan.Short(selected.Id));
        if (group != null) Find<TextBlock>("ChatAbout").Text = Lang.T("{0} çevrimiçi", Online(group)) + " · " + string.Join(", ", group.Members.Keys.OrderBy(m => m != lan.Id).Select(m => NameOf(m) + (m == group.Owner ? " (" + Lang.T("kuran") + ")" : "")));
        bool own = group != null && group.Owner == lan.Id;
        Find<Button>("ChatRename").Visibility = group == null || own ? Visibility.Visible : Visibility.Collapsed;
        Label("ChatRename", own ? Lang.T("Grubu düzenle") : Lang.T("İsim ver"));
        Label("ChatForget", group == null ? Lang.T("Eşleşmeyi kaldır") : own ? Lang.T("Grubu kapat") : Lang.T("Gruptan ayrıl"));
        Find<Button>("ChatGroup").Visibility = paired.Count > 1 && !card ? Visibility.Visible : Visibility.Collapsed;
        Find<StackPanel>("ChatLookPanel").Visibility = pairing && codeAnswer == null ? Visibility.Visible : Visibility.Collapsed;
        Find<Button>("ChatAdd").Content = pairing ? Lang.T("Aramayı bitir") : Lang.T("Bilgisayar ekle");
        Find<Button>("ChatAdd").Tag = pairing ? "selected" : null;
        if (codeAnswer != null) Hint("");
        else if (pairing && all.Count == paired.Count) Hint(Lang.T("Aranıyor… Öbür bilgisayarda da OCP'nin Mesaj modülünü açıp \"Bilgisayar ekle\"ye bas. Görünmüyorsa Windows Güvenlik Duvarı'nda OCP'ye izin ver."));
        else if (lan != null && paired.Count == 0 && groups.Count == 0 && !pairing) Hint(Lang.T("Aynı ağdaki bir bilgisayarla yazışmak için önce ikisini eşleştir."));
        else if (lan != null) Hint("");

        // Rebuilding the buttons would drop the keyboard focus, so only when something changed.
        var now = pairing + string.Join("|", all.Select(p => p.Id + p.Called + p.Paired + p.Online + unread.Contains(p.Id))) + string.Join("|", groups.Select(g => g.Id + g.Version + Online(g) + unread.Contains(g.Id))) + Current;
        if (now == shown) return;
        shown = now;
        peers.Children.Clear();
        found.Children.Clear();
        foreach (var each in all)
        {
            var peer = each;
            var button = new Button { Margin = new Thickness(3, 0, 3, 6), Tag = peer.Id == Current ? "selected" : null };
            var name = new TextBlock { Text = peer.Called, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 };
            if (!peer.Paired)
            {
                name.Text = Lang.T("{0} ile eşleş", peer.Name);
                var id = new TextBlock { Text = Lang.T("Kimlik: {0}", Lan.Short(peer.Id)), FontSize = 11 };
                button.Content = new StackPanel { Children = { name, id }, Margin = new Thickness(0, 3, 0, 3) };
                button.Tag = "selected";
                button.Click += async (s, e) =>
                {
                    button.IsEnabled = false;
                    try { await Task.Run(() => lan.PairWith(peer)); }
                    catch (Exception) { Hint(Lang.T("{0} yanıt vermedi. Birkaç saniye sonra yeniden dene.", peer.Name)); }
                    button.IsEnabled = true;
                };
                found.Children.Add(button);
                continue;
            }
            var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0) };
            var dot = new Ellipse { Width = 11, Height = 11, StrokeThickness = 1.5, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Shape.FillProperty, peer.Online ? "Good" : "Low");
            dot.SetResourceReference(Shape.StrokeProperty, "Card"); // stands out from any accent colour
            content.Children.Add(dot);
            content.Children.Add(name);
            if (unread.Contains(peer.Id)) name.FontWeight = FontWeights.Bold;
            button.Content = content;
            button.ToolTip = State(peer) + (peer.Given == null ? "" : " · " + peer.Name);
            AutomationProperties.SetName(button, peer.Called + ", " + State(peer) + (unread.Contains(peer.Id) ? ", " + Lang.T("yeni mesaj") : ""));
            button.Click += (s, e) => { Select(peer); Show(); text.Focus(); };
            peers.Children.Add(button);
        }
        foreach (var each in groups)
        {
            var one = each;
            var icon = new TextBlock { Text = "\uE716", Style = (Style)window.FindResource("Icon"), Margin = new Thickness(0, 0, 7, 0) };
            var name = new TextBlock { Text = one.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150, FontWeight = unread.Contains(one.Id) ? FontWeights.Bold : FontWeights.Normal };
            var count = new TextBlock { Text = Online(one), FontSize = 12, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var button = new Button { Margin = new Thickness(3, 0, 3, 6), Tag = one.Id == Current ? "selected" : null, ToolTip = Lang.T("{0} çevrimiçi", Online(one)), Content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0), Children = { icon, name, count } } };
            AutomationProperties.SetName(button, one.Name + ", " + button.ToolTip + (unread.Contains(one.Id) ? ", " + Lang.T("yeni mesaj") : ""));
            button.Click += (s, e) => { Select(null, one); Show(); text.Focus(); };
            peers.Children.Add(button);
        }
        Find<TextBlock>("ChatUnread").Text = unread.Count == 0 ? "" : Lang.T("yeni mesaj");
    }

    void Label(string button, string words)
    {
        Find<Button>(button).ToolTip = words;
        AutomationProperties.SetName(Find<Button>(button), words);
    }

    // ---- Groups ----

    string NameOf(string id)
    {
        if (id == lan.Id) return Lang.T("Sen");
        var peer = lan.Everyone().Find(p => p.Id == id);
        return peer != null ? peer.Called : group != null && group.Members.ContainsKey(id) ? group.Members[id] : "?";
    }

    string Online(Group one)
    {
        var there = lan.Everyone().Where(p => p.Online).Select(p => p.Id).ToList();
        return one.Members.Keys.Count(m => m == lan.Id || there.Contains(m)) + "/" + one.Members.Count;
    }

    // Takes over what the network has learnt about the groups.
    List<Group> FollowGroups()
    {
        if (lan == null) { group = null; return new List<Group>(); }
        var groups = lan.Groups();
        var saved = lan.SavedGroups();
        if (string.Join("\n", saved) != savedGroups)
        {
            savedGroups = string.Join("\n", saved);
            Registry.SetValue(Popup.OwnKey, "Groups", saved, RegistryValueKind.MultiString);
        }
        foreach (var gone in joined.Where(id => !groups.Exists(g => g.Id == id)).ToList())
        {
            joined.Remove(gone);
            talks.Remove(gone);
            unread.Remove(gone);
        }
        foreach (var waiting in outbox.Where(w => w.Group != null && !groups.Exists(g => g.Id == w.Group && g.Members.ContainsKey(w.To))).ToList())
        {
            outbox.Remove(waiting);
            waiting.Show(null);
        }
        if (group != null)
        {
            group = groups.Find(g => g.Id == group.Id);
            if (group == null) lines.Children.Clear(); // closed, or this computer is out
        }
        foreach (var one in groups.Where(g => joined.Add(g.Id) && g.Owner != lan.Id))
        {
            Add(one.Id, Note(Lang.T("{0} seni bu gruba ekledi", NameOf(one.Owner))));
            Tell(one.Id, Lang.T("Bir gruba eklendin"));
        }
        return groups;
    }

    static FrameworkElement Note(string words)
    {
        var note = new TextBlock { Text = words, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return note;
    }

    void EditGroup(Group one)
    {
        editing = one == null ? null : one.Id;
        Find<TextBox>("ChatGroupName").Text = one == null ? "" : one.Name;
        var who = Find<StackPanel>("ChatGroupWho");
        who.Children.Clear();
        foreach (var id in lan.Peers().Where(p => p.Paired).Select(p => p.Id).Union(one == null ? new string[0] : one.Members.Keys.Where(m => m != lan.Id)))
            who.Children.Add(new CheckBox { Tag = id, Content = NameOf(id), IsChecked = one != null && one.Members.ContainsKey(id), Margin = new Thickness(0, 0, 0, 6) });
        Find<Border>("ChatNaming").Visibility = Visibility.Collapsed;
        Find<Border>("ChatGrouping").Visibility = Visibility.Visible;
        Find<TextBox>("ChatGroupName").Focus();
    }

    void SaveGroup()
    {
        var with = Find<StackPanel>("ChatGroupWho").Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        var name = Find<TextBox>("ChatGroupName").Text.Trim();
        if (lan == null) return;
        if (name == "" || with.Count == 0 || with.Count >= Group.Most) { Hint(Lang.T("Gruba bir isim ver ve en az 1, en çok {0} bilgisayar seç.", Group.Most - 1)); return; }
        Find<Border>("ChatGrouping").Visibility = Visibility.Collapsed;
        if (editing != null && !lan.Groups().Exists(g => g.Id == editing)) return; // closed meanwhile
        var made = lan.Make(editing, name, with);
        joined.Add(made.Id);
        Select(null, made);
        Show();
    }

    static string State(Peer peer) { return peer.Online ? Lang.T("Çevrimiçi") : Lang.T("Çevrimdışı"); }

    void AskName(bool justPaired)
    {
        Find<StackPanel>("ChatNamingDone").Visibility = justPaired ? Visibility.Visible : Visibility.Collapsed;
        Find<TextBlock>("ChatNamingAbout").Text = Lang.T("Bilgisayarın adı: {0}. Verdiğin ismi yalnızca sen görürsün.", selected.Name);
        Find<Border>("ChatNaming").Visibility = Visibility.Visible;
        var box = Find<TextBox>("ChatGiven");
        box.Text = selected.Called;
        box.Focus();
        box.SelectAll();
    }

    void Rename()
    {
        Find<Border>("ChatNaming").Visibility = Visibility.Collapsed;
        if (selected == null) return;
        var given = Find<TextBox>("ChatGiven").Text.Trim();
        selected.Given = given == "" || given == selected.Name ? null : given;
        if (selected.Given == null) Delete(GivenKey, selected.Id);
        else Registry.SetValue(GivenKey, selected.Id, given);
        Show();
    }

    static void Delete(string key, string name)
    {
        using (var saved = Registry.CurrentUser.CreateSubKey(key.Substring(key.IndexOf('\\') + 1))) saved.DeleteValue(name, false);
    }

    void Select(Peer peer, Group inGroup = null)
    {
        var before = Current;
        selected = inGroup == null ? peer : null;
        group = inGroup;
        if (Current != before) Find<Border>("ChatNaming").Visibility = Find<Border>("ChatGrouping").Visibility = Visibility.Collapsed;
        lines.Children.Clear();
        if (Current == null) return;
        foreach (var line in Talk(Current)) lines.Children.Add(line);
        Find<ScrollViewer>("ChatScroll").ScrollToEnd();
        MarkRead();
    }

    void MarkRead()
    {
        if (Current != null && lines.IsVisible && unread.Remove(Current)) Show();
    }

    void Forget()
    {
        if (group != null)
        {
            var one = group;
            if (!sure(one.Owner == lan.Id ? Lang.T("{0} grubu herkes için kapatılsın mı?", one.Name) : Lang.T("{0} grubundan ayrılmak istiyor musun?", one.Name))) return;
            lan.Leave(one);
            Show();
            return;
        }
        var peer = selected;
        if (peer == null || !sure(Lang.T("{0} ile eşleşme kaldırılsın mı?\n\nBirbirinize yeniden yazmak için tekrar eşleşmeniz gerekir.", peer.Called))) return;
        Drop(peer);
        Show();
    }

    void Drop(Peer peer)
    {
        foreach (var key in new[] { Key, AddressKey, GivenKey }) Delete(key, peer.Id);
        addresses.Remove(peer.Id);
        outbox.RemoveAll(w => w.To == peer.Id && w.Group == null);
        talks.Remove(peer.Id);
        unread.Remove(peer.Id);
        if (lan != null) lan.Forget(peer);
    }

    // ---- Pairing ----

    Task<bool> ShowCode(string name, string code)
    {
        var answer = new TaskCompletionSource<bool>();
        OnScreen(() =>
        {
            codeAnswer = answer;
            Find<TextBlock>("ChatCodeName").Text = Lang.T("{0} ekranında da bu kod mu yazıyor?", name);
            pairingEnds = DateTime.UtcNow.AddSeconds(Lan.AnswerSeconds);
            var digits = Find<StackPanel>("ChatDigits");
            digits.Children.Clear();
            foreach (var digit in code) digits.Children.Add(Digit(digit));
            AutomationProperties.SetName(Find<TextBlock>("ChatCodeName"), Find<TextBlock>("ChatCodeName").Text + " " + code);
            Find<StackPanel>("ChatCode").Visibility = Visibility.Visible;
            Find<Button>("ChatYes").IsEnabled = true;
            Show();
            if ((locked || !window.IsVisible) && Notify != null) Notify(Lang.T("{0} eşleşmek istiyor", name), Lang.T("Kodu karşılaştırmak için tıkla."));
        });
        return answer.Task;
    }

    static FrameworkElement Digit(char digit)
    {
        if (digit == ' ') return new Border { Width = 10 };
        var number = new TextBlock { Text = digit.ToString(), FontSize = 26, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        number.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
        var box = new Border { Width = 34, Height = 46, CornerRadius = new CornerRadius(6), Margin = new Thickness(2, 0, 2, 0), Child = number };
        box.SetResourceReference(Border.BackgroundProperty, "Accent");
        return box;
    }

    void ShowLeft()
    {
        var left = pairingEnds - DateTime.UtcNow;
        bool open = Find<Border>("ChatPairing").Visibility == Visibility.Visible && left > TimeSpan.Zero;
        Find<TextBlock>("ChatLeft").Text = open ? Lang.T("{0} kaldı", left.ToString(@"m\:ss")) : "";
        countdown.IsEnabled = open;
    }

    void AnswerCode(bool same)
    {
        if (codeAnswer == null) return;
        codeAnswer.TrySetResult(same);
        if (same)
        {
            Find<TextBlock>("ChatCodeName").Text = Lang.T("Öbür bilgisayarda da onaylanması bekleniyor…");
            Find<Button>("ChatYes").IsEnabled = false;
        }
        else Find<StackPanel>("ChatCode").Visibility = Visibility.Collapsed;
    }

    void EndPairing(bool paired)
    {
        codeAnswer = null;
        Find<StackPanel>("ChatCode").Visibility = Visibility.Collapsed;
        if (lan == null) return;
        var known = Known();
        var all = lan.Peers().Where(p => p.Paired).ToList();
        foreach (var peer in all) Registry.SetValue(Key, peer.Id, peer.Name);
        var fresh = all.Find(p => !known.Exists(k => k.Id == p.Id));
        if (fresh != null) Select(fresh);
        Show();
        if (fresh != null) AskName(true);
        if (!paired) Hint(Lang.T("Eşleşme tamamlanmadı."));
    }

    // ---- The talk ----

    List<FrameworkElement> Talk(string id)
    {
        List<FrameworkElement> talk;
        if (!talks.TryGetValue(id, out talk)) talks[id] = talk = new List<FrameworkElement>();
        return talk;
    }

    void Add(string id, FrameworkElement line)
    {
        var talk = Talk(id);
        talk.Add(line);
        if (talk.Count > 300)
        {
            lines.Children.Remove(talk[0]);
            talk.RemoveAt(0);
        }
        if (id != Current) return;
        lines.Children.Add(line);
        Find<ScrollViewer>("ChatScroll").ScrollToEnd();
    }

    void Came(Peer from, string words)
    {
        Add(from.Id, Bubble(words, false));
        Tell(from.Id, Lang.T("Yeni mesajın var"));
    }

    // Says that something came, never what or from whom: anybody can see a notification.
    void Tell(string id, string what)
    {
        if (id == Current && lines.IsVisible && window.IsVisible) return; // being read
        if (!(id == Current && lines.IsVisible)) unread.Add(id); // else it is on the desktop, maybe under other windows
        if (Notify != null) Notify(what, "");
        Show();
    }

    // Opens the talk with whoever wrote last, after a click on the notification.
    public void OpenUnread()
    {
        if (lan != null)
        {
            var peer = lan.Peers().Find(p => unread.Contains(p.Id));
            var one = lan.Groups().Find(g => unread.Contains(g.Id));
            if (peer != null || one != null) Select(peer, peer == null ? one : null);
        }
        Show();
        Find<System.Windows.Controls.Primitives.ToggleButton>("ChatSection").IsChecked = true;
        if (Open != null) Open();
    }

    Border Bubble(object content, bool mine, string from = null)
    {
        var bubble = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 5, 9, 6), Margin = new Thickness(mine ? 36 : 0, 0, mine ? 0 : 36, 6), HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        bubble.SetResourceReference(Border.BackgroundProperty, mine ? "Accent" : "Card");
        bubble.ToolTip = DateTime.Now.ToString("HH:mm");
        var words = content as string;
        var all = new StackPanel(); // in a group with who wrote it
        bubble.Child = all;
        if (from != null)
        {
            var who = new TextBlock { Text = from, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
            who.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            all.Children.Add(who);
        }
        if (words == null) { all.Children.Add((UIElement)content); return bubble; }
        // A text box, so that it can be selected and copied.
        var box = new TextBox { Text = words, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
        box.SetResourceReference(Control.ForegroundProperty, mine ? "OnAccent" : "Text");
        AutomationProperties.SetName(box, mine ? Lang.T("Sen") : from ?? Lang.T("Gelen mesaj"));
        all.Children.Add(box);
        return bubble;
    }

    void SendText()
    {
        var words = text.Text.Trim();
        if (words == "" || Current == null || lan == null) return;
        text.Clear();
        string place = group == null ? null : group.Id, number = Guid.NewGuid().ToString("N");
        var to = group == null ? new List<Peer> { selected } : lan.Everyone().Where(p => group.Members.ContainsKey(p.Id)).ToList();
        var waiting = to.Select(p => new Waiting { To = p.Id, Text = words, Group = place, Number = number }).ToArray();
        if (waiting.Length == 0) { Add(Current, Bubble(words, true)); return; } // everybody else has left
        outbox.AddRange(waiting);
        Add(Current, WaitingLine(waiting));
        foreach (var peer in to)
        {
            notBefore.Remove(peer.Id + place);
            Deliver(peer, place);
        }
    }

    // Sends what waits for this peer, in the order in which it was written. What does not arrive is tried again while OCP is open.
    // Each group on its own: one that a peer does not know yet must not hold up the rest.
    // shortcut: outside groups a message whose confirmation gets lost arrives twice, number those too when that is ever seen.
    async void Deliver(Peer to, string place)
    {
        var by = lan;
        DateTime again;
        string queue = to.Id + place;
        if (by == null || notBefore.TryGetValue(queue, out again) && DateTime.UtcNow < again || !delivering.Add(queue)) return;
        for (Waiting next; (next = outbox.Find(w => w.To == to.Id && w.Group == place)) != null;)
        {
            var words = next.Text;
            next.Sending = true;
            bool arrived = true;
            var number = next.Number;
            try { await Task.Run(() => { if (place == null) by.Send(to, words); else by.Send(to, place, number, words); }); }
            catch (Exception) { arrived = false; }
            next.Sending = false;
            if (arrived)
            {
                next.Arrived = true;
                outbox.Remove(next);
                next.Show(null);
                continue;
            }
            notBefore[queue] = DateTime.UtcNow.AddSeconds(15);
            foreach (var waiting in outbox.Where(w => w.To == to.Id && w.Group == place))
                waiting.Show(to.Online ? Lang.T("Bekliyor: {0} yanıt vermiyor ya da eşleşmeyi kaldırmış", to.Called) : Lang.T("Bekliyor: {0} ağa gelince gönderilecek", to.Called));
            break;
        }
        delivering.Remove(queue);
    }

    // One message, in a group once for every member.
    FrameworkElement WaitingLine(params Waiting[] all)
    {
        string place = all[0].Group, talk = place ?? all[0].To;
        var bubble = Bubble(all[0].Text, true);
        var why = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        why.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        var cancel = Small(Lang.T("Vazgeç"));
        var below = new DockPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(36, -3, 0, 6), Visibility = Visibility.Collapsed };
        DockPanel.SetDock(cancel, Dock.Right);
        below.Children.Add(cancel);
        below.Children.Add(why);
        var line = new StackPanel();
        line.Children.Add(bubble);
        line.Children.Add(below);
        Action<string> show = reason =>
        {
            int left = all.Count(outbox.Contains), arrived = all.Count(w => w.Arrived);
            bubble.Opacity = left > 0 && arrived == 0 && reason != null ? 0.5 : 1;
            why.Text = place == null ? reason ?? "" : Lang.T("{0}/{1} ulaştı", arrived, arrived + left);
            below.Visibility = left == 0 || place == null && reason == null ? Visibility.Collapsed : Visibility.Visible;
        };
        foreach (var waiting in all) waiting.Show = show;
        show(null);
        cancel.Click += (s, e) =>
        {
            foreach (var waiting in all) if (!waiting.Sending) outbox.Remove(waiting); // else it may be arriving right now
            show(null);
            if (all.Any(w => w.Sending || w.Arrived)) return;
            Talk(talk).Remove(line);
            lines.Children.Remove(line);
        };
        return line;
    }

    // ---- Files ----

    async void SendFiles(string[] paths)
    {
        var by = lan;
        var to = selected;
        var one = group;
        if (by == null) return;
        if (one != null)
        {
            var members = by.Everyone().Where(p => one.Members.ContainsKey(p.Id)).ToList();
            foreach (var path in paths)
            {
                var name = Path.GetFileName(path);
                var title = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
                title.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
                var parts = new StackPanel { Children = { title } };
                var sending = new List<Task>();
                foreach (var each in members)
                {
                    var member = each;
                    var transfer = new Transfer { Name = name };
                    parts.Children.Add(FilePart(transfer, true, null, member.Called));
                    sending.Add(Task.Run(() => by.Send(member, path, transfer, one.Id)));
                }
                Add(one.Id, Bubble(parts, true));
                await Task.WhenAll(sending);
            }
            return;
        }
        if (to == null) return;
        foreach (var path in paths) // one after the other, so that the other side is not asked everything at once
        {
            var transfer = new Transfer { Name = Path.GetFileName(path) };
            Add(to.Id, Bubble(FilePart(transfer, true, null, transfer.Name), true));
            await Task.Run(() => by.Send(to, path, transfer));
        }
    }

    Task<bool> OfferFile(Peer from, Group inGroup, Transfer transfer)
    {
        var answer = new TaskCompletionSource<bool>();
        OnScreen(() =>
        {
            var talk = inGroup == null ? from.Id : inGroup.Id;
            Add(talk, Bubble(FilePart(transfer, false, answer, transfer.Name), false, inGroup == null ? null : from.Called));
            Tell(talk, Lang.T("Sana bir dosya gönderilmek isteniyor"));
        });
        return answer.Task;
    }

    FrameworkElement FilePart(Transfer transfer, bool mine, TaskCompletionSource<bool> answer, string title)
    {
        var name = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        var state = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
        foreach (var line in new[] { name, state }) line.SetResourceReference(TextBlock.ForegroundProperty, mine ? "OnAccent" : "Text");
        var take = Small(Lang.T("Al"));
        var refuse = Small(Lang.T("Reddet"));
        var cancel = Small(Lang.T("Vazgeç"));
        var show = Small(Lang.T("Klasörde göster"));
        var buttons = new WrapPanel { Margin = new Thickness(-3, 5, 0, 0) };
        foreach (var button in new[] { take, refuse, cancel, show }) buttons.Children.Add(button);
        take.Click += (s, e) => { take.IsEnabled = refuse.IsEnabled = false; answer.TrySetResult(true); };
        refuse.Click += (s, e) => { take.IsEnabled = refuse.IsEnabled = false; answer.TrySetResult(false); };
        cancel.Click += (s, e) => { cancel.IsEnabled = false; transfer.Cancel(); };
        show.Click += (s, e) => { if (File.Exists(transfer.SavedAs)) Process.Start("explorer.exe", "/select,\"" + transfer.SavedAs + "\""); };

        Action refresh = null;
        refresh = () =>
        {
            var now = transfer.State;
            bool open = now == TransferState.Waiting || now == TransferState.Moving;
            var size = NetworkLoad.Amount(transfer.Size);
            state.Text = now == TransferState.Moving ? (mine ? Lang.T("Gönderiliyor") : Lang.T("Alınıyor")) + " · " + Lang.Percent(transfer.Size == 0 ? 100 : 100 * transfer.Moved / transfer.Size) + " · " + size
                : now == TransferState.Done ? size + " · " + (mine ? Lang.T("gönderildi") : Lang.T("İndirilenler\\OCP klasöründe"))
                : now == TransferState.Refused ? Lang.T("Alınmadı")
                : now == TransferState.Failed ? Lang.T("Tamamlanamadı")
                : mine ? Lang.T("Karşı tarafın onayı bekleniyor") : size + " · " + Lang.T("alınsın mı?");
            take.Visibility = refuse.Visibility = !mine && now == TransferState.Waiting ? Visibility.Visible : Visibility.Collapsed;
            cancel.Visibility = open && (mine || now == TransferState.Moving) ? Visibility.Visible : Visibility.Collapsed;
            show.Visibility = !mine && now == TransferState.Done ? Visibility.Visible : Visibility.Collapsed;
            buttons.Visibility = open || show.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            if (!open) moving.Remove(refresh);
        };
        moving.Add(refresh);
        refresh();
        progress.Start();
        var all = new StackPanel();
        all.Children.Add(name);
        all.Children.Add(state);
        all.Children.Add(buttons);
        return all;
    }

    static Button Small(string label)
    {
        return new Button { Content = new TextBlock { Text = label, Margin = new Thickness(10, 0, 10, 0) }, Height = 26, Margin = new Thickness(3, 0, 3, 0) };
    }
}
