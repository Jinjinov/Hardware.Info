using System;
using System.Collections.Generic;
using System.Globalization;

namespace Hardware.Info.Linux
{
    /// <summary>
    /// Builds the memory module list from <c>udevadm info -q property -p /devices/virtual/dmi/id</c>.
    /// </summary>
    /// <remarks>
    /// The DMI tables can only be read by root, but since systemd 248 udev (which runs as root) decodes the memory devices at boot
    /// and stores them as <c>MEMORY_DEVICE_&lt;n&gt;_*</c> properties, which every user can read. The values are the SMBIOS strings.
    /// </remarks>
    internal static class UdevMemory
    {
        public static List<Memory> Parse(string udevadmOutput)
        {
            Dictionary<string, string> properties = Sysfs.ParseUevent(udevadmOutput);

            List<Memory> memoryList = new List<Memory>();

            foreach (int slot in GetSlots(properties))
            {
                string prefix = $"MEMORY_DEVICE_{slot}_";

                // Empty slots have PRESENT=0 and no size.
                if (Get(properties, prefix + "PRESENT") == "0")
                    continue;

                if (!ulong.TryParse(Get(properties, prefix + "SIZE"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong size) || size == 0)
                    continue;

                string bankLabel = Get(properties, prefix + "BANK_LOCATOR");

                memoryList.Add(new Memory
                {
                    // Win32_PhysicalMemory.BankLabel is the SMBIOS bank locator
                    BankLabel = bankLabel.Length > 0 ? bankLabel : Get(properties, prefix + "LOCATOR"),
                    Capacity = size,
                    DataWidth = ushort.TryParse(Get(properties, prefix + "DATA_WIDTH"), out ushort dataWidth) ? dataWidth : (ushort)0,
                    FormFactor = ToFormFactor(Get(properties, prefix + "FORM_FACTOR")),
                    Manufacturer = Get(properties, prefix + "MANUFACTURER"),
                    MinVoltage = ToMillivolts(Get(properties, prefix + "MINIMUM_VOLTAGE")),
                    MaxVoltage = ToMillivolts(Get(properties, prefix + "MAXIMUM_VOLTAGE")),
                    PartNumber = Get(properties, prefix + "PART_NUMBER"),
                    SerialNumber = Get(properties, prefix + "SERIAL_NUMBER"),
                    MemoryType = ToMemoryType(Get(properties, prefix + "TYPE")),
                    Speed = uint.TryParse(Get(properties, prefix + "SPEED_MTS"), out uint speed) ? speed : 0
                });
            }

            return memoryList;
        }

        private static List<int> GetSlots(Dictionary<string, string> properties)
        {
            const string devicePrefix = "MEMORY_DEVICE_";

            SortedSet<int> slots = new SortedSet<int>();

            foreach (string key in properties.Keys)
            {
                if (!key.StartsWith(devicePrefix, StringComparison.Ordinal))
                    continue;

                int end = key.IndexOf('_', devicePrefix.Length);

                if (end > devicePrefix.Length && int.TryParse(key.Substring(devicePrefix.Length, end - devicePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int slot))
                    slots.Add(slot);
            }

            return new List<int>(slots);
        }

        private static string Get(Dictionary<string, string> properties, string key)
        {
            return properties.TryGetValue(key, out string value) ? value.Trim() : string.Empty;
        }

        /// <summary>
        /// systemd prints the voltage in volts, e.g. <c>1.2</c>; Win32_PhysicalMemory uses millivolts.
        /// </summary>
        private static uint ToMillivolts(string text)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double volts) || volts <= 0)
                return 0;

            return (uint)Math.Round(volts < 100 ? volts * 1000 : volts);
        }

        private static FormFactor ToFormFactor(string text)
        {
            return text switch
            {
                "Other" => FormFactor.OTHER,
                "SIMM" => FormFactor.SIMM,
                "SIP" => FormFactor.SIP,
                "DIP" => FormFactor.DIP,
                "ZIP" => FormFactor.ZIP,
                "Proprietary Card" => FormFactor.PROPRIETARY,
                "DIMM" => FormFactor.DIMM,
                "TSOP" => FormFactor.TSOP,
                "RIMM" => FormFactor.RIMM,
                "SODIMM" => FormFactor.SODIMM,
                "SRIMM" => FormFactor.SRIMM,
                _ => FormFactor.UNKNOWN
            };
        }

        /// <summary>
        /// The MemoryType values are the SMBIOS memory type codes, so the SMBIOS names map one to one.
        /// </summary>
        private static MemoryType ToMemoryType(string text)
        {
            return text switch
            {
                "Other" => MemoryType.Other,
                "DRAM" => MemoryType.DRAM,
                "EDRAM" => MemoryType.EDRAM,
                "VRAM" => MemoryType.VRAM,
                "SRAM" => MemoryType.SRAM,
                "RAM" => MemoryType.RAM,
                "ROM" => MemoryType.ROM,
                "Flash" => MemoryType.Flash,
                "EEPROM" => MemoryType.EEPROM,
                "FEPROM" => MemoryType.FEPROM,
                "EPROM" => MemoryType.EPROM,
                "CDRAM" => MemoryType.CDRAM,
                "3DRAM" => MemoryType._3DRAM,
                "SDRAM" => MemoryType.SDRAM,
                "SGRAM" => MemoryType.SGRAM,
                "RDRAM" => MemoryType.RDRAM,
                "DDR" => MemoryType.DDR,
                "DDR2" => MemoryType.DDR2,
                "DDR2 FB-DIMM" => MemoryType.DDR2_FB_DIMM,
                "DDR3" => MemoryType.DDR3,
                "FBD2" => MemoryType.FBD2,
                "DDR4" => MemoryType.DDR4,
                "LPDDR" => MemoryType.LPDDR,
                "LPDDR2" => MemoryType.LPDDR2,
                "LPDDR3" => MemoryType.LPDDR3,
                "LPDDR4" => MemoryType.LPDDR4,
                "Logical non-volatile device" => MemoryType.LogicalNonVolatileDevice,
                "HBM" => MemoryType.HBM,
                "HBM2" => MemoryType.HBM2,
                "DDR5" => MemoryType.DDR5,
                "LPDDR5" => MemoryType.LPDDR5,
                "HBM3" => MemoryType.HBM3,
                _ => MemoryType.Unknown
            };
        }
    }
}
