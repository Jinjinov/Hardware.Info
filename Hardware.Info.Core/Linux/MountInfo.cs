using System;
using System.Collections.Generic;
using System.Text;

namespace Hardware.Info.Linux
{
    /// <summary>
    /// One line of <c>/proc/self/mountinfo</c>.
    /// </summary>
    internal class MountEntry
    {
        /// <summary>The <c>major:minor</c> of the mounted device, e.g. <c>8:1</c>. Btrfs, FUSE and pseudo file systems have major 0.</summary>
        public string Device = string.Empty;

        public string MountPoint = string.Empty;
        public string FileSystem = string.Empty;

        /// <summary>The mount source, e.g. <c>/dev/sda1</c>, <c>/dev/mapper/vg-root</c> or <c>tmpfs</c>.</summary>
        public string Source = string.Empty;
    }

    /// <summary>
    /// Parses <c>/proc/self/mountinfo</c>, whose format is documented in <c>proc(5)</c>:
    /// <c>36 35 98:0 /mnt1 /mnt2 rw,noatime master:1 - ext3 /dev/root rw,errors=continue</c>.
    /// </summary>
    internal static class MountInfo
    {
        public static List<MountEntry> Parse(string text)
        {
            List<MountEntry> entries = new List<MountEntry>();

            foreach (string line in text.Split('\n'))
            {
                string[] fields = line.TrimEnd('\r').Split(' ');

                if (fields.Length < 9)
                    continue;

                // The optional fields end with a single "-"; the file system type and the source follow it.
                int separator = Array.IndexOf(fields, "-", 6);

                if (separator < 0 || separator + 2 >= fields.Length)
                    continue;

                entries.Add(new MountEntry
                {
                    Device = fields[2],
                    MountPoint = Unescape(fields[4]),
                    FileSystem = fields[separator + 1],
                    Source = Unescape(fields[separator + 2])
                });
            }

            return entries;
        }

        /// <summary>
        /// Spaces, tabs, newlines and backslashes in paths are written as octal escapes, e.g. <c>\040</c> for a space.
        /// </summary>
        private static string Unescape(string text)
        {
            if (text.IndexOf('\\') < 0)
                return text;

            List<byte> bytes = new List<byte>();
            byte[] utf8 = Encoding.UTF8.GetBytes(text);

            for (int i = 0; i < utf8.Length; i++)
            {
                if (utf8[i] == '\\' && i + 3 < utf8.Length && IsOctal(utf8[i + 1]) && IsOctal(utf8[i + 2]) && IsOctal(utf8[i + 3]))
                {
                    bytes.Add((byte)Convert.ToInt32(Encoding.ASCII.GetString(utf8, i + 1, 3), 8));
                    i += 3;
                }
                else
                {
                    bytes.Add(utf8[i]);
                }
            }

            return Encoding.UTF8.GetString(bytes.ToArray());

            static bool IsOctal(byte b) => b >= '0' && b <= '7';
        }
    }
}
