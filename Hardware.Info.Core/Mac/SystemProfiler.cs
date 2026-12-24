using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;

namespace Hardware.Info.Mac
{
    /// <summary>
    /// Reads the output of <c>system_profiler -xml</c>. Unlike the text output, its keys are never translated.
    /// </summary>
    internal static class SystemProfiler
    {
        /// <summary>
        /// Returns the items of the first data type in the output, or an empty list.
        /// </summary>
        public static List<Dictionary<string, object?>> GetItems(string xml)
        {
            List<Dictionary<string, object?>> items = new List<Dictionary<string, object?>>();

            if (Plist.Parse(xml) is List<object?> root && root.Count > 0 && root[0] is Dictionary<string, object?> dataType)
                items.AddRange(dataType.GetDicts("_items"));

            return items;
        }

        /// <summary>
        /// Returns the hardware overview of <c>SPHardwareDataType</c>, or an empty dictionary.
        /// </summary>
        public static Dictionary<string, object?> GetHardware(string xml)
        {
            List<Dictionary<string, object?>> items = GetItems(xml);

            return items.Count > 0 ? items[0] : new Dictionary<string, object?>();
        }

        /// <summary>
        /// Memory modules from <c>SPMemoryDataType</c>.
        /// Intel Macs have one item per slot, below a "global_name" item. Apple Silicon has a single item for all the memory and no slots.
        /// </summary>
        public static List<Memory> ParseMemory(string xml)
        {
            List<Memory> memoryList = new List<Memory>();

            foreach (Dictionary<string, object?> item in GetItems(xml))
                AddMemory(item, memoryList);

            return memoryList;
        }

        private static void AddMemory(Dictionary<string, object?> item, List<Memory> memoryList)
        {
            string size = item.GetString("dimm_size");

            if (size.Length == 0)
                size = item.GetString("SPMemoryDataType");

            ulong capacity = ParseSize(size);

            // An empty slot has the size "empty".
            if (capacity > 0)
            {
                memoryList.Add(new Memory
                {
                    BankLabel = item.GetString("_name"),
                    Capacity = capacity,
                    Manufacturer = item.GetString("dimm_manufacturer"),
                    PartNumber = item.GetString("dimm_part_number").Trim(),
                    SerialNumber = item.GetString("dimm_serial_number"),
                    MemoryType = ParseMemoryType(item.GetString("dimm_type")),
                    Speed = (uint)ParseLeadingNumber(item.GetString("dimm_speed"))
                });
            }

            foreach (Dictionary<string, object?> child in item.GetDicts("_items"))
                AddMemory(child, memoryList);
        }

        /// <summary>
        /// Parses a size such as "8 GB" or "1536 MB" in binary units. Returns 0 if it is not a size.
        /// </summary>
        public static ulong ParseSize(string text)
        {
            string[] parts = text.Split(new[] { ' ', '\u00A0' }, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length != 2 || !ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ulong size))
                return 0;

            return parts[1] switch
            {
                "TB" => size * 1024uL * 1024uL * 1024uL * 1024uL,
                "GB" => size * 1024uL * 1024uL * 1024uL,
                "MB" => size * 1024uL * 1024uL,
                "KB" => size * 1024uL,
                _ => 0
            };
        }

        /// <summary>
        /// Parses a memory type such as "DDR4", "LPDDR5" or "DDR2 FB-DIMM". A suffix, as in "LPDDR4X", is ignored.
        /// </summary>
        public static MemoryType ParseMemoryType(string text)
        {
            if (text.StartsWith("DDR2 FB-DIMM", StringComparison.OrdinalIgnoreCase))
                return MemoryType.DDR2_FB_DIMM;

            string type = text.Split(' ')[0].ToUpperInvariant().TrimEnd('X');

            return type switch
            {
                "SDRAM" => MemoryType.SDRAM,
                "DDR" => MemoryType.DDR,
                "DDR2" => MemoryType.DDR2,
                "DDR3" => MemoryType.DDR3,
                "DDR4" => MemoryType.DDR4,
                "DDR5" => MemoryType.DDR5,
                "LPDDR" => MemoryType.LPDDR,
                "LPDDR2" => MemoryType.LPDDR2,
                "LPDDR3" => MemoryType.LPDDR3,
                "LPDDR4" => MemoryType.LPDDR4,
                "LPDDR5" => MemoryType.LPDDR5,
                _ => MemoryType.Unknown
            };
        }

        /// <summary>
        /// Returns the number a text starts with, e.g. 2667 for "2667 MHz", or 0.
        /// </summary>
        public static ulong ParseLeadingNumber(string text)
        {
            int length = 0;

            while (length < text.Length && text[length] >= '0' && text[length] <= '9')
                length++;

            return ulong.TryParse(text.Substring(0, length), NumberStyles.None, CultureInfo.InvariantCulture, out ulong number) ? number : 0;
        }

        /// <summary>
        /// Audio devices from <c>SPAudioDataType</c>.
        /// </summary>
        public static List<SoundDevice> ParseAudio(string xml)
        {
            List<SoundDevice> soundDeviceList = new List<SoundDevice>();

            foreach (Dictionary<string, object?> group in GetItems(xml))
            {
                foreach (Dictionary<string, object?> device in group.GetDicts("_items"))
                {
                    string name = device.GetString("_name");

                    if (name.Length == 0)
                        continue;

                    soundDeviceList.Add(new SoundDevice
                    {
                        Caption = name,
                        Description = name,
                        Name = name,
                        ProductName = name,
                        Manufacturer = device.GetString("coreaudio_device_manufacturer")
                    });
                }
            }

            return soundDeviceList;
        }

        /// <summary>
        /// Adds the network services of <c>SPNetworkDataType</c> to the adapters they use.
        /// </summary>
        public static void AddNetworkServices(string xml, IDictionary<string, NetworkAdapter> adapterByName, bool includeNetworkAdapterConfiguration)
        {
            foreach (Dictionary<string, object?> service in GetItems(xml))
            {
                if (!adapterByName.TryGetValue(service.GetString("interface"), out NetworkAdapter? adapter))
                    continue;

                string name = service.GetString("_name");
                string type = service.GetString("type");

                if (name.Length > 0)
                {
                    adapter.NetConnectionID = name;
                    adapter.AdapterType = type.Length > 0 ? type : name;
                }

                if (!includeNetworkAdapterConfiguration)
                    continue;

                if (service.GetDict("IPv4") is Dictionary<string, object?> ipv4)
                {
                    AddAddress(adapter.DefaultIPGatewayList, ipv4.GetString("Router"));
                    AddAddresses(adapter.IPSubnetList, ipv4, "SubnetMasks");
                }

                if (service.GetDict("DNS") is Dictionary<string, object?> dns)
                    AddAddresses(adapter.DNSServerSearchOrderList, dns, "ServerAddresses");

                if (service.GetDict("dhcp") is Dictionary<string, object?> dhcp && IPAddress.TryParse(dhcp.GetString("dhcp_server_identifier"), out IPAddress? server))
                    adapter.DHCPServer = server;
            }
        }

        private static void AddAddresses(List<IPAddress> addressList, Dictionary<string, object?> dict, string key)
        {
            if (!dict.TryGetValue(key, out object? value) || !(value is List<object?> list))
                return;

            foreach (object? item in list)
            {
                if (item is string text)
                    AddAddress(addressList, text);
            }
        }

        private static void AddAddress(List<IPAddress> addressList, string text)
        {
            if (IPAddress.TryParse(text.Trim(), out IPAddress? address))
                addressList.Add(address);
        }
    }
}
