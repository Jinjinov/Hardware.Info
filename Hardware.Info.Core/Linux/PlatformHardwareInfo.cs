using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

// https://www.binarytides.com/linux-commands-hardware-info/

namespace Hardware.Info.Linux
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
            string[] lines = TryReadLinesFromFile("/etc/os-release");

            foreach (string line in lines)
            {
                if (line.StartsWith("NAME="))
                {
                    _os.Name = line.Replace("NAME=", string.Empty).Trim('"');
                }

                if (line.StartsWith("VERSION_ID="))
                {
                    _os.VersionString = line.Replace("VERSION_ID=", string.Empty).Trim('"');

                    if (Version.TryParse(_os.VersionString, out Version version))
                        _os.Version = version;
                }
            }

            return _os;
        }

        public MemoryStatus GetMemoryStatus()
        {
            string[] meminfo = TryReadLinesFromFile("/proc/meminfo");

            _memoryStatus.TotalPhysical = GetBytesFromLine(meminfo, "MemTotal:");
            _memoryStatus.AvailablePhysical = GetBytesFromLine(meminfo, "MemAvailable:");
            _memoryStatus.TotalVirtual = GetBytesFromLine(meminfo, "SwapTotal:");
            _memoryStatus.AvailableVirtual = GetBytesFromLine(meminfo, "SwapFree:");

            // On Windows the page file values are the commit limit, which is RAM plus the page file, so RAM plus swap is the closest match.
            _memoryStatus.TotalPageFile = _memoryStatus.TotalPhysical + _memoryStatus.TotalVirtual;
            _memoryStatus.AvailablePageFile = _memoryStatus.AvailablePhysical + _memoryStatus.AvailableVirtual;

            return _memoryStatus;
        }

        private ulong GetBytesFromLine(string[] meminfo, string token)
        {
            const string KbToken = "kB";

            string? memLine = meminfo.FirstOrDefault(line => line.StartsWith(token) && line.EndsWith(KbToken));

            if (memLine != null)
            {
                string mem = memLine.Replace(token, string.Empty).Replace(KbToken, string.Empty).Trim();

                if (ulong.TryParse(mem, out ulong memKb))
                    return memKb * 1024;
            }

            return 0;
        }

        public List<Battery> GetBatteryList()
        {
            List<Battery> batteryList = new List<Battery>();

            const string powerSupplyPath = "/sys/class/power_supply";

            if (!Directory.Exists(powerSupplyPath))
                return batteryList;

            // Batteries aren't always named BATn (e.g. CMB0, BATT, macsmc-battery), so every power supply is checked by its type.
            foreach (string powerSupplyDir in Directory.EnumerateDirectories(powerSupplyPath).OrderBy(dir => dir, StringComparer.Ordinal))
            {
                Dictionary<string, string> uevent = Sysfs.ParseUevent(TryReadTextFromFile(Path.Combine(powerSupplyDir, "uevent")));

                // Older kernels don't put the type in uevent.
                if (!uevent.ContainsKey("POWER_SUPPLY_TYPE"))
                    uevent["POWER_SUPPLY_TYPE"] = TryReadTextFromFile(Path.Combine(powerSupplyDir, "type"));

                if (PowerSupply.IsSystemBattery(uevent))
                    batteryList.Add(PowerSupply.ToBattery(uevent));
            }

            return batteryList;
        }

        public List<BIOS> GetBiosList()
        {
            List<BIOS> biosList = new List<BIOS>();

            string version = TryReadTextFromFile("/sys/class/dmi/id/bios_version");

            // As on Windows, the name, caption and description of a BIOS are its version.
            BIOS bios = new BIOS
            {
                Name = version,
                Caption = version,
                Description = version,
                ReleaseDate = TryReadTextFromFile("/sys/class/dmi/id/bios_date"),
                Version = version,
                Manufacturer = TryReadTextFromFile("/sys/class/dmi/id/bios_vendor")
            };

            biosList.Add(bios);

            return biosList;
        }

        public List<ComputerSystem> GetComputerSystemList()
        {
            List<ComputerSystem> computerSystemList = new List<ComputerSystem>();

            ComputerSystem computerSystem = new ComputerSystem
            {
                Caption = TryReadTextFromFile("/sys/class/dmi/id/product_name"),
                Description = TryReadTextFromFile("/sys/class/dmi/id/product_family"),
                IdentifyingNumber = TryReadTextFromFile("/sys/class/dmi/id/product_serial"),
                Name = TryReadTextFromFile("/sys/class/dmi/id/product_name"),
                SKUNumber = TryReadTextFromFile("/sys/class/dmi/id/product_sku"),
                UUID = TryReadTextFromFile("/sys/class/dmi/id/product_uuid"),
                Vendor = TryReadTextFromFile("/sys/class/dmi/id/sys_vendor"),
                Version = TryReadTextFromFile("/sys/class/dmi/id/product_version")
            };

            computerSystemList.Add(computerSystem);

            return computerSystemList;
        }

        private class Processor
        {
            public string ProcessorId = string.Empty;
            public string VendorId = string.Empty;
            public string ModelName = string.Empty;
            public uint CpuMhz;
            public uint CacheSize;
            public uint PhysicalId;
            public uint Siblings;
            public uint CoreId;
            public uint CpuCores;

            public string CpuFamily = string.Empty;
            public string Model = string.Empty;
            public string Stepping = string.Empty;
            public bool LongMode;

            public uint PackageId;

            /// <summary>Identifies the physical core: the CPUs that share it, from topology/core_cpus_list.</summary>
            public string CoreKey = string.Empty;

            public uint MaxFrequencyKhz;
            public uint CurrentFrequencyKhz;

            public uint L1DataCacheSize;
            public uint L1InstructionCacheSize;
            public uint L2CacheSize;
            public uint L3CacheSize;

            public ulong PercentProcessorTime;
        }

        public List<CPU> GetCpuList(bool includePercentProcessorTime = true, int millisecondsDelayBetweenTwoMeasurements = 500, bool includePerformanceCounter = true)
        {
            string[] lines = TryReadLinesFromFile("/proc/cpuinfo");

            Regex processorRegex = new Regex(@"^processor\s+:\s+(\d+)"); // processor ID (from 0 to 7 in a PC with two quad core CPUs)
            Regex vendorIdRegex = new Regex(@"^vendor_id\s+:\s+(.+)");
            Regex modelNameRegex = new Regex(@"^model name\s+:\s+(.+)");
            Regex cpuSpeedRegex = new Regex(@"^cpu MHz\s+:\s+(.+)");
            Regex cacheSizeRegex = new Regex(@"^cache size\s+:\s+(.+)\s+KB"); // L2 cache size in KB
            Regex physicalIdRegex = new Regex(@"^physical id\s+:\s+(\d+)"); // physical CPU ID (a PC with two quad core CPUs, 4 cores will have one value, and the other 4 will have another value)
            Regex logicalCoresRegex = new Regex(@"^siblings\s+:\s+(.+)"); // number of logical cores (no hyperthreading = same as physical, with hyperthreading = 2 * physical)
            Regex coreIdRegex = new Regex(@"^core id\s+:\s+(.+)"); // core ID (from 0 to 3 in a PC with two quad core CPUs - for the first CPU, and then the same for second CPU)
            Regex physicalCoresRegex = new Regex(@"^cpu cores\s+:\s+(.+)"); // number of cores (in a quad core CPU = 4)
            Regex cpuFamilyRegex = new Regex(@"^cpu family\s+:\s+(\d+)"); // x86 only, like model and stepping
            Regex modelRegex = new Regex(@"^model\s+:\s+(\d+)");
            Regex steppingRegex = new Regex(@"^stepping\s+:\s+(\d+)");
            Regex flagsRegex = new Regex(@"^flags\s+:\s+(.*)");

            List<Processor> processorList = new List<Processor>();

            Processor processor = null!;

            foreach (string line in lines)
            {
                Match match = processorRegex.Match(line);
                if (match.Success && match.Groups.Count > 1)
                {
                    processor = new Processor();

                    if (uint.TryParse(match.Groups[1].Value, out uint processorId))
                    {
                        processor.ProcessorId = $"cpu{processorId}";

                        GetCpuCacheSize(processor);

                        processorList.Add(processor);
                    }
                    continue;
                }

                if (processor == null)
                {
                    continue;
                }

                match = vendorIdRegex.Match(line);
                if (match.Success && match.Groups.Count > 1)
                {
                    processor.VendorId = match.Groups[1].Value.Trim();
                    continue;
                }

                match = modelNameRegex.Match(line);
                if (match.Success && match.Groups.Count > 1)
                {
                    processor.ModelName = match.Groups[1].Value.Trim();
                    continue;
                }

                match = cpuSpeedRegex.Match(line);
                if (match.Success && match.Groups.Count > 1)
                {
                    if (double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double currentClockSpeed))
                        processor.CpuMhz = (uint)currentClockSpeed;
                    continue;
                }

                match = cacheSizeRegex.Match(line);
                if (match.Success && match.Groups.Count > 1)
                {
                    if (uint.TryParse(match.Groups[1].Value, out uint cacheSize))
                        processor.CacheSize = 1024 * cacheSize;
                    continue;
                }

                match = physicalIdRegex.Match(line);
                if (match.Success && match.Groups.Count > 1)
                {
                    if (uint.TryParse(match.Groups[1].Value, out uint physicalId))
                        processor.PhysicalId = physicalId;
                    continue;
                }

                match = logicalCoresRegex.Match(line);
                if (match.Success && match.Groups.Count > 1)
                {
                    if (uint.TryParse(match.Groups[1].Value, out uint numberOfLogicalProcessors))
                        processor.Siblings = numberOfLogicalProcessors;
                    continue;
                }

                match = coreIdRegex.Match(line);
                if (match.Success && match.Groups.Count > 1)
                {
                    if (uint.TryParse(match.Groups[1].Value, out uint coreId))
                        processor.CoreId = coreId;
                    continue;
                }

                match = physicalCoresRegex.Match(line);
                if (match.Success && match.Groups.Count > 1)
                {
                    if (uint.TryParse(match.Groups[1].Value, out uint numberOfCores))
                        processor.CpuCores = numberOfCores;
                    continue;
                }

                match = cpuFamilyRegex.Match(line);
                if (match.Success)
                {
                    processor.CpuFamily = match.Groups[1].Value;
                    continue;
                }

                match = modelRegex.Match(line);
                if (match.Success)
                {
                    processor.Model = match.Groups[1].Value;
                    continue;
                }

                match = steppingRegex.Match(line);
                if (match.Success)
                {
                    processor.Stepping = match.Groups[1].Value;
                    continue;
                }

                match = flagsRegex.Match(line);
                if (match.Success)
                {
                    processor.LongMode = match.Groups[1].Value.Split(' ').Contains("lm");
                    continue;
                }
            }

            foreach (Processor proc in processorList)
            {
                GetCpuTopologyAndFrequency(proc);
            }

            // ARM has no model name in /proc/cpuinfo; lscpu (util-linux) knows the core names.
            string lscpuModelName = string.Empty;
            string lscpuVendor = string.Empty;

            if (processorList.Any(proc => string.IsNullOrEmpty(proc.ModelName) || string.IsNullOrEmpty(proc.VendorId)))
            {
                GetLscpuNameAndVendor(out lscpuModelName, out lscpuVendor);
            }

            ulong percentProcessorTime = 0;

            if (includePercentProcessorTime)
            {
                percentProcessorTime = GetCpuUsage(processorList, millisecondsDelayBetweenTwoMeasurements);
            }

            List<CPU> cpuList = new List<CPU>();

            foreach (var group in processorList.GroupBy(processor => processor.PackageId))
            {
                Processor first = group.First();

                // Every physical core has one core_cpus_list; cpuinfo's "cpu cores" is missing on ARM.
                uint numberOfCores = group.All(proc => proc.CoreKey.Length > 0)
                    ? (uint)group.Select(proc => proc.CoreKey).Distinct().Count()
                    : first.CpuCores;

                // cpufreq is in kHz; without it (some VMs) the current clock comes from cpuinfo's "cpu MHz", which ARM doesn't have.
                uint maxClockSpeed = group.Max(proc => proc.MaxFrequencyKhz) / 1000;

                List<uint> currentFrequencies = group.Where(proc => proc.CurrentFrequencyKhz > 0).Select(proc => proc.CurrentFrequencyKhz).ToList();

                uint currentClockSpeed = currentFrequencies.Count > 0
                    ? (uint)(currentFrequencies.Average(frequency => (double)frequency) / 1000)
                    : first.CpuMhz;

                string caption = string.Empty;

                // The same string Windows builds from the same CPUID values, e.g. "Intel64 Family 6 Model 158 Stepping 10".
                if (first.CpuFamily.Length > 0 && first.Model.Length > 0 && first.Stepping.Length > 0)
                {
                    string architecture = !first.LongMode ? "x86" : first.VendorId == "GenuineIntel" ? "Intel64" : "AMD64";

                    caption = $"{architecture} Family {first.CpuFamily} Model {first.Model} Stepping {first.Stepping}";
                }

                CPU cpu = new CPU
                {
                    Caption = caption,
                    Description = caption,
                    PercentProcessorTime = percentProcessorTime,
                    ProcessorId = group.Key.ToString(),
                    Manufacturer = string.IsNullOrEmpty(first.VendorId) ? lscpuVendor : first.VendorId,
                    Name = string.IsNullOrEmpty(first.ModelName) ? lscpuModelName : first.ModelName,
                    CurrentClockSpeed = currentClockSpeed,
                    MaxClockSpeed = maxClockSpeed,
                    NumberOfLogicalProcessors = (uint)group.Count(),
                    NumberOfCores = numberOfCores,
                    L1DataCacheSize = first.L1DataCacheSize,
                    L1InstructionCacheSize = first.L1InstructionCacheSize,
                    L2CacheSize = first.L2CacheSize,
                    L3CacheSize = first.L3CacheSize
                };

                if (cpu.L2CacheSize == 0)
                    cpu.L2CacheSize = first.CacheSize;

                foreach (Processor proc in group)
                {
                    CpuCore core = new CpuCore
                    {
                        Name = proc.ProcessorId,
                        PercentProcessorTime = proc.PercentProcessorTime
                    };

                    cpu.CpuCoreList.Add(core);
                }

                cpuList.Add(cpu);
            }

            return cpuList;
        }

        private void GetCpuTopologyAndFrequency(Processor processor)
        {
            string cpuPath = $"/sys/devices/system/cpu/{processor.ProcessorId}";

            // physical_package_id is -1 on some older ARM kernels
            string packageId = TryReadTextFromFile($"{cpuPath}/topology/physical_package_id");

            if (int.TryParse(packageId, out int package))
                processor.PackageId = package > 0 ? (uint)package : 0;
            else
                processor.PackageId = processor.PhysicalId;

            // core_id repeats across clusters on ARM, so a core is identified by the list of CPUs that share it.
            processor.CoreKey = TryReadTextFromFile($"{cpuPath}/topology/core_cpus_list");

            if (processor.CoreKey.Length == 0)
                processor.CoreKey = TryReadTextFromFile($"{cpuPath}/topology/thread_siblings_list");

            processor.MaxFrequencyKhz = TryReadIntegerFromFile($"{cpuPath}/cpufreq/cpuinfo_max_freq");
            processor.CurrentFrequencyKhz = TryReadIntegerFromFile($"{cpuPath}/cpufreq/scaling_cur_freq");
        }

        private void GetLscpuNameAndVendor(out string modelName, out string vendor)
        {
            List<string> modelNames = new List<string>();
            vendor = string.Empty;

            foreach (string line in ReadProcessOutput("lscpu", string.Empty).Split('\n'))
            {
                int colon = line.IndexOf(':');

                if (colon < 0)
                    continue;

                string key = line.Substring(0, colon).Trim();
                string value = line.Substring(colon + 1).Trim();

                // big.LITTLE ARM chips have one "Model name" for each cluster, e.g. Cortex-A55 and Cortex-A76.
                if (key == "Model name" && value.Length > 0 && value != "-" && !modelNames.Contains(value))
                    modelNames.Add(value);
                else if (key == "Vendor ID" && vendor.Length == 0)
                    vendor = value;
            }

            modelName = string.Join(", ", modelNames);
        }

        private void GetCpuCacheSize(Processor processor)
        {
            for (int i = 0; i <= 3; i++)
            {
                string level = TryReadTextFromFile($"/sys/devices/system/cpu/{processor.ProcessorId}/cache/index{i}/level");
                string type = TryReadTextFromFile($"/sys/devices/system/cpu/{processor.ProcessorId}/cache/index{i}/type");
                string size = TryReadTextFromFile($"/sys/devices/system/cpu/{processor.ProcessorId}/cache/index{i}/size");

                if (uint.TryParse(size.TrimEnd('K'), out uint cacheSize))
                {
                    cacheSize *= 1024;

                    if (level == "1")
                    {
                        if (type == "Data")
                            processor.L1DataCacheSize = cacheSize;

                        if (type == "Instruction")
                            processor.L1InstructionCacheSize = cacheSize;
                    }

                    if (level == "2")
                        processor.L2CacheSize = cacheSize;

                    if (level == "3")
                        processor.L3CacheSize = cacheSize;
                }
            }
        }

        private ulong GetCpuUsage(List<Processor> processorList, int millisecondsDelayBetweenTwoMeasurements)
        {
            // Column   Name    Description
            // 1        user    Time spent with normal processing in user mode.
            // 2        nice    Time spent with niced processes in user mode.
            // 3        system  Time spent running in kernel mode.
            // 4        idle    Time spent in vacations twiddling thumbs.
            // 5        iowait  Time spent waiting for I / O to completed.This is considered idle time too.
            // 6        irq     Time spent serving hardware interrupts.See the description of the intr line for more details.
            // 7        softirq Time spent serving software interrupts.
            // 8        steal   Time stolen by other operating systems running in a virtual environment.
            // 9        guest   Time spent for running a virtual CPU or guest OS under the control of the kernel.

            string[] cpuUsageLineLast = TryReadLinesFromFile("/proc/stat");
            Task.Delay(millisecondsDelayBetweenTwoMeasurements).Wait();
            string[] cpuUsageLineNow = TryReadLinesFromFile("/proc/stat");

            ulong percentProcessorTime = 0;

            if (cpuUsageLineLast.Length > 0 && cpuUsageLineNow.Length > 0)
            {
                percentProcessorTime = GetCpuPercentage(cpuUsageLineLast[0], cpuUsageLineNow[0]);

                foreach (Processor processor in processorList)
                {
                    string? cpuStatLast = cpuUsageLineLast.FirstOrDefault(s => s.StartsWith(processor.ProcessorId));
                    string? cpuStatNow = cpuUsageLineNow.FirstOrDefault(s => s.StartsWith(processor.ProcessorId));

                    if (!string.IsNullOrEmpty(cpuStatLast) && !string.IsNullOrEmpty(cpuStatNow))
                    {
                        processor.PercentProcessorTime = GetCpuPercentage(cpuStatLast, cpuStatNow);
                    }
                }
            }

            return percentProcessorTime;
        }

        private static UInt64 GetCpuPercentage(string cpuStatLast, string cpuStatNow)
        {
            char[] charSeparators = new char[] { ' ' };

            // Get all columns but skip the first (which is the "cpu" string) 
            List<string> cpuSumLineNow = cpuStatNow.Split(charSeparators, StringSplitOptions.RemoveEmptyEntries).ToList();
            cpuSumLineNow.RemoveAt(0);

            // Get all columns but skip the first (which is the "cpu" string) 
            List<string> cpuSumLineLast = cpuStatLast.Split(charSeparators, StringSplitOptions.RemoveEmptyEntries).ToList();
            cpuSumLineLast.RemoveAt(0);

            ulong cpuSumNow = 0;

            foreach (string cpuLineNow in cpuSumLineNow)
            {
                if (ulong.TryParse(cpuLineNow, out ulong cpuNow))
                    cpuSumNow += cpuNow;
            }

            ulong cpuSumLast = 0;

            foreach (string cpuLineLast in cpuSumLineLast)
            {
                if (ulong.TryParse(cpuLineLast, out ulong cpuLast))
                    cpuSumLast += cpuLast;
            }

            // Get the delta between two reads 
            ulong cpuDelta = cpuSumNow - cpuSumLast;

            if (cpuDelta == 0)
            {
                return 0; // avoid System.DivideByZeroException: Attempted to divide by zero.
            }

            // Get the idle time Delta 
            ulong cpuIdle = 0;

            if (cpuSumLineNow.Count > 3 && cpuSumLineLast.Count > 3)
            {
                if (ulong.TryParse(cpuSumLineNow[3], out ulong cpuIdleNow) && ulong.TryParse(cpuSumLineLast[3], out ulong cpuIdleLast))
                {
                    cpuIdle = cpuIdleNow - cpuIdleLast;
                }
            }

            // Calc percentage 
            ulong cpuUsed = cpuDelta - cpuIdle;

            return 100 * cpuUsed / cpuDelta;
        }

        public override List<Drive> GetDriveList()
        {
            List<Drive> driveList = new List<Drive>();

            // Partitions by block device name (sda1, nvme0n1p2); a file system on a whole disk gets a partition named after the disk.
            Dictionary<string, Partition> partitionByName = new Dictionary<string, Partition>(StringComparer.Ordinal);
            Dictionary<string, Drive> driveByName = new Dictionary<string, Drive>(StringComparer.Ordinal);

            const string blockPath = "/sys/block";

            if (Directory.Exists(blockPath))
            {
                foreach (string diskDir in Directory.EnumerateDirectories(blockPath).OrderBy(dir => dir, StringComparer.Ordinal))
                {
                    string diskName = Path.GetFileName(diskDir);
                    string deviceDir = Path.Combine(diskDir, "device");

                    // Physical disks have a device link; loop, ram, zram, dm and md devices don't.
                    if (!Directory.Exists(deviceDir))
                        continue;

                    // CD and DVD drives (SCSI type 5) aren't disk drives, as on Windows.
                    if (TryReadTextFromFile(Path.Combine(deviceDir, "type")) == "5")
                        continue;

                    driveList.Add(GetDrive(diskDir, diskName, (uint)driveList.Count, partitionByName));
                    driveByName[diskName] = driveList[driveList.Count - 1];
                }
            }

            // lshw has values /sys/block doesn't, such as the vendor of SATA disks, but only for root. For other users it would only cost time.
            List<Drive> lshwDriveList = new List<Drive>();
            Dictionary<Drive, List<string>> lshwLogicalNames = new Dictionary<Drive, List<string>>();

            if (driveList.Count == 0 || IsRoot())
                lshwDriveList = GetLshwDriveList(out lshwLogicalNames);

            foreach (Drive drive in driveList)
            {
                Drive? lshwDrive = lshwDriveList.FirstOrDefault(d => lshwLogicalNames[d].Contains(drive.Name));

                if (lshwDrive == null)
                    continue;

                if (string.IsNullOrEmpty(drive.Manufacturer))
                    drive.Manufacturer = lshwDrive.Manufacturer;

                if (string.IsNullOrEmpty(drive.SerialNumber))
                    drive.SerialNumber = lshwDrive.SerialNumber;

                if (string.IsNullOrEmpty(drive.FirmwareRevision))
                    drive.FirmwareRevision = lshwDrive.FirmwareRevision;

                if (string.IsNullOrEmpty(drive.Model))
                    drive.Model = drive.Caption = lshwDrive.Model;
            }

            if (driveList.Count == 0)
                driveList.AddRange(lshwDriveList);

            // Volumes are matched to partitions by the major:minor in mountinfo, or by the mount source for btrfs and FUSE,
            // whose major:minor is an anonymous 0:n. LVM, LUKS and RAID volumes are followed through slaves/ down to the partitions.
            Dictionary<string, MountEntry> mountByPoint = new Dictionary<string, MountEntry>(StringComparer.Ordinal);

            foreach (MountEntry mount in MountInfo.Parse(TryReadTextFromFile("/proc/self/mountinfo")))
            {
                mountByPoint[mount.MountPoint] = mount;
            }

            Dictionary<string, string> blockNameByDevice = new Dictionary<string, string>(StringComparer.Ordinal);

            const string classBlockPath = "/sys/class/block";

            if (Directory.Exists(classBlockPath))
            {
                foreach (string blockDir in Directory.EnumerateDirectories(classBlockPath))
                {
                    string device = TryReadTextFromFile(Path.Combine(blockDir, "dev"));

                    if (device.Length > 0)
                        blockNameByDevice[device] = Path.GetFileName(blockDir);
                }
            }

            // udev links each file system's label and UUID to its block device. Without udev (containers) the volumes keep the values from DriveInfo.
            Dictionary<string, string> labelByBlockName = GetDiskLinks("/dev/disk/by-label");
            Dictionary<string, string> uuidByBlockName = GetDiskLinks("/dev/disk/by-uuid");

            // Volumes without a block device (network mounts, tmpfs and other pseudo file systems) go into a catch-all drive.
            Partition otherPartition = new Partition();

            foreach ((Volume volume, DriveInfo driveInfo) in GetVolumeList())
            {
                List<Partition> partitions = new List<Partition>();

                if (mountByPoint.TryGetValue(driveInfo.Name, out MountEntry? mount))
                {
                    // .NET 8 calls ext4 "ext3" and doesn't know ntfs3; .NET 10 reports the wrong type for a mount point with a space.
                    volume.FileSystem = mount.FileSystem;

                    string blockName = string.Empty;

                    if (!mount.Device.StartsWith("0:", StringComparison.Ordinal))
                        blockNameByDevice.TryGetValue(mount.Device, out blockName);

                    if (string.IsNullOrEmpty(blockName) && mount.Source.StartsWith("/dev/", StringComparison.Ordinal))
                    {
                        // e.g. /dev/mapper/vg-root, a link to ../dm-0
                        string realSource = Sysfs.RealPath(mount.Source);

                        if (realSource.Length > 0 && Directory.Exists(Path.Combine(classBlockPath, Path.GetFileName(realSource))))
                            blockName = Path.GetFileName(realSource);
                    }

                    if (!string.IsNullOrEmpty(blockName))
                    {
                        List<string> blockNames = new List<string> { blockName! };

                        // mountinfo names only one device of a btrfs file system that spans several, and udev's links may point to another one.
                        if (mount.FileSystem == "btrfs")
                            blockNames.AddRange(GetBtrfsDevices(blockName!));

                        HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);

                        foreach (string name in blockNames)
                        {
                            FindPartitions(name, partitions, visited);

                            if (labelByBlockName.TryGetValue(name, out string? label))
                                volume.VolumeName = label;

                            if (uuidByBlockName.TryGetValue(name, out string? uuid))
                                volume.VolumeSerialNumber = uuid;
                        }
                    }
                }

                if (partitions.Count == 0)
                {
                    otherPartition.VolumeList.Add(volume);
                }
                else
                {
                    foreach (Partition partition in partitions)
                    {
                        partition.VolumeList.Add(volume);
                    }
                }
            }

            if (otherPartition.VolumeList.Count > 0)
            {
                Drive otherDrive = new Drive();
                otherDrive.PartitionList.Add(otherPartition);
                driveList.Add(otherDrive);
            }

            return driveList;

            void FindPartitions(string blockName, List<Partition> partitions, HashSet<string> visited)
            {
                if (!visited.Add(blockName))
                    return;

                if (partitionByName.TryGetValue(blockName, out Partition? partition))
                {
                    if (!partitions.Contains(partition))
                        partitions.Add(partition);

                    return;
                }

                if (driveByName.TryGetValue(blockName, out Drive? drive))
                {
                    // A file system on the whole disk, without a partition table
                    partition = new Partition
                    {
                        Name = drive.Name,
                        Caption = drive.Name,
                        DiskIndex = drive.Index,
                        Index = 0,
                        Size = drive.Size
                    };

                    drive.PartitionList.Add(partition);
                    partitionByName[blockName] = partition;
                    partitions.Add(partition);

                    return;
                }

                string slavesDir = Path.Combine(classBlockPath, blockName, "slaves");

                if (!Directory.Exists(slavesDir))
                    return;

                foreach (string slave in Directory.EnumerateFileSystemEntries(slavesDir))
                {
                    FindPartitions(Path.GetFileName(slave), partitions, visited);
                }
            }
        }

        /// <summary>
        /// Returns the block device names of the mounted btrfs file system that <paramref name="blockName"/> belongs to, from <c>/sys/fs/btrfs/&lt;uuid&gt;/devices</c>.
        /// </summary>
        private static List<string> GetBtrfsDevices(string blockName)
        {
            const string btrfsPath = "/sys/fs/btrfs";

            if (Directory.Exists(btrfsPath))
            {
                foreach (string fileSystemDir in Directory.EnumerateDirectories(btrfsPath))
                {
                    string devicesDir = Path.Combine(fileSystemDir, "devices");

                    if (Directory.Exists(Path.Combine(devicesDir, blockName)))
                        return Directory.EnumerateFileSystemEntries(devicesDir).Select(device => Path.GetFileName(device)).ToList();
                }
            }

            return new List<string>();
        }

        /// <summary>
        /// Reads a <c>/dev/disk/by-*</c> folder of udev links, e.g. <c>by-label/My\x20Disk -&gt; ../../sdb1</c>, into a map from block device name to link name.
        /// </summary>
        private static Dictionary<string, string> GetDiskLinks(string directory)
        {
            Dictionary<string, string> linkByBlockName = new Dictionary<string, string>(StringComparer.Ordinal);

            if (!Directory.Exists(directory))
                return linkByBlockName;

            foreach (string link in Directory.EnumerateFileSystemEntries(directory))
            {
                string target = Sysfs.RealPath(link);

                if (target.Length > 0)
                    linkByBlockName[Path.GetFileName(target)] = UnescapeUdev(Path.GetFileName(link));
            }

            return linkByBlockName;

            // udev writes bytes that aren't allowed in a file name as \xHH; the rest stays UTF-8.
            static string UnescapeUdev(string name)
            {
                if (name.IndexOf("\\x", StringComparison.Ordinal) < 0)
                    return name;

                List<byte> bytes = new List<byte>();
                byte[] utf8 = Encoding.UTF8.GetBytes(name);

                for (int i = 0; i < utf8.Length; i++)
                {
                    if (utf8[i] == '\\' && i + 3 < utf8.Length && utf8[i + 1] == 'x' &&
                        byte.TryParse(Encoding.ASCII.GetString(utf8, i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value))
                    {
                        bytes.Add(value);
                        i += 3;
                    }
                    else
                    {
                        bytes.Add(utf8[i]);
                    }
                }

                return Encoding.UTF8.GetString(bytes.ToArray());
            }
        }

        private Drive GetDrive(string diskDir, string diskName, uint index, Dictionary<string, Partition> partitionByName)
        {
            string deviceDir = Path.Combine(diskDir, "device");

            // NVMe: device is the controller (nvme0) with model, serial and firmware_rev. SCSI and SATA: model, vendor and rev. MMC and SD: name, serial and fwrev.
            string model = FirstNonEmpty(Path.Combine(deviceDir, "model"), Path.Combine(deviceDir, "name"));

            // libata reports "ATA" as the vendor of every SATA disk, and virtio a numeric ID such as 0x1af4.
            string vendor = TryReadTextFromFile(Path.Combine(deviceDir, "vendor"));

            if (vendor == "ATA" || vendor.StartsWith("0x", StringComparison.Ordinal))
                vendor = string.Empty;

            string devicePath = Sysfs.RealPath(deviceDir);
            bool usb = devicePath.Contains("/usb");
            bool removable = TryReadTextFromFile(Path.Combine(diskDir, "removable")) == "1";

            string description;

            if (usb)
                description = "USB Disk";
            else if (diskName.StartsWith("nvme", StringComparison.Ordinal))
                description = "NVMe Disk";
            else if (devicePath.Contains("/ata"))
                description = "ATA Disk";
            else if (devicePath.Contains("/virtio"))
                description = "Virtio Disk";
            else if (diskName.StartsWith("mmcblk", StringComparison.Ordinal))
                description = TryReadTextFromFile(Path.Combine(deviceDir, "type")) == "SD" ? "SD Card" : "MMC Disk";
            else
                description = "SCSI Disk";

            Drive drive = new Drive
            {
                Index = index,
                Name = "/dev/" + diskName,
                Model = model,
                Caption = model,
                Description = description,
                Manufacturer = vendor,
                FirmwareRevision = FirstNonEmpty(Path.Combine(deviceDir, "firmware_rev"), Path.Combine(deviceDir, "rev"), Path.Combine(deviceDir, "fwrev")),
                SerialNumber = FirstNonEmpty(Path.Combine(deviceDir, "serial"), Path.Combine(diskDir, "serial")),
                // The size files always count 512-byte sectors, whatever the disk's sector size.
                Size = ReadUInt64FromFile(Path.Combine(diskDir, "size")) * 512,
                MediaType = removable ? "Removable Media" : usb ? "External hard disk media" : "Fixed hard disk media"
            };

            List<(uint Number, Partition Partition)> partitions = new List<(uint, Partition)>();

            foreach (string partitionDir in Directory.EnumerateDirectories(diskDir))
            {
                if (!uint.TryParse(TryReadTextFromFile(Path.Combine(partitionDir, "partition")), out uint number))
                    continue;

                string partitionName = Path.GetFileName(partitionDir);

                Partition partition = new Partition
                {
                    Name = "/dev/" + partitionName,
                    Caption = "/dev/" + partitionName,
                    DiskIndex = index,
                    Index = number > 0 ? number - 1 : 0,
                    Size = ReadUInt64FromFile(Path.Combine(partitionDir, "size")) * 512,
                    StartingOffset = ReadUInt64FromFile(Path.Combine(partitionDir, "start")) * 512
                };

                partitionByName[partitionName] = partition;
                partitions.Add((number, partition));
            }

            foreach ((uint _, Partition partition) in partitions.OrderBy(p => p.Number))
            {
                drive.PartitionList.Add(partition);
            }

            drive.Partitions = (uint)partitions.Count;

            // SATA and PATA disks: the full model and firmware revision from the cached IDENTIFY data,
            // found from the SCSI address in the device path, e.g. .../ata1/host0/target0:0:0/0:0:0:0 is ata_device dev1.0.
            Match ataMatch = Regex.Match(devicePath, @"/ata(\d+)/host\d+/target\d+:\d+:(\d+)/");

            if (ataMatch.Success)
            {
                ushort[] identify = AtaIdentify.ParseWords(TryReadTextFromFile($"/sys/class/ata_device/dev{ataMatch.Groups[1].Value}.{ataMatch.Groups[2].Value}/id"));

                string ataModel = AtaIdentify.GetModel(identify);
                string ataFirmwareRevision = AtaIdentify.GetFirmwareRevision(identify);
                string ataSerialNumber = AtaIdentify.GetSerialNumber(identify);

                if (ataModel.Length > 0)
                    drive.Model = drive.Caption = ataModel;

                if (ataFirmwareRevision.Length > 0)
                    drive.FirmwareRevision = ataFirmwareRevision;

                if (ataSerialNumber.Length > 0)
                    drive.SerialNumber = ataSerialNumber;
            }

            // SCSI and SAS disks, and USB bridges that pass it on: the Unit Serial Number VPD page.
            if (drive.SerialNumber.Length == 0)
                drive.SerialNumber = AtaIdentify.GetVpdSerialNumber(TryReadBytesFromFile(Path.Combine(deviceDir, "vpd_pg80")));

            // USB sticks and disks: the serial number of the USB device.
            if (drive.SerialNumber.Length == 0 && usb)
            {
                string usbDevice = Sysfs.FindUsbDevice(devicePath);

                if (usbDevice.Length > 0)
                    drive.SerialNumber = TryReadTextFromFile(Path.Combine(usbDevice, "serial"));
            }

            return drive;

            string FirstNonEmpty(params string[] paths)
            {
                foreach (string path in paths)
                {
                    string text = TryReadTextFromFile(path);

                    if (text.Length > 0)
                        return text;
                }

                return string.Empty;
            }
        }

        private ulong ReadUInt64FromFile(string path)
        {
            return ulong.TryParse(TryReadTextFromFile(path), out ulong value) ? value : 0;
        }

        /// <summary>
        /// Whether the effective user is root: the second ID in <c>Uid: real effective saved filesystem</c> of <c>/proc/self/status</c>.
        /// </summary>
        private bool IsRoot()
        {
            string uid = TryReadLinesFromFile("/proc/self/status").FirstOrDefault(line => line.StartsWith("Uid:", StringComparison.Ordinal)) ?? string.Empty;
            string[] ids = uid.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

            return ids.Length > 2 && ids[2] == "0";
        }

        private List<Drive> GetLshwDriveList(out Dictionary<Drive, List<string>> logicalNames)
        {
            List<Drive> driveList = new List<Drive>();
            logicalNames = new Dictionary<Drive, List<string>>();

            string processOutput = ReadProcessOutput("lshw", "-class disk");

            string[] lines = processOutput.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);

            Drive? disk = null;

            foreach (string line in lines)
            {
                string trimmed = line.Trim();

                if (trimmed.StartsWith("*-cdrom") || trimmed.StartsWith("*-disk"))
                {
                    disk = new Drive();
                    driveList.Add(disk);
                    logicalNames[disk] = new List<string>();

                    continue;
                }

                if (disk != null)
                {
                    if (trimmed.StartsWith("product:"))
                    {
                        disk.Model = disk.Caption = trimmed.Replace("product:", string.Empty).Trim();
                    }
                    else if (trimmed.StartsWith("vendor:"))
                    {
                        disk.Manufacturer = trimmed.Replace("vendor:", string.Empty).Trim();
                    }
                    else if (trimmed.StartsWith("description:"))
                    {
                        disk.Description = trimmed.Replace("description:", string.Empty).Trim();
                    }
                    else if (trimmed.StartsWith("version:"))
                    {
                        disk.FirmwareRevision = trimmed.Replace("version:", string.Empty).Trim();
                    }
                    else if (trimmed.StartsWith("logical name:"))
                    {
                        disk.Name = trimmed.Replace("logical name:", string.Empty).Trim();
                        logicalNames[disk].Add(disk.Name);
                    }
                    else if (trimmed.StartsWith("serial:"))
                    {
                        disk.SerialNumber = trimmed.Replace("serial:", string.Empty).Trim();
                    }
                    else if (trimmed.StartsWith("size:"))
                    {
                        string size = trimmed.Replace("size:", string.Empty).Trim();
                        disk.Size = ExtractSizeInBytes(size);
                    }
                }
            }

            return driveList;

            static ulong ExtractSizeInBytes(string input)
            {
                Regex regex = new Regex(@"(\d+)\s*(KB|MB|GB|TB)");
                Match match = regex.Match(input);

                if (match.Success)
                {
                    if (ulong.TryParse(match.Groups[1].Value, out ulong size))
                    {
                        return match.Groups[2].Value switch
                        {
                            "KB" => size * 1024UL,
                            "MB" => size * 1024UL * 1024UL,
                            "GB" => size * 1024UL * 1024UL * 1024UL,
                            "TB" => size * 1024UL * 1024UL * 1024UL * 1024UL,
                            _ => size,
                        };
                    }
                }

                return 0;
            }
        }

        public List<Keyboard> GetKeyboardList()
        {
            List<Keyboard> keyboardList = new List<Keyboard>();

            // Devices are found by what they can do, not by their names: names like "Logitech USB Receiver" don't say "keyboard".
            foreach (InputDevice device in GetInputDevices())
            {
                if (!InputDevices.IsKeyboard(device))
                    continue;

                keyboardList.Add(new Keyboard
                {
                    Caption = device.Name,
                    Description = device.Name,
                    Name = device.Name,
                    NumberOfFunctionKeys = InputDevices.CountFunctionKeys(device)
                });
            }

            return keyboardList;
        }

        private List<InputDevice> GetInputDevices()
        {
            // The key bitmap is printed in words of the kernel's long.
            Architecture architecture = RuntimeInformation.OSArchitecture;
            int wordBits = architecture == Architecture.X86 || architecture == Architecture.Arm ? 32 : 64;

            return InputDevices.Parse(TryReadTextFromFile("/proc/bus/input/devices"), wordBits);
        }

        public List<Memory> GetMemoryList()
        {
            // systemd 248+ keeps the decoded DMI memory devices in the udev database, which every user can read.
            List<Memory> memoryList = UdevMemory.Parse(ReadProcessOutput("udevadm", "info -q property -p /devices/virtual/dmi/id"));

            if (memoryList.Count > 0)
                return memoryList;

            // Older or systemd-free systems and containers: lshw, which without root returns only the total.
            string processOutput = ReadProcessOutput("lshw", "-short -C memory");

            string[] lines = processOutput.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);

            string[] formFactorNames = Enum.GetNames(typeof(FormFactor));

            foreach (string line in lines)
            {
                string[] split = line.Split(new[] { "memory" }, StringSplitOptions.RemoveEmptyEntries);

                if (split.Length > 1)
                {
                    string relevant = split[1].Trim();

                    if (relevant.Contains("DDR") || relevant.Contains("DIMM") || relevant.Contains("System"))
                    {
                        Memory ram = new Memory();

                        string[] parts = relevant.Split(' ');

                        foreach (string part in parts)
                        {
                            Regex sizeRegex = new Regex("^([0-9]+)(K|M|G|T)iB");

                            if (formFactorNames.Any(name => name == part))
                            {
                                if (Enum.TryParse(part, out FormFactor formFactor))
                                    ram.FormFactor = formFactor;
                            }
                            else if (new Regex("^[0-9]+$").IsMatch(part))
                            {
                                if (uint.TryParse(part, out uint speed))
                                    ram.Speed = speed;
                            }
                            else if (sizeRegex.IsMatch(part))
                            {
                                Match match = sizeRegex.Match(part);

                                if (match.Groups.Count > 2)
                                {
                                    if (ulong.TryParse(match.Groups[1].Value, out ulong number))
                                    {
                                        string exponent = match.Groups[2].Value;

                                        ram.Capacity = exponent switch
                                        {
                                            "T" => number * 1024uL * 1024uL * 1024uL * 1024uL,
                                            "G" => number * 1024uL * 1024uL * 1024uL,
                                            "M" => number * 1024uL * 1024uL,
                                            "K" => number * 1024uL,
                                            _ => number,
                                        };
                                    }
                                }
                            }
                        }

                        memoryList.Add(ram);
                    }
                }
            }

            return memoryList;
        }

        public List<Monitor> GetMonitorList()
        {
            return ReadMonitors().Select(m => m.Monitor).ToList();
        }

        /// <summary>
        /// Reads the monitors, each with the connector name and EDID it was found by.
        /// </summary>
        private List<(Monitor Monitor, DrmConnector Connector)> ReadMonitors()
        {
            List<(Monitor Monitor, DrmConnector Connector)> monitorList = new List<(Monitor Monitor, DrmConnector Connector)>();

            string xrandrOutput = ReadProcessOutput("xrandr", "--props");

            if (!string.IsNullOrEmpty(xrandrOutput))
            {
                string? currentConnector = null;
                StringBuilder edidHex = new StringBuilder();
                bool inEdid = false;
                uint currentHorizontalResolution = 0;
                uint currentVerticalResolution = 0;
                uint currentRefreshRate = 0;

                void TryAddMonitorFromXrandrEdid()
                {
                    if (currentConnector == null || edidHex.Length < 256)
                        return;

                    byte[] edid;

                    try
                    {
                        string hex = edidHex.ToString();
                        edid = new byte[hex.Length / 2];
                        for (int i = 0; i < edid.Length; i++)
                            edid[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed to decode xrandr EDID for connector: {connector}", currentConnector);
                        return;
                    }

                    AddMonitorFromEdid(edid, currentConnector, currentHorizontalResolution, currentVerticalResolution, currentRefreshRate);
                }

                foreach (string line in xrandrOutput.Split('\n'))
                {
                    Match connectedMatch = Regex.Match(line, @"^(\S+) connected");
                    if (connectedMatch.Success)
                    {
                        TryAddMonitorFromXrandrEdid();
                        currentConnector = connectedMatch.Groups[1].Value;
                        edidHex.Clear();
                        inEdid = false;
                        currentHorizontalResolution = 0;
                        currentVerticalResolution = 0;
                        currentRefreshRate = 0;

                        Match resMatch = Regex.Match(line, @"(\d+)x(\d+)\+\d+\+\d+");
                        if (resMatch.Success)
                        {
                            uint.TryParse(resMatch.Groups[1].Value, out currentHorizontalResolution);
                            uint.TryParse(resMatch.Groups[2].Value, out currentVerticalResolution);
                        }
                        continue;
                    }

                    if (currentConnector == null)
                        continue;

                    if (line.TrimStart().StartsWith("EDID:"))
                    {
                        inEdid = true;
                        continue;
                    }

                    if (inEdid)
                    {
                        string trimmed = line.Trim();
                        if (Regex.IsMatch(trimmed, @"^[0-9a-fA-F]+$"))
                            edidHex.Append(trimmed);
                        else
                            inEdid = false;
                    }
                    else if (currentRefreshRate == 0)
                    {
                        Match rateMatch = Regex.Match(line, @"(\d+\.?\d*)\*");
                        if (rateMatch.Success && double.TryParse(rateMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double rr))
                            currentRefreshRate = (uint)Math.Round(rr);
                    }
                }

                TryAddMonitorFromXrandrEdid();
            }

            if (monitorList.Count == 0)
            {
                const string drmPath = "/sys/class/drm";

                if (Directory.Exists(drmPath))
                {
                    foreach (string connectorDir in Directory.EnumerateDirectories(drmPath))
                    {
                        string dirName = Path.GetFileName(connectorDir);

                        Match connectorMatch = Regex.Match(dirName, @"^card\d+-(.+)$");
                        if (!connectorMatch.Success)
                            continue;

                        string connectorName = connectorMatch.Groups[1].Value;

                        string status = TryReadTextFromFile(Path.Combine(connectorDir, "status"));
                        if (status != "connected")
                            continue;

                        byte[] edid = TryReadBytesFromFile(Path.Combine(connectorDir, "edid"));
                        AddMonitorFromEdid(edid, connectorName);
                    }
                }
            }

            return monitorList;

            void AddMonitorFromEdid(byte[] edid, string connectorName, uint horizontalResolution = 0, uint verticalResolution = 0, uint refreshRate = 0)
            {
                if (edid.Length < 128)
                    return;

                if (edid[0] != 0x00 || edid[1] != 0xFF || edid[2] != 0xFF || edid[3] != 0xFF ||
                    edid[4] != 0xFF || edid[5] != 0xFF || edid[6] != 0xFF || edid[7] != 0x00)
                    return;

                string manufacturerCode = DecodeEisaId(edid[0x08], edid[0x09]);
                ushort productCode = (ushort)(edid[0x0A] | (edid[0x0B] << 8));
                string productCodeHex = productCode.ToString("X4");
                ushort week = (ushort)edid[0x10];
                ushort year = (ushort)(edid[0x11] + 1990);
                string serialStr = ReadEdidDescriptor(edid, 0xFF);
                string friendlyName = ReadEdidDescriptor(edid, 0xFC);

                string name = !string.IsNullOrEmpty(friendlyName) ? friendlyName
                            : !string.IsNullOrEmpty(manufacturerCode) ? $"{manufacturerCode}{productCodeHex}"
                            : connectorName;

                Monitor monitor = new Monitor
                {
                    Name = name,
                    Caption = name,
                    Description = connectorName,
                    MonitorManufacturer = manufacturerCode,
                    MonitorType = ParseConnectorType(connectorName),
                    ManufacturerName = manufacturerCode,
                    ProductCodeID = productCodeHex,
                    SerialNumberID = serialStr,
                    UserFriendlyName = friendlyName,
                    WeekOfManufacture = week,
                    YearOfManufacture = year,
                    CurrentHorizontalResolution = horizontalResolution,
                    CurrentVerticalResolution = verticalResolution,
                    CurrentRefreshRate = refreshRate,
                    Active = true
                };

                monitorList.Add((monitor, new DrmConnector(connectorName, edid)));
            }

            static string DecodeEisaId(byte b0, byte b1)
            {
                int c1 = (b0 >> 2) & 0x1F;
                int c2 = ((b0 & 0x03) << 3) | ((b1 >> 5) & 0x07);
                int c3 = b1 & 0x1F;

                if (c1 < 1 || c1 > 26 || c2 < 1 || c2 > 26 || c3 < 1 || c3 > 26)
                    return string.Empty;

                return new string(new[] { (char)('A' + c1 - 1), (char)('A' + c2 - 1), (char)('A' + c3 - 1) });
            }

            static string ReadEdidDescriptor(byte[] edid, byte type)
            {
                int[] offsets = { 0x36, 0x48, 0x5A, 0x6C };

                foreach (int offset in offsets)
                {
                    if (offset + 17 >= edid.Length)
                        break;

                    if (edid[offset] != 0 || edid[offset + 1] != 0)
                        continue;

                    if (edid[offset + 3] != type)
                        continue;

                    int start = offset + 5;
                    int end = start;
                    while (end < start + 13 && edid[end] != 0x0A && edid[end] != 0x00)
                        end++;

                    return Encoding.ASCII.GetString(edid, start, end - start).Trim();
                }

                return string.Empty;
            }

            static string ParseConnectorType(string connectorName)
            {
                if (connectorName.StartsWith("HDMI"))  return "HDMI";
                if (connectorName.StartsWith("eDP"))   return "Embedded DisplayPort";
                if (connectorName.StartsWith("DP"))    return "DisplayPort";
                if (connectorName.StartsWith("DisplayPort")) return "DisplayPort"; // the amdgpu X driver
                if (connectorName.StartsWith("VGA"))   return "VGA";
                if (connectorName.StartsWith("DVI"))   return "DVI";
                if (connectorName.StartsWith("LVDS"))  return "LVDS";
                if (connectorName.StartsWith("TV"))    return "TV";
                return connectorName;
            }
        }

        public List<Motherboard> GetMotherboardList()
        {
            List<Motherboard> motherboardList = new List<Motherboard>();

            Motherboard motherboard = new Motherboard
            {
                Product = TryReadTextFromFile("/sys/class/dmi/id/board_name"),
                Manufacturer = TryReadTextFromFile("/sys/class/dmi/id/board_vendor"),
                SerialNumber = TryReadTextFromFile("/sys/class/dmi/id/board_serial")
            };

            motherboardList.Add(motherboard);

            return motherboardList;
        }

        public List<Mouse> GetMouseList()
        {
            List<Mouse> mouseList = new List<Mouse>();

            foreach (InputDevice device in GetInputDevices())
            {
                if (!InputDevices.IsMouse(device))
                    continue;

                // The input device's sysfs path has no links, so its parents can be walked as text up to the USB device.
                // PS/2, I2C and Bluetooth mice have no USB device, so their manufacturer stays empty.
                string usbDevice = device.Sysfs.Length > 0 ? Sysfs.FindUsbDevice("/sys" + device.Sysfs) : string.Empty;

                mouseList.Add(new Mouse
                {
                    Caption = device.Name,
                    Description = device.Name,
                    Name = device.Name,
                    Manufacturer = usbDevice.Length > 0 ? TryReadTextFromFile(Path.Combine(usbDevice, "manufacturer")) : string.Empty,
                    NumberOfButtons = InputDevices.CountMouseButtons(device)
                });
            }

            return mouseList;
        }

        private List<NetworkAdapter> GetNetworkAdapters(bool includeNetworkAdapterConfiguration)
        {
            List<NetworkAdapter> networkAdapterList = new List<NetworkAdapter>();

            string[] route = includeNetworkAdapterConfiguration ? TryReadLinesFromFile("/proc/net/route") : Array.Empty<string>();

            // NetworkInterface uses getifaddrs, which lists every address, also those without a matching route and extra addresses on one interface.
            Dictionary<string, NetworkInterface> networkInterfaceByName = new Dictionary<string, NetworkInterface>(StringComparer.Ordinal);

            if (includeNetworkAdapterConfiguration)
            {
                try
                {
                    foreach (NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        networkInterfaceByName[networkInterface.Name] = networkInterface;
                    }
                }
                catch (NetworkInformationException ex)
                {
                    _logger.LogDebug(ex, "Failed to get network interfaces");
                }
            }

            Dictionary<string, PciDevice>? pciDeviceBySlot = null;

            foreach (string interfaceDirectory in Directory.EnumerateDirectories("/sys/class/net"))
            {
                string interfaceName = Path.GetFileName(interfaceDirectory);

                string macAddress = TryReadTextFromFile($"/sys/class/net/{interfaceName}/address");

                NetworkAdapter networkAdapter = new NetworkAdapter
                {
                    AdapterType = GetAdapterType(interfaceName),
                    Caption = interfaceName,
                    Description = interfaceName,
                    Name = interfaceName,
                    MACAddress = macAddress.Replace(":", "").ToUpper(),
                    NetConnectionID = interfaceName,
                    ProductName = interfaceName,
                };

                GetNetworkAdapterManufacturerAndProduct(networkAdapter, interfaceName, ref pciDeviceBySlot);

                string speedString = TryReadTextFromFile($"/sys/class/net/{interfaceName}/speed");

                if (ulong.TryParse(speedString, out ulong speed))
                {
                    networkAdapter.Speed = speed;
                }

                foreach (string line in route)
                {
                    string[] parts = line.Split('\t');

                    if (parts.Length >= 8 && parts[0] == interfaceName && parts[1] == "00000000" && parts[7] == "00000000")
                    {
                        // The kernel prints the address as a host-order integer of its network-order bytes,
                        // so the integer's bytes in host order are the address bytes, on little- and big-endian machines alike.
                        string gatewayHex = parts[2];
                        byte[] gatewayBytes = BitConverter.GetBytes(Convert.ToUInt32(gatewayHex, 16));
                        IPAddress gatewayAddress = new IPAddress(gatewayBytes);

                        networkAdapter.DefaultIPGatewayList.Add(gatewayAddress);
                    }
                }

                if (networkInterfaceByName.TryGetValue(interfaceName, out NetworkInterface? networkInterfaceInfo))
                {
                    try
                    {
                        foreach (UnicastIPAddressInformation addressInformation in networkInterfaceInfo.GetIPProperties().UnicastAddresses)
                        {
                            if (addressInformation.Address.AddressFamily == AddressFamily.InterNetwork)
                            {
                                networkAdapter.IPAddressList.Add(addressInformation.Address);
                                networkAdapter.IPSubnetList.Add(addressInformation.IPv4Mask);
                            }
                        }
                    }
                    catch (NetworkInformationException ex)
                    {
                        _logger.LogDebug(ex, "Failed to get IP addresses of {interface}", interfaceName);
                    }
                }

                networkAdapterList.Add(networkAdapter);
            }

            return networkAdapterList;
        }

        /// <summary>
        /// Maps <c>/sys/class/net/&lt;if&gt;/type</c>, an ARPHRD constant from the kernel header <c>if_arp.h</c>, to a Win32_NetworkAdapter AdapterType.
        /// </summary>
        private string GetAdapterType(string interfaceName)
        {
            string interfaceDirectory = $"/sys/class/net/{interfaceName}";

            if (Directory.Exists(Path.Combine(interfaceDirectory, "wireless")) || Directory.Exists(Path.Combine(interfaceDirectory, "phy80211")))
                return "Wireless";

            if (!uint.TryParse(TryReadTextFromFile(Path.Combine(interfaceDirectory, "type")), out uint type))
                return string.Empty;

            return type switch
            {
                1 => "Ethernet 802.3",              // ARPHRD_ETHER
                6 => "Token Ring 802.5",            // ARPHRD_IEEE802
                7 => "ARCNET",                      // ARPHRD_ARCNET
                19 => "ATM",                        // ARPHRD_ATM
                24 => "1394",                       // ARPHRD_IEEE1394
                32 => "InfiniBand",                 // ARPHRD_INFINIBAND
                512 => "Wide Area Network (WAN)",   // ARPHRD_PPP
                768 => "Tunnel",                    // ARPHRD_TUNNEL
                769 => "Tunnel",                    // ARPHRD_TUNNEL6
                772 => "Loopback",                  // ARPHRD_LOOPBACK
                776 => "Tunnel",                    // ARPHRD_SIT
                778 => "Tunnel",                    // ARPHRD_IPGRE
                801 => "Wireless",                  // ARPHRD_IEEE80211
                802 => "Wireless",                  // ARPHRD_IEEE80211_PRISM
                803 => "Wireless",                  // ARPHRD_IEEE80211_RADIOTAP
                823 => "Tunnel",                    // ARPHRD_IP6GRE
                65534 => "Tunnel",                  // ARPHRD_NONE: tun, WireGuard
                _ => string.Empty
            };
        }

        /// <summary>
        /// PCI adapters get the vendor and device names from lspci; USB adapters get the USB manufacturer and product strings.
        /// Virtual interfaces (lo, bridges, veth) have no device, so their manufacturer stays empty and their product name stays the interface name.
        /// </summary>
        private void GetNetworkAdapterManufacturerAndProduct(NetworkAdapter networkAdapter, string interfaceName, ref Dictionary<string, PciDevice>? pciDeviceBySlot)
        {
            string devicePath = Sysfs.RealPath($"/sys/class/net/{interfaceName}/device");

            if (devicePath.Length == 0)
                return;

            Dictionary<string, string> uevent = Sysfs.ParseUevent(TryReadTextFromFile(Path.Combine(devicePath, "uevent")));

            if (uevent.TryGetValue("PCI_SLOT_NAME", out string? slot))
            {
                pciDeviceBySlot ??= GetPciDevices().GroupBy(device => device.Slot).ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

                if (pciDeviceBySlot.TryGetValue(slot, out PciDevice? pciDevice))
                {
                    networkAdapter.Manufacturer = pciDevice.Vendor;
                    networkAdapter.ProductName = pciDevice.Device;
                }

                return;
            }

            string usbDevice = Sysfs.FindUsbDevice(devicePath);

            if (usbDevice.Length > 0)
            {
                networkAdapter.Manufacturer = TryReadTextFromFile(Path.Combine(usbDevice, "manufacturer"));

                string product = TryReadTextFromFile(Path.Combine(usbDevice, "product"));

                if (product.Length > 0)
                    networkAdapter.ProductName = product;
            }
        }

        /// <summary>
        /// Reads the PCI address, display state and memory size of every NVIDIA GPU from nvidia-smi; empty without the NVIDIA driver.
        /// </summary>
        private List<(string BusId, bool DisplayActive, ulong MemoryBytes)> GetNvidiaSmiGpus()
        {
            List<(string, bool, ulong)> gpus = new List<(string, bool, ulong)>();

            string output = ReadProcessOutput("nvidia-smi", "--query-gpu=pci.bus_id,display_active,memory.total --format=csv,noheader,nounits");

            foreach (string line in output.Split('\n'))
            {
                string[] parts = line.Split(',');

                if (parts.Length < 3)
                    continue;

                // nvidia-smi reports "00000000:01:00.0"; normalize to the sysfs form "0000:01:00.0"
                string rawBusId = parts[0].Trim();
                int colon = rawBusId.IndexOf(':');
                string busId = colon > 4 ? rawBusId.Substring(colon - 4) : rawBusId;

                bool displayActive = string.Equals(parts[1].Trim(), "Enabled", StringComparison.OrdinalIgnoreCase);

                // memory.total in MiB
                ulong memoryBytes = ulong.TryParse(parts[2].Trim(), out ulong mebibytes) ? mebibytes * 1024 * 1024 : 0;

                gpus.Add((busId, displayActive, memoryBytes));
            }

            return gpus;
        }

        /// <summary>
        /// Vendor, device and revision, as plain lspci prints them, e.g. <c>NVIDIA Corporation TU117 [GeForce GTX 1650] (rev a1)</c>.
        /// </summary>
        private static string GetPciDescription(PciDevice pciDevice)
        {
            string description = $"{pciDevice.Vendor} {pciDevice.Device}".Trim();

            return pciDevice.Revision.Length > 0 ? $"{description} (rev {pciDevice.Revision})" : description;
        }

        private List<PciDevice> GetPciDevices()
        {
            // -D: slots with the PCI domain, as in sysfs; -nn: numeric class IDs, which aren't translated or renamed in pci.ids
            return Lspci.Parse(ReadProcessOutput("lspci", "-mm -D -nn"));
        }

        public override List<NetworkAdapter> GetNetworkAdapterList(bool includeBytesPersec = true, bool includeNetworkAdapterConfiguration = true, int millisecondsDelayBetweenTwoMeasurements = 1000)
        {
            List<NetworkAdapter> networkAdapterList = GetNetworkAdapters(includeNetworkAdapterConfiguration);

            if (includeBytesPersec)
            {
                Dictionary<string, (ulong Received, ulong Sent)> bytesLast = ReadNetworkDeviceBytes();
                Stopwatch stopwatch = Stopwatch.StartNew();
                Task.Delay(millisecondsDelayBetweenTwoMeasurements).Wait();
                Dictionary<string, (ulong Received, ulong Sent)> bytesNow = ReadNetworkDeviceBytes();
                double seconds = stopwatch.Elapsed.TotalSeconds;

                foreach (NetworkAdapter networkAdapter in networkAdapterList)
                {
                    if (seconds > 0 &&
                        bytesLast.TryGetValue(networkAdapter.Name, out (ulong Received, ulong Sent) last) &&
                        bytesNow.TryGetValue(networkAdapter.Name, out (ulong Received, ulong Sent) now))
                    {
                        // The counters are totals; the difference is divided by the time actually elapsed, not the requested delay.
                        if (now.Received >= last.Received)
                            networkAdapter.BytesReceivedPersec = (ulong)((now.Received - last.Received) / seconds);

                        if (now.Sent >= last.Sent)
                            networkAdapter.BytesSentPersec = (ulong)((now.Sent - last.Sent) / seconds);
                    }
                }
            }

            return networkAdapterList;
        }

        /// <summary>
        /// Reads the received and sent byte counters of every interface from <c>/proc/net/dev</c>.
        /// </summary>
        private Dictionary<string, (ulong Received, ulong Sent)> ReadNetworkDeviceBytes()
        {
            Dictionary<string, (ulong, ulong)> bytes = new Dictionary<string, (ulong, ulong)>(StringComparer.Ordinal);

            foreach (string line in TryReadLinesFromFile("/proc/net/dev"))
            {
                // "  eth0: 1234 ..." - a large counter can follow the colon without a space
                int colon = line.IndexOf(':');

                if (colon < 0)
                    continue;

                string[] fields = line.Substring(colon + 1).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

                // receive: bytes packets errs drop fifo frame compressed multicast, then transmit: bytes ...
                if (fields.Length > 8 && ulong.TryParse(fields[0], out ulong received) && ulong.TryParse(fields[8], out ulong sent))
                    bytes[line.Substring(0, colon).Trim()] = (received, sent);
            }

            return bytes;
        }

        public List<Printer> GetPrinterList()
        {
            // CUPS knows every printer, also network printers, and which is the default and which are shared.
            List<string> cupsDeviceUris = new List<string>();
            List<Printer> printerList = Cups.GetPrinters(macOS: false, cupsDeviceUris) ?? new List<Printer>();

            // USB printers that have no CUPS queue (or all USB printers, without CUPS) are listed from sysfs.
            foreach ((Printer printer, string serial, string product) in GetUsbPrinters())
            {
                if (!HasCupsQueue(serial, product, cupsDeviceUris))
                    printerList.Add(printer);
            }

            return printerList;

            // CUPS names a USB printer's queue device usb://Make/Model?serial=..., with the make and model from the printer's IEEE 1284 ID.
            static bool HasCupsQueue(string serial, string product, List<string> deviceUris)
            {
                foreach (string deviceUri in deviceUris)
                {
                    if (!deviceUri.StartsWith("usb:", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string uri = Uri.UnescapeDataString(deviceUri);

                    if (serial.Length > 0 && uri.IndexOf("serial=" + serial, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;

                    if (product.Length > 0 && uri.IndexOf(product, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }

                return false;
            }
        }

        private List<(Printer Printer, string Serial, string Product)> GetUsbPrinters()
        {
            List<(Printer, string, string)> printerList = new List<(Printer, string, string)>();

            const string usbDevicesPath = "/sys/bus/usb/devices";

            if (!Directory.Exists(usbDevicesPath))
                return printerList;

            foreach (string deviceDir in Directory.EnumerateDirectories(usbDevicesPath))
            {
                string dirName = Path.GetFileName(deviceDir);

                // Skip root hub dirs ("usbN") and interface dirs ("1-1:1.0") — only port-based device dirs like "1-1", "2-1.3"
                if (!Regex.IsMatch(dirName, @"^\d+-[\d.]+$"))
                    continue;

                string deviceClass = TryReadTextFromFile(Path.Combine(deviceDir, "bDeviceClass"));

                bool isPrinter = deviceClass == "07";

                if (!isPrinter)
                {
                    // Composite/multi-function device: bDeviceClass is "00", printer class is on an interface
                    foreach (string interfaceDir in Directory.EnumerateDirectories(deviceDir))
                    {
                        if (!Path.GetFileName(interfaceDir).StartsWith(dirName + ":"))
                            continue;

                        if (TryReadTextFromFile(Path.Combine(interfaceDir, "bInterfaceClass")) == "07")
                        {
                            isPrinter = true;
                            break;
                        }
                    }
                }

                if (!isPrinter)
                    continue;

                string manufacturer = TryReadTextFromFile(Path.Combine(deviceDir, "manufacturer"));
                string product = TryReadTextFromFile(Path.Combine(deviceDir, "product"));
                string idVendor = TryReadTextFromFile(Path.Combine(deviceDir, "idVendor"));
                string idProduct = TryReadTextFromFile(Path.Combine(deviceDir, "idProduct"));

                string name = !string.IsNullOrWhiteSpace(product) ? product
                            : !string.IsNullOrEmpty(idVendor) || !string.IsNullOrEmpty(idProduct) ? $"{idVendor}:{idProduct}"
                            : string.Empty;

                if (string.IsNullOrWhiteSpace(name))
                    continue;

                string caption = string.IsNullOrWhiteSpace(manufacturer) ? name : $"{manufacturer} {product}".Trim();

                printerList.Add((new Printer
                {
                    Name = name,
                    Caption = caption,
                    Description = "USB Printer",
                    Local = true
                }, TryReadTextFromFile(Path.Combine(deviceDir, "serial")), product));
            }

            return printerList;
        }

        public List<SoundDevice> GetSoundDeviceList()
        {
            List<SoundDevice> soundDeviceList = new List<SoundDevice>();

            // PCI class 0403 is an audio device (HD Audio), 0401 a multimedia audio controller
            foreach (PciDevice pciDevice in GetPciDevices())
            {
                if (pciDevice.ClassId != "0403" && pciDevice.ClassId != "0401")
                    continue;

                string name = $"{pciDevice.Vendor} {pciDevice.Device}".Trim();

                soundDeviceList.Add(new SoundDevice
                {
                    Caption = name,
                    Description = GetPciDescription(pciDevice),
                    Name = name,
                    Manufacturer = pciDevice.Vendor,
                    ProductName = pciDevice.Device
                });
            }

            if (soundDeviceList.Count > 0)
            {
                GetUsbSoundDevices(soundDeviceList);

                return soundDeviceList;
            }

            string[] soundCards = TryReadLinesFromFile("/proc/asound/cards");

            foreach (string soundCard in soundCards)
            {
                if (soundCard.Contains(" at "))
                {
                    string[] name = soundCard.Split(new[] { " at " }, StringSplitOptions.RemoveEmptyEntries);

                    if (name.Length > 0)
                    {
                        string trimmed = name[0].Trim();

                        SoundDevice soundDevice = new SoundDevice()
                        {
                            Caption = trimmed,
                            Description = trimmed,
                            Name = trimmed
                        };

                        soundDeviceList.Add(soundDevice);
                    }
                }
            }

            if (soundDeviceList.Count > 0)
                return soundDeviceList;

            string processOutput = ReadProcessOutput("aplay", "-l");

            string[] lines = processOutput.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);

            foreach (string line in lines)
            {
                if (line.StartsWith("card "))
                {
                    string[] name = line.Split(':');

                    if (name.Length > 0)
                    {
                        string trimmed = name[name.Length - 1].Trim();

                        SoundDevice soundDevice = new SoundDevice()
                        {
                            Caption = trimmed,
                            Description = trimmed,
                            Name = trimmed
                        };

                        soundDeviceList.Add(soundDevice);
                    }
                }
            }

            return soundDeviceList;
        }

        /// <summary>
        /// Adds the USB sound cards: <c>/sys/class/sound/cardN/device</c> leads to the USB device with its manufacturer and product strings.
        /// </summary>
        private void GetUsbSoundDevices(List<SoundDevice> soundDeviceList)
        {
            const string soundPath = "/sys/class/sound";

            if (!Directory.Exists(soundPath))
                return;

            foreach (string cardDir in Directory.EnumerateDirectories(soundPath).OrderBy(dir => dir, StringComparer.Ordinal))
            {
                if (!Regex.IsMatch(Path.GetFileName(cardDir), @"^card\d+$"))
                    continue;

                string usbDevice = Sysfs.FindUsbDevice(Sysfs.RealPath(Path.Combine(cardDir, "device")));

                if (usbDevice.Length == 0)
                    continue;

                string manufacturer = TryReadTextFromFile(Path.Combine(usbDevice, "manufacturer"));
                string product = TryReadTextFromFile(Path.Combine(usbDevice, "product"));
                string name = $"{manufacturer} {product}".Trim();

                if (name.Length == 0)
                    continue;

                soundDeviceList.Add(new SoundDevice
                {
                    Caption = name,
                    Description = name,
                    Name = name,
                    Manufacturer = manufacturer,
                    ProductName = product
                });
            }
        }

        public List<VideoController> GetVideoControllerList(bool refreshMonitorList = true)
        {
            List<VideoController> videoControllerList = new List<VideoController>();

            uint currentHorizontalResolution = 0;
            uint currentVerticalResolution = 0;
            uint currentRefreshRate = 0;

            string processOutput = ReadProcessOutput("xrandr", "-q");

            string[] lines = processOutput.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);

            foreach (string line in lines)
            {
                if (line.Contains('*') && line.Contains('x'))
                {
                    string[] currentMode = line.Split(new[] { " " }, StringSplitOptions.RemoveEmptyEntries);

                    if (currentMode.Length > 1)
                    {
                        string resolution = currentMode[0];

                        if (resolution.Contains('x'))
                        {
                            string[] resolutionXY = resolution.Split('x');

                            if (resolutionXY.Length > 1)
                            {
                                string resolutionX = resolutionXY[0];

                                if (uint.TryParse(resolutionX, out uint rx))
                                {
                                    currentHorizontalResolution = rx;
                                }

                                string resolutionY = resolutionXY[1];

                                if (uint.TryParse(resolutionY, out uint ry))
                                {
                                    currentVerticalResolution = ry;
                                }
                            }
                        }

                        string refreshRate = currentMode[1].Trim('*', '+');

                        if (double.TryParse(refreshRate, NumberStyles.Float, CultureInfo.InvariantCulture, out double rr))
                        {
                            currentRefreshRate = (uint)Math.Round(rr);
                        }
                    }
                }
            }

            Dictionary<string, VideoController> gpuByPciAddress = new Dictionary<string, VideoController>(StringComparer.OrdinalIgnoreCase);

            // PCI class 0300 is a VGA compatible controller, 0302 a 3D controller, 0380 a display controller
            foreach (PciDevice pciDevice in GetPciDevices())
            {
                if (pciDevice.ClassId != "0300" && pciDevice.ClassId != "0302" && pciDevice.ClassId != "0380")
                    continue;

                VideoController gpu = new VideoController
                {
                    Description = GetPciDescription(pciDevice),
                    Manufacturer = pciDevice.Vendor,
                    Name = pciDevice.Device,
                    Caption = pciDevice.Device,
                    VideoProcessor = pciDevice.Device,
                    CurrentHorizontalResolution = currentHorizontalResolution,
                    CurrentVerticalResolution = currentVerticalResolution,
                    CurrentRefreshRate = currentRefreshRate
                };

                videoControllerList.Add(gpu);

                gpuByPciAddress[pciDevice.Slot] = gpu;
            }

            // nvidia-smi runs at most once, for the memory size and for the monitor fallback below.
            List<(string BusId, bool DisplayActive, ulong MemoryBytes)>? nvidiaGpus = null;

            List<(string BusId, bool DisplayActive, ulong MemoryBytes)> GetNvidiaGpus()
            {
                return nvidiaGpus ??= GetNvidiaSmiGpus();
            }

            // Dedicated video memory: amdgpu has it in sysfs, NVIDIA's driver through nvidia-smi. Integrated Intel GPUs have none.
            foreach (KeyValuePair<string, VideoController> gpuBySlot in gpuByPciAddress)
            {
                ulong vram = ReadUInt64FromFile($"/sys/bus/pci/devices/{gpuBySlot.Key}/mem_info_vram_total");

                if (vram == 0 && gpuBySlot.Value.Manufacturer.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase))
                {
                    vram = GetNvidiaGpus().FirstOrDefault(nvidiaGpu => string.Equals(nvidiaGpu.BusId, gpuBySlot.Key, StringComparison.OrdinalIgnoreCase)).MemoryBytes;
                }

                gpuBySlot.Value.AdapterRAM = vram;

                // NVIDIA's driver has a version of its own. The other drivers are part of the kernel and have none.
                if (Path.GetFileName(Sysfs.RealPath($"/sys/bus/pci/devices/{gpuBySlot.Key}/driver")) == "nvidia")
                    gpuBySlot.Value.DriverVersion = TryReadTextFromFile("/sys/module/nvidia/version");
            }

            if (refreshMonitorList && videoControllerList.Count > 0)
            {
                List<(Monitor Monitor, DrmConnector Connector)> monitorList = ReadMonitors();

                if (monitorList.Count > 0)
                {
                    bool anyMapped = false;

                    const string drmPath = "/sys/class/drm";

                    if (Directory.Exists(drmPath) && gpuByPciAddress.Count > 0)
                    {
                        Dictionary<string, VideoController> gpuByCard = new Dictionary<string, VideoController>();

                        foreach (string cardDir in Directory.EnumerateDirectories(drmPath))
                        {
                            string cardName = Path.GetFileName(cardDir);
                            if (!Regex.IsMatch(cardName, @"^card\d+$"))
                                continue;

                            string uevent = TryReadTextFromFile(Path.Combine(cardDir, "device", "uevent"));
                            Match slotMatch = Regex.Match(uevent, @"PCI_SLOT_NAME=(\S+)");

                            if (slotMatch.Success && gpuByPciAddress.TryGetValue(slotMatch.Groups[1].Value, out VideoController? mappedGpu))
                                gpuByCard[cardName] = mappedGpu;
                        }

                        List<DrmConnector> connectors = new List<DrmConnector>();
                        List<VideoController> connectorGpus = new List<VideoController>();

                        foreach (string connectorDir in Directory.EnumerateDirectories(drmPath))
                        {
                            string dirName = Path.GetFileName(connectorDir);
                            Match connectorMatch = Regex.Match(dirName, @"^(card\d+)-(.+)$");
                            if (!connectorMatch.Success)
                                continue;

                            string cardName = connectorMatch.Groups[1].Value;
                            string connectorName = connectorMatch.Groups[2].Value;

                            if (gpuByCard.TryGetValue(cardName, out VideoController? gpu) &&
                                TryReadTextFromFile(Path.Combine(connectorDir, "status")) == "connected")
                            {
                                connectors.Add(new DrmConnector(connectorName, TryReadBytesFromFile(Path.Combine(connectorDir, "edid"))));
                                connectorGpus.Add(gpu);
                            }
                        }

                        int[] matches = DrmConnector.Match(monitorList.Select(m => m.Connector).ToList(), connectors);

                        for (int i = 0; i < matches.Length; i++)
                        {
                            if (matches[i] >= 0)
                            {
                                connectorGpus[matches[i]].MonitorList.Add(monitorList[i].Monitor);
                                anyMapped = true;
                            }
                        }
                    }

                    if (!anyMapped && gpuByPciAddress.Count > 0)
                    {
                        // The kernel has no EDID and a different connector name with some NVIDIA proprietary drivers
                        // (xrandr uses DP-0, DRM sysfs uses DP-1, DP-2, etc.). Use nvidia-smi to find the active display GPU.
                        foreach ((string busId, bool displayActive, ulong _) in GetNvidiaGpus())
                        {
                            if (!displayActive)
                                continue;

                            if (gpuByPciAddress.TryGetValue(busId, out VideoController? activeGpu))
                            {
                                foreach ((Monitor monitor, DrmConnector _) in monitorList)
                                    activeGpu.MonitorList.Add(monitor);
                                anyMapped = true;
                                break;
                            }
                        }
                    }

                    if (!anyMapped && videoControllerList.Count == 1)
                    {
                        foreach ((Monitor monitor, DrmConnector _) in monitorList)
                            videoControllerList[0].MonitorList.Add(monitor);
                    }
                }

                // Each GPU gets the resolution of a monitor connected to it; a GPU with no linked monitor keeps the global xrandr resolution.
                foreach (VideoController gpu in videoControllerList)
                {
                    Monitor? monitor = gpu.MonitorList.FirstOrDefault(m => m.CurrentHorizontalResolution > 0);

                    if (monitor != null)
                    {
                        gpu.CurrentHorizontalResolution = monitor.CurrentHorizontalResolution;
                        gpu.CurrentVerticalResolution = monitor.CurrentVerticalResolution;
                        gpu.CurrentRefreshRate = monitor.CurrentRefreshRate;
                    }
                }
            }

            return videoControllerList;
        }
    }
}
