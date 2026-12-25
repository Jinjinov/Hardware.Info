using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

// https://developer.apple.com/library/archive/documentation/System/Conceptual/ManPages_iPhoneOS/man3/sysctlbyname.3.html
// https://wiki.freepascal.org/Accessing_macOS_System_Information
// https://stackoverflow.com/questions/6592578/how-to-to-print-motherboard-and-display-card-info-on-mac
// https://stackoverflow.com/questions/53117107/cocoa-nstask-ouput-extraction
// https://docs.python.org/3/library/plistlib.html
// https://ss64.com/osx/system_profiler.html

namespace Hardware.Info.Mac
{
    internal class PlatformHardwareInfo : PlatformHardwareInfoBase, IPlatformHardwareInfo
    {
        private readonly MemoryStatus _memoryStatus = new MemoryStatus();

        private readonly OS _os = new OS();

        public PlatformHardwareInfo(ILogger? logger = null)
        {
            _logger = logger ?? NullLogger.Instance;
        }

        public OS GetOperatingSystem()
        {
            _os.Name = ReadProcessOutput("sw_vers", "-productName");
            _os.VersionString = ReadProcessOutput("sw_vers", "-productVersion");

            if (Version.TryParse(_os.VersionString, out Version version))
                _os.Version = version;

            return _os;
        }

        [DllImport("libc")]
        static extern int sysctlbyname(string name, out IntPtr oldp, ref IntPtr oldlenp, IntPtr newp, IntPtr newlen);

        [DllImport("libc")]
        static extern int sysctlbyname(string name, out SwapUsage oldp, ref IntPtr oldlenp, IntPtr newp, IntPtr newlen);

        // struct xsw_usage in sys/sysctl.h
        [StructLayout(LayoutKind.Sequential)]
        private struct SwapUsage
        {
            public ulong Total;
            public ulong Available;
            public ulong Used;
            public uint PageSize;
            public int Encrypted;
        }

        /*
        public PlatformHardwareInfo()
        {
            //SystemProfiler();

            //SystemProfilerPList();
        }
        /**/

        /*
        private void SystemProfilerPList()
        {
            try
            {
                using MemoryStream stream = new MemoryStream();
                using StreamWriter output = new StreamWriter(stream);
                StringBuilder error = new StringBuilder();

                if (StartProcess("system_profiler", "-xml", standardOutput => output.Write(standardOutput), standardError => error.AppendLine(standardError)))
                {
                    output.Flush();
                    stream.Position = 0;

                    PNode system_profiler = PList.Load(stream);
                }
            }
            catch (Exception ex)
            {
            }
        }
        /**/

        /*
        private void SystemProfiler()
        {
            string[] dataTypes = {
                "SPParallelATADataType",
                "SPUniversalAccessDataType",
                //"SPApplicationsDataType",
                "SPAudioDataType",
                "SPBluetoothDataType",
                "SPCameraDataType",
                "SPCardReaderDataType",
                //"SPComponentDataType",
                "SPDeveloperToolsDataType",
                "SPDiagnosticsDataType",
                "SPDisabledSoftwareDataType",
                "SPDiscBurningDataType",
                "SPEthernetDataType",
                //"SPExtensionsDataType",
                "SPFibreChannelDataType",
                "SPFireWireDataType",
                "SPFirewallDataType",
                //"SPFontsDataType",
                //"SPFrameworksDataType",
                "SPDisplaysDataType",
                "SPHardwareDataType",
                "SPHardwareRAIDDataType",
                //"SPInstallHistoryDataType",
                "SPNetworkLocationDataType",
                //"SPLogsDataType",
                "SPManagedClientDataType",
                "SPMemoryDataType",
                "SPNVMeDataType",
                "SPNetworkDataType",
                "SPPCIDataType",
                "SPParallelSCSIDataType",
                "SPPowerDataType",
                //"SPPrefPaneDataType",
                //"SPPrintersSoftwareDataType",
                "SPPrintersDataType",
                "SPConfigurationProfileDataType",
                //"SPRawCameraDataType",
                "SPSASDataType",
                "SPSerialATADataType",
                "SPSPIDataType",
                //"SPSmartCardsDataType",
                "SPSoftwareDataType",
                "SPStartupItemDataType",
                "SPStorageDataType",
                //"SPSyncServicesDataType",
                "SPThunderboltDataType",
                "SPUSBDataType",
                "SPNetworkVolumeDataType",
                "SPWWANDataType",
                "SPAirPortDataType",
                "SPiBridgeDataType"
            };

            foreach (string dataType in dataTypes)
            {
                Console.WriteLine(dataType);

                StartProcess("system_profiler", dataType, standardOutput => Console.WriteLine(standardOutput), standardError => Console.WriteLine(standardError));

                Console.WriteLine(dataType + " END");

                //Console.ReadLine();
            }
        }
        /**/

        public MemoryStatus GetMemoryStatus()
        {
            IntPtr SizeOfLineSize = (IntPtr)IntPtr.Size;

            if (sysctlbyname("hw.memsize", out IntPtr lineSize, ref SizeOfLineSize, IntPtr.Zero, IntPtr.Zero) == 0)
            {
                _memoryStatus.TotalPhysical = (ulong)lineSize.ToInt64();
            }

            IntPtr sizeOfPageSize = (IntPtr)IntPtr.Size;

            if (sysctlbyname("hw.pagesize", out IntPtr pageSize, ref sizeOfPageSize, IntPtr.Zero, IntPtr.Zero) == 0)
            {
                _memoryStatus.AvailablePhysical = Mach.GetAvailablePages() * (ulong)pageSize.ToInt64();
            }

            IntPtr sizeOfSwapUsage = (IntPtr)Marshal.SizeOf<SwapUsage>();

            if (sysctlbyname("vm.swapusage", out SwapUsage swapUsage, ref sizeOfSwapUsage, IntPtr.Zero, IntPtr.Zero) == 0)
            {
                // macOS adds swap files as it needs them, so the total changes.
                _memoryStatus.TotalVirtual = swapUsage.Total;
                _memoryStatus.AvailableVirtual = swapUsage.Available;

                // On Windows, the page file values are the commit limit: the memory and the page file together.
                _memoryStatus.TotalPageFile = _memoryStatus.TotalPhysical + swapUsage.Total;
                _memoryStatus.AvailablePageFile = _memoryStatus.AvailablePhysical + swapUsage.Available;
            }

            return _memoryStatus;
        }

        public List<Battery> GetBatteryList()
        {
            // https://developer.apple.com/documentation/iokit/iopowersources_h

            List<Battery> batteryList = PowerSource.ParsePmset(ReadProcessOutputRaw("pmset", "-g batt"));

            if (batteryList.Count > 0)
            {
                PowerSource.ParseCapacity(ReadProcessOutputRaw("ioreg", "-r -c AppleSmartBattery -a"), out uint designCapacity, out uint fullChargeCapacity);

                batteryList[0].DesignCapacity = designCapacity;
                batteryList[0].FullChargeCapacity = fullChargeCapacity;
            }

            return batteryList;
        }

        public List<BIOS> GetBiosList()
        {
            Dictionary<string, object?> hardware = GetHardware();

            return new List<BIOS>
            {
                new BIOS
                {
                    Manufacturer = "Apple Inc.",
                    SerialNumber = hardware.GetString("serial_number"),
                    Version = hardware.GetString("boot_rom_version")
                }
            };
        }

        private string ReadSystemProfiler(string dataType)
        {
            return ReadProcessOutputRaw("system_profiler", "-xml " + dataType);
        }

        private Dictionary<string, object?> GetHardware()
        {
            return SystemProfiler.GetHardware(ReadSystemProfiler("SPHardwareDataType"));
        }

        public List<ComputerSystem> GetComputerSystemList()
        {
            Dictionary<string, object?> hardware = GetHardware();

            string name = hardware.GetString("machine_name");

            return new List<ComputerSystem>
            {
                new ComputerSystem
                {
                    Vendor = "Apple",
                    Caption = name,
                    Name = name,
                    Description = hardware.GetString("machine_model"),
                    IdentifyingNumber = hardware.GetString("serial_number"),
                    SKUNumber = hardware.GetString("model_number"),
                    UUID = hardware.GetString("platform_UUID"),
                    Version = hardware.GetString("boot_rom_version")
                }
            };
        }

        public List<CPU> GetCpuList(bool includePercentProcessorTime = true, int millisecondsDelayBetweenTwoMeasurements = 500, bool includePerformanceCounter = true)
        {
            List<CPU> cpuList = new List<CPU>();

            string processOutput = ReadProcessOutput("sysctl", "-n hw.nperflevels");

            if (uint.TryParse(processOutput, out uint levels) && levels > 1)
            {
                for (int i = 0; i < levels; i++)
                {
                    string perflevel = "perflevel" + i;

                    CPU cpu = new CPU();

                    cpu.Caption = i.ToString();
                    cpu.Description = perflevel;

                    processOutput = ReadProcessOutput("sysctl", "-n machdep.cpu.brand_string");

                    // Intel CPUs include the clock speed as part of the name
                    cpu.Name = processOutput.Split('@')[0].Trim();

                    processOutput = ReadProcessOutput("sysctl", "-n hw.cpufrequency_max");

                    if (uint.TryParse(processOutput, out uint maxFrequency))
                        cpu.MaxClockSpeed = maxFrequency / 1_000_000;

                    processOutput = ReadProcessOutput("sysctl", "-n hw.cpufrequency");

                    if (uint.TryParse(processOutput, out uint frequency))
                        cpu.CurrentClockSpeed = frequency / 1_000_000;

                    processOutput = ReadProcessOutput("sysctl", $"-n hw.{perflevel}.l1icachesize");

                    if (uint.TryParse(processOutput, out uint L1InstructionCacheSize))
                        cpu.L1InstructionCacheSize = L1InstructionCacheSize;

                    processOutput = ReadProcessOutput("sysctl", $"-n hw.{perflevel}.l1dcachesize");

                    if (uint.TryParse(processOutput, out uint L1DataCacheSize))
                        cpu.L1DataCacheSize = L1DataCacheSize;

                    processOutput = ReadProcessOutput("sysctl", $"-n hw.{perflevel}.l2cachesize");

                    if (uint.TryParse(processOutput, out uint L2CacheSize))
                        cpu.L2CacheSize = L2CacheSize;

                    processOutput = ReadProcessOutput("sysctl", $"-n hw.{perflevel}.l3cachesize");

                    if (uint.TryParse(processOutput, out uint L3CacheSize))
                        cpu.L3CacheSize = L3CacheSize;

                    processOutput = ReadProcessOutput("sysctl", $"-n hw.{perflevel}.physicalcpu");

                    if (uint.TryParse(processOutput, out uint numberOfCores))
                        cpu.NumberOfCores = numberOfCores;

                    processOutput = ReadProcessOutput("sysctl", $"-n hw.{perflevel}.logicalcpu");

                    if (uint.TryParse(processOutput, out uint numberOfLogicalProcessors))
                        cpu.NumberOfLogicalProcessors = numberOfLogicalProcessors;

                    cpuList.Add(cpu);
                }
            }
            else
            {
                CPU cpu = new CPU();

                processOutput = ReadProcessOutput("sysctl", "-n machdep.cpu.brand_string");

                // Intel CPUs include the clock speed as part of the name
                cpu.Name = processOutput.Split('@')[0].Trim();

                processOutput = ReadProcessOutput("sysctl", "-n hw.cpufrequency_max");

                if (uint.TryParse(processOutput, out uint maxFrequency))
                    cpu.MaxClockSpeed = maxFrequency / 1_000_000;

                processOutput = ReadProcessOutput("sysctl", "-n hw.cpufrequency");

                if (uint.TryParse(processOutput, out uint frequency))
                    cpu.CurrentClockSpeed = frequency / 1_000_000;

                processOutput = ReadProcessOutput("sysctl", "-n hw.l1icachesize");

                if (uint.TryParse(processOutput, out uint L1InstructionCacheSize))
                    cpu.L1InstructionCacheSize = L1InstructionCacheSize;

                processOutput = ReadProcessOutput("sysctl", "-n hw.l1dcachesize");

                if (uint.TryParse(processOutput, out uint L1DataCacheSize))
                    cpu.L1DataCacheSize = L1DataCacheSize;

                processOutput = ReadProcessOutput("sysctl", "-n hw.l2cachesize");

                if (uint.TryParse(processOutput, out uint L2CacheSize))
                    cpu.L2CacheSize = L2CacheSize;

                processOutput = ReadProcessOutput("sysctl", "-n hw.l3cachesize");

                if (uint.TryParse(processOutput, out uint L3CacheSize))
                    cpu.L3CacheSize = L3CacheSize;

                processOutput = ReadProcessOutput("sysctl", "-n hw.physicalcpu");

                if (uint.TryParse(processOutput, out uint numberOfCores))
                    cpu.NumberOfCores = numberOfCores;

                processOutput = ReadProcessOutput("sysctl", "-n hw.logicalcpu");

                if (uint.TryParse(processOutput, out uint numberOfLogicalProcessors))
                    cpu.NumberOfLogicalProcessors = numberOfLogicalProcessors;

                cpuList.Add(cpu);
            }

            string manufacturer = ReadProcessOutput("sysctl", "-n machdep.cpu.vendor");

            // Apple Silicon has no CPU vendor string.
            if (manufacturer.Length == 0 && ReadProcessOutput("sysctl", "-n hw.optional.arm64") == "1")
                manufacturer = "Apple";

            // 1 if Hypervisor.framework can run, which needs VT-x with EPT on Intel and is always there on Apple Silicon
            bool virtualization = ReadProcessOutput("sysctl", "-n kern.hv_support") == "1";

            ulong[] coreLoad = Array.Empty<ulong>();
            ulong totalLoad = 0;

            if (includePercentProcessorTime)
            {
                uint[][] first = Mach.GetCpuTicks();
                Thread.Sleep(millisecondsDelayBetweenTwoMeasurements);
                coreLoad = Mach.GetCpuLoad(first, Mach.GetCpuTicks(), out totalLoad);
            }

            foreach (CPU cpu in cpuList)
            {
                cpu.Manufacturer = manufacturer;
                cpu.VirtualizationFirmwareEnabled = virtualization;
                cpu.VMMonitorModeExtensions = virtualization;
                cpu.SecondLevelAddressTranslationExtensions = virtualization;
                cpu.PercentProcessorTime = totalLoad;

                // Nothing documented tells which core belongs to which performance level, so every entry gets all of them, as on Windows.
                for (int i = 0; i < coreLoad.Length; i++)
                {
                    cpu.CpuCoreList.Add(new CpuCore
                    {
                        Name = i.ToString(CultureInfo.InvariantCulture),
                        PercentProcessorTime = coreLoad[i]
                    });
                }
            }

            return cpuList;
        }

        public override List<Drive> GetDriveList()
        {
            List<Dictionary<string, object?>> disks = DiskUtil.ParseList(ReadProcessOutputRaw("diskutil", "list -plist"));

            // diskutil info takes about 0.1 s for one device and cannot list several, so some run at the same time.
            ConcurrentDictionary<string, Dictionary<string, object?>> info = new ConcurrentDictionary<string, Dictionary<string, object?>>();

            Parallel.ForEach(DiskUtil.GetInfoIdentifiers(disks), new ParallelOptions { MaxDegreeOfParallelism = 6 }, identifier =>
            {
                if (Plist.Parse(ReadProcessOutputRaw("diskutil", "info -plist " + identifier)) is Dictionary<string, object?> dict)
                    info[identifier] = dict;
            });

            Dictionary<string, Dictionary<string, object?>> devices = DiskUtil.ParseStorageDevices(ReadProcessOutputRaw("ioreg", "-r -c IOBlockStorageDevice -a -l"));

            List<Drive> driveList = DiskUtil.GetDrives(disks, info, devices);

            if (driveList.Count == 0)
                return base.GetDriveList();

            foreach (Volume volume in driveList.SelectMany(drive => drive.PartitionList).SelectMany(partition => partition.VolumeList))
            {
                try
                {
                    DriveInfo driveInfo = new DriveInfo(volume.Name);

                    volume.Description = driveInfo.DriveType.ToString();
                    volume.FreeSpace = (ulong)driveInfo.TotalFreeSpace;

                    if (volume.FileSystem.Length == 0)
                        volume.FileSystem = driveInfo.DriveFormat;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                {
                    // for example, a volume that was unmounted in the meantime
                    _logger.LogDebug(ex, "Failed to read the free space of volume: {volume}", volume.Name);
                }
            }

            return driveList;
        }

        public List<Keyboard> GetKeyboardList()
        {
            return HidDevices.ParseKeyboards(ReadHidDevices());
        }

        private string ReadHidDevices()
        {
            return ReadProcessOutputRaw("ioreg", "-r -c IOHIDDevice -a");
        }

        public List<Memory> GetMemoryList()
        {
            return SystemProfiler.ParseMemory(ReadSystemProfiler("SPMemoryDataType"));
        }

        public List<Monitor> GetMonitorList()
        {
            return GetVideoControllerList(true).SelectMany(videoController => videoController.MonitorList).ToList();
        }

        public List<Motherboard> GetMotherboardList()
        {
            Dictionary<string, object?> hardware = GetHardware();

            return new List<Motherboard>
            {
                new Motherboard
                {
                    Manufacturer = "Apple Inc.",
                    Product = hardware.GetString("machine_model"),
                    SerialNumber = hardware.GetString("serial_number")
                }
            };
        }

        public List<Mouse> GetMouseList()
        {
            return HidDevices.ParseMice(ReadHidDevices());
        }

        public override List<NetworkAdapter> GetNetworkAdapterList(bool includeBytesPersec = true, bool includeNetworkAdapterConfiguration = true, int millisecondsDelayBetweenTwoMeasurements = 1000)
        {
            List<NetworkAdapter> networkAdapterList = base.GetNetworkAdapterList(false, includeNetworkAdapterConfiguration, millisecondsDelayBetweenTwoMeasurements);

            foreach (NetworkAdapter networkAdapter in networkAdapterList)
            {
                networkAdapter.Caption = networkAdapter.Name;
                networkAdapter.ProductName = networkAdapter.Name;
            }

            Dictionary<string, NetworkAdapter> adapterByName = networkAdapterList.ToDictionary(a => a.Name);

            // system_profiler SPNetworkDataType → AdapterType, NetConnectionID, DefaultIPGatewayList, IPSubnetList, DNSServerSearchOrderList, DHCPServer
            SystemProfiler.AddNetworkServices(ReadSystemProfiler("SPNetworkDataType"), adapterByName, includeNetworkAdapterConfiguration);

            // netstat -ib × 2 with delay → BytesSentPersec, BytesReceivedPersec
            if (includeBytesPersec)
            {
                static Dictionary<string, (ulong ibytes, ulong obytes)> ParseNetstatIb(string output)
                {
                    var result = new Dictionary<string, (ulong ibytes, ulong obytes)>();
                    foreach (string rawLine in output.Split('\n'))
                    {
                        string[] cols = rawLine.Trim().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (cols.Length < 10 || !cols[2].StartsWith("<Link#"))
                            continue;
                        // Count from the end: Ibytes is 5th from end, Obytes is 2nd from end.
                        // This is robust regardless of whether the Address column is present.
                        int ibytesIdx = cols.Length - 5;
                        int obytesIdx = cols.Length - 2;
                        if (ulong.TryParse(cols[ibytesIdx], out ulong ibytes) && ulong.TryParse(cols[obytesIdx], out ulong obytes))
                            result[cols[0]] = (ibytes, obytes);
                    }
                    return result;
                }

                var snapshot1 = ParseNetstatIb(ReadProcessOutput("netstat", "-ib"));
                Stopwatch stopwatch = Stopwatch.StartNew();
                Thread.Sleep(millisecondsDelayBetweenTwoMeasurements);
                var snapshot2 = ParseNetstatIb(ReadProcessOutput("netstat", "-ib"));

                // netstat takes time too, so the time between the two measurements is longer than the delay.
                double seconds = stopwatch.Elapsed.TotalSeconds;

                foreach (KeyValuePair<string, (ulong ibytes, ulong obytes)> kv in snapshot2)
                {
                    if (!adapterByName.TryGetValue(kv.Key, out NetworkAdapter? adapter))
                        continue;
                    if (!snapshot1.TryGetValue(kv.Key, out (ulong ibytes, ulong obytes) s1))
                        continue;

                    ulong deltaRx = kv.Value.ibytes >= s1.ibytes ? kv.Value.ibytes - s1.ibytes : 0;
                    ulong deltaTx = kv.Value.obytes >= s1.obytes ? kv.Value.obytes - s1.obytes : 0;

                    adapter.BytesReceivedPersec = (ulong)(deltaRx / seconds);
                    adapter.BytesSentPersec = (ulong)(deltaTx / seconds);
                }
            }

            return networkAdapterList;
        }

        public List<Printer> GetPrinterList()
        {
            List<Printer>? printerList = Cups.GetPrinters(macOS: true);

            if (printerList == null)
                _logger.LogWarning("Failed to load libcups - printer list will be empty");

            return printerList ?? new List<Printer>();
        }

        public List<SoundDevice> GetSoundDeviceList()
        {
            List<SoundDevice> soundDeviceList = SystemProfiler.ParseAudio(ReadSystemProfiler("SPAudioDataType"));

            if (soundDeviceList.Count == 0)
            {
                string name = GetHardware().GetString("chip_type");

                if (name.Length > 0)
                {
                    soundDeviceList.Add(new SoundDevice
                    {
                        Caption = name,
                        Description = name,
                        Name = name,
                        ProductName = name,
                        Manufacturer = "Apple Inc."
                    });
                }
            }

            return soundDeviceList;
        }

        public List<VideoController> GetVideoControllerList(bool refreshMonitorList = true)
        {
            return Displays.Parse(ReadSystemProfiler("SPDisplaysDataType"), refreshMonitorList);
        }
    }
}
