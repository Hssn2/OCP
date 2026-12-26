using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

public class ModuleItem
{
    public string Id, Name;
    public bool On;
    public FrameworkElement Element;
}

// A box on the panel that the user can move, colour, trim and switch off.
public class Module
{
    public const int Line = 0, Bars = 1, NoChart = 2;

    public string Id, Name, Icon;
    public int Column, Span = 2; // of the four, see Tiles
    public double Tall; // of each graph or the talk, 0 is as it was made
    public bool On = true;
    public bool Pinned; // on the desktop instead of on the panel
    public int Chart;
    public string Color = ""; // like "1D9E75", empty follows Windows
    public List<ModuleItem> Items;
    public Border Box;
    public List<FrameworkElement> Stretch; // what Tall is for

    public bool HasGraphs { get { return Id == "System" || Id == "Network"; } }

    // Only these can go on the desktop.
    // shortcut: the other modules follow Windows only while the panel is open, let Popup.live run for them to pin those too.
    public bool Live { get { return HasGraphs || Id == "Chat"; } }
    // Narrower than this its buttons do not fit.
    public int Least { get { return Id == "Shortcut" || Id == "Chat" ? 2 : 1; } }

    public bool InPanel { get { return On && !Pinned; } }
}

public class Modules
{
    const string Key = Popup.OwnKey + @"\Modules"; // Units, Layout, and per module <id>.Color, .Hidden, .Pinned, .Chart, .Tall and .At (its place on the desktop)

    public readonly List<Module> All; // in the order on the panel
    public int Columns = Tiles.Most;

    readonly Window window;
    readonly Tiles host;
    readonly Dictionary<Module, Window> pins = new Dictionary<Module, Window>();

    public double Height { get { return host.ActualHeight; } } // of all of them on the panel

    public event Action Changed, Resized; // Resized: a module on the panel became higher or lower

    // A module or item that starts with "-" is off until the user asks for it.
    static readonly string[] Known =
    {
        "Mouse|Mouse|\uE962|0|Dpi=DPI ayarı|Speed=İşaretçi hızı|-Scroll=Kaydırma satırı|-DoubleClick=Çift tıklama süresi|-Acceleration=İşaretçi hızlandırması",
        "Keyboard|Klavye|\uE765|0|Speed=Tekrar hızı|Delay=Tekrar gecikmesi",
        "Shortcut|Kısayollar|\uE945|0|List=Kısayol listesi|New=Yeni kısayol ekleme",
        "Screen|Ekran|\uE7F4|2|Brightness=Parlaklık|Projection=Yansıt / genişlet|Night=Gece ışığı|-Strength=Gece ışığı gücü",
        "Sound|Ses|\uE767|2|Outputs=Çıkış aygıtı|Speaker=Ses düzeyi|Microphone=Mikrofon|-Inputs=Giriş aygıtı|-Apps=Uygulama sesleri|-Windows=Windows ses ayarları",
        "System|Sistem|\uE9D9|0|Cpu=İşlemci|Ram=Bellek|Gpu=Ekran kartı|Disk=Disk|Space=Depolama|Net=Ağ hızı",
        "Network|Ağ|\uE968|2|Down=Gelen hız|Up=Giden hız|Total=Toplam|Local=Yerel IP|Public=İnternet IP'si",
        "Video|Uçan video|\uE8B2|2|Size=Boyut|Corner=Köşe|Opacity=Opaklık|Key=Kısayol tuşu",
        "-Chat|Mesaj|\uE8BD|2|Talk=Yazışma|Add=Bilgisayar ekleme"
    };

    public static List<Module> Defaults()
    {
        return Known.Select(line => line.Split('|')).Select(part => new Module
        {
            Id = part[0].TrimStart('-'), On = part[0][0] != '-', Name = Lang.T(part[1]), Icon = part[2], Column = int.Parse(part[3]),
            Items = part.Skip(4).Select(item => item.TrimStart('-').Split('=')).Zip(part.Skip(4), (item, raw) => new ModuleItem { Id = item[0], Name = Lang.T(item[1]), On = raw[0] != '-' }).ToList()
        }).ToList();
    }

    public Modules(Window window)
    {
        this.window = window;
        host = (Tiles)window.FindName("Modules");
        All = Read(Registry.GetValue(Key, "Layout", null) as string, Defaults());
        // Before 1.6 there were one or two columns, each as wide as two are now.
        Columns = Math.Max(2, Math.Min(Tiles.Most, Registry.GetValue(Key, "Units", null) as int? ?? (Registry.GetValue(Key, "Columns", null) as int? == 1 ? 2 : Tiles.Most)));
        foreach (var module in All)
        {
            module.Box = (Border)window.FindName(module.Id + "Module");
            module.Color = Registry.GetValue(Key, module.Id + ".Color", null) as string ?? "";
            module.Pinned = module.Live && Registry.GetValue(Key, module.Id + ".Pinned", null) as int? == 1;
            module.Chart = Registry.GetValue(Key, module.Id + ".Chart", null) as int? ?? Module.Line;
            double tall;
            double.TryParse(Registry.GetValue(Key, module.Id + ".Tall", null) as string, NumberStyles.Any, CultureInfo.InvariantCulture, out tall);
            module.Stretch = Stretches.Where(s => s.StartsWith(module.Id + ".")).Select(s => (FrameworkElement)window.FindName(s.Substring(module.Id.Length + 1))).ToList();
            foreach (var part in module.Stretch) part.Tag = part.Height; // as it was made
            module.Tall = module.Stretch.Count == 0 || tall <= 0 ? 0 : LimitTall(module, tall);
            var hidden = Registry.GetValue(Key, module.Id + ".Hidden", null) as string;
            foreach (var item in module.Items)
            {
                item.Element = (FrameworkElement)window.FindName(module.Id + "Item" + item.Id);
                if (hidden != null) item.On = !hidden.Split(',').Contains(item.Id);
            }
        }
        foreach (var module in All) module.Box.SizeChanged += (s, e) => { if (e.HeightChanged && Resized != null) Resized(); };
        Show();
    }

    static readonly string[] Stretches = { "System.CpuGraph", "System.RamGraph", "System.GpuGraph", "System.DiskGraph", "System.NetGraph", "Network.DownGraph", "Network.UpGraph", "Chat.ChatScroll" };

    public static double LimitTall(Module module, double tall)
    {
        double made = (double)module.Stretch[0].Tag;
        return Math.Max(made / 2, Math.Min(tall, made * 5));
    }

    // Layout is "Mouse:0:2:1;Sound:0:4:0": id, column, how many columns wide, on. Modules that a newer version brought along are not in it and come last.
    // Before 1.6 it was id, place, on, with left, right and both halves as places.
    public static List<Module> Read(string layout, List<Module> known)
    {
        var found = new List<Module>();
        foreach (var part in (layout ?? "").Split(';').Select(p => p.Split(':')))
        {
            var module = known.Find(m => m.Id == part[0]);
            int column, span;
            if (module == null || found.Contains(module) || part.Length < 3 || part.Length > 4 || !int.TryParse(part[1], out column) || !int.TryParse(part[2], out span)) continue;
            if (part.Length == 3)
            {
                span = column == 2 ? 4 : 2;
                column = column == 1 ? 2 : column == 2 ? 0 : column;
            }
            if (column < 0 || column >= Tiles.Most || span < 1 || span > Tiles.Most) continue;
            module.Span = Math.Max(module.Least, span);
            module.Column = Tiles.Column(column, module.Span, Tiles.Most);
            module.On = part.Last() == "1";
            found.Add(module);
        }
        return found.Concat(known.Except(found)).ToList();
    }

    public static string Write(IEnumerable<Module> modules)
    {
        return string.Join(";", modules.Select(m => m.Id + ":" + m.Column + ":" + m.Span + ":" + (m.On ? 1 : 0)));
    }

    public void Save()
    {
        Registry.SetValue(Key, "Layout", Write(All));
        Registry.SetValue(Key, "Units", Columns);
        foreach (var module in All)
        {
            Registry.SetValue(Key, module.Id + ".Color", module.Color);
            Registry.SetValue(Key, module.Id + ".Hidden", string.Join(",", module.Items.Where(i => !i.On).Select(i => i.Id)));
            Registry.SetValue(Key, module.Id + ".Tall", module.Tall.ToString(CultureInfo.InvariantCulture));
            if (!module.Live) continue;
            Registry.SetValue(Key, module.Id + ".Pinned", module.Pinned ? 1 : 0);
            Registry.SetValue(Key, module.Id + ".Chart", module.Chart);
        }
        Show();
        if (Changed != null) Changed();
    }

    public void Show()
    {
        window.Width = Tiles.WidthOf(Columns) + 22;
        foreach (var module in All)
        {
            module.Box.Visibility = module.On ? Visibility.Visible : Visibility.Collapsed;
            foreach (var item in module.Items) item.Element.Visibility = item.On ? Visibility.Visible : Visibility.Collapsed;
            foreach (var part in module.Stretch) part.Height = module.Tall > 0 ? module.Tall : (double)part.Tag;
            // The colours inside the box are looked up from the inside out, so this one wins from the Windows accent.
            module.Box.Resources.Clear();
            if (module.Color == "") continue;
            var color = Parse(module.Color);
            module.Box.Resources["Accent"] = new SolidColorBrush(color);
            module.Box.Resources["OnAccent"] = new SolidColorBrush(Theme.TextOn(color));
        }
        // Hidden ones stay in the window, last, because the rest of the panel keeps filling them.
        Arrange(host, All.Where(m => !m.On || !m.Pinned).OrderBy(m => !m.On), m => m.Box, Columns);
        KeepPins();
    }

    // Called again and again, because the pins go down with Explorer when that restarts.
    public void KeepPins()
    {
        foreach (var each in All.Where(m => m.Live))
        {
            var module = each;
            Window pin;
            pins.TryGetValue(module, out pin);
            if (!module.On || !module.Pinned)
            {
                if (pin != null) pin.Close();
                continue;
            }
            if (pin == null)
            {
                if (Desktop.Handle == IntPtr.Zero) continue;
                Detach(module.Box);
                pins[module] = pin = Desktop.Pin(module, window, at => Registry.SetValue(Key, module.Id + ".At", (int)at.X + ";" + (int)at.Y));
                pin.Closed += (s, e) => pins.Remove(module);
                var place = PinPlace(Registry.GetValue(Key, module.Id + ".At", null) as string, All.Where(m => m.Live).ToList().IndexOf(module));
                pin.Left = place.X;
                pin.Top = place.Y;
                pin.Show();
            }
            pin.Width = Tiles.WidthOf(module.Span); // as on the panel
        }
    }

    // Where the user left it, but never out of sight when a monitor is gone. At first in the top right corner, one below the other.
    static Point PinPlace(string saved, int index)
    {
        var place = new Point(SystemParameters.WorkArea.Right - 350, SystemParameters.WorkArea.Top + 18 + index * 300);
        var parts = (saved ?? "").Split(';');
        int x, y;
        if (parts.Length == 2 && int.TryParse(parts[0], out x) && int.TryParse(parts[1], out y)) place = new Point(x, y);
        double left = SystemParameters.VirtualScreenLeft, top = SystemParameters.VirtualScreenTop;
        return new Point(Math.Max(left, Math.Min(place.X, left + SystemParameters.VirtualScreenWidth - 100)), Math.Max(top, Math.Min(place.Y, top + SystemParameters.VirtualScreenHeight - 60)));
    }

    static void Detach(FrameworkElement part) { if (part.Parent != null) ((Panel)part.Parent).Children.Remove(part); }

    public static Color Parse(string color) { return (Color)ColorConverter.ConvertFromString("#" + color); }

    public static void Arrange(Tiles host, IEnumerable<Module> modules, Func<Module, FrameworkElement> look, int columns)
    {
        var parts = modules.ToList();
        foreach (var module in parts) Detach(look(module));
        host.Children.Clear();
        host.Columns = columns;
        foreach (var module in parts)
        {
            Grid.SetColumn(look(module), module.Column);
            Grid.SetColumnSpan(look(module), module.Span);
            host.Children.Add(look(module));
        }
        host.InvalidateMeasure();
    }

    // Whether one can be above the other.
    public static bool Meet(Module a, Module b, int columns)
    {
        int ofA = Tiles.Column(a.Column, a.Span, columns), ofB = Tiles.Column(b.Column, b.Span, columns);
        return ofA < ofB + Tiles.Span(b.Span, columns) && ofB < ofA + Tiles.Span(a.Span, columns);
    }

    // Puts a module where it was dropped: before the first module of those columns whose middle is below the pointer.
    // "middles" holds the vertical middle of the other modules that are on.
    public static List<Module> Move(List<Module> all, Module moved, int column, double y, Dictionary<Module, double> middles, int columns)
    {
        var rest = all.Where(m => m != moved).ToList();
        moved.Column = Tiles.Column(column, moved.Span, columns);
        moved.On = true;
        moved.Pinned = false;
        var next = rest.Find(m => middles.ContainsKey(m) && middles[m] > y && Meet(m, moved, columns));
        rest.Insert(next == null ? rest.Count : rest.IndexOf(next), moved);
        return rest;
    }
}
