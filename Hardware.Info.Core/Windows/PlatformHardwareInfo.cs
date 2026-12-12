using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

// https://docs.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-osversioninfoexa

namespace Hardware.Info.Windows
{
    // https://docs.microsoft.com/en-us/windows/win32/api/sysinfoapi/ns-sysinfoapi-memorystatusex

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    internal class MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;

        public MEMORYSTATUSEX()
        {
            dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DISPLAYCONFIG_ADAPTER_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string adapterDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public uint refreshRateNumerator;
        public uint refreshRateDenominator;
        public uint scanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)]
        public bool targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 12)]
        public uint[] modeInfo;
    }

    internal class PlatformHardwareInfo : PlatformHardwareInfoBase, IPlatformHardwareInfo
    {
        private readonly MEMORYSTATUSEX _memoryStatusEx = new MEMORYSTATUSEX();

        private readonly MemoryStatus _memoryStatus = new MemoryStatus();

        private readonly OS _os = new OS();

        private readonly string _managementScope = "root\\cimv2";
        private readonly string _managementScopeWmi = "root\\wmi";

        private readonly IWmiQueryProvider _wmiQueryProvider;

        public PlatformHardwareInfo(IWmiQueryProvider wmiQueryProvider, ILogger? logger = null)
        {
            _logger = logger ?? NullLogger.Instance;
            _wmiQueryProvider = wmiQueryProvider;

            GetOs();
        }

        [DllImport("ntdll.dll", SetLastError = true)]
        private static extern int RtlGetVersion([In, Out] ref OSVERSIONINFOEX lpVersionInformation);

        [StructLayout(LayoutKind.Sequential)]
        private struct OSVERSIONINFOEX
        {
            public uint dwOSVersionInfoSize;
            public uint dwMajorVersion;
            public uint dwMinorVersion;
            public uint dwBuildNumber;
            public uint dwPlatformId;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;

            public ushort wServicePackMajor;
            public ushort wServicePackMinor;
            public ushort wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        public static Version? GetOsVersionByRtlGetVersion()
        {
            OSVERSIONINFOEX info = new OSVERSIONINFOEX();
            info.dwOSVersionInfoSize = (uint)Marshal.SizeOf(info);

            int result = RtlGetVersion(ref info);

            return (result == 0) // STATUS_SUCCESS
                ? new Version((int)info.dwMajorVersion, (int)info.dwMinorVersion, (int)info.dwBuildNumber)
                : null;
        }

        public void GetOs()
        {
            string queryString = "SELECT Caption, Version FROM Win32_OperatingSystem";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                _os.Name = GetPropertyString(mo["Caption"]);
                _os.VersionString = GetPropertyString(mo["Version"]);

                if (Version.TryParse(_os.VersionString, out Version version))
                    _os.Version = version;
            }

            if (string.IsNullOrEmpty(_os.Name))
            {
                _os.Name = "Windows";
            }

            if (string.IsNullOrEmpty(_os.VersionString))
            {
                Version? version = GetOsVersionByRtlGetVersion();

                if (version != null)
                {
                    _os.Version = version;
                    _os.VersionString = version.ToString();
                }
            }
        }

        public OS GetOperatingSystem()
        {
            return _os;
        }

        // https://docs.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex

        [DllImport("user32.dll")]
        private static extern uint GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);

        [DllImport("user32.dll")]
        private static extern uint QueryDisplayConfig(uint flags, ref uint numPaths, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint numModes, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr reserved);

        [DllImport("user32.dll")]
        private static extern uint DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_ADAPTER_NAME request);

        [DllImport("user32.dll")]
        private static extern uint DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME request);

        private const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
        private const uint ERROR_SUCCESS = 0;
        private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
        private const uint DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME = 4;
        private const uint DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE = 1;

        private static string NormalizeDevicePath(string? path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                path = path.Substring(4);
            int guidIdx = path.LastIndexOf("#{", StringComparison.Ordinal);
            if (guidIdx >= 0)
                path = path.Substring(0, guidIdx);
            return path.Replace('#', '\\');
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        public MemoryStatus GetMemoryStatus()
        {
            if (GlobalMemoryStatusEx(_memoryStatusEx))
            {
                _memoryStatus.TotalPhysical = _memoryStatusEx.ullTotalPhys;
                _memoryStatus.AvailablePhysical = _memoryStatusEx.ullAvailPhys;
                _memoryStatus.TotalPageFile = _memoryStatusEx.ullTotalPageFile;
                _memoryStatus.AvailablePageFile = _memoryStatusEx.ullAvailPageFile;
                _memoryStatus.TotalVirtual = _memoryStatusEx.ullTotalVirtual;
                _memoryStatus.AvailableVirtual = _memoryStatusEx.ullAvailVirtual;
                _memoryStatus.AvailableExtendedVirtual = _memoryStatusEx.ullAvailExtendedVirtual;
            }

            return _memoryStatus;
        }

        public static T GetPropertyValue<T>(object obj) where T : struct
        {
            return (obj == null) ? default : (T)obj;
        }

        public static T[] GetPropertyArray<T>(object obj)
        {
            return (obj is T[] array) ? array : Array.Empty<T>();
        }

        public static string GetPropertyString(object obj)
        {
            return (obj is string str) ? str : string.Empty;
        }

        public string GetStringFromUInt16Array(ushort[] array)
        {
            try
            {
                if (array.Length == 0)
                    return string.Empty;

                byte[] byteArray = new byte[array.Length * 2];
                Buffer.BlockCopy(array, 0, byteArray, 0, byteArray.Length);

                string str = Encoding.Unicode.GetString(byteArray).Trim('\0');

                return str;
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Failed to convert UInt16 array to string");
                return string.Empty;
            }
        }

        // https://docs.microsoft.com/en-us/dotnet/api/system.management.managementpath.defaultpath?view=netframework-4.8

        public List<Battery> GetBatteryList()
        {
            List<Battery> batteryList = new List<Battery>();

            string queryString = "SELECT FullChargeCapacity, DesignCapacity, BatteryStatus, EstimatedChargeRemaining, EstimatedRunTime, ExpectedLife, MaxRechargeTime, TimeOnBattery, TimeToFullCharge FROM Win32_Battery";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                Battery battery = new Battery
                {
                    FullChargeCapacity = GetPropertyValue<uint>(mo["FullChargeCapacity"]),
                    DesignCapacity = GetPropertyValue<uint>(mo["DesignCapacity"]),
                    BatteryStatus = GetPropertyValue<ushort>(mo["BatteryStatus"]),
                    EstimatedChargeRemaining = GetPropertyValue<ushort>(mo["EstimatedChargeRemaining"]),
                    EstimatedRunTime = GetPropertyValue<uint>(mo["EstimatedRunTime"]),
                    ExpectedLife = GetPropertyValue<uint>(mo["ExpectedLife"]),
                    MaxRechargeTime = GetPropertyValue<uint>(mo["MaxRechargeTime"]),
                    TimeOnBattery = GetPropertyValue<uint>(mo["TimeOnBattery"]),
                    TimeToFullCharge = GetPropertyValue<uint>(mo["TimeToFullCharge"])
                };

                batteryList.Add(battery);
            }

            FillFromBatteryDevices(batteryList);

            return batteryList;
        }

        // Win32_Battery reports this for EstimatedRunTime when the time is unknown, e.g. on AC power.
        private const uint EstimatedRunTimeUnknown = 71582788;

        /// <summary>
        /// Fills the properties Win32_Battery left empty with what the battery devices report.
        /// Win32_Battery and the battery devices are matched by order, so they are only combined when their counts match.
        /// </summary>
        private void FillFromBatteryDevices(List<Battery> batteryList)
        {
            List<BatteryDeviceInfo> devices;

            try
            {
                devices = BatteryDevice.Query(_logger);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to query battery devices");
                return;
            }

            if (batteryList.Count == 0)
            {
                foreach (BatteryDeviceInfo _ in devices)
                    batteryList.Add(new Battery());
            }

            if (batteryList.Count != devices.Count)
                return;

            for (int i = 0; i < devices.Count; i++)
            {
                Battery battery = batteryList[i];
                BatteryDeviceInfo device = devices[i];

                // Relative capacities have no unit, so only their ratios are meaningful.
                if (!device.RelativeCapacity)
                {
                    if (battery.DesignCapacity == 0)
                        battery.DesignCapacity = device.DesignedCapacity;

                    if (battery.FullChargeCapacity == 0)
                        battery.FullChargeCapacity = device.FullChargedCapacity;
                }

                if (battery.EstimatedChargeRemaining == 0 && device.FullChargedCapacity > 0)
                    battery.EstimatedChargeRemaining = (ushort)Math.Min(100ul, 100ul * device.Capacity / device.FullChargedCapacity);

                if ((battery.EstimatedRunTime == 0 || battery.EstimatedRunTime == EstimatedRunTimeUnknown) && device.Discharging && device.EstimatedTimeSeconds.HasValue)
                    battery.EstimatedRunTime = device.EstimatedTimeSeconds.Value / 60;

                // Rate is in mW, capacities in mWh: mWh / mW = hours.
                if (battery.TimeToFullCharge == 0 && device.Charging && !device.RelativeCapacity && device.Rate > 0 && device.FullChargedCapacity > device.Capacity)
                    battery.TimeToFullCharge = (uint)(60ul * (device.FullChargedCapacity - device.Capacity) / (ulong)device.Rate.Value);

                if (battery.BatteryStatus == 0)
                {
                    if (device.Charging)
                        battery.BatteryStatus = 6; // Charging
                    else if (device.Discharging)
                        battery.BatteryStatus = device.Critical ? (ushort)5 : (ushort)1; // Critical, Discharging
                    else if (device.PowerOnline)
                        battery.BatteryStatus = 2; // On AC, not necessarily charging
                }
            }
        }

        public List<BIOS> GetBiosList()
        {
            List<BIOS> biosList = new List<BIOS>();

            string queryString = "SELECT Caption, Description, Manufacturer, Name, ReleaseDate, SerialNumber, SoftwareElementID, Version FROM Win32_BIOS";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                BIOS bios = new BIOS
                {
                    Caption = GetPropertyString(mo["Caption"]),
                    Description = GetPropertyString(mo["Description"]),
                    Manufacturer = GetPropertyString(mo["Manufacturer"]),
                    Name = GetPropertyString(mo["Name"]),
                    ReleaseDate = GetPropertyString(mo["ReleaseDate"]),
                    SerialNumber = GetPropertyString(mo["SerialNumber"]),
                    SoftwareElementID = GetPropertyString(mo["SoftwareElementID"]),
                    Version = GetPropertyString(mo["Version"])
                };

                biosList.Add(bios);
            }

            return biosList;
        }

        public List<ComputerSystem> GetComputerSystemList()
        {
            List<ComputerSystem> computerSystemList = new List<ComputerSystem>();

            string queryString = "SELECT Caption, Description, IdentifyingNumber, Name, SKUNumber, UUID, Vendor, Version FROM Win32_ComputerSystemProduct";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                ComputerSystem computerSystem = new ComputerSystem
                {
                    Caption = GetPropertyString(mo["Caption"]),
                    Description = GetPropertyString(mo["Description"]),
                    IdentifyingNumber = GetPropertyString(mo["IdentifyingNumber"]),
                    Name = GetPropertyString(mo["Name"]),
                    SKUNumber = GetPropertyString(mo["SKUNumber"]),
                    UUID = GetPropertyString(mo["UUID"]),
                    Vendor = GetPropertyString(mo["Vendor"]),
                    Version = GetPropertyString(mo["Version"])
                };

                computerSystemList.Add(computerSystem);
            }

            return computerSystemList;
        }

        public List<CPU> GetCpuList(bool includePercentProcessorTime = true, int millisecondsDelayBetweenTwoMeasurements = 500, bool includePerformanceCounter = true)
        {
            List<CPU> cpuList = new List<CPU>();

            List<CpuCore> cpuCoreList = new List<CpuCore>();

            ulong percentProcessorTime = 0ul;

            if (includePercentProcessorTime)
            {
                string queryString = "SELECT Name, PercentProcessorTime FROM Win32_PerfFormattedData_PerfOS_Processor WHERE Name != '_Total'";

                string totalQueryString = "SELECT PercentProcessorTime FROM Win32_PerfFormattedData_PerfOS_Processor WHERE Name = '_Total'";

                try
                {
                    foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
                    {
                        CpuCore core = new CpuCore
                        {
                            Name = GetPropertyString(mo["Name"]),
                            PercentProcessorTime = GetPropertyValue<ulong>(mo["PercentProcessorTime"])
                        };

                        cpuCoreList.Add(core);
                    }

                    foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, totalQueryString))
                    {
                        percentProcessorTime = GetPropertyValue<ulong>(mo["PercentProcessorTime"]);
                    }
                }
                catch (Exception ex) //(ManagementException)
                {
                    // https://github.com/Jinjinov/Hardware.Info/issues/30
                    _logger.LogWarning(ex, "Failed to query Win32_PerfFormattedData_PerfOS_Processor - CPU core list and load average will be empty");
                }

                // https://github.com/Jinjinov/Hardware.Info/issues/101
                // Win32_PerfFormattedData_PerfOS_Processor is unavailable on some Windows builds (e.g. Insider experimental ARM64).
                // Fall back to Win32_PerfFormattedData_Counters_ProcessorInformation which uses "socket,core" Name format.
                if (cpuCoreList.Count == 0)
                {
                    string fallbackQueryString = "SELECT Name, PercentProcessorTime FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE NOT Name LIKE '%_Total'";

                    string fallbackTotalQueryString = "SELECT PercentProcessorTime FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name = '_Total'";

                    try
                    {
                        foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, fallbackQueryString))
                        {
                            CpuCore core = new CpuCore
                            {
                                Name = GetPropertyString(mo["Name"]),
                                PercentProcessorTime = GetPropertyValue<ulong>(mo["PercentProcessorTime"])
                            };

                            cpuCoreList.Add(core);
                        }

                        foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, fallbackTotalQueryString))
                        {
                            percentProcessorTime = GetPropertyValue<ulong>(mo["PercentProcessorTime"]);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to query Win32_PerfFormattedData_Counters_ProcessorInformation - CPU core list and load average will be empty");
                    }
                }

                if (percentProcessorTime == 0ul)
                {
                    string processorQueryString = "SELECT LoadPercentage FROM Win32_Processor";

                    foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, processorQueryString))
                    {
                        percentProcessorTime = GetPropertyValue<ushort>(mo["LoadPercentage"]);
                    }
                }
            }

            bool isAtLeastWin8 = (_os.Version.Major == 6 && _os.Version.Minor >= 2) || (_os.Version.Major > 6);

            string processorQuery = isAtLeastWin8 ? "SELECT Caption, CurrentClockSpeed, Description, L2CacheSize, L3CacheSize, Manufacturer, MaxClockSpeed, Name, NumberOfCores, NumberOfLogicalProcessors, ProcessorId, SecondLevelAddressTranslationExtensions, SocketDesignation, VirtualizationFirmwareEnabled, VMMonitorModeExtensions FROM Win32_Processor"
                                         : "SELECT Caption, CurrentClockSpeed, Description, L2CacheSize, L3CacheSize, Manufacturer, MaxClockSpeed, Name, NumberOfCores, NumberOfLogicalProcessors, ProcessorId, SocketDesignation FROM Win32_Processor";

            float processorPerformance = 100f;

            if (includePerformanceCounter)
            {
                try
                {
                    using PerformanceCounter cpuCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
                    processorPerformance = cpuCounter.NextValue();
                    System.Threading.Thread.Sleep(1); // the first call to NextValue() always returns 0
                    processorPerformance = cpuCounter.NextValue();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to read PerformanceCounter - CPU clock speed will be reported at 100%");
                }
            }

            uint L1InstructionCacheSize = 0;
            uint L1DataCacheSize = 0;
            // L1 = 3
            // L2 = 4
            // L3 = 5
            string cacheMemoryquery = "SELECT CacheType, MaxCacheSize FROM Win32_CacheMemory WHERE Level = 3";

            // Other = 1
            // Unknown = 2
            // Instruction = 3
            // Data = 4
            // Unified = 5
            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, cacheMemoryquery))
            {
                ushort CacheType = GetPropertyValue<ushort>(mo["CacheType"]);
                uint MaxCacheSize = 1024 * GetPropertyValue<uint>(mo["MaxCacheSize"]);

                // if CacheType is Other or Unknown
                if (L1InstructionCacheSize == 0)
                    L1InstructionCacheSize = MaxCacheSize;

                // if CacheType is Other or Unknown
                if (L1DataCacheSize == 0)
                    L1DataCacheSize = MaxCacheSize;

                if (CacheType == 3) // Instruction
                    L1InstructionCacheSize = MaxCacheSize;

                if (CacheType == 4) // Data
                    L1DataCacheSize = MaxCacheSize;
            }

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, processorQuery))
            {
                uint maxClockSpeed = GetPropertyValue<uint>(mo["MaxClockSpeed"]);

                uint currentClockSpeed = (uint)(maxClockSpeed * (processorPerformance / 100));

                CPU cpu = new CPU
                {
                    Caption = GetPropertyString(mo["Caption"]),
                    //CurrentClockSpeed = GetPropertyValue<uint>(mo["CurrentClockSpeed"]), https://stackoverflow.com/questions/61802420/unable-to-get-current-cpu-frequency-in-powershell-or-python
                    CurrentClockSpeed = currentClockSpeed,
                    Description = GetPropertyString(mo["Description"]),
                    L1InstructionCacheSize = L1InstructionCacheSize,
                    L1DataCacheSize = L1DataCacheSize,
                    L2CacheSize = 1024 * GetPropertyValue<uint>(mo["L2CacheSize"]),
                    L3CacheSize = 1024 * GetPropertyValue<uint>(mo["L3CacheSize"]),
                    Manufacturer = GetPropertyString(mo["Manufacturer"]),
                    MaxClockSpeed = maxClockSpeed,
                    Name = GetPropertyString(mo["Name"]),
                    NumberOfCores = GetPropertyValue<uint>(mo["NumberOfCores"]),
                    NumberOfLogicalProcessors = GetPropertyValue<uint>(mo["NumberOfLogicalProcessors"]),
                    ProcessorId = GetPropertyString(mo["ProcessorId"]),
                    SocketDesignation = GetPropertyString(mo["SocketDesignation"]),
                    PercentProcessorTime = percentProcessorTime,
                    CpuCoreList = cpuCoreList
                };

                if (isAtLeastWin8)
                {
                    cpu.SecondLevelAddressTranslationExtensions = GetPropertyValue<bool>(mo["SecondLevelAddressTranslationExtensions"]);
                    cpu.VirtualizationFirmwareEnabled = GetPropertyValue<bool>(mo["VirtualizationFirmwareEnabled"]);
                    cpu.VMMonitorModeExtensions = GetPropertyValue<bool>(mo["VMMonitorModeExtensions"]);
                }

                cpuList.Add(cpu);
            }

            return cpuList;
        }

        public override List<Drive> GetDriveList()
        {
            List<Drive> driveList = new List<Drive>();

            string diskDriveQueryString = "SELECT Caption, Description, DeviceID, FirmwareRevision, Index, Manufacturer, MediaType, Model, Name, Partitions, SerialNumber, Size FROM Win32_DiskDrive";

            foreach (IWmiPropertySource DiskDrive in _wmiQueryProvider.Query(_managementScope, diskDriveQueryString))
            {
                Drive drive = new Drive
                {
                    Caption = GetPropertyString(DiskDrive["Caption"]),
                    Description = GetPropertyString(DiskDrive["Description"]),
                    FirmwareRevision = GetPropertyString(DiskDrive["FirmwareRevision"]),
                    Index = GetPropertyValue<uint>(DiskDrive["Index"]),
                    Manufacturer = GetPropertyString(DiskDrive["Manufacturer"]),
                    MediaType = GetPropertyString(DiskDrive["MediaType"]),
                    Model = GetPropertyString(DiskDrive["Model"]),
                    Name = GetPropertyString(DiskDrive["Name"]),
                    Partitions = GetPropertyValue<uint>(DiskDrive["Partitions"]),
                    SerialNumber = GetPropertyString(DiskDrive["SerialNumber"]),
                    Size = GetPropertyValue<ulong>(DiskDrive["Size"])
                };

                string diskPartitionQueryString = "ASSOCIATORS OF {Win32_DiskDrive.DeviceID='" + DiskDrive["DeviceID"] + "'} WHERE AssocClass = Win32_DiskDriveToDiskPartition";

                foreach (IWmiPropertySource DiskPartition in _wmiQueryProvider.Query(_managementScope, diskPartitionQueryString))
                {
                    Partition partition = new Partition
                    {
                        Bootable = GetPropertyValue<bool>(DiskPartition["Bootable"]),
                        BootPartition = GetPropertyValue<bool>(DiskPartition["BootPartition"]),
                        Caption = GetPropertyString(DiskPartition["Caption"]),
                        Description = GetPropertyString(DiskPartition["Description"]),
                        DiskIndex = GetPropertyValue<uint>(DiskPartition["DiskIndex"]),
                        Index = GetPropertyValue<uint>(DiskPartition["Index"]),
                        Name = GetPropertyString(DiskPartition["Name"]),
                        PrimaryPartition = GetPropertyValue<bool>(DiskPartition["PrimaryPartition"]),
                        Size = GetPropertyValue<ulong>(DiskPartition["Size"]),
                        StartingOffset = GetPropertyValue<ulong>(DiskPartition["StartingOffset"])
                    };

                    string logicalDiskQueryString = "ASSOCIATORS OF {Win32_DiskPartition.DeviceID='" + DiskPartition["DeviceID"] + "'} WHERE AssocClass = Win32_LogicalDiskToPartition";

                    foreach (IWmiPropertySource LogicalDisk in _wmiQueryProvider.Query(_managementScope, logicalDiskQueryString))
                    {
                        Volume volume = new Volume
                        {
                            Caption = GetPropertyString(LogicalDisk["Caption"]),
                            Compressed = GetPropertyValue<bool>(LogicalDisk["Compressed"]),
                            Description = GetPropertyString(LogicalDisk["Description"]),
                            FileSystem = GetPropertyString(LogicalDisk["FileSystem"]),
                            FreeSpace = GetPropertyValue<ulong>(LogicalDisk["FreeSpace"]),
                            Name = GetPropertyString(LogicalDisk["Name"]),
                            Size = GetPropertyValue<ulong>(LogicalDisk["Size"]),
                            VolumeName = GetPropertyString(LogicalDisk["VolumeName"]),
                            VolumeSerialNumber = GetPropertyString(LogicalDisk["VolumeSerialNumber"])
                        };

                        partition.VolumeList.Add(volume);
                    }

                    drive.PartitionList.Add(partition);
                }

                driveList.Add(drive);
            }

            return driveList;
        }

        public List<Keyboard> GetKeyboardList()
        {
            List<Keyboard> keyboardList = new List<Keyboard>();

            string queryString = "SELECT Caption, Description, Name, NumberOfFunctionKeys FROM Win32_Keyboard";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                Keyboard keyboard = new Keyboard
                {
                    Caption = GetPropertyString(mo["Caption"]),
                    Description = GetPropertyString(mo["Description"]),
                    Name = GetPropertyString(mo["Name"]),
                    NumberOfFunctionKeys = GetPropertyValue<ushort>(mo["NumberOfFunctionKeys"])
                };

                keyboardList.Add(keyboard);
            }

            return keyboardList;
        }

        public List<Memory> GetMemoryList()
        {
            List<Memory> memoryList = new List<Memory>();

            string queryString = _os.Version.Major >= 10 ? "SELECT BankLabel, Capacity, DataWidth, FormFactor, Manufacturer, MaxVoltage, MinVoltage, PartNumber, SerialNumber, SMBIOSMemoryType, Speed FROM Win32_PhysicalMemory"
                                                         : "SELECT BankLabel, Capacity, DataWidth, FormFactor, Manufacturer, PartNumber, SerialNumber, Speed FROM Win32_PhysicalMemory";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                Memory memory = new Memory
                {
                    BankLabel = GetPropertyString(mo["BankLabel"]),
                    Capacity = GetPropertyValue<ulong>(mo["Capacity"]),
                    DataWidth = GetPropertyValue<ushort>(mo["DataWidth"]),
                    FormFactor = (FormFactor)GetPropertyValue<ushort>(mo["FormFactor"]),
                    Manufacturer = GetPropertyString(mo["Manufacturer"]),
                    PartNumber = GetPropertyString(mo["PartNumber"]),
                    SerialNumber = GetPropertyString(mo["SerialNumber"]),
                    Speed = GetPropertyValue<uint>(mo["Speed"])
                };

                if (_os.Version.Major >= 10)
                {
                    memory.MaxVoltage = GetPropertyValue<uint>(mo["MaxVoltage"]);
                    memory.MinVoltage = GetPropertyValue<uint>(mo["MinVoltage"]);
                    
                    memory.MemoryType = (MemoryType)GetPropertyValue<uint>(mo["SMBIOSMemoryType"]);
                }

                memoryList.Add(memory);
            }

            return memoryList;
        }

        public List<Monitor> GetMonitorList()
        {
            List<KeyValuePair<string, Monitor>> monitors = GetMonitorsWithDeviceId();

            Dictionary<string, Monitor> monitorByDeviceId = ToMonitorByDeviceId(monitors);

            foreach (DisplayPath path in GetActiveDisplayPaths())
            {
                if (monitorByDeviceId.TryGetValue(path.MonitorPath, out Monitor? monitor))
                    path.ApplyModeTo(monitor);
            }

            return monitors.Select(pair => pair.Value).ToList();
        }

        /// <summary>
        /// Monitors from WMI, in enumeration order, each with its <c>Win32_PnPEntity.DeviceId</c>,
        /// e.g. <c>DISPLAY\DEL4098\4&amp;1a2b3c4d&amp;0&amp;UID265</c>.
        /// </summary>
        private List<KeyValuePair<string, Monitor>> GetMonitorsWithDeviceId()
        {
            List<KeyValuePair<string, Monitor>> monitors = new List<KeyValuePair<string, Monitor>>();

            string win32PnpEntityQuery = "SELECT DeviceId FROM Win32_PnPEntity WHERE PNPClass='Monitor'";

            foreach (IWmiPropertySource win32PnpEntityMo in _wmiQueryProvider.Query(_managementScope, win32PnpEntityQuery))
            {
                string deviceId = string.Empty;

                try
                {
                    deviceId = GetPropertyString(win32PnpEntityMo["DeviceId"]);
                    string win32DesktopMonitorQuery = $"SELECT Caption, Description, MonitorManufacturer, MonitorType, Name, PixelsPerXLogicalInch, PixelsPerYLogicalInch FROM Win32_DesktopMonitor WHERE PNPDeviceId='{deviceId}'".Replace(@"\", @"\\");

                    string wmiMonitorIdQuery = $"SELECT Active, ProductCodeID, SerialNumberID, ManufacturerName, UserFriendlyName, WeekOfManufacture, YearOfManufacture FROM WmiMonitorID WHERE InstanceName LIKE '{deviceId}%'".Replace(@"\", "_");

                    IWmiPropertySource? desktopMonitorMo = _wmiQueryProvider.Query(_managementScope, win32DesktopMonitorQuery).FirstOrDefault();
                    IWmiPropertySource? wmiMonitorIdMo = _wmiQueryProvider.Query(_managementScopeWmi, wmiMonitorIdQuery).FirstOrDefault();

                    Monitor monitor = new Monitor();

                    if (desktopMonitorMo != null)
                    {
                        monitor.Caption = GetPropertyString(desktopMonitorMo["Caption"]);
                        monitor.Description = GetPropertyString(desktopMonitorMo["Description"]);
                        monitor.MonitorManufacturer = GetPropertyString(desktopMonitorMo["MonitorManufacturer"]);
                        monitor.MonitorType = GetPropertyString(desktopMonitorMo["MonitorType"]);
                        monitor.Name = GetPropertyString(desktopMonitorMo["Name"]);
                        monitor.PixelsPerXLogicalInch = GetPropertyValue<uint>(desktopMonitorMo["PixelsPerXLogicalInch"]);
                        monitor.PixelsPerYLogicalInch = GetPropertyValue<uint>(desktopMonitorMo["PixelsPerYLogicalInch"]);
                    }

                    if (wmiMonitorIdMo != null)
                    {
                        monitor.Active = GetPropertyValue<bool>(wmiMonitorIdMo["Active"]);
                        monitor.ProductCodeID = GetStringFromUInt16Array(GetPropertyArray<ushort>(wmiMonitorIdMo["ProductCodeID"]));
                        monitor.UserFriendlyName = GetStringFromUInt16Array(GetPropertyArray<ushort>(wmiMonitorIdMo["UserFriendlyName"]));
                        monitor.SerialNumberID = GetStringFromUInt16Array(GetPropertyArray<ushort>(wmiMonitorIdMo["SerialNumberID"]));
                        monitor.ManufacturerName = GetStringFromUInt16Array(GetPropertyArray<ushort>(wmiMonitorIdMo["ManufacturerName"]));
                        monitor.WeekOfManufacture = GetPropertyValue<byte>(wmiMonitorIdMo["WeekOfManufacture"]);
                        monitor.YearOfManufacture = GetPropertyValue<ushort>(wmiMonitorIdMo["YearOfManufacture"]);
                    }

                    monitors.Add(new KeyValuePair<string, Monitor>(deviceId, monitor));
                }
                catch (Exception ex) //(ManagementException)
                {
                    _logger.LogWarning(ex, "Failed to query monitor details for device: {deviceId}", deviceId);
                }
            }

            return monitors;
        }

        private static Dictionary<string, Monitor> ToMonitorByDeviceId(List<KeyValuePair<string, Monitor>> monitors)
        {
            Dictionary<string, Monitor> monitorByDeviceId = new Dictionary<string, Monitor>(StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<string, Monitor> pair in monitors)
            {
                if (!string.IsNullOrEmpty(pair.Key))
                    monitorByDeviceId[pair.Key] = pair.Value;
            }

            return monitorByDeviceId;
        }

        /// <summary>
        /// One active display path from <c>QueryDisplayConfig</c>: which adapter drives which monitor, and in which mode.
        /// </summary>
        private class DisplayPath
        {
            /// <summary>Adapter device path, normalized to the form of <c>Win32_VideoController.PNPDeviceID</c>.</summary>
            public string AdapterPath = string.Empty;

            /// <summary>Monitor device path, normalized to the form of <c>Win32_PnPEntity.DeviceId</c>.</summary>
            public string MonitorPath = string.Empty;

            public uint Width;
            public uint Height;
            public uint RefreshRate;

            public void ApplyModeTo(Monitor monitor)
            {
                monitor.CurrentHorizontalResolution = Width;
                monitor.CurrentVerticalResolution = Height;
                monitor.CurrentRefreshRate = RefreshRate;
            }
        }

        /// <summary>
        /// Active display paths. Empty when there is no interactive session, e.g. in a Windows service.
        /// </summary>
        private List<DisplayPath> GetActiveDisplayPaths()
        {
            List<DisplayPath> displayPaths = new List<DisplayPath>();

            try
            {
                if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint numPaths, out uint numModes) != ERROR_SUCCESS)
                    return displayPaths;

                DISPLAYCONFIG_PATH_INFO[] paths = new DISPLAYCONFIG_PATH_INFO[numPaths];
                DISPLAYCONFIG_MODE_INFO[] modes = new DISPLAYCONFIG_MODE_INFO[numModes];

                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref numPaths, paths, ref numModes, modes, IntPtr.Zero) != ERROR_SUCCESS)
                    return displayPaths;

                for (int i = 0; i < numPaths; i++)
                {
                    DISPLAYCONFIG_PATH_INFO path = paths[i];

                    DISPLAYCONFIG_ADAPTER_NAME adapterReq = new DISPLAYCONFIG_ADAPTER_NAME();
                    adapterReq.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME;
                    adapterReq.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_ADAPTER_NAME>();
                    adapterReq.header.adapterId = path.targetInfo.adapterId;

                    DISPLAYCONFIG_TARGET_DEVICE_NAME targetReq = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                    targetReq.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                    targetReq.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                    targetReq.header.adapterId = path.targetInfo.adapterId;
                    targetReq.header.id = path.targetInfo.id;

                    if (DisplayConfigGetDeviceInfo(ref adapterReq) != ERROR_SUCCESS)
                        continue;
                    if (DisplayConfigGetDeviceInfo(ref targetReq) != ERROR_SUCCESS)
                        continue;

                    DisplayPath displayPath = new DisplayPath
                    {
                        AdapterPath = NormalizeDevicePath(adapterReq.adapterDevicePath),
                        MonitorPath = NormalizeDevicePath(targetReq.monitorDevicePath)
                    };

                    // The source mode is the desktop area the monitor shows, which is what Windows display settings call the resolution.
                    uint modeIndex = path.sourceInfo.modeInfoIdx;

                    if (modeIndex < numModes && modes[modeIndex].infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                    {
                        displayPath.Width = modes[modeIndex].modeInfo[0];
                        displayPath.Height = modes[modeIndex].modeInfo[1];
                    }

                    if (path.targetInfo.refreshRateDenominator != 0)
                    {
                        displayPath.RefreshRate = (uint)Math.Round((double)path.targetInfo.refreshRateNumerator / path.targetInfo.refreshRateDenominator);
                    }

                    displayPaths.Add(displayPath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to query the display configuration");
            }

            return displayPaths;
        }

        public List<Motherboard> GetMotherboardList()
        {
            List<Motherboard> motherboardList = new List<Motherboard>();

            string queryString = "SELECT Manufacturer, Product, SerialNumber FROM Win32_BaseBoard";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                Motherboard motherboard = new Motherboard
                {
                    Manufacturer = GetPropertyString(mo["Manufacturer"]),
                    Product = GetPropertyString(mo["Product"]),
                    SerialNumber = GetPropertyString(mo["SerialNumber"])
                };

                motherboardList.Add(motherboard);
            }

            return motherboardList;
        }

        public List<Mouse> GetMouseList()
        {
            List<Mouse> mouseList = new List<Mouse>();

            string queryString = "SELECT Caption, Description, Manufacturer, Name, NumberOfButtons FROM Win32_PointingDevice";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                Mouse mouse = new Mouse
                {
                    Caption = GetPropertyString(mo["Caption"]),
                    Description = GetPropertyString(mo["Description"]),
                    Manufacturer = GetPropertyString(mo["Manufacturer"]),
                    Name = GetPropertyString(mo["Name"]),
                    NumberOfButtons = GetPropertyValue<byte>(mo["NumberOfButtons"])
                };

                mouseList.Add(mouse);
            }

            return mouseList;
        }

        public override List<NetworkAdapter> GetNetworkAdapterList(bool includeBytesPersec = true, bool includeNetworkAdapterConfiguration = true, int millisecondsDelayBetweenTwoMeasurements = 1000)
        {
            List<NetworkAdapter> networkAdapterList = new List<NetworkAdapter>();

            string queryString = "SELECT AdapterType, Caption, Description, DeviceID, MACAddress, Manufacturer, Name, NetConnectionID, ProductName, Speed FROM Win32_NetworkAdapter WHERE PhysicalAdapter=True AND MACAddress IS NOT NULL";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                NetworkAdapter networkAdapter = new NetworkAdapter
                {
                    AdapterType = GetPropertyString(mo["AdapterType"]),
                    Caption = GetPropertyString(mo["Caption"]),
                    Description = GetPropertyString(mo["Description"]),
                    MACAddress = GetPropertyString(mo["MACAddress"]),
                    Manufacturer = GetPropertyString(mo["Manufacturer"]),
                    Name = GetPropertyString(mo["Name"]),
                    NetConnectionID = GetPropertyString(mo["NetConnectionID"]),
                    ProductName = GetPropertyString(mo["ProductName"]),
                    Speed = GetPropertyValue<ulong>(mo["Speed"])
                };

                if (includeBytesPersec)
                {
                    // https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.performancecounter.instancename

                    string name = networkAdapter.Name.Replace('(', '[').Replace(')', ']').Replace('#', '_').Replace('\\', '_').Replace('/', '_');

                    string query = $"SELECT BytesSentPersec, BytesReceivedPersec, CurrentBandwidth FROM Win32_PerfFormattedData_Tcpip_NetworkAdapter WHERE Name = '{name}'";

                    foreach (IWmiPropertySource managementObject in _wmiQueryProvider.Query(_managementScope, query))
                    {
                        networkAdapter.BytesSentPersec = GetPropertyValue<ulong>(managementObject["BytesSentPersec"]);
                        networkAdapter.BytesReceivedPersec = GetPropertyValue<ulong>(managementObject["BytesReceivedPersec"]);

                        if (networkAdapter.Speed == 0 || networkAdapter.Speed == long.MaxValue)
                        {
                            networkAdapter.Speed = GetPropertyValue<ulong>(managementObject["CurrentBandwidth"]);
                        }
                    }
                }

                if (includeNetworkAdapterConfiguration)
                {
                    IPAddress address;

                    foreach (IWmiPropertySource configuration in _wmiQueryProvider.QueryRelated(_managementScope, mo, "Win32_NetworkAdapterConfiguration"))
                    {
                        foreach (string str in GetPropertyArray<string>(configuration["DefaultIPGateway"]))
                            if (IPAddress.TryParse(str, out address))
                                networkAdapter.DefaultIPGatewayList.Add(address);

                        if (IPAddress.TryParse(GetPropertyString(configuration["DHCPServer"]), out address))
                            networkAdapter.DHCPServer = address;

                        foreach (string str in GetPropertyArray<string>(configuration["DNSServerSearchOrder"]))
                            if (IPAddress.TryParse(str, out address))
                                networkAdapter.DNSServerSearchOrderList.Add(address);

                        foreach (string str in GetPropertyArray<string>(configuration["IPAddress"]))
                            if (IPAddress.TryParse(str, out address))
                                networkAdapter.IPAddressList.Add(address);

                        foreach (string str in GetPropertyArray<string>(configuration["IPSubnet"]))
                            if (IPAddress.TryParse(str, out address))
                                networkAdapter.IPSubnetList.Add(address);
                    }
                }

                networkAdapterList.Add(networkAdapter);
            }

            return networkAdapterList;
        }

        public List<Printer> GetPrinterList()
        {
            List<Printer> printerList = new List<Printer>();

            string queryString = "SELECT Caption, Default, Description, HorizontalResolution, Local, Name, Network, Shared, VerticalResolution FROM Win32_Printer";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                Printer printer = new Printer
                {
                    Caption = GetPropertyString(mo["Caption"]),
                    Default = GetPropertyValue<bool>(mo["Default"]),
                    Description = GetPropertyString(mo["Description"]),
                    HorizontalResolution = GetPropertyValue<uint>(mo["HorizontalResolution"]),
                    Local = GetPropertyValue<bool>(mo["Local"]),
                    Name = GetPropertyString(mo["Name"]),
                    Network = GetPropertyValue<bool>(mo["Network"]),
                    Shared = GetPropertyValue<bool>(mo["Shared"]),
                    VerticalResolution = GetPropertyValue<uint>(mo["VerticalResolution"])
                };

                printerList.Add(printer);
            }

            return printerList;
        }

        public List<SoundDevice> GetSoundDeviceList()
        {
            List<SoundDevice> soundDeviceList = new List<SoundDevice>();

            string queryString = "SELECT Caption, Description, Manufacturer, Name, ProductName FROM Win32_SoundDevice WHERE NOT Manufacturer='Microsoft'";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                SoundDevice soundDevice = new SoundDevice
                {
                    Caption = GetPropertyString(mo["Caption"]),
                    Description = GetPropertyString(mo["Description"]),
                    Manufacturer = GetPropertyString(mo["Manufacturer"]),
                    Name = GetPropertyString(mo["Name"]),
                    ProductName = GetPropertyString(mo["ProductName"])
                };

                soundDeviceList.Add(soundDevice);
            }

            return soundDeviceList;
        }

        public List<VideoController> GetVideoControllerList(bool refreshMonitorList = true)
        {
            List<VideoController> videoControllerList = new List<VideoController>();
            Dictionary<string, VideoController> gpuByPnpId = new Dictionary<string, VideoController>(StringComparer.OrdinalIgnoreCase);

            string queryString = "SELECT AdapterCompatibility, AdapterRAM, Caption, CurrentBitsPerPixel, CurrentHorizontalResolution, CurrentNumberOfColors, CurrentRefreshRate, CurrentVerticalResolution, Description, DriverDate, DriverVersion, MaxRefreshRate, MinRefreshRate, Name, PNPDeviceID, VideoModeDescription, VideoProcessor FROM Win32_VideoController";

            foreach (IWmiPropertySource mo in _wmiQueryProvider.Query(_managementScope, queryString))
            {
                VideoController videoController = new VideoController
                {
                    Manufacturer = GetPropertyString(mo["AdapterCompatibility"]),
                    AdapterRAM = GetPropertyValue<uint>(mo["AdapterRAM"]),
                    Caption = GetPropertyString(mo["Caption"]),
                    CurrentBitsPerPixel = GetPropertyValue<uint>(mo["CurrentBitsPerPixel"]),
                    CurrentHorizontalResolution = GetPropertyValue<uint>(mo["CurrentHorizontalResolution"]),
                    CurrentNumberOfColors = GetPropertyValue<ulong>(mo["CurrentNumberOfColors"]),
                    CurrentRefreshRate = GetPropertyValue<uint>(mo["CurrentRefreshRate"]),
                    CurrentVerticalResolution = GetPropertyValue<uint>(mo["CurrentVerticalResolution"]),
                    Description = GetPropertyString(mo["Description"]),
                    DriverDate = GetPropertyString(mo["DriverDate"]),
                    DriverVersion = GetPropertyString(mo["DriverVersion"]),
                    MaxRefreshRate = GetPropertyValue<uint>(mo["MaxRefreshRate"]),
                    MinRefreshRate = GetPropertyValue<uint>(mo["MinRefreshRate"]),
                    Name = GetPropertyString(mo["Name"]),
                    VideoModeDescription = GetPropertyString(mo["VideoModeDescription"]),
                    VideoProcessor = GetPropertyString(mo["VideoProcessor"])
                };

                string deviceID = string.Empty;

                try
                {
                    deviceID = GetPropertyString(mo["PNPDeviceID"]);

                    if (string.IsNullOrEmpty(deviceID))
                        continue;

                    object? driverObject = Microsoft.Win32.Registry.GetValue(@$"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\{deviceID}", "Driver", default(string));

                    if (driverObject is string driver && !string.IsNullOrEmpty(driver))
                    {
                        object? qwMemorySizeObject = Microsoft.Win32.Registry.GetValue(@$"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Class\{driver}", "HardwareInformation.qwMemorySize", default(long));

                        if (qwMemorySizeObject is long qwMemorySize && qwMemorySize != 0L)
                        {
                            videoController.AdapterRAM = (ulong)qwMemorySize;
                        }
                    }
                }
                catch (SecurityException ex)
                {
                    _logger.LogDebug(ex, "Security exception reading registry for video controller: {deviceId}", deviceID);
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogDebug(ex, "Unauthorized access reading registry for video controller: {deviceId}", deviceID);
                }

                videoControllerList.Add(videoController);

                if (!string.IsNullOrEmpty(deviceID))
                    gpuByPnpId[deviceID] = videoController;
            }

            if (!refreshMonitorList)
                return videoControllerList;

            Dictionary<string, Monitor> monitorByDeviceId = ToMonitorByDeviceId(GetMonitorsWithDeviceId());

            foreach (DisplayPath path in GetActiveDisplayPaths())
            {
                if (!monitorByDeviceId.TryGetValue(path.MonitorPath, out Monitor? monitor))
                    continue;

                path.ApplyModeTo(monitor);

                if (gpuByPnpId.TryGetValue(path.AdapterPath, out VideoController? gpu))
                    gpu.MonitorList.Add(monitor);
            }

            return videoControllerList;
        }
    }
}
