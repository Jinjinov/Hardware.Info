using System;
using System.Collections.Generic;
using System.Text;

namespace Hardware.Info.Linux
{
    /// <summary>
    /// One device from <c>lspci -mm</c>.
    /// </summary>
    internal class PciDevice
    {
        /// <summary>Slot, e.g. <c>0000:00:02.0</c> with <c>-D</c>, or <c>00:02.0</c> without it.</summary>
        public string Slot = string.Empty;

        public string Class = string.Empty;
        public string Vendor = string.Empty;
        public string Device = string.Empty;
        public string SubsystemVendor = string.Empty;
        public string SubsystemDevice = string.Empty;

        /// <summary>Numeric class from <c>-nn</c> output, e.g. <c>0300</c>; empty without <c>-nn</c>.</summary>
        public string ClassId = string.Empty;

        /// <summary>Numeric vendor from <c>-nn</c> output, e.g. <c>8086</c>; empty without <c>-nn</c>.</summary>
        public string VendorId = string.Empty;

        /// <summary>Numeric device from <c>-nn</c> output; empty without <c>-nn</c>.</summary>
        public string DeviceId = string.Empty;

        /// <summary>Revision from the <c>-rXX</c> field, e.g. <c>a1</c>; empty when lspci leaves it out (revision 0).</summary>
        public string Revision = string.Empty;
    }

    /// <summary>
    /// Parses <c>lspci -mm</c> output, one of the machine-readable formats that the lspci man page tells scripts to use.
    /// </summary>
    /// <remarks>
    /// Each line is: slot, then quoted class, vendor and device, then optional <c>-rXX</c> and <c>-pXX</c>,
    /// then quoted subsystem vendor and subsystem device.
    /// With <c>-nn</c>, every name ends with its numeric ID in brackets, e.g. <c>"VGA compatible controller [0300]"</c>.
    /// </remarks>
    internal static class Lspci
    {
        public static List<PciDevice> Parse(string output)
        {
            List<PciDevice> devices = new List<PciDevice>();

            foreach (string rawLine in output.Split('\n'))
            {
                string line = rawLine.Trim();

                if (line.Length == 0)
                    continue;

                List<string> quoted = new List<string>();
                string slot = string.Empty;
                string revision = string.Empty;
                int i = 0;

                while (i < line.Length)
                {
                    if (line[i] == ' ')
                    {
                        i++;
                    }
                    else if (line[i] == '"')
                    {
                        quoted.Add(ReadQuoted(line, ref i));
                    }
                    else
                    {
                        int start = i;

                        while (i < line.Length && line[i] != ' ')
                            i++;

                        string token = line.Substring(start, i - start);

                        // The first unquoted token is the slot; later ones are the -r (revision) and -p (programming interface) options.
                        if (slot.Length == 0 && quoted.Count == 0)
                            slot = token;
                        else if (token.StartsWith("-r", StringComparison.Ordinal))
                            revision = token.Substring(2);
                    }
                }

                if (slot.Length == 0 || quoted.Count < 3)
                    continue;

                PciDevice device = new PciDevice { Slot = slot, Revision = revision };

                (device.Class, device.ClassId) = SplitId(quoted[0]);
                (device.Vendor, device.VendorId) = SplitId(quoted[1]);
                (device.Device, device.DeviceId) = SplitId(quoted[2]);

                if (quoted.Count > 3)
                    device.SubsystemVendor = SplitId(quoted[3]).Name;

                if (quoted.Count > 4)
                    device.SubsystemDevice = SplitId(quoted[4]).Name;

                devices.Add(device);
            }

            return devices;
        }

        private static string ReadQuoted(string line, ref int i)
        {
            StringBuilder value = new StringBuilder();

            i++; // opening quote

            while (i < line.Length && line[i] != '"')
            {
                value.Append(line[i]);
                i++;
            }

            i++; // closing quote

            return value.ToString();
        }

        /// <summary>
        /// Splits <c>"Name [1234]"</c> into its name and numeric ID.
        /// Returns the whole text and an empty ID if there is no bracketed ID at the end.
        /// </summary>
        private static (string Name, string Id) SplitId(string text)
        {
            if (text.EndsWith("]", StringComparison.Ordinal))
            {
                int open = text.LastIndexOf(" [", StringComparison.Ordinal);

                if (open >= 0)
                {
                    string id = text.Substring(open + 2, text.Length - open - 3);

                    // PCI IDs are always 4 hex digits; names can contain brackets too, e.g. "TU117 [GeForce GTX 1650]".
                    if (id.Length == 4 && IsHex(id))
                    {
                        string name = text.Substring(0, open);

                        // A name missing from pci.ids is printed as a placeholder word and the ID: "Device 10fa" without -nn,
                        // "Device [10fa]" with it. Keep the ID in the name, so the name is the same with and without -nn.
                        if (name == "Device" || name == "Vendor" || name == "Class")
                            name = $"{name} {id}";

                        return (name, id);
                    }
                }
            }

            return (text, string.Empty);
        }

        private static bool IsHex(string text)
        {
            foreach (char c in text)
            {
                if (!Uri.IsHexDigit(c))
                    return false;
            }

            return true;
        }
    }
}
