using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

// Processor, memory and graphics card load in percent, as Task Manager shows them. NaN when unknown.
public class SystemLoad
{
    [StructLayout(LayoutKind.Sequential)] struct CounterValue { public int Status; public double Value; }
    [StructLayout(LayoutKind.Sequential)] struct CounterItem { public IntPtr Name; public CounterValue Value; }
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public int Size, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr counter, int format, ref int size, out int count, IntPtr items);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    readonly IntPtr query, processor, graphics, diskIdle, diskBytes;
    public double Cpu = double.NaN, Gpu = double.NaN, Ram = double.NaN, Disk = double.NaN, DiskSpeed = double.NaN;
    public List<DriveInfo> Drives = new List<DriveInfo>();
    int age;
    public ulong RamUsed, RamTotal;

    public SystemLoad()
    {
        PdhOpenQuery(null, IntPtr.Zero, out query);
        PdhAddEnglishCounter(query, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out processor);
        PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out graphics);
        PdhAddEnglishCounter(query, @"\PhysicalDisk(*)\% Idle Time", IntPtr.Zero, out diskIdle);
        PdhAddEnglishCounter(query, @"\PhysicalDisk(_Total)\Disk Bytes/sec", IntPtr.Zero, out diskBytes);
    }

    public void Read()
    {
        PdhCollectQueryData(query);
        // Counts turbo speed as more than 100%; Task Manager stops at 100 too.
        Cpu = Math.Min(100, Values(processor).Select(v => v.Value).DefaultIfEmpty(double.NaN).First());
        Gpu = Busiest(Values(graphics));
        // The busiest disk, and a disk is busy whenever it is not idle.
        Disk = Values(diskIdle).Where(v => v.Key != "_Total").Select(v => Math.Max(0, 100 - v.Value)).DefaultIfEmpty(double.NaN).Max();
        DiskSpeed = Values(diskBytes).Select(v => v.Value).DefaultIfEmpty(double.NaN).First();
        // Not the network drives: asking one that is gone takes half a minute.
        if (age++ % 10 == 0) Drives = DriveInfo.GetDrives().Where(d => (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady).ToList();
        var memory = new MemoryStatus { Size = Marshal.SizeOf(typeof(MemoryStatus)) };
        if (!GlobalMemoryStatusEx(ref memory)) return;
        RamTotal = memory.Total;
        RamUsed = memory.Total - memory.Free;
        Ram = 100.0 * RamUsed / RamTotal;
    }

    // There is one counter per process and engine (3D, video, copy...). A card is as busy as its busiest engine.
    public static double Busiest(IEnumerable<KeyValuePair<string, double>> values)
    {
        return values.GroupBy(v => v.Key.Substring(Math.Max(0, v.Key.IndexOf("_luid", StringComparison.Ordinal))))
            .Select(engine => Math.Min(100, engine.Sum(v => v.Value))).DefaultIfEmpty(double.NaN).Max();
    }

    static List<KeyValuePair<string, double>> Values(IntPtr counter)
    {
        const int AsDouble = 0x200;
        var values = new List<KeyValuePair<string, double>>();
        int size = 0, count;
        PdhGetFormattedCounterArray(counter, AsDouble, ref size, out count, IntPtr.Zero);
        if (size == 0) return values;
        var items = Marshal.AllocHGlobal(size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, AsDouble, ref size, out count, items) != 0) return values;
            for (int i = 0; i < count; i++)
            {
                var item = (CounterItem)Marshal.PtrToStructure(items + i * Marshal.SizeOf(typeof(CounterItem)), typeof(CounterItem));
                if (item.Value.Status <= 1) values.Add(new KeyValuePair<string, double>(Marshal.PtrToStringUni(item.Name), item.Value.Value)); // 0 and 1 are valid data
            }
        }
        finally { Marshal.FreeHGlobal(items); }
        return values;
    }
}

// The network adapter that leads to the internet, or any connected one without internet.
public class NetworkLoad
{
    NetworkInterface adapter;
    int age;
    long lastReceived, lastSent;
    readonly Stopwatch since = new Stopwatch();

    public string Name, LocalIp; // null when not connected
    public double Down = double.NaN, Up = double.NaN; // bytes per second
    public long Received, Sent;

    public void Read()
    {
        if (age++ % 5 == 0) FindAdapter();
        if (adapter == null) { Down = Up = double.NaN; return; }
        var now = adapter.GetIPStatistics();
        double seconds = since.Elapsed.TotalSeconds;
        bool first = !since.IsRunning;
        Received = now.BytesReceived;
        Sent = now.BytesSent;
        Down = first ? double.NaN : Math.Max(0, Received - lastReceived) / seconds;
        Up = first ? double.NaN : Math.Max(0, Sent - lastSent) / seconds;
        lastReceived = Received;
        lastSent = Sent;
        since.Restart();
    }

    void FindAdapter()
    {
        var connected = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => new { Adapter = n, Ip = a.Address.ToString() })).ToList();
        var route = RouteIp();
        var found = connected.Find(c => c.Ip == route) ?? connected.FirstOrDefault();
        if (found == null || adapter == null || found.Adapter.Id != adapter.Id) since.Reset();
        adapter = found == null ? null : found.Adapter;
        Name = found == null ? null : adapter.Name;
        LocalIp = found == null ? null : found.Ip;
    }

    // Connecting a UDP socket sends nothing; Windows only picks the address it would send from.
    static string RouteIp()
    {
        using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
        {
            try { socket.Connect("1.1.1.1", 53); }
            catch (SocketException) { return null; }
            return ((IPEndPoint)socket.LocalEndPoint).Address.ToString();
        }
    }

    // Only an outside server can tell this one. By IP address, so that the answer is the IPv4 one.
    public static string PublicIp()
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create("https://1.1.1.1/cdn-cgi/trace");
        request.Timeout = 5000;
        using (var response = request.GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream()))
            return IpIn(reader.ReadToEnd());
    }

    // The answer is lines like "ip=203.0.113.7".
    public static string IpIn(string trace)
    {
        var line = trace.Split('\n').FirstOrDefault(l => l.StartsWith("ip=", StringComparison.Ordinal));
        IPAddress ip;
        if (line == null || !IPAddress.TryParse(line.Substring(3).Trim(), out ip)) throw new InvalidDataException(Lang.T("Adres okunamadı."));
        return ip.ToString();
    }

    public static string Speed(double bytes)
    {
        return double.IsNaN(bytes) ? "–" : bytes < 999.5 * 1024 ? (bytes / 1024).ToString("0") + " " + Lang.T("KB/sn") : (bytes / 1024 / 1024).ToString("0.0") + " " + Lang.T("MB/sn");
    }

    public static string Amount(double bytes)
    {
        double mega = bytes / 1024 / 1024;
        return mega < 999.5 ? mega.ToString("0") + " MB" : mega < 999.5 * 1024 ? (mega / 1024).ToString("0.0") + " GB" : (mega / 1024 / 1024).ToString("0.0") + " TB";
    }
}

// The last minute of one value.
public class Graph
{
    const int Points = 60;
    readonly Queue<double> values = new Queue<double>();
    readonly Module module;
    readonly double floor; // the top of the graph is at least this
    readonly bool grows;
    readonly Border frame;
    readonly Canvas canvas = new Canvas { ClipToBounds = true };
    readonly Path area = new Path { Opacity = 0.25 }, line = new Path { StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };

    public Graph(Border frame, Module module, double floor, bool grows)
    {
        this.frame = frame;
        this.module = module;
        this.floor = floor;
        this.grows = grows;
        area.SetResourceReference(Shape.FillProperty, "Accent");
        line.SetResourceReference(Shape.StrokeProperty, "Accent");
        canvas.Children.Add(area);
        canvas.Children.Add(line);
        frame.Child = canvas;
        frame.IsVisibleChanged += (s, e) => Draw();
        canvas.SizeChanged += (s, e) => Draw();
    }

    public void Add(double value)
    {
        if (values.Count == 0 && double.IsNaN(value)) return; // speeds and loads need two readings
        values.Enqueue(double.IsNaN(value) ? 0 : value);
        if (values.Count > Points) values.Dequeue();
        Draw();
    }

    public void Draw()
    {
        frame.Visibility = module.Chart == Module.NoChart ? Visibility.Collapsed : Visibility.Visible;
        double width = canvas.ActualWidth, height = canvas.ActualHeight;
        if (!frame.IsVisible || width == 0 || values.Count == 0) return;
        double top = grows ? Math.Max(floor, values.Max()) : floor;
        bool bars = module.Chart == Module.Bars;
        double step = width / (bars ? Points : Points - 1);
        // The newest value is on the right.
        var points = values.Select((v, i) => new Point(width - (values.Count - (bars ? 0 : 1) - i) * step, height - 1 - v / top * (height - 2))).ToList();
        if (bars)
        {
            var all = new GeometryGroup();
            foreach (var p in points) all.Children.Add(new RectangleGeometry(new Rect(p.X, p.Y, Math.Max(1, step - 1), height - p.Y)));
            area.Data = all;
            area.Opacity = 0.8;
            line.Data = null;
            return;
        }
        area.Data = new PathGeometry(new[] { new PathFigure(new Point(points[0].X, height), points.Concat(new[] { new Point(width, height) }).Select(p => new LineSegment(p, false)), true) });
        area.Opacity = 0.25;
        line.Data = new PathGeometry(new[] { new PathFigure(points[0], points.Skip(1).Select(p => new LineSegment(p, true)), false) });
    }
}

// Fills the System and Network modules.
public class Meters
{
    const string Hidden = "•••";

    readonly Window window;
    readonly Module system, network;
    readonly SystemLoad load = new SystemLoad();
    readonly NetworkLoad traffic = new NetworkLoad();
    readonly Graph cpu, ram, gpu, disk, net, down, up;
    string shownDrives;
    readonly Button publicShow;
    string publicFor; // the local address that the public one was asked for

    T Find<T>(string name) { return (T)window.FindName(name); }

    public Meters(Window window, Modules modules)
    {
        this.window = window;
        system = modules.All.Find(m => m.Id == "System");
        network = modules.All.Find(m => m.Id == "Network");
        cpu = new Graph(Find<Border>("CpuGraph"), system, 100, false);
        ram = new Graph(Find<Border>("RamGraph"), system, 100, false);
        gpu = new Graph(Find<Border>("GpuGraph"), system, 100, false);
        disk = new Graph(Find<Border>("DiskGraph"), system, 100, false);
        net = new Graph(Find<Border>("NetGraph"), system, 100 * 1024, true);
        // At least 100 KB/s high, otherwise the background noise looks like a busy line.
        down = new Graph(Find<Border>("DownGraph"), network, 100 * 1024, true);
        up = new Graph(Find<Border>("UpGraph"), network, 100 * 1024, true);
        modules.Changed += () => { foreach (var graph in new[] { cpu, ram, gpu, disk, net, down, up }) graph.Draw(); };
        publicShow = Find<Button>("PublicShow");
        publicShow.Click += (s, e) => { if (publicFor == null) ShowPublic(); else HidePublic(); };
        HidePublic();
    }

    // Also while nothing is visible, so that the graphs show the last minute as soon as the panel opens.
    public async Task Sample()
    {
        if (system.On)
        {
            await Task.Run(() => load.Read());
            Find<TextBlock>("CpuText").Text = Percent(load.Cpu);
            Find<TextBlock>("GpuText").Text = Percent(load.Gpu);
            Find<TextBlock>("RamText").Text = (load.RamUsed / 1073741824.0).ToString("0.0") + " / " + (load.RamTotal / 1073741824.0).ToString("0") + " GB · " + Percent(load.Ram);
            cpu.Add(load.Cpu);
            ram.Add(load.Ram);
            gpu.Add(load.Gpu);
            Find<TextBlock>("DiskText").Text = NetworkLoad.Speed(load.DiskSpeed) + " · " + Percent(load.Disk);
            disk.Add(load.Disk);
            ShowDrives(load.Drives);
        }
        if (!network.On && !system.On) return;
        await Task.Run(() => traffic.Read());
        if (system.On)
        {
            Find<TextBlock>("NetText").Text = ("↓ " + NetworkLoad.Speed(traffic.Down) + "  ↑ " + NetworkLoad.Speed(traffic.Up)).Replace("/", "/\u2060"); // no new line inside "MB/s"
            net.Add(traffic.Down + traffic.Up);
        }
        if (network.On)
        {
            Find<TextBlock>("DownText").Text = NetworkLoad.Speed(traffic.Down);
            Find<TextBlock>("UpText").Text = NetworkLoad.Speed(traffic.Up);
            Find<TextBlock>("TotalText").Text = Lang.T("{0} alındı · {1} gönderildi", NetworkLoad.Amount(traffic.Received), NetworkLoad.Amount(traffic.Sent));
            Find<TextBlock>("LocalName").Text = Lang.T("Yerel IP") + (traffic.Name == null ? "" : " · " + traffic.Name);
            Set(Find<TextBox>("LocalText"), traffic.LocalIp ?? Lang.T("bağlı değil"));
            down.Add(traffic.Down);
            up.Add(traffic.Up);
            if (publicFor != null && publicFor != (traffic.LocalIp ?? "")) HidePublic(); // another network, another address
        }
    }

    void ShowDrives(List<DriveInfo> drives)
    {
        List<Tuple<string, long, long>> all;
        try { all = drives.Select(d => Tuple.Create(d.Name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize)).ToList(); }
        catch (IOException) { return; } // just pulled out, gone at the next look
        var now = string.Join("|", all);
        if (now == shownDrives) return;
        shownDrives = now;
        var list = Find<StackPanel>("Drives");
        list.Children.Clear();
        foreach (var drive in all)
        {
            var text = new TextBlock { Text = Lang.T("{0} boş / {1}", NetworkLoad.Amount(drive.Item2), NetworkLoad.Amount(drive.Item3)) };
            text.SetResourceReference(FrameworkElement.StyleProperty, "Value");
            var row = new Row();
            row.Children.Add(text);
            row.Children.Add(new TextBlock { Text = drive.Item1 });
            double used = drive.Item3 == 0 ? 0 : 1 - (double)drive.Item2 / drive.Item3;
            var bar = new Grid { Height = 6, Margin = new Thickness(0, 3, 0, 8) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(used, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - used, GridUnitType.Star) });
            var back = new Border { CornerRadius = new CornerRadius(3) };
            back.SetResourceReference(Border.BackgroundProperty, "Track");
            Grid.SetColumnSpan(back, 2);
            var fill = new Border { CornerRadius = new CornerRadius(3) };
            fill.SetResourceReference(Border.BackgroundProperty, used > 0.9 ? "Low" : "Accent");
            bar.Children.Add(back);
            bar.Children.Add(fill);
            list.Children.Add(row);
            list.Children.Add(bar);
        }
    }

    static string Percent(double value) { return double.IsNaN(value) ? "–" : Lang.Percent(value.ToString("0")); }

    // Setting the same text again would drop what the user is selecting to copy.
    static void Set(TextBox box, string text) { if (box.Text != text) box.Text = text; }

    async void ShowPublic()
    {
        publicShow.IsEnabled = false;
        Set(Find<TextBox>("PublicText"), Lang.T("soruluyor…"));
        string ip = null;
        try { ip = await Task.Run(() => NetworkLoad.PublicIp()); }
        catch (Exception) { } // offline or blocked, the text below says so
        publicShow.IsEnabled = true;
        if (ip == null) { Set(Find<TextBox>("PublicText"), Lang.T("alınamadı")); return; }
        Set(Find<TextBox>("PublicText"), ip);
        ShowEye("\uED1A", Lang.T("Gizle"));
        publicFor = traffic.LocalIp ?? "";
    }

    void ShowEye(string glyph, string hint)
    {
        Find<TextBlock>("PublicEye").Text = glyph;
        publicShow.ToolTip = hint;
        AutomationProperties.SetName(publicShow, hint);
    }

    void HidePublic()
    {
        publicFor = null;
        ShowEye("\uE7B3", Lang.T("Adresini öğrenmek için Cloudflare'e sorar"));
        Set(Find<TextBox>("PublicText"), Hidden);
    }
}
