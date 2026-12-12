using System;
using System.Collections.Generic;
using System.Globalization;

namespace Hardware.Info.Linux
{
    /// <summary>
    /// Builds a <see cref="Battery"/> from the <c>uevent</c> file of <c>/sys/class/power_supply/&lt;name&gt;</c>,
    /// whose keys are documented in the kernel ABI file <c>Documentation/ABI/testing/sysfs-class-power</c>.
    /// </summary>
    /// <remarks>
    /// Units: energy in µWh, power in µW, charge in µAh, current in µA, voltage in µV.
    /// A battery reports either energy and power, or charge and current; some report the amount in one family and the rate in the other.
    /// The capacities are returned in mWh, as on Windows; a charge is turned into energy with the design voltage, as upower does.
    /// </remarks>
    internal static class PowerSupply
    {
        /// <summary>
        /// Whether the power supply is a system battery: type <c>Battery</c>, present, and not the battery of a device such as a wireless mouse (scope <c>Device</c>).
        /// </summary>
        public static bool IsSystemBattery(IDictionary<string, string> uevent)
        {
            return Get(uevent, "TYPE") == "Battery"
                && Get(uevent, "PRESENT") != "0"
                && Get(uevent, "SCOPE") != "Device";
        }

        public static Battery ToBattery(IDictionary<string, string> uevent)
        {
            string status = Get(uevent, "STATUS");

            long voltage = GetNumber(uevent, "VOLTAGE_NOW");

            ulong now, full, design, rate;
            uint designCapacity, fullChargeCapacity;

            if (uevent.ContainsKey("POWER_SUPPLY_ENERGY_NOW") || uevent.ContainsKey("POWER_SUPPLY_ENERGY_FULL"))
            {
                now = GetUnsigned(uevent, "ENERGY_NOW");
                full = GetUnsigned(uevent, "ENERGY_FULL");
                design = GetUnsigned(uevent, "ENERGY_FULL_DESIGN");

                // µA × µV = 10⁻¹² W, so divide by 10⁶ for µW
                rate = uevent.ContainsKey("POWER_SUPPLY_POWER_NOW")
                    ? Abs(GetNumber(uevent, "POWER_NOW"))
                    : Abs(GetNumber(uevent, "CURRENT_NOW")) * Abs(voltage) / 1_000_000;

                // µWh to mWh
                designCapacity = ToUInt32(design / 1000);
                fullChargeCapacity = ToUInt32(full / 1000);
            }
            else
            {
                now = GetUnsigned(uevent, "CHARGE_NOW");
                full = GetUnsigned(uevent, "CHARGE_FULL");
                design = GetUnsigned(uevent, "CHARGE_FULL_DESIGN");

                // µW / µV = A, so multiply by 10⁶ for µA
                rate = uevent.ContainsKey("POWER_SUPPLY_CURRENT_NOW")
                    ? Abs(GetNumber(uevent, "CURRENT_NOW"))
                    : voltage != 0 ? Abs(GetNumber(uevent, "POWER_NOW")) * 1_000_000 / Abs(voltage) : 0;

                // µAh × µV = 10⁻¹² Wh, so divide by 10⁹ for mWh. Without a design voltage the capacities stay in mAh.
                ulong designVoltage = GetUnsigned(uevent, "VOLTAGE_MIN_DESIGN");

                if (designVoltage == 0)
                    designVoltage = GetUnsigned(uevent, "VOLTAGE_MAX_DESIGN");

                designCapacity = ToUInt32(designVoltage > 0 ? design * designVoltage / 1_000_000_000 : design / 1000);
                fullChargeCapacity = ToUInt32(designVoltage > 0 ? full * designVoltage / 1_000_000_000 : full / 1000);
            }

            Battery battery = new Battery
            {
                DesignCapacity = designCapacity,
                FullChargeCapacity = fullChargeCapacity,
                BatteryStatus = ToBatteryStatus(status, Get(uevent, "CAPACITY_LEVEL")),
                BatteryStatusDescription = status
            };

            if (uevent.ContainsKey("POWER_SUPPLY_CAPACITY"))
                battery.EstimatedChargeRemaining = (ushort)Math.Min(100, GetUnsigned(uevent, "CAPACITY"));
            else if (full > 0)
                battery.EstimatedChargeRemaining = (ushort)Math.Min(100, now * 100 / full);

            if (rate > 0)
            {
                if (status == "Discharging")
                {
                    // minutes until empty, and minutes a full battery lasts, under the present load
                    battery.EstimatedRunTime = ToUInt32(now * 60 / rate);
                    battery.ExpectedLife = ToUInt32(full * 60 / rate);
                }
                else if (status == "Charging" && full > now)
                {
                    battery.TimeToFullCharge = ToUInt32((full - now) * 60 / rate);
                }
            }

            // MaxRechargeTime (the time to charge from empty) has no source: the charge rate changes as the battery fills.

            return battery;
        }

        /// <summary>
        /// Maps the <c>status</c> and <c>capacity_level</c> values to the Win32_Battery BatteryStatus codes.
        /// </summary>
        public static ushort ToBatteryStatus(string status, string capacityLevel)
        {
            switch (status)
            {
                case "Discharging":
                    return capacityLevel switch
                    {
                        "Critical" => 5,
                        "Low" => 4,
                        _ => 1
                    };
                case "Charging":
                    return capacityLevel switch
                    {
                        "Critical" => 9,
                        "Low" => 8,
                        "High" => 7,
                        _ => 6
                    };
                case "Full":
                    return 3;
                case "Not charging":
                    return 2;
                default:
                    return 0;
            }
        }

        private static string Get(IDictionary<string, string> uevent, string key)
        {
            return uevent.TryGetValue("POWER_SUPPLY_" + key, out string value) ? value.Trim() : string.Empty;
        }

        // CURRENT_NOW and POWER_NOW are negative while discharging on some drivers
        private static long GetNumber(IDictionary<string, string> uevent, string key)
        {
            return long.TryParse(Get(uevent, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0;
        }

        private static ulong GetUnsigned(IDictionary<string, string> uevent, string key)
        {
            long value = GetNumber(uevent, key);
            return value > 0 ? (ulong)value : 0;
        }

        private static ulong Abs(long value) => value < 0 ? (ulong)(-value) : (ulong)value;

        private static uint ToUInt32(ulong value) => value > uint.MaxValue ? uint.MaxValue : (uint)value;
    }
}
