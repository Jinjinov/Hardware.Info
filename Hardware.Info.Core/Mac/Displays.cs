using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Hardware.Info.Mac
{
    /// <summary>
    /// GPUs and their monitors from <c>system_profiler -xml SPDisplaysDataType</c>.
    /// Many values are tokens such as "spdisplays_uwqhd", which the text output replaces with (translated) text.
    /// </summary>
    internal static class Displays
    {
        private static readonly Regex SizeRegex = new Regex(@"(\d{3,5})\s*x\s*(\d{3,5})");

        // "3440 x 1440 @ 100.00Hz"
        private static readonly Regex RefreshRateRegex = new Regex(@"@\s*(\d+(?:[.,]\d+)?)\s*Hz", RegexOptions.IgnoreCase);

        public static List<VideoController> Parse(string xml, bool includeMonitors)
        {
            List<VideoController> videoControllerList = new List<VideoController>();

            foreach (Dictionary<string, object?> gpu in SystemProfiler.GetItems(xml))
            {
                // _name is a token on Apple Silicon and on many AMD GPUs, e.g. "kHW_AppleM1Item".
                string model = gpu.GetString("sppci_model");
                string name = model.Length > 0 ? model : gpu.GetString("_name");

                VideoController videoController = new VideoController
                {
                    Caption = name,
                    Description = name,
                    Name = name,
                    VideoProcessor = model,
                    Manufacturer = ParseVendor(gpu.GetString("spdisplays_vendor")),
                    AdapterRAM = ParseVideoMemory(gpu)
                };

                foreach (Dictionary<string, object?> display in gpu.GetDicts("spdisplays_ndrvs"))
                {
                    // An unused connector of an older Mac is listed as a display.
                    if (display.GetString("spdisplays_status") == "spdisplays_not_connected")
                        continue;

                    Monitor monitor = ParseMonitor(display);

                    if (monitor.CurrentHorizontalResolution > 0)
                    {
                        videoController.CurrentHorizontalResolution = monitor.CurrentHorizontalResolution;
                        videoController.CurrentVerticalResolution = monitor.CurrentVerticalResolution;
                    }

                    if (monitor.CurrentRefreshRate > 0)
                        videoController.CurrentRefreshRate = monitor.CurrentRefreshRate;

                    uint bitsPerPixel = ParseDepth(display.GetString("spdisplays_depth"));

                    if (bitsPerPixel > 0)
                        videoController.CurrentBitsPerPixel = bitsPerPixel;

                    if (includeMonitors)
                        videoController.MonitorList.Add(monitor);
                }

                SetVideoMode(videoController);

                videoControllerList.Add(videoController);
            }

            return videoControllerList;
        }

        /// <summary>
        /// Calculates the number of colors from the bits per pixel, and describes the mode as Windows does, e.g. "3440 x 1440 x 16777216 colors".
        /// </summary>
        private static void SetVideoMode(VideoController videoController)
        {
            // 2^64 colors don't fit in the property.
            if (videoController.CurrentBitsPerPixel == 0 || videoController.CurrentBitsPerPixel >= 64)
                return;

            videoController.CurrentNumberOfColors = 1uL << (int)videoController.CurrentBitsPerPixel;

            if (videoController.CurrentHorizontalResolution > 0 && videoController.CurrentVerticalResolution > 0)
                videoController.VideoModeDescription = $"{videoController.CurrentHorizontalResolution} x {videoController.CurrentVerticalResolution} x {videoController.CurrentNumberOfColors} colors";
        }

        private static Monitor ParseMonitor(Dictionary<string, object?> display)
        {
            string name = display.GetString("_name");

            if (name.StartsWith("spdisplays_", StringComparison.Ordinal))
                name = "Display";

            string connectionType = display.GetString("spdisplays_connection_type");

            Monitor monitor = new Monitor
            {
                Caption = name,
                Description = name,
                Name = name,
                UserFriendlyName = name,
                MonitorType = ParseType(connectionType.Length > 0 ? connectionType : display.GetString("spdisplays_display_type")),
                SerialNumberID = display.GetString("spdisplays_display-serial-number"),
                Active = display.GetString("spdisplays_main") == "spdisplays_yes"
            };

            ParseResolution(display, out uint width, out uint height);

            monitor.CurrentHorizontalResolution = width;
            monitor.CurrentVerticalResolution = height;
            monitor.CurrentRefreshRate = ParseRefreshRate(display);

            // The same numbers as CGDisplayVendorNumber and CGDisplayModelNumber, in hex.
            // A display without an EDID has the vendor "756e6b6e" (the ASCII codes of "unkn").
            string vendor = TryParseHex(display.GetString("_spdisplays_display-vendor-id"), out uint vendorId) && vendorId <= ushort.MaxValue
                ? DecodeEisaId(vendorId)
                : string.Empty;

            if (vendor.Length > 0)
            {
                monitor.MonitorManufacturer = vendor;
                monitor.ManufacturerName = vendor;

                if (TryParseHex(display.GetString("_spdisplays_display-product-id"), out uint productId) && productId <= ushort.MaxValue)
                    monitor.ProductCodeID = productId.ToString("X4", CultureInfo.InvariantCulture);

                if (ushort.TryParse(display.GetString("_spdisplays_display-year"), NumberStyles.None, CultureInfo.InvariantCulture, out ushort year) && year > 1990)
                {
                    monitor.YearOfManufacture = year;

                    if (ushort.TryParse(display.GetString("_spdisplays_display-week"), NumberStyles.None, CultureInfo.InvariantCulture, out ushort week))
                        monitor.WeekOfManufacture = week;
                }
            }

            return monitor;
        }

        private static bool TryParseHex(string text, out uint value)
        {
            return uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>
        /// Decodes an EDID manufacturer ID: three letters of five bits each, e.g. 0x0610 is "APP".
        /// </summary>
        public static string DecodeEisaId(uint id)
        {
            uint c1 = (id >> 10) & 0x1F;
            uint c2 = (id >> 5) & 0x1F;
            uint c3 = id & 0x1F;

            if (c1 < 1 || c1 > 26 || c2 < 1 || c2 > 26 || c3 < 1 || c3 > 26)
                return string.Empty;

            return new string(new[] { (char)('A' + c1 - 1), (char)('A' + c2 - 1), (char)('A' + c3 - 1) });
        }

        /// <summary>
        /// The resolution of the panel, or the size of the frame buffer if macOS has no name for the panel's resolution.
        /// They differ when macOS scales the image.
        /// </summary>
        private static void ParseResolution(Dictionary<string, object?> display, out uint width, out uint height)
        {
            string panel = display.GetString("spdisplays_pixelresolution");

            if (NamedResolutions.TryGetValue(panel, out uint[]? size))
            {
                width = size[0];
                height = size[1];
                return;
            }

            foreach (string text in new[] { panel, display.GetString("_spdisplays_pixels"), display.GetString("_spdisplays_resolution") })
            {
                Match match = SizeRegex.Match(text);

                if (match.Success)
                {
                    width = uint.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    height = uint.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                    return;
                }
            }

            width = 0;
            height = 0;
        }

        private static uint ParseRefreshRate(Dictionary<string, object?> display)
        {
            foreach (string key in new[] { "_spdisplays_resolution", "spdisplays_resolution" })
            {
                Match match = RefreshRateRegex.Match(display.GetString(key));

                if (match.Success && double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double hz))
                    return (uint)Math.Round(hz);
            }

            return 0;
        }

        private static string ParseVendor(string vendor)
        {
            const string prefix = "sppci_vendor_";

            return vendor switch
            {
                "sppci_vendor_Apple" => "Apple (0x106b)",
                "sppci_vendor_Nvidia" => "NVIDIA (0x10de)",
                "sppci_vendor_amd" => "AMD (0x1002)",
                _ => vendor.StartsWith(prefix, StringComparison.Ordinal) ? vendor.Substring(prefix.Length) : vendor
            };
        }

        private static string ParseType(string type)
        {
            const string prefix = "spdisplays_";

            return type switch
            {
                "spdisplays_2dbacklitlcd" => "2D backlit LCD",
                "spdisplays_LCD" => "LCD",
                "spdisplays_retinaLCD" => "Retina LCD",
                "spdisplays_built-in_retinaLCD" => "Built-In Retina LCD",
                "spdisplays_built-in-liquid-retina" => "Built-in Liquid Retina Display",
                "spdisplays_built-in-liquid-retina-xdr" => "Built-in Liquid Retina XDR Display",
                "spdisplays_internal" => "Internal",
                "spdisplays_airplay" => "AirPlay",
                "spdisplays_airplaydisplay" => "AirPlay Display",
                "spdisplays_projector" => "Projector",
                "spdisplays_television" => "Television",
                "spdisplays_displayport_dongletype_dp" => "Thunderbolt/DisplayPort",
                "spdisplays_displayport_dongletype_dvi" => "DVI or HDMI",
                "spdisplays_displayport_dongletype_vga" => "Analog VGA or Analog Over DVI-I",
                _ => type.StartsWith(prefix, StringComparison.Ordinal) ? type.Substring(prefix.Length) : type
            };
        }

        private static ulong ParseVideoMemory(Dictionary<string, object?> gpu)
        {
            string memory = gpu.GetString("spdisplays_vram");

            if (memory.Length == 0)
                memory = gpu.GetString("spdisplays_vram_shared");

            return SystemProfiler.ParseSize(memory);
        }

        // The text output names the bits used for color, so 32 bits per pixel with 8 bits of alpha is "24-Bit Color (ARGB8888)".
        private static uint ParseDepth(string depth)
        {
            return depth switch
            {
                "CGSEightBitColor" => 8,
                "CGSEightBitGray" => 8,
                "CGSSixteenBitColor" => 16,
                "CGSThirtytwoBitColor" => 24,
                "CGSThirtyBitColor" => 30,
                "CGSSixtyfourBitColor" => 64,
                _ => 0
            };
        }

        // The resolutions system_profiler names without giving their size. Others contain it, e.g. "spdisplays_2560x1600Retina".
        private static readonly Dictionary<string, uint[]> NamedResolutions = new Dictionary<string, uint[]>(StringComparer.Ordinal)
        {
            { "spdisplays_1080i", new uint[] { 1920, 1080 } },
            { "spdisplays_1080p", new uint[] { 1920, 1080 } },
            { "spdisplays_1080p60", new uint[] { 1920, 1080 } },
            { "spdisplays_2160p", new uint[] { 3840, 2160 } },
            { "spdisplays_480i", new uint[] { 704, 480 } },
            { "spdisplays_480p", new uint[] { 720, 480 } },
            { "spdisplays_5k-uhgplus", new uint[] { 5120, 2880 } },
            { "spdisplays_720p", new uint[] { 1280, 720 } },
            { "spdisplays_8k-uhd", new uint[] { 7680, 4320 } },
            { "spdisplays_cinema2k", new uint[] { 2048, 1080 } },
            { "spdisplays_cinema4k", new uint[] { 4096, 2160 } },
            { "spdisplays_dvga", new uint[] { 960, 640 } },
            { "spdisplays_fhdplus", new uint[] { 2160, 1140 } },
            { "spdisplays_fwvga", new uint[] { 854, 480 } },
            { "spdisplays_hdplus", new uint[] { 1600, 920 } },
            { "spdisplays_hsxga", new uint[] { 5120, 4096 } },
            { "spdisplays_huxga", new uint[] { 6400, 4800 } },
            { "spdisplays_hxga", new uint[] { 4096, 3072 } },
            { "spdisplays_qhd", new uint[] { 2560, 1440 } },
            { "spdisplays_qhdplus", new uint[] { 3200, 1800 } },
            { "spdisplays_quxga", new uint[] { 3200, 2400 } },
            { "spdisplays_svga", new uint[] { 800, 600 } },
            { "spdisplays_sxga", new uint[] { 1280, 1024 } },
            { "spdisplays_sxgaplus", new uint[] { 1400, 1050 } },
            { "spdisplays_true480p", new uint[] { 704, 480 } },
            { "spdisplays_uw10k", new uint[] { 10240, 4320 } },
            { "spdisplays_uw4k", new uint[] { 3840, 1600 } },
            { "spdisplays_uw5k", new uint[] { 5120, 2160 } },
            { "spdisplays_uwqhd", new uint[] { 3440, 1440 } },
            { "spdisplays_uwuxga", new uint[] { 2560, 1080 } },
            { "spdisplays_uxga", new uint[] { 1600, 1200 } },
            { "spdisplays_vga", new uint[] { 640, 480 } },
            { "spdisplays_whsxga", new uint[] { 6400, 4096 } },
            { "spdisplays_whuxga", new uint[] { 7680, 4800 } },
            { "spdisplays_whxga", new uint[] { 5120, 3200 } },
            { "spdisplays_wqsxga", new uint[] { 3200, 2048 } },
            { "spdisplays_wquxga", new uint[] { 3840, 2400 } },
            { "spdisplays_wsvga", new uint[] { 1024, 576 } },
            { "spdisplays_wsvga6", new uint[] { 1024, 600 } },
            { "spdisplays_wsxgaplus", new uint[] { 1680, 1050 } },
            { "spdisplays_wuxga", new uint[] { 1920, 1200 } },
            { "spdisplays_wvga", new uint[] { 768, 480 } },
            { "spdisplays_wxga", new uint[] { 1366, 768 } },
            { "spdisplays_wxgaplus", new uint[] { 1440, 900 } },
            { "spdisplays_xga", new uint[] { 1024, 768 } },
            { "spdisplays_xgaplus", new uint[] { 1152, 864 } }
        };
    }
}
