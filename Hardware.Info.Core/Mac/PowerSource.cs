using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Hardware.Info.Mac
{
    /// <summary>
    /// Batteries from <c>pmset -g batt</c> (state, charge and time), and <c>ioreg -r -c AppleSmartBattery -a</c> (capacities).
    /// </summary>
    internal static class PowerSource
    {
        // " -InternalBattery-0 (id=4522083)	48%; charging; 1:12 remaining present: true"
        private static readonly Regex BatteryRegex = new Regex(@"^\s*-InternalBattery.*?(\d+)%;\s*([^;]+?)\s*(?:;\s*(.*))?$");

        private static readonly Regex TimeRegex = new Regex(@"(\d+):(\d+)");

        /// <summary>
        /// Parses the output of <c>pmset -g batt</c>. A Mac without a battery has no "InternalBattery" line.
        /// </summary>
        public static List<Battery> ParsePmset(string output)
        {
            List<Battery> batteryList = new List<Battery>();

            foreach (string line in output.Split('\n'))
            {
                Match match = BatteryRegex.Match(line.TrimEnd('\r'));

                if (!match.Success)
                    continue;

                Battery battery = new Battery();

                if (ushort.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort charge))
                    battery.EstimatedChargeRemaining = charge;

                // "(no estimate)" has no time.
                uint minutes = 0;
                Match time = TimeRegex.Match(match.Groups[3].Value);

                if (time.Success)
                    minutes = uint.Parse(time.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + uint.Parse(time.Groups[2].Value, CultureInfo.InvariantCulture);

                switch (match.Groups[2].Value.ToLowerInvariant())
                {
                    case "discharging":
                        battery.BatteryStatus = 1;
                        battery.EstimatedRunTime = minutes;
                        break;
                    case "ac attached": // connected, but neither charging nor full
                        battery.BatteryStatus = 2;
                        break;
                    case "charged":
                        battery.BatteryStatus = 3;
                        break;
                    case "charging":
                    case "finishing charge":
                        battery.BatteryStatus = 6;
                        battery.TimeToFullCharge = minutes;
                        break;
                }

                batteryList.Add(battery);
            }

            return batteryList;
        }

        /// <summary>
        /// Reads the design and full charge capacity in mAh from the first battery ioreg lists. Values it doesn't have are 0.
        /// </summary>
        public static void ParseCapacity(string xml, out uint designCapacity, out uint fullChargeCapacity)
        {
            designCapacity = 0;
            fullChargeCapacity = 0;

            if (!(Plist.Parse(xml) is List<object?> list))
                return;

            foreach (object? item in list)
            {
                // A desktop Mac can have an AppleSmartBattery without a battery.
                if (!(item is Dictionary<string, object?> battery) || !battery.GetBool("BatteryInstalled"))
                    continue;

                designCapacity = ToUInt32(battery.GetUInt64("DesignCapacity"));

                fullChargeCapacity = ToUInt32(battery.GetUInt64("AppleRawMaxCapacity"));

                // MaxCapacity is in mAh on Intel Macs and a percentage on Apple Silicon.
                if (fullChargeCapacity == 0 && battery.GetUInt64("MaxCapacity") > 100)
                    fullChargeCapacity = ToUInt32(battery.GetUInt64("MaxCapacity"));

                return;
            }
        }

        private static uint ToUInt32(ulong value) => value <= uint.MaxValue ? (uint)value : 0;
    }
}
