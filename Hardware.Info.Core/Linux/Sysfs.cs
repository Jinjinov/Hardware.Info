using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Hardware.Info.Linux
{
    /// <summary>
    /// Helpers for reading <c>/sys</c>.
    /// </summary>
    internal static class Sysfs
    {
        /// <summary>
        /// Parses the <c>KEY=value</c> lines of a sysfs <c>uevent</c> file, e.g. <c>PCI_SLOT_NAME=0000:01:00.0</c>.
        /// </summary>
        public static Dictionary<string, string> ParseUevent(string text)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                int equals = line.IndexOf('=');

                if (equals > 0)
                    values[line.Substring(0, equals)] = line.Substring(equals + 1);
            }

            return values;
        }

        /// <summary>
        /// Resolves every symbolic link and <c>..</c> in <paramref name="path"/>, like <c>realpath(3)</c>.
        /// Returns an empty string if the path does not exist.
        /// </summary>
        /// <remarks>
        /// netstandard2.0 has no <c>FileSystemInfo.LinkTarget</c>, and .NET removes <c>..</c> from paths as plain text
        /// instead of following the link, so a walk from a sysfs class link up to its parent device needs the real path.
        /// </remarks>
        public static string RealPath(string path)
        {
            byte[] buffer = new byte[PathMax];

            try
            {
                if (LibcSo6.realpath(path, buffer) == IntPtr.Zero)
                    return string.Empty;
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                // musl (Alpine) has no libc.so.6
                try
                {
                    if (Libc.realpath(path, buffer) == IntPtr.Zero)
                        return string.Empty;
                }
                catch (Exception ex2) when (ex2 is DllNotFoundException || ex2 is EntryPointNotFoundException)
                {
                    return string.Empty;
                }
            }

            int length = Array.IndexOf(buffer, (byte)0);

            return Encoding.UTF8.GetString(buffer, 0, length < 0 ? buffer.Length : length);
        }

        /// <summary>
        /// Walks up from <paramref name="realPath"/> (a path without links, e.g. from <see cref="RealPath"/>) to the first folder
        /// that contains <paramref name="fileName"/>, and returns that folder, or an empty string if no folder below <c>/sys/devices</c> has it.
        /// </summary>
        public static string FindAncestorWithFile(string realPath, string fileName)
        {
            string? directory = realPath;

            while (!string.IsNullOrEmpty(directory) && directory!.StartsWith("/sys/devices/", StringComparison.Ordinal))
            {
                if (File.Exists(Path.Combine(directory, fileName)))
                    return directory;

                directory = Path.GetDirectoryName(directory);
            }

            return string.Empty;
        }

        /// <summary>
        /// Returns the USB device folder (the one with <c>idVendor</c>) above <paramref name="realPath"/>, or an empty string if the device is not on USB.
        /// </summary>
        public static string FindUsbDevice(string realPath)
        {
            return FindAncestorWithFile(realPath, "idVendor");
        }

        private const int PathMax = 4096;

        private static class LibcSo6
        {
            [DllImport("libc.so.6", SetLastError = true)]
            public static extern IntPtr realpath(string path, byte[] resolvedPath);
        }

        private static class Libc
        {
            [DllImport("libc", SetLastError = true)]
            public static extern IntPtr realpath(string path, byte[] resolvedPath);
        }
    }
}
