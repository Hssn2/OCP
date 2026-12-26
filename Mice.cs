using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;
using Windows.Storage;

// A mouse whose DPI can be set. Every brand has its own protocol: to add one, derive from this and put it in Brands.
public abstract class DpiMouse
{
    public static readonly DpiMouse[] Brands = { new RazerMouse(), new SteelSeriesMouse(), new LogitechMouse() };

    public const int MinDpi = 100;
    public abstract int MaxDpi { get; } // 0 when it cannot be set
    public abstract int DpiStep { get; }

    public abstract Task<bool> Connected();
    public abstract Task<int> Dpi(); // 0 when unknown
    public abstract Task<int> SetDpi(int dpi); // returns what the mouse ended up with
    public virtual Task<int?> Battery() { return Task.FromResult<int?>(null); }

    public virtual async Task<string> Name()
    {
        var device = await InputDevice.Mouse();
        return device == null ? "Mouse" : device.Name;
    }

    public virtual int RoundDpi(double dpi)
    {
        return Math.Max(MinDpi, Math.Min(MaxDpi, (int)Math.Round(dpi / DpiStep) * DpiStep));
    }
}

// On a cable, written down in docs/protokoller.md. These models share one command; the others need their own.
public class SteelSeriesMouse : DpiMouse
{
    // Product id and the USB interface that takes commands.
    static readonly Dictionary<string, int> Models = new Dictionary<string, int>
    {
        { "183C", 0 }, { "183E", 0 },                // Rival 5
        { "183A", 3 }, { "187A", 3 },                // Aerox 3 Wireless
        { "1850", 3 },                               // Aerox 5
        { "1854", 3 }, { "185E", 3 }, { "1862", 3 }, // Aerox 5 Wireless
        { "185A", 3 }, { "1876", 3 },                // Aerox 9 Wireless
        { "1842", 3 }, { "184A", 3 }                 // Prime Wireless
    };

    // The code of 100, 200, 300... DPI: they count up, but the sensor leaves these out.
    static readonly byte[] Codes = Enumerable.Range(0, 0xD7).Except(new[] { 1, 8, 15, 21, 28, 34, 36, 43, 49, 55, 61, 67, 73, 79, 85, 91, 97, 103,
        109, 115, 121, 127, 133, 139, 145, 151, 157, 163, 169, 175, 190, 193, 200, 206, 212 }).Select(code => (byte)code).ToArray();

    static readonly byte[] KeepAfterUnplugging = { 0x11, 0 };

    public override int MaxDpi { get { return 18000; } }
    public override int DpiStep { get { return 100; } }

    public override async Task<bool> Connected() { return await Find() != null; }

    // The mouse cannot be asked, so this is what was last set here.
    public override Task<int> Dpi() { return Task.FromResult(Registry.GetValue(Popup.OwnKey, "SteelSeriesDpi", null) as int? ?? 0); }

    public override async Task<int> SetDpi(int dpi)
    {
        var command = Command(dpi);
        var id = await Find();
        if (id == null) throw new IOException(Lang.T("SteelSeries mouse bulunamadı."));
        using (var device = await HidDevice.FromIdAsync(id, FileAccessMode.ReadWrite).AsTask())
        {
            if (device == null) throw new IOException(Lang.T("Mouse'a ulaşılamadı. SteelSeries GG açıksa kapatıp tekrar dene."));
            await Send(device, command);
            await Task.Delay(50); // the mouse needs a moment between commands
            await Send(device, KeepAfterUnplugging);
        }
        Registry.SetValue(Popup.OwnKey, "SteelSeriesDpi", dpi);
        return dpi;
    }

    // Always sends the whole list that the mouse's DPI button walks through: the values on the panel's buttons and the chosen one.
    public static byte[] Command(int dpi)
    {
        if (dpi < MinDpi || dpi > Codes.Length * 100 || dpi % 100 != 0) throw new ArgumentOutOfRangeException("dpi");
        var stages = new[] { 800, 1600, 2000, 3200, dpi }.Distinct().OrderBy(d => d).ToList();
        return new byte[] { 0x2D, (byte)stages.Count, (byte)stages.IndexOf(dpi) }.Concat(stages.Select(d => Codes[d / 100 - 1])).ToArray();
    }

    static async Task<string> Find()
    {
        var found = await DeviceInformation.FindAllAsync(HidDevice.GetDeviceSelector(0xFFC0, 1)).AsTask();
        return found.Select(d => d.Id).FirstOrDefault(id => Models.Any(m => id.IndexOf("VID_1038&PID_" + m.Key + "&MI_0" + m.Value, StringComparison.OrdinalIgnoreCase) >= 0));
    }

    static async Task Send(HidDevice device, byte[] command)
    {
        var report = device.CreateOutputReport();
        var data = new byte[report.Data.Length]; // starts with the report id, which is 0
        command.CopyTo(data, 1);
        report.Data = data.AsBuffer();
        await device.SendOutputReportAsync(report).AsTask();
    }
}
