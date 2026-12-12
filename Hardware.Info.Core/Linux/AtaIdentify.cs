using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Hardware.Info.Linux
{
    /// <summary>
    /// Reads the cached IDENTIFY DEVICE data of an ATA disk from <c>/sys/class/ata_device/devX.Y/id</c>
    /// (documented in <c>Documentation/ABI/testing/sysfs-ata</c>): 256 words printed as 4-digit hex, 8 per line.
    /// </summary>
    /// <remarks>
    /// libata's SCSI emulation cuts the model to 16 characters and the firmware revision to 4 in <c>device/model</c> and <c>device/rev</c>;
    /// IDENTIFY has all 40 and 8 (ATA8-ACS 7.16: words 10-19 serial number, words 23-26 firmware revision, words 27-46 model number).
    /// </remarks>
    internal static class AtaIdentify
    {
        public static ushort[] ParseWords(string text)
        {
            List<ushort> words = new List<ushort>();

            foreach (string token in text.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!ushort.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort word))
                    return Array.Empty<ushort>();

                words.Add(word);
            }

            return words.ToArray();
        }

        public static string GetModel(ushort[] words) => GetString(words, 27, 20);

        public static string GetFirmwareRevision(ushort[] words) => GetString(words, 23, 4);

        public static string GetSerialNumber(ushort[] words) => GetString(words, 10, 10);

        /// <summary>
        /// Reads the serial number from a SCSI Unit Serial Number VPD page (<c>device/vpd_pg80</c>):
        /// byte 1 is the page code 0x80, bytes 2-3 the length, then the serial number in ASCII, often padded with spaces on either side.
        /// </summary>
        public static string GetVpdSerialNumber(byte[] page)
        {
            if (page.Length < 4 || page[1] != 0x80)
                return string.Empty;

            int length = Math.Min((page[2] << 8) | page[3], page.Length - 4);

            StringBuilder text = new StringBuilder(length);

            for (int i = 4; i < 4 + length; i++)
            {
                if (page[i] >= 0x20 && page[i] < 0x7F)
                    text.Append((char)page[i]);
            }

            return text.ToString().Trim();
        }

        /// <summary>
        /// ATA strings hold two ASCII characters in each word, the first in the high byte, padded with spaces.
        /// </summary>
        private static string GetString(ushort[] words, int firstWord, int wordCount)
        {
            if (words.Length < firstWord + wordCount)
                return string.Empty;

            StringBuilder text = new StringBuilder(wordCount * 2);

            for (int i = firstWord; i < firstWord + wordCount; i++)
            {
                AppendPrintable(text, (char)(words[i] >> 8));
                AppendPrintable(text, (char)(words[i] & 0xFF));
            }

            return text.ToString().Trim();

            static void AppendPrintable(StringBuilder builder, char c)
            {
                if (c >= 0x20 && c < 0x7F)
                    builder.Append(c);
            }
        }
    }
}
