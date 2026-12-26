using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Forms = System.Windows.Forms;

public static class WindowsKeyboard
{
    public static int RepeatSpeed // 0..31
    {
        get { return Forms.SystemInformation.KeyboardSpeed; }
        set { WindowsMouse.Set(0x0B, (uint)value); }
    }

    public static int RepeatDelayMs // 250, 500, 750 or 1000
    {
        get { return (Forms.SystemInformation.KeyboardDelay + 1) * 250; }
        set { WindowsMouse.Set(0x17, (uint)(value / 250 - 1)); }
    }
}

// The mouse or keyboard that is connected, whatever its brand. Null when there is only a built-in one.
// shortcut: Bluetooth Low Energy and USB only, older Bluetooth devices stay nameless until one needs to be shown.
public class InputDevice
{
    public string Name;
    public int? Battery; // null on USB

    public static async Task<InputDevice> Mouse() { return await Bluetooth(0x03C2) ?? await Usb(2); }
    public static async Task<InputDevice> Keyboard() { return await Bluetooth(0x03C1) ?? await Usb(1); }

    // Gaming mice and keyboards each report themselves as both; the protocol they offer to the BIOS tells which one they are.
    static async Task<InputDevice> Usb(int bootProtocol)
    {
        const string container = "System.Devices.ContainerId";
        var computer = new Guid("00000000-0000-0000-ffff-ffffffffffff"); // holds everything that is built in
        var names = new List<string>();
        foreach (var each in await DeviceInformation.FindAllAsync("System.Devices.Present:=System.StructuredQueryType.Boolean#True AND System.Devices.CompatibleIds:~~\"USB\\Class_03&SubClass_01&Prot_0"
            + bootProtocol + "\"", new[] { container }, DeviceInformationKind.Device).AsTask())
        {
            var id = each.Properties[container] as Guid?;
            if (id == null || id == computer) continue;
            names.Add((await DeviceInformation.CreateFromIdAsync(id.Value.ToString("B"), new string[0], DeviceInformationKind.DeviceContainer).AsTask()).Name);
        }
        return names.Count == 0 ? null : new InputDevice { Name = string.Join(", ", names.Distinct()) };
    }

    // Through the standard battery service.
    static async Task<InputDevice> Bluetooth(ushort appearance)
    {
        foreach (var each in await DeviceInformation.FindAllAsync(GattDeviceService.GetDeviceSelectorFromUuid(GattServiceUuids.Battery)).AsTask())
        {
            using (var service = await GattDeviceService.FromIdAsync(each.Id).AsTask())
            {
                if (service == null) continue;
                using (var device = await BluetoothLEDevice.FromIdAsync(service.Session.DeviceId.Id).AsTask())
                    if (device == null || device.Appearance.RawValue != appearance || device.ConnectionStatus != BluetoothConnectionStatus.Connected) continue;
                var found = await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel).AsTask();
                if (found.Status != GattCommunicationStatus.Success || found.Characteristics.Count == 0) continue;
                var read = await found.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached).AsTask();
                if (read.Status != GattCommunicationStatus.Success) throw new IOException(Lang.T("{0} pil bilgisini vermedi ({1}).", each.Name, read.Status));
                return new InputDevice { Name = each.Name, Battery = read.Value.ToArray()[0] };
            }
        }
        return null;
    }
}
