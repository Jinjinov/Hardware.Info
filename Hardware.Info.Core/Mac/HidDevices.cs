using System.Collections.Generic;

namespace Hardware.Info.Mac
{
    /// <summary>
    /// Keyboards and mice from <c>ioreg -r -c IOHIDDevice -a</c>, found by their HID usage and not by their name.
    /// The keys are public constants in IOHIDKeys.h, and reading them needs no Input Monitoring permission.
    /// </summary>
    internal static class HidDevices
    {
        private const ulong GenericDesktopPage = 0x01;
        private const ulong MouseUsage = 0x02;
        private const ulong KeyboardUsage = 0x06;

        public static List<Keyboard> ParseKeyboards(string xml)
        {
            List<Keyboard> keyboardList = new List<Keyboard>();

            foreach (Dictionary<string, object?> device in GetDevices(xml, KeyboardUsage))
            {
                string name = device.GetString("Product").Trim();

                keyboardList.Add(new Keyboard
                {
                    Caption = name,
                    Description = name,
                    Name = name
                });
            }

            return keyboardList;
        }

        public static List<Mouse> ParseMice(string xml)
        {
            List<Mouse> mouseList = new List<Mouse>();

            foreach (Dictionary<string, object?> device in GetDevices(xml, MouseUsage))
            {
                string name = device.GetString("Product").Trim();

                mouseList.Add(new Mouse
                {
                    Caption = name,
                    Description = name,
                    Name = name,
                    Manufacturer = device.GetString("Manufacturer").Trim()
                });
            }

            return mouseList;
        }

        private static List<Dictionary<string, object?>> GetDevices(string xml, ulong usage)
        {
            List<Dictionary<string, object?>> deviceList = new List<Dictionary<string, object?>>();
            HashSet<string> seen = new HashSet<string>();

            if (!(Plist.Parse(xml) is List<object?> list))
                return deviceList;

            foreach (object? item in list)
                AddDevices(item as Dictionary<string, object?>, usage, seen, deviceList);

            return deviceList;
        }

        private static void AddDevices(Dictionary<string, object?>? device, ulong usage, HashSet<string> seen, List<Dictionary<string, object?>> deviceList)
        {
            if (device == null)
                return;

            // Software can create devices too, e.g. the "TouchBarUserDevice" keyboard of Xcode's Touch Bar simulator.
            bool isVirtual = device.GetBool("HIDVirtualDevice") || device.GetString("Transport") == "Virtual";

            if (!isVirtual && device.GetUInt64("PrimaryUsagePage") == GenericDesktopPage && device.GetUInt64("PrimaryUsage") == usage)
            {
                // One physical device can have several interfaces with the same usage. They share the location.
                ulong location = device.GetUInt64("LocationID");
                string key = $"{location}/{device.GetUInt64("VendorID")}/{device.GetUInt64("ProductID")}/{device.GetString("Product")}/{device.GetString("SerialNumber")}";

                if (location == 0 || seen.Add(key))
                    deviceList.Add(device);
            }

            foreach (Dictionary<string, object?> child in device.GetDicts("IORegistryEntryChildren"))
                AddDevices(child, usage, seen, deviceList);
        }
    }
}
