// A made-up receiver with a keyboard and a mouse, answering as the protocol says; called by test.ps1.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

public class LogitechTest
{
    class Device
    {
        public byte Type;
        public string Name = "";
        public int[] Features; // at places 1, 2, 3...
        public int Dpi;
        public byte[] DpiList = { 0 }, Battery = { 0 };

        public byte[] Answer(int feature, int function, byte[] values)
        {
            if (feature == 0x0005 && function == 0) return new[] { (byte)Name.Length };
            if (feature == 0x0005 && function == 1) return Encoding.UTF8.GetBytes(Name).Skip(values[0]).Take(16).ToArray();
            if (feature == 0x0005 && function == 2) return new[] { Type };
            if (feature == 0x2201 && function == 1) return DpiList;
            if (feature == 0x2201 && function == 2) return new byte[] { 0, (byte)(Dpi >> 8), (byte)Dpi, 0x03, 0xE8 };
            if (feature == 0x2201 && function == 3) { Dpi = values[1] << 8 | values[2]; return values.Take(3).ToArray(); }
            if (feature == 0x1000 && function == 0 || feature == 0x1004 && function == 1) return Battery;
            return null;
        }
    }

    // Each question is first met with noise: another program's answer, and something nobody asked for.
    static HidPp Connect(Dictionary<int, Device> devices, bool silent)
    {
        HidPp talk = null;
        talk = new HidPp(message =>
        {
            Check(message.Length == 20 && message[0] == 0x11 && (message[3] & 15) != 0, "a long message with a mark");
            byte index = message[1], place = message[2];
            int function = message[3] >> 4;
            var values = message.Skip(4).ToArray();
            Device device;
            if (!devices.TryGetValue(index, out device))
            {
                if (!silent) Task.Run(() => talk.Received(new byte[] { 0x10, index, 0x8F, place, message[3], 8, 0 }));
                return Task.FromResult(0);
            }
            byte[] answer = place == 0 && function == 0 ? new[] { (byte)(Array.IndexOf(device.Features, values[0] << 8 | values[1]) + 1) }
                : place > 0 && place <= device.Features.Length ? device.Answer(device.Features[place - 1], function, values) : null;
            var report = new byte[20];
            report[0] = 0x11;
            report[1] = index;
            new[] { place, message[3] }.Concat(answer ?? new byte[0]).ToArray().CopyTo(report, 2);
            if (answer == null) new byte[] { 0xFF, place, message[3], 7 }.CopyTo(report, 2);
            Task.Run(() =>
            {
                var noise = Enumerable.Repeat((byte)0x55, 20).ToArray();
                noise[1] = index;
                noise[2] = place;
                noise[3] = (byte)(message[3] & 0xF0);
                talk.Received(noise);
                talk.Received(noise.Select((b, i) => i == 1 ? (byte)(index + 1) : i == 3 ? message[3] : b).ToArray());
                talk.Received(report);
            });
            return Task.FromResult(0);
        }) { Timeout = 200 };
        return talk;
    }

    public static void Run() { Task.Run(new Func<Task>(All)).GetAwaiter().GetResult(); }

    static async Task All()
    {
        var keyboard = new Device { Type = 0, Name = "K780", Features = new[] { 0x0005, 0x1000 } };
        var master = new Device { Type = 3, Name = "Wireless Mouse MX Master 3S", Features = new[] { 0x0001, 0x0005, 0x1004, 0x2201 }, Dpi = 1000,
            DpiList = new byte[] { 0, 0x00, 0xC8, 0xE0, 0x32, 0x1F, 0x40, 0, 0 }, Battery = new byte[] { 85, 8, 0 } }; // 200 to 8000 by 50
        var talk = Connect(new Dictionary<int, Device> { { 1, keyboard }, { 3, master } }, false);
        Check(await talk.FindMouse(true), "the mouse is found behind the keyboard");
        Check(talk.Name == "MX Master 3S", "name in two pieces: " + talk.Name);
        Check(talk.Dpis.First() == 200 && talk.Dpis[1] == 250 && talk.Dpis.Last() == 8000 && talk.Dpis.Length == 157, "range of DPI");
        Check(await talk.Dpi() == 1000 && await talk.SetDpi(1650) == 1650 && master.Dpi == 1650, "DPI is set");
        Check(await talk.Battery() == 85, "battery");
        try { await talk.SetDpi(1660); Check(false, "refuses a DPI that is not on the list"); } catch (ArgumentOutOfRangeException) { }
        await Task.WhenAll(Enumerable.Range(0, 20).Select(async i => Check(i % 2 == 0 ? await talk.Battery() == 85 : await talk.Dpi() == 1650, "questions at the same time")));

        // Bluetooth, separate values, still at its default, and a battery that only knows a level.
        var direct = new Device { Type = 3, Name = "M720", Features = new[] { 0x0005, 0x2201, 0x1004 }, DpiList = new byte[] { 0, 0x01, 0x90, 0x03, 0xE8, 0x06, 0x40 }, Battery = new byte[] { 0, 2, 0 } };
        talk = Connect(new Dictionary<int, Device> { { 0xFF, direct } }, false);
        Check(await talk.FindMouse(false) && string.Join(",", talk.Dpis) == "400,1000,1600" && await talk.Dpi() == 1000 && await talk.Battery() == 20, "a direct mouse");

        // Fixed DPI, older battery feature, charging.
        var basic = new Device { Type = 3, Name = "M185", Features = new[] { 0x0005, 0x1000 }, Battery = new byte[] { 50, 20, 0 } };
        talk = Connect(new Dictionary<int, Device> { { 1, basic } }, false);
        Check(await talk.FindMouse(true) && talk.Dpis.Length == 0 && await talk.Battery() == 50, "a mouse with a fixed DPI");
        basic.Battery = new byte[] { 0, 0, 1 };
        Check(await talk.Battery() == null, "unknown while charging");

        Check(!await Connect(new Dictionary<int, Device> { { 1, keyboard } }, false).FindMouse(true), "only a keyboard");
        Check(!await Connect(new Dictionary<int, Device>(), true).FindMouse(false), "no answer at all");
    }

    static void Check(bool ok, string what) { if (!ok) throw new Exception("Logitech: " + what); }
}
