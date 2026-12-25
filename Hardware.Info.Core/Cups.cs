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

                    Printer printer = ToPrinter(PtrToString(dest.Name), PtrToString(dest.Instance), dest.IsDefault != 0, options);

                    if (options.TryGetValue("printer-uri-supported", out string? printerUri) && printerUri.Length > 0)
                        SetResolution(macOS, printer, printerUri);

                    printerList.Add(printer);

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

        private const int IPP_OP_GET_PRINTER_ATTRIBUTES = 0x000B;
        private const int IPP_TAG_OPERATION = 0x01;
        private const int IPP_TAG_RESOLUTION = 0x32;
        private const int IPP_TAG_KEYWORD = 0x44;
        private const int IPP_TAG_URI = 0x45;
        private const int IPP_RES_PER_CM = 4;

        /// <summary>
        /// Asks the CUPS server for the default resolution of a printer, the IPP attribute <c>printer-resolution-default</c>.
        /// It stays 0 if the printer has none.
        /// </summary>
        private static void SetResolution(bool macOS, Printer printer, string printerUri)
        {
            const string attributeName = "printer-resolution-default";

            try
            {
                IntPtr request = macOS ? CupsMac.ippNewRequest(IPP_OP_GET_PRINTER_ATTRIBUTES) : CupsLinux.ippNewRequest(IPP_OP_GET_PRINTER_ATTRIBUTES);

                AddString(IPP_TAG_URI, "printer-uri", printerUri);
                AddString(IPP_TAG_KEYWORD, "requested-attributes", attributeName);

                // Frees the request. Without a connection, it uses the default server, as cupsGetDests does.
                IntPtr response = macOS ? CupsMac.cupsDoRequest(IntPtr.Zero, request, "/") : CupsLinux.cupsDoRequest(IntPtr.Zero, request, "/");

                if (response == IntPtr.Zero)
                    return;

                IntPtr attribute = macOS
                    ? CupsMac.ippFindAttribute(response, attributeName, IPP_TAG_RESOLUTION)
                    : CupsLinux.ippFindAttribute(response, attributeName, IPP_TAG_RESOLUTION);

                if (attribute != IntPtr.Zero)
                {
                    int x = macOS
                        ? CupsMac.ippGetResolution(attribute, 0, out int y, out int units)
                        : CupsLinux.ippGetResolution(attribute, 0, out y, out units);

                    printer.HorizontalResolution = ToDotsPerInch(x, units);
                    printer.VerticalResolution = ToDotsPerInch(y, units);
                }

                if (macOS)
                    CupsMac.ippDelete(response);
                else
                    CupsLinux.ippDelete(response);

                void AddString(int valueTag, string name, string value)
                {
                    if (macOS)
                        CupsMac.ippAddString(request, IPP_TAG_OPERATION, valueTag, name, null, value);
                    else
                        CupsLinux.ippAddString(request, IPP_TAG_OPERATION, valueTag, name, null, value);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                // ippGetResolution and the request functions are there since CUPS 1.6.
            }
        }

        private static uint ToDotsPerInch(int resolution, int units)
        {
            if (resolution <= 0)
                return 0;

            return units == IPP_RES_PER_CM ? (uint)Math.Round(resolution * 2.54) : (uint)resolution;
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

            [DllImport("libcups.so.2")]
            public static extern IntPtr ippNewRequest(int operation);

            [DllImport("libcups.so.2")]
            public static extern IntPtr ippAddString(IntPtr ipp, int group, int valueTag, string name, string? language, string value);

            [DllImport("libcups.so.2")]
            public static extern IntPtr cupsDoRequest(IntPtr http, IntPtr request, string resource);

            [DllImport("libcups.so.2")]
            public static extern IntPtr ippFindAttribute(IntPtr ipp, string name, int valueTag);

            [DllImport("libcups.so.2")]
            public static extern int ippGetResolution(IntPtr attribute, int element, out int yResolution, out int units);

            [DllImport("libcups.so.2")]
            public static extern void ippDelete(IntPtr ipp);
        }

        private static class CupsMac
        {
            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern int cupsGetDests(out IntPtr dests);

            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern void cupsFreeDests(int numDests, IntPtr dests);

            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern IntPtr ippNewRequest(int operation);

            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern IntPtr ippAddString(IntPtr ipp, int group, int valueTag, string name, string? language, string value);

            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern IntPtr cupsDoRequest(IntPtr http, IntPtr request, string resource);

            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern IntPtr ippFindAttribute(IntPtr ipp, string name, int valueTag);

            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern int ippGetResolution(IntPtr attribute, int element, out int yResolution, out int units);

            [DllImport("/usr/lib/libcups.2.dylib")]
            public static extern void ippDelete(IntPtr ipp);
        }
    }
}
