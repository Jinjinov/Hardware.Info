using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Hardware.Info
{
    /// <summary>
    /// Printers from CUPS through <c>cupsGetDests</c>, whose interface has been stable since CUPS 1.2.
    /// The same library is in <c>/usr/lib</c> on every Mac, so Linux and macOS share this code.
    /// </summary>
    internal static class Cups
    {
        /// <summary>
        /// Returns the CUPS destinations as printers, or null if libcups cannot be loaded.
        /// </summary>
        /// <param name="macOS">Load the macOS library instead of the Linux one.</param>
        /// <param name="deviceUris">If given, receives the <c>device-uri</c> of every destination that has one, e.g. <c>usb://HP/LaserJet?serial=123</c>.</param>
        public static List<Printer>? GetPrinters(bool macOS, List<string>? deviceUris = null)
        {
            IntPtr dests = IntPtr.Zero;
            int count;

            try
            {
                count = macOS ? CupsMac.cupsGetDests(out dests) : CupsLinux.cupsGetDests(out dests);
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                return null;
            }

            List<Printer> printerList = new List<Printer>();

            if (dests == IntPtr.Zero)
                return printerList;

            try
            {
                int destSize = Marshal.SizeOf<CupsDest>();
                int optionSize = Marshal.SizeOf<CupsOption>();

                for (int i = 0; i < count; i++)
                {
                    CupsDest dest = Marshal.PtrToStructure<CupsDest>(dests + i * destSize);

                    Dictionary<string, string> options = new Dictionary<string, string>(StringComparer.Ordinal);

                    for (int j = 0; j < dest.NumOptions && dest.Options != IntPtr.Zero; j++)
                    {
                        CupsOption option = Marshal.PtrToStructure<CupsOption>(dest.Options + j * optionSize);
                        string name = PtrToString(option.Name);

                        if (name.Length > 0)
                            options[name] = PtrToString(option.Value);
                    }

                    printerList.Add(ToPrinter(PtrToString(dest.Name), PtrToString(dest.Instance), dest.IsDefault != 0, options));

                    if (deviceUris != null && options.TryGetValue("device-uri", out string? deviceUri) && deviceUri.Length > 0)
                        deviceUris.Add(deviceUri);
                }
            }
            finally
            {
                try
                {
                    if (macOS)
                        CupsMac.cupsFreeDests(count, dests);
                    else
                        CupsLinux.cupsFreeDests(count, dests);
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
                {
                }
            }

            return printerList;
        }

        /// <summary>
        /// Builds a printer from one CUPS destination and its options.
        /// </summary>
        public static Printer ToPrinter(string name, string instance, bool isDefault, IDictionary<string, string> options)
        {
            if (instance.Length > 0)
                name = $"{name}/{instance}";

            options.TryGetValue("printer-info", out string? info);
            options.TryGetValue("device-uri", out string? deviceUri);
            options.TryGetValue("printer-is-shared", out string? isShared);
            options.TryGetValue("printer-type", out string? printerType);

            bool network = IsRemote(printerType) || IsNetworkUri(deviceUri);

            return new Printer
            {
                Name = name,
                Caption = name,
                Description = info ?? string.Empty,
                Default = isDefault,
                Shared = string.Equals(isShared, "true", StringComparison.OrdinalIgnoreCase),
                Network = network,
                Local = !network
            };
        }

        // CUPS_PRINTER_REMOTE in cups_ptype_t: the queue is on another server
        private const uint CupsPrinterRemote = 0x0002;

        private static bool IsRemote(string? printerType)
        {
            return uint.TryParse(printerType, out uint type) && (type & CupsPrinterRemote) != 0;
        }

        private static readonly string[] NetworkSchemes = { "ipp", "ipps", "http", "https", "socket", "lpd", "smb", "dnssd", "mdns", "implicitclass" };

        /// <summary>
        /// A device URI such as <c>usb://...</c>, <c>parallel:/dev/lp0</c> or <c>cups-pdf:/</c> is local; <c>ipp://</c>, <c>socket://</c> and the like are on the network.
        /// </summary>
        public static bool IsNetworkUri(string? deviceUri)
        {
            if (string.IsNullOrEmpty(deviceUri))
                return false;

            int colon = deviceUri!.IndexOf(':');

            if (colon <= 0)
                return false;

            string scheme = deviceUri.Substring(0, colon);

            return Array.IndexOf(NetworkSchemes, scheme.ToLowerInvariant()) >= 0;
        }

        private static string PtrToString(IntPtr ptr)
        {
            return ptr == IntPtr.Zero ? string.Empty : Utf8ToString(ptr);
        }

        private static string Utf8ToString(IntPtr ptr)
        {
            int length = 0;

            while (Marshal.ReadByte(ptr, length) != 0)
                length++;

            byte[] bytes = new byte[length];
            Marshal.Copy(ptr, bytes, 0, length);

            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        // typedef struct cups_dest_s { char *name, *instance; int is_default; int num_options; cups_option_t *options; } cups_dest_t;
        [StructLayout(LayoutKind.Sequential)]
        private struct CupsDest
        {
            public IntPtr Name;
            public IntPtr Instance;
            public int IsDefault;
            public int NumOptions;
            public IntPtr Options;
        }

        // typedef struct cups_option_s { char *name; char *value; } cups_option_t;
        [StructLayout(LayoutKind.Sequential)]
        private struct CupsOption
        {
            public IntPtr Name;
            public IntPtr Value;
        }

        private static class CupsLinux
        {
            [DllImport("libcups.so.2")]
            public static extern int cupsGetDests(out IntPtr dests);

            [DllImport("libcups.so.2")]
            public static extern void cupsFreeDests(int numDests, IntPtr dests);
        }

        private static class CupsMac
        {
            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern int cupsGetDests(out IntPtr dests);

            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern void cupsFreeDests(int numDests, IntPtr dests);
        }
    }
}
