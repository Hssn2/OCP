using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;
using Windows.Storage;

// Any Logitech mouse that speaks HID++ 2.0, which the office ones do: through a receiver, Bluetooth or a cable.
// shortcut: written from the protocol and tried on a made-up mouse only, check it when a real one is at hand.
public class LogitechMouse : DpiMouse
{
    readonly List<HidDevice> open = new List<HidDevice>();
    HidPp mouse;

    public override int MaxDpi { get { return mouse == null ? 0 : mouse.Dpis.LastOrDefault(); } } // 0 when it is fixed
    public override int DpiStep { get { return 1; } }

    // The mouse has its own list.
    public override int RoundDpi(double dpi) { return mouse.Dpis.OrderBy(d => Math.Abs(d - dpi)).First(); }

    public override Task<int> Dpi() { return MaxDpi == 0 ? Task.FromResult(0) : mouse.Dpi(); }
    public override Task<int> SetDpi(int dpi) { return mouse.SetDpi(dpi); }
    public override Task<int?> Battery() { return mouse.Battery(); }
    public override Task<string> Name() { return Task.FromResult("Logitech " + mouse.Name); }

    // Questions and most answers are long messages; a receiver tells in short ones that nothing is paired in a place.
    const string Long = "(System.DeviceInterface.Hid.UsagePage:=65280 AND System.DeviceInterface.Hid.UsageId:=2) OR (System.DeviceInterface.Hid.UsagePage:=65347 AND "
        + "(System.DeviceInterface.Hid.UsageId:=514 OR System.DeviceInterface.Hid.UsageId:=770 OR System.DeviceInterface.Hid.UsageId:=1538 OR System.DeviceInterface.Hid.UsageId:=1794))";
    const string Short = "(System.DeviceInterface.Hid.UsagePage:=65280 AND System.DeviceInterface.Hid.UsageId:=1) OR (System.DeviceInterface.Hid.UsagePage:=65347 AND "
        + "(System.DeviceInterface.Hid.UsageId:=257 OR System.DeviceInterface.Hid.UsageId:=769 OR System.DeviceInterface.Hid.UsageId:=1793))";

    static async Task<List<string>> Interfaces(string usage)
    {
        var found = await DeviceInformation.FindAllAsync("System.Devices.InterfaceClassGuid:=\"{4D1E55B2-F16F-11CF-88CB-001111000030}\" AND "
            + "System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True AND System.DeviceInterface.Hid.VendorId:=1133 AND (" + usage + ")").AsTask();
        return found.Select(d => d.Id).ToList();
    }

    static string Owner(string id) // the same for the parts of one device
    {
        int part = id.IndexOf("&Col", StringComparison.OrdinalIgnoreCase);
        return part < 0 ? id : id.Substring(0, part);
    }

    public override async Task<bool> Connected()
    {
        foreach (var device in open) device.Dispose();
        open.Clear();
        var longs = await Interfaces(Long);
        if (longs.Count == 0) return false;
        var shorts = await Interfaces(Short);
        foreach (var id in longs)
        {
            var device = await HidDevice.FromIdAsync(id, FileAccessMode.ReadWrite).AsTask();
            if (device == null) continue;
            open.Add(device);
            var talk = new HidPp(async message =>
            {
                var report = device.CreateOutputReport(message[0]);
                report.Data = message.AsBuffer();
                await device.SendOutputReportAsync(report).AsTask();
            });
            device.InputReportReceived += (s, e) => talk.Received(e.Report.Data.ToArray());
            foreach (var other in shorts.Where(s => Owner(s) == Owner(id)))
            {
                var listens = await HidDevice.FromIdAsync(other, FileAccessMode.Read).AsTask();
                if (listens == null) continue;
                open.Add(listens);
                listens.InputReportReceived += (s, e) => talk.Received(e.Report.Data.ToArray());
            }
            if (!await talk.FindMouse(id.IndexOf("PID_C5", StringComparison.OrdinalIgnoreCase) >= 0)) continue;
            mouse = talk;
            return true;
        }
        return false;
    }
}

// Logitech's protocol, version 2: a device has numbered features, and says itself at which place it keeps each of them.
// Written down in docs/protokoller.md.
public class HidPp
{
    const byte LongMessage = 0x11, Direct = 0xFF;
    const int NameAndType = 0x0005, BatteryStatus = 0x1000, UnifiedBattery = 0x1004, AdjustableDpi = 0x2201;

    readonly Func<byte[], Task> send;
    readonly SemaphoreSlim one = new SemaphoreSlim(1);
    readonly object answering = new object();
    readonly Dictionary<int, byte> places = new Dictionary<int, byte>();
    byte[] question;
    TaskCompletionSource<byte[]> answer;
    byte device;
    int mark;

    public int Timeout = 500; // milliseconds
    public string Name;
    public int[] Dpis = new int[0]; // from low to high, empty when it cannot be set

    public HidPp(Func<byte[], Task> send) { this.send = send; }

    // A receiver has up to six devices, and a keyboard can be one of them.
    public async Task<bool> FindMouse(bool receiver)
    {
        foreach (var each in receiver ? new byte[] { 1, 2, 3, 4, 5, 6 } : new[] { Direct })
        {
            device = each;
            places.Clear();
            try
            {
                if (await Place(NameAndType) == 0) continue;
                int type = (await Ask(NameAndType, 2))[0];
                if (type != 3 && type != 5) continue; // mouse, trackball
                Name = await ReadName();
                Dpis = await Place(AdjustableDpi) == 0 ? new int[0] : List(await Ask(AdjustableDpi, 1, 0));
                return true;
            }
            catch (IOException) { } // nothing there, asleep, or older than this protocol
        }
        return false;
    }

    async Task<string> ReadName()
    {
        int length = (await Ask(NameAndType, 0))[0];
        var name = new List<byte>();
        while (name.Count < length) name.AddRange((await Ask(NameAndType, 1, (byte)name.Count)).Take(16));
        return Encoding.UTF8.GetString(name.ToArray(), 0, length).Replace("Wireless Mouse ", "").Trim('\0', ' ');
    }

    // Values up to a zero; one above 0xE000 is the step between its neighbours.
    public static int[] List(byte[] answer)
    {
        var all = new List<int>();
        int step = 0;
        for (int i = 1; i + 1 < answer.Length; i += 2)
        {
            int value = answer[i] << 8 | answer[i + 1];
            if (value == 0) break;
            if (value > 0xE000) { step = value - 0xE000; continue; }
            if (step > 0 && all.Count > 0) for (int d = all.Last() + step; d < value; d += step) all.Add(d);
            all.Add(value);
            step = 0;
        }
        return all.Distinct().OrderBy(d => d).ToArray();
    }

    public async Task<int> Dpi()
    {
        var now = await Ask(AdjustableDpi, 2, 0);
        int dpi = now[1] << 8 | now[2];
        return dpi != 0 ? dpi : now[3] << 8 | now[4]; // still at its default
    }

    public async Task<int> SetDpi(int dpi)
    {
        if (!Dpis.Contains(dpi)) throw new ArgumentOutOfRangeException("dpi");
        await Ask(AdjustableDpi, 3, 0, (byte)(dpi >> 8), (byte)dpi);
        return await Dpi();
    }

    // shortcut: gaming mice that only tell their voltage (0x1001) show no battery, add their curve when one is used.
    public async Task<int?> Battery()
    {
        if (await Place(UnifiedBattery) != 0)
        {
            var status = await Ask(UnifiedBattery, 1);
            if (status[0] != 0) return Math.Min((int)status[0], 100);
            // Some only know full, good, low and critical.
            return (status[1] & 8) != 0 ? 90 : (status[1] & 4) != 0 ? 50 : (status[1] & 2) != 0 ? 20 : (status[1] & 1) != 0 ? 5 : (int?)null;
        }
        if (await Place(BatteryStatus) == 0) return null;
        int percent = (await Ask(BatteryStatus, 0))[0];
        return percent == 0 ? (int?)null : Math.Min(percent, 100); // 0 while it charges
    }

    // 0 when the device does not have the feature.
    async Task<byte> Place(int feature)
    {
        byte place;
        if (!places.TryGetValue(feature, out place)) places[feature] = place = (await Send(0, 0, (byte)(feature >> 8), (byte)feature))[0];
        return place;
    }

    async Task<byte[]> Ask(int feature, int function, params byte[] values) { return await Send(await Place(feature), function, values); }

    async Task<byte[]> Send(byte place, int function, params byte[] values)
    {
        await one.WaitAsync();
        try
        {
            mark = mark % 15 + 1; // comes back in the answer, so that a late one is not taken for the next; 0 is for what a device says unasked
            var message = new byte[20];
            message[0] = LongMessage;
            message[1] = device;
            message[2] = place;
            message[3] = (byte)(function << 4 | mark);
            values.CopyTo(message, 4);
            var waiting = new TaskCompletionSource<byte[]>();
            lock (answering) { question = message; answer = waiting; }
            await send(message);
            if (await Task.WhenAny(waiting.Task, Task.Delay(Timeout)) != waiting.Task) throw new IOException(Lang.T("Logitech mouse cevap vermedi. Uyuduysa oynatıp tekrar dene."));
            return await waiting.Task;
        }
        finally { one.Release(); }
    }

    // Everything the device says; most of it can be for other programs.
    public void Received(byte[] message)
    {
        lock (answering)
        {
            if (question == null || message.Length < 7 || message[1] != question[1]) return;
            if (message[2] == question[2] && message[3] == question[3]) answer.TrySetResult(message.Skip(4).Concat(new byte[16]).ToArray());
            else if ((message[2] == 0xFF || message[2] == 0x8F) && message[3] == question[2] && message[4] == question[3])
                answer.TrySetException(new IOException("Logitech mouse kabul etmedi (hata " + message[5] + ")."));
        }
    }
}
