using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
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

// The Messages module. Nothing reaches the network until the user switches it on.
public class Chat
{
    const string Key = Popup.OwnKey + @"\Peers", KeyName = "OCP chat"; // Peers holds <id> = <name>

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
    Lan lan;
    bool starting;
    Peer selected;
    TaskCompletionSource<bool> codeAnswer;
    string shown;

    public event Action<string, string> Notify; // title, text
    public Action Open; // the panel

    T Find<T>(string name) { return (T)window.FindName(name); }

    public Chat(Window window, Modules modules, Func<string[]> pickFiles, Func<string, bool> sure)
    {
        this.window = window;
        this.pickFiles = pickFiles;
        this.sure = sure;
        module = modules.All.Find(m => m.Id == "Chat");
        found = Find<StackPanel>("ChatFound");
        lines = Find<StackPanel>("ChatLines");
        peers = Find<WrapPanel>("ChatPeers");
        text = Find<TextBox>("ChatText");
        hint = Find<TextBlock>("ChatHint");

        Find<Button>("ChatAdd").Click += (s, e) => { if (lan == null) return; lan.Pairing = !lan.Pairing; Show(); };
        Find<Button>("ChatYes").Click += (s, e) => AnswerCode(true);
        Find<Button>("ChatNo").Click += (s, e) => AnswerCode(false);
        Find<Button>("ChatSend").Click += (s, e) => SendText();
        Find<Button>("ChatFile").Click += (s, e) => { if (selected != null) SendFiles(selected, pickFiles()); };
        Find<Button>("ChatForget").Click += (s, e) => Forget();
        text.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) SendText(); };
        progress.Tick += (s, e) => { foreach (var show in moving.ToList()) show(); if (moving.Count == 0) progress.Stop(); };
        lines.IsVisibleChanged += (s, e) => MarkRead();
        modules.Changed += Switch;
        Switch();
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
            var folder = Path.Combine(Downloads(), "OCP");
            started = await Task.Run(() => // making a key takes a moment, the first time
            {
                var me = Lan.Certificate(KeyName, saved);
                Registry.SetValue(Popup.OwnKey, "ChatCertificate", me.RawData);
                return new Lan(me, Environment.MachineName, known, IPAddress.Any) { Folder = folder, CodeShown = ShowCode, FileOffered = OfferFile };
            });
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
            return saved == null ? new List<Peer>() : saved.GetValueNames().Select(id => new Peer { Id = id, Name = saved.GetValue(id) as string ?? "?", Paired = true }).ToList();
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

    // ---- Who is there ----

    void Show()
    {
        var all = lan == null ? new List<Peer>() : lan.Peers();
        var paired = all.Where(p => p.Paired).ToList();
        if (selected == null || !paired.Contains(selected)) Select(paired.FirstOrDefault());
        bool pairing = lan != null && lan.Pairing;
        Find<Button>("ChatAdd").Content = pairing ? Lang.T("Aramayı bitir") : Lang.T("Bilgisayar ekle");
        Find<Button>("ChatAdd").Tag = pairing ? "selected" : null;
        if (pairing && all.Count == paired.Count) Hint(Lang.T("Aranıyor… Öbür bilgisayarda da OCP'nin Mesaj modülünü açıp \"Bilgisayar ekle\"ye bas. Görünmüyorsa Windows Güvenlik Duvarı'nda OCP'ye izin ver."));
        else if (lan != null && paired.Count == 0 && !pairing) Hint(Lang.T("Aynı ağdaki bir bilgisayarla yazışmak için önce ikisini eşleştir."));
        else if (lan != null) Hint("");

        // Rebuilding the buttons would drop the keyboard focus, so only when something changed.
        var now = pairing + string.Join("|", all.Select(p => p.Id + p.Name + p.Paired + p.Online + unread.Contains(p.Id) + (p == selected)));
        if (now == shown) return;
        shown = now;
        peers.Children.Clear();
        found.Children.Clear();
        foreach (var each in all)
        {
            var peer = each;
            var button = new Button { Margin = new Thickness(3, 0, 3, 6), Tag = peer == selected ? "selected" : null };
            var name = new TextBlock { Text = peer.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 };
            if (!peer.Paired)
            {
                name.Text = Lang.T("{0} ile eşleş", peer.Name);
                button.Content = name;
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
            var dot = new Ellipse { Width = 8, Height = 8, StrokeThickness = 1.5, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            // The text colour of the button, filled when online.
            dot.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { Source = button });
            if (peer.Online) dot.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { Source = button });
            content.Children.Add(dot);
            content.Children.Add(name);
            if (unread.Contains(peer.Id)) name.FontWeight = FontWeights.Bold;
            button.Content = content;
            button.ToolTip = peer.Online ? Lang.T("Ağda") : Lang.T("Şu an ağda görünmüyor");
            AutomationProperties.SetName(button, peer.Name + ", " + button.ToolTip + (unread.Contains(peer.Id) ? ", " + Lang.T("yeni mesaj") : ""));
            button.Click += (s, e) => { Select(peer); Show(); text.Focus(); };
            peers.Children.Add(button);
        }
        Find<TextBlock>("ChatUnread").Text = unread.Count == 0 ? "" : Lang.T("yeni mesaj");
    }

    void Select(Peer peer)
    {
        selected = peer;
        Find<StackPanel>("ChatTalk").Visibility = peer == null ? Visibility.Collapsed : Visibility.Visible;
        lines.Children.Clear();
        if (peer == null) return;
        foreach (var line in Talk(peer)) lines.Children.Add(line);
        Find<ScrollViewer>("ChatScroll").ScrollToEnd();
        MarkRead();
    }

    void MarkRead()
    {
        if (selected != null && lines.IsVisible && unread.Remove(selected.Id)) Show();
    }

    void Forget()
    {
        var peer = selected;
        if (peer == null || !sure(Lang.T("{0} ile eşleşme kaldırılsın mı?\n\nBirbirinize yeniden yazmak için tekrar eşleşmeniz gerekir.", peer.Name))) return;
        using (var saved = Registry.CurrentUser.CreateSubKey(Key.Substring(Key.IndexOf('\\') + 1))) saved.DeleteValue(peer.Id, false);
        talks.Remove(peer.Id);
        unread.Remove(peer.Id);
        if (lan != null) lan.Forget(peer);
        Show();
    }

    // ---- Pairing ----

    Task<bool> ShowCode(string name, string code)
    {
        var answer = new TaskCompletionSource<bool>();
        OnScreen(() =>
        {
            codeAnswer = answer;
            Find<TextBlock>("ChatCodeName").Text = Lang.T("{0} ekranında da bu kod mu yazıyor?", name);
            Find<TextBlock>("ChatCodeText").Text = code;
            Find<StackPanel>("ChatCode").Visibility = Visibility.Visible;
            Find<Button>("ChatYes").IsEnabled = true;
            if (!window.IsVisible && Notify != null) Notify(Lang.T("{0} eşleşmek istiyor", name), Lang.T("Kodu karşılaştırmak için tıkla."));
        });
        return answer.Task;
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
        foreach (var peer in lan.Peers().Where(p => p.Paired)) Registry.SetValue(Key, peer.Id, peer.Name);
        Show();
        if (!paired) Hint(Lang.T("Eşleşme tamamlanmadı."));
    }

    // ---- The talk ----

    List<FrameworkElement> Talk(Peer peer)
    {
        List<FrameworkElement> talk;
        if (!talks.TryGetValue(peer.Id, out talk)) talks[peer.Id] = talk = new List<FrameworkElement>();
        return talk;
    }

    void Add(Peer peer, FrameworkElement line)
    {
        var talk = Talk(peer);
        talk.Add(line);
        if (talk.Count > 300)
        {
            lines.Children.Remove(talk[0]);
            talk.RemoveAt(0);
        }
        if (peer != selected) return;
        lines.Children.Add(line);
        Find<ScrollViewer>("ChatScroll").ScrollToEnd();
    }

    void Came(Peer from, string words)
    {
        Add(from, Bubble(words, false));
        Tell(from, words);
    }

    void Tell(Peer from, string words)
    {
        if (from == selected && lines.IsVisible && window.IsVisible) return; // being read
        if (!(from == selected && lines.IsVisible)) unread.Add(from.Id); // else it is on the desktop, maybe under other windows
        if (Notify != null) Notify(from.Name, words.Length > 200 ? words.Substring(0, 200) + "…" : words);
        Show();
    }

    // Opens the talk with whoever wrote last, after a click on the notification.
    public void OpenUnread()
    {
        if (lan != null)
        {
            var peer = lan.Peers().Find(p => unread.Contains(p.Id));
            if (peer != null) Select(peer);
        }
        Show();
        Find<System.Windows.Controls.Primitives.ToggleButton>("ChatSection").IsChecked = true;
        if (Open != null) Open();
    }

    Border Bubble(object content, bool mine)
    {
        var bubble = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 5, 9, 6), Margin = new Thickness(mine ? 36 : 0, 0, mine ? 0 : 36, 6), HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        bubble.SetResourceReference(Border.BackgroundProperty, mine ? "Accent" : "Card");
        bubble.ToolTip = DateTime.Now.ToString("HH:mm");
        var words = content as string;
        if (words == null) { bubble.Child = (UIElement)content; return bubble; }
        // A text box, so that it can be selected and copied.
        var box = new TextBox { Text = words, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
        box.SetResourceReference(Control.ForegroundProperty, mine ? "OnAccent" : "Text");
        AutomationProperties.SetName(box, mine ? Lang.T("Sen") : Lang.T("Gelen mesaj"));
        bubble.Child = box;
        return bubble;
    }

    async void SendText()
    {
        var words = text.Text.Trim();
        var to = selected;
        var by = lan;
        if (words == "" || to == null || by == null) return;
        text.Clear();
        var bubble = Bubble(words, true);
        Add(to, bubble);
        try { await Task.Run(() => by.Send(to, words)); }
        catch (Exception)
        {
            bubble.Opacity = 0.5;
            bubble.ToolTip = Lang.T("Gönderilemedi");
            var failed = new TextBlock { Text = to.Online ? Lang.T("Gönderilemedi, {0} yanıt vermiyor ya da eşleşmeyi kaldırmış", to.Name) : Lang.T("Gönderilemedi, {0} ağda görünmüyor", to.Name), TextWrapping = TextWrapping.Wrap, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(36, -3, 0, 6) };
            failed.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
            Add(to, failed);
        }
    }

    // ---- Files ----

    async void SendFiles(Peer to, string[] paths)
    {
        var by = lan;
        if (by == null) return;
        foreach (var path in paths) // one after the other, so that the other side is not asked everything at once
        {
            var transfer = new Transfer { Name = Path.GetFileName(path) };
            Add(to, FileLine(transfer, true, null));
            await Task.Run(() => by.Send(to, path, transfer));
        }
    }

    Task<bool> OfferFile(Peer from, Transfer transfer)
    {
        var answer = new TaskCompletionSource<bool>();
        OnScreen(() =>
        {
            Add(from, FileLine(transfer, false, answer));
            Tell(from, Lang.T("Dosya göndermek istiyor: {0} ({1})", transfer.Name, NetworkLoad.Amount(transfer.Size)));
        });
        return answer.Task;
    }

    FrameworkElement FileLine(Transfer transfer, bool mine, TaskCompletionSource<bool> answer)
    {
        var name = new TextBlock { Text = transfer.Name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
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
        return Bubble(all, mine);
    }

    static Button Small(string label)
    {
        return new Button { Content = new TextBlock { Text = label, Margin = new Thickness(10, 0, 10, 0) }, Height = 26, Margin = new Thickness(3, 0, 3, 0) };
    }
}
