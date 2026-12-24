# Hardware.Info

Battery, BIOS, CPU - processor, storage drive, keyboard, RAM - memory, monitor, motherboard, mouse, NIC - network adapter, printer, sound card - audio card, graphics card - video card. Hardware.Info is a .NET Standard 2.0 library and uses WMI on Windows, /dev, /proc, /sys on Linux and sysctl, system_profiler on macOS.

`Hardware.Info.Aot` uses [WmiLight](https://github.com/MartinKuschnik/WmiLight) instead of `System.Management` and supports AOT.

## How to use:

1. Include `Hardware.Info` or `Hardware.Info.Aot` NuGet package

    a. https://www.nuget.org/packages/Hardware.Info

            <ItemGroup>
                <PackageReference Include="Hardware.Info" Version="110.0.0.1" />
            </ItemGroup>

    b. https://www.nuget.org/packages/Hardware.Info.Aot

            <ItemGroup>
                <PackageReference Include="Hardware.Info.Aot" Version="110.0.0.1" />
            </ItemGroup>

2. Call `RefreshAll()` or one of the other `Refresh*()` methods:

        class Program
        {
            static IHardwareInfo hardwareInfo;

            static void Main(string[] _)
            {
                try
                {
                    hardwareInfo = new HardwareInfo();

                    //hardwareInfo.RefreshOperatingSystem();
                    //hardwareInfo.RefreshMemoryStatus();
                    //hardwareInfo.RefreshBatteryList();
                    //hardwareInfo.RefreshBIOSList();
                    //hardwareInfo.RefreshComputerSystemList();
                    //hardwareInfo.RefreshCPUList();
                    //hardwareInfo.RefreshDriveList();
                    //hardwareInfo.RefreshKeyboardList();
                    //hardwareInfo.RefreshMemoryList();
                    //hardwareInfo.RefreshMonitorList();
                    //hardwareInfo.RefreshMotherboardList();
                    //hardwareInfo.RefreshMouseList();
                    //hardwareInfo.RefreshNetworkAdapterList();
                    //hardwareInfo.RefreshPrinterList();
                    //hardwareInfo.RefreshSoundDeviceList();
                    //hardwareInfo.RefreshVideoControllerList();

                    hardwareInfo.RefreshAll();
                }
                catch (Exception ex)
                {
                    Console.WriteLine(ex);
                }

                Console.WriteLine(hardwareInfo.OperatingSystem);

                Console.WriteLine(hardwareInfo.MemoryStatus);

                foreach (var hardware in hardwareInfo.BatteryList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.BiosList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.ComputerSystemList)
                    Console.WriteLine(hardware);

                foreach (var cpu in hardwareInfo.CpuList)
                {
                    Console.WriteLine(cpu);

                    foreach (var cpuCore in cpu.CpuCoreList)
                        Console.WriteLine(cpuCore);
                }

                foreach (var drive in hardwareInfo.DriveList)
                {
                    Console.WriteLine(drive);

                    foreach (var partition in drive.PartitionList)
                    {
                        Console.WriteLine(partition);

                        foreach (var volume in partition.VolumeList)
                            Console.WriteLine(volume);
                    }
                }

                foreach (var hardware in hardwareInfo.KeyboardList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.MemoryList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.MonitorList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.MotherboardList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.MouseList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.NetworkAdapterList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.PrinterList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.SoundDeviceList)
                    Console.WriteLine(hardware);

                foreach (var hardware in hardwareInfo.VideoControllerList)
                    Console.WriteLine(hardware);

                foreach (var address in HardwareInfo.GetLocalIPv4Addresses(NetworkInterfaceType.Ethernet, OperationalStatus.Up))
                    Console.WriteLine(address);

                Console.WriteLine();

                foreach (var address in HardwareInfo.GetLocalIPv4Addresses(NetworkInterfaceType.Wireless80211))
                    Console.WriteLine(address);

                Console.WriteLine();

                foreach (var address in HardwareInfo.GetLocalIPv4Addresses(OperationalStatus.Up))
                    Console.WriteLine(address);

                Console.WriteLine();

                foreach (var address in HardwareInfo.GetLocalIPv4Addresses())
                    Console.WriteLine(address);

                Console.ReadLine();
            }
        }

## Known issues

### 21 second delay on first use in Windows

Hardware.Info uses WMI (Windows Management Instrumentation) on Windows OS. For certain queries WMI takes 21 seconds to initialize the first time you use it, after that all subsequent queries will execute immediately. If WMI isn't used for 15 minutes it will have to be initialized again the next time you use it.

The 21 second initialization delay is caused by RPC that WMI uses internally. In RPC [documentation](https://docs.microsoft.com/en-us/windows/win32/services/services-and-rpc-tcp) it says that the RPC/TCP time-out interval is defined with a `SCMApiConnectionParam` registry value located at `HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control` and that the default value is set to 21,000 (21 seconds).

You can avoid the 21 second delay by excluding the queries that cause it (see Settings).

### Invalid `NetworkAdapter.Speed` in Windows

Sometimes `NetworkAdapter.Speed` in `Win32_NetworkAdapter` can be `0` or `long.MaxValue`. The correct value can be retrieved from `CurrentBandwidth` in `Win32_PerfFormattedData_Tcpip_NetworkAdapter` but unfortunately reading from `Win32_PerfFormattedData_Tcpip_NetworkAdapter` causes a 21 second delay on the first read, like mentioned in the previous paragraph. Calling `RefreshNetworkAdapterList` with `includeBytesPersec = true` will also read the `CurrentBandwidth`.

### `WmiNetUtilsHelper` will throw an exception in Windows if publish settings use `<PublishTrimmed>true</PublishTrimmed>`

This is a known error: https://github.com/dotnet/core/issues/7051#issuecomment-1071484354

### `PerformanceCounter` may crash msvcr80.dll with an invalid-parameter exception

When using `PerformanceCounter` on a machine without the Visual C++ 2005 CRT installed, the native shim pulls in msvcr80.dll and may crash with an invalid-parameter exception (0xc000000d).

To skip the usage of `PerformanceCounter` set `includePerformanceCounter` to `false` (see Settings).

### No monitor resolution in Linux under Wayland

Under Wayland `xrandr` doesn't say which monitor a resolution belongs to, so `CurrentHorizontalResolution`, `CurrentVerticalResolution` and `CurrentRefreshRate` in `Monitor` are `0`. In `VideoController` they are the values `xrandr` reports, the same for every video controller. Everything works in an X11 session.

## Settings

### Constructor settings:

```
HardwareInfo(TimeSpan? timeoutInWMI = null, ILogger<HardwareInfo>? logger = null)
```

The constructor accepts these settings:
- `timeoutInWMI` sets the `Timeout` property of the `EnumerationOptions` in the `ManagementObjectSearcher` that executes each query. The default value is `EnumerationOptions.InfiniteTimeout`. There are one or more queries for each hardware component, so there are more than 16 queries executed on `RefreshAll()`. If a query reaches the timeout it will throw a `System.Management.ManagementException` exception where `ErrorCode` will be `System.Management.ManagementStatus.Timedout`. If you set the `timeoutInWMI` then use a `try-catch` block like this:

        IHardwareInfo hardwareInfo;

        try
        {
            hardwareInfo = new HardwareInfo(timeoutInWMI: TimeSpan.FromMilliseconds(100));

            hardwareInfo.RefreshAll();
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.Timedout)
        {
            Console.WriteLine(ex);
        }
- `logger` is used to log every exception in every `catch` block.

### Refresh methods settings:

```
RefreshCPUList(
    bool includePercentProcessorTime = true, 
    int millisecondsDelayBetweenTwoMeasurements = 500,
    bool includePerformanceCounter = true)

RefreshNetworkAdapterList(
    bool includeBytesPersec = true, 
    bool includeNetworkAdapterConfiguration = true, 
    int millisecondsDelayBetweenTwoMeasurements = 1000)
```

Setting `includePercentProcessorTime` and `includeBytesPersec` to `false` will exclude the queries that:
- cause a 21 second delay the first time they are called in Windows
- cause a 1 second delay every time they are called in Linux

Setting `includeNetworkAdapterConfiguration` to `false` has only a small impact on performance.

Delay in milliseconds between two measurements in Linux:

For `PercentProcessorTime` in Linux:
```
string[] cpuUsageLineLast = TryReadLinesFromFile("/proc/stat");
Task.Delay(millisecondsDelayBetweenTwoMeasurements).Wait();
string[] cpuUsageLineNow = TryReadLinesFromFile("/proc/stat");
```
If `includePercentProcessorTime` is false, `millisecondsDelayBetweenTwoMeasurements` has no effect.

For `BytesSentPersec` and `BytesReceivedPersec` in Linux:
```
string[] procNetDevLast = TryReadLinesFromFile("/proc/net/dev");
Task.Delay(millisecondsDelayBetweenTwoMeasurements).Wait();
string[] procNetDevNow = TryReadLinesFromFile("/proc/net/dev");
```
If `includeBytesPersec` is false, `millisecondsDelayBetweenTwoMeasurements` has no effect.

Setting `includePerformanceCounter` to `false` excludes `PerformanceCounter` in Windows and avoids the exception in case Visual C++ 2005 CRT is not installed.

```
void RefreshVideoControllerList(bool refreshMonitorList = true)
```

When `refreshMonitorList` is `true` `VideoController.MonitorList` is populated and `IHardwareInfo.MonitorList` is refreshed.  
When `refreshMonitorList` is `false` `VideoController.MonitorList` is empty and `IHardwareInfo.MonitorList` is not refreshed.

## Benchmarks

### Windows 8.1 (Intel i5-2500, 8 GB RAM):

|                     Method |               Mean |            Error |           StdDev |
|--------------------------- |-------------------:|-----------------:|-----------------:|
|        RefreshMemoryStatus |           947.8 ns |          3.77 ns |          3.53 ns |
|         RefreshBatteryList |     1,811,885.7 ns |     12,921.05 ns |     11,454.17 ns |
|            RefreshBIOSList |     2,086,001.0 ns |     23,896.69 ns |     22,352.98 ns |
|             RefreshCPUList | 1,543,579,005.2 ns |  2,405,376.47 ns |  2,132,303.59 ns |
|           RefreshDriveList |   409,137,516.3 ns |  8,612,410.99 ns | 25,258,710.57 ns |
|        RefreshKeyboardList |     5,568,039.5 ns |     44,228.57 ns |     41,371.43 ns |
|          RefreshMemoryList |     2,120,024.5 ns |     26,103.39 ns |     24,417.13 ns |
|         RefreshMonitorList |     5,669,237.8 ns |     50,801.76 ns |     45,034.44 ns |
|     RefreshMotherboardList |     1,965,222.9 ns |     14,387.30 ns |     13,457.89 ns |
|           RefreshMouseList |     6,003,924.9 ns |     60,725.05 ns |     50,708.17 ns |
|  RefreshNetworkAdapterList | 1,412,244,738.6 ns | 14,681,615.28 ns | 12,259,813.69 ns |
|         RefreshPrinterList |    28,244,822.2 ns |    143,359.60 ns |    134,098.66 ns |
|     RefreshSoundDeviceList |     3,608,577.5 ns |     68,688.62 ns |     73,496.06 ns |
| RefreshVideoControllerList |    11,568,549.2 ns |     54,666.07 ns |     48,460.05 ns |

### Windows 10 (AMD Ryzen 5 5600G, 64 GB RAM):

| Method                     | Mean               | Error             | StdDev            |
|--------------------------- |-------------------:|------------------:|------------------:|
| RefreshOperatingSystem     |           2.046 ns |         0.0307 ns |         0.0272 ns |
| RefreshMemoryStatus        |         469.680 ns |         4.0498 ns |         3.7882 ns |
| RefreshBatteryList         |   1,777,491.817 ns |    35,152.1973 ns |    51,525.6350 ns |
| RefreshBIOSList            |   1,852,422.626 ns |    18,993.7977 ns |    15,860.6813 ns |
| RefreshComputerSystemList  |   1,820,464.681 ns |    19,044.7535 ns |    14,868.8908 ns |
| RefreshCPUList             | 555,111,080.000 ns | 1,847,327.7564 ns | 1,727,991.5295 ns |
| RefreshDriveList           |  89,599,241.026 ns | 1,102,661.3996 ns |   920,772.2084 ns |
| RefreshKeyboardList        |   4,429,312.620 ns |    68,401.8608 ns |    57,118.6517 ns |
| RefreshMemoryList          |   2,036,883.952 ns |    11,312.9592 ns |     8,832.4144 ns |
| RefreshMonitorList         |  18,092,150.260 ns |    74,986.1106 ns |    58,544.2228 ns |
| RefreshMotherboardList     |   1,759,256.820 ns |     6,461.0223 ns |     5,044.3413 ns |
| RefreshMouseList           |   4,785,541.146 ns |    20,806.7050 ns |    16,244.5066 ns |
| RefreshNetworkAdapterList  | 330,524,628.571 ns | 2,777,963.8563 ns | 2,462,592.6011 ns |
| RefreshPrinterList         |  39,180,143.056 ns |   595,540.7830 ns |   464,959.0704 ns |
| RefreshSoundDeviceList     |   4,403,473.858 ns |    17,233.7442 ns |    14,390.9570 ns |
| RefreshVideoControllerList |  32,073,261.979 ns |   155,126.1169 ns |   121,112.2683 ns |

### Hardware.Info.Aot - Windows 10 (AMD Ryzen 5 5600G, 64 GB RAM):

| Method                     | Mean                 | Error               | StdDev              |
|--------------------------- |---------------------:|--------------------:|--------------------:|
| RefreshOperatingSystem     |             2.048 ns |           0.0238 ns |           0.0211 ns |
| RefreshMemoryStatus        |           471.288 ns |           2.8719 ns |           2.6864 ns |
| RefreshBatteryList         |       819,240.332 ns |       1,780.1353 ns |       1,389.8126 ns |
| RefreshBIOSList            |       912,030.371 ns |       1,461.6012 ns |       1,220.5032 ns |
| RefreshComputerSystemList  |       893,696.834 ns |       8,456.3126 ns |       6,602.1327 ns |
| RefreshCPUList             | 1,114,365,933.000 ns | 173,982,398.1829 ns | 512,991,026.4887 ns |
| RefreshDriveList           |    70,272,822.917 ns |     151,916.8330 ns |     118,606.6705 ns |
| RefreshKeyboardList        |     3,394,814.746 ns |      14,058.9911 ns |      10,976.3355 ns |
| RefreshMemoryList          |     1,033,507.975 ns |       3,724.6362 ns |       2,907.9509 ns |
| RefreshMonitorList         |    15,452,833.073 ns |      80,912.7706 ns |      63,171.3691 ns |
| RefreshMotherboardList     |       843,435.938 ns |       7,782.6893 ns |       6,076.2119 ns |
| RefreshMouseList           |     3,759,108.529 ns |      10,990.9585 ns |       8,581.0174 ns |
| RefreshNetworkAdapterList  |   331,634,007.692 ns |   1,436,539.9363 ns |   1,199,575.9080 ns |
| RefreshPrinterList         |    38,118,072.781 ns |     552,711.2082 ns |     461,538.8913 ns |
| RefreshSoundDeviceList     |     3,380,584.766 ns |      18,472.3339 ns |      15,425.2354 ns |
| RefreshVideoControllerList |    27,457,169.271 ns |     281,150.7668 ns |     219,504.0254 ns |

## Version history:

- 110.0.1.0
    - Fixed `GetDriveList` crash in Linux if a mount point contains a space (.NET 10) or if a mounted server isn't available
    - Fixed `GetMemoryList` in macOS on Apple Silicon
    - Fixed `GetKeyboardList`, `GetMouseList` in Linux and macOS - devices are found by their type, not by their name
    - Fixed `GetCpuList` in Linux on ARM
    - Fixed `GetNetworkAdapterList` in Linux - gateway addresses were reversed, some IP addresses were missing, bytes per second were wrong if the delay wasn't 1000 ms
    - Fixed `GetVideoControllerList` in Linux - each video controller has the resolution of its own monitor
    - Fixed a deadlock when an external command writes a lot of output in Linux and macOS
    - Fixed external commands in Linux and macOS if the system language isn't English
    - Added `CurrentHorizontalResolution`, `CurrentVerticalResolution`, `CurrentRefreshRate` in `Monitor` in Windows
    - Added `Battery` capacities in Windows if WMI doesn't have them
    - Added partitions, disk size, serial number and firmware in `GetDriveList` in Linux and macOS, without root
    - Added memory module details in Linux, without root
    - Added network printers and `Default`, `Network`, `Shared` in `Printer` in Linux
    - Added `AdapterRAM` in `VideoController`, `AdapterType` and `Manufacturer` in `NetworkAdapter`, `MaxClockSpeed`, `Caption` and `Description` in `CPU`, `BatteryStatus` in `Battery`, page file in `MemoryStatus` in Linux
    - Added available memory, swap and page file in `MemoryStatus`, usage and core list in `CPU`, `SerialNumber` in `BIOS`, manufacturer, product code and date in `Monitor` in macOS
    - Changed values, please check if you depend on them:
        - Linux, macOS: `DriveList` has a drive for each disk with its partitions and volumes, instead of one drive with all the volumes. In Linux, volumes that aren't on a disk are in the last drive, and CD and DVD drives aren't listed
        - Linux: `Battery` times are in minutes instead of hours, and capacities in mWh instead of µWh. Times are `0` if they don't apply, `MaxRechargeTime` is always `0`
        - Linux: `Volume.VolumeName` is the label instead of the mount point, if the volume has a label. `Volume.FileSystem` is the name the kernel uses, for example `ext4` instead of `ext3`
        - Linux: `Name` in `VideoController` and `SoundDevice` doesn't include the revision
        - macOS: `EstimatedRunTime` in `Battery` is `0` while charging, the time is in `TimeToFullCharge`
        - macOS: `Printer.Name` is the name of the CUPS queue, the display name is in `Description`
- 110.0.0.1
    - Fixed `GetCpuList` in `Windows` - by [@TekuSP](https://github.com/TekuSP)
- 110.0.0.0
    - Added `ILogger<HardwareInfo>? logger = null` to `HardwareInfo` - thanks to [@TekuSP](https://github.com/TekuSP)
    - Added `bool refreshMonitorList = true` to `RefreshVideoControllerList` - thanks to [@TekuSP](https://github.com/TekuSP)
    - Added `MonitorList` in `VideoController` - thanks to [@TekuSP](https://github.com/TekuSP)
    - Fixed `GetCpuList` in `Windows` - thanks to [@TekuSP](https://github.com/TekuSP)
    - Added `CurrentHorizontalResolution`, `CurrentVerticalResolution`, `CurrentRefreshRate` in `Monitor`
    - Added `GetMonitorList`, `GetPrinterList` in Linux
    - Added `GetBiosList`, `GetKeyboardList`, `GetMotherboardList`, `GetMouseList` in macOS
    - Added `GetPrinterList`, `GetSoundDeviceList` in macOS
    - Fixed `GetBatteryList`, `GetDriveList`, `GetMonitorList`, `GetNetworkAdapterList` in macOS
- 101.1.1.1
    - Fixed `EnumerationOptions` for `ManagementObjectSearcher` - by [@campersau](https://github.com/campersau)
- 101.1.1.0
    - Added `Hardware.Info.Aot` - thanks to [@MartinKuschnik](https://github.com/MartinKuschnik)
    - Added `Memory.MemoryType` - thanks to [@loyvsc](https://github.com/loyvsc)
- 101.1.0.1
    - Added `Drive.MediaType` in Windows - by [@Bastani](https://github.com/Bastani)
- 101.1.0.0
    - Fixed `GetBatteryList` in Linux - by [@jonko0493](https://github.com/jonko0493)
- 101.0.1.1
    - Fixed `GetCpuList` in Windows - by [@ilCosmico](https://github.com/ilCosmico)
- 101.0.1.0
    - Fixed `GetCpuList` in macOS - thanks to [@OudomMunint](https://github.com/OudomMunint)
- 101.0.0.1
    - Removed `UseAsteriskInWMI` in Windows - thanks to [@simonedd](https://github.com/simonedd)
    - Fixed `GetMonitorList` in Windows - thanks to [@Agent-JY](https://github.com/Agent-JY)
- 101.0.0.0
    - Fixed `GetCpuList` in Linux - thanks to [@inelisoni](https://github.com/inelisoni)
    - Added `int millisecondsDelayBetweenTwoMeasurements` to `GetCpuList`
    - Added `int millisecondsDelayBetweenTwoMeasurements` to `GetNetworkAdapterList`
- 100.1.1.1
    - Fixed `GetNetworkAdapterList` in Linux - thanks to [@Pregath0r](https://github.com/Pregath0r)
- 100.1.1.0
    - Added `ComputerSystem` info in Windows, macOS, Linux - thanks to [@Zagrthos](https://github.com/Zagrthos)
- 100.1.0.1
    - Fixed `GetVideoControllerList` in Linux - thanks to [@NogginBops](https://github.com/NogginBops)
- 100.1.0.0
    - Fixed `GetDriveList` in Linux - thanks to [@GusanoGris](https://github.com/GusanoGris)
    - Added `Microsoft.SourceLink.GitHub` - by [@andreas-eriksson](https://github.com/andreas-eriksson)
- 100.0.1.1
    - Added XML documentation - thanks to [@andreas-eriksson](https://github.com/andreas-eriksson)
- 100.0.1.0
    - Added `Disk.Description` in Linux
    - Added `Disk.FirmwareRevision` in Linux
    - Added `Disk.Name` in Linux
    - Added `Disk.SerialNumber` in Linux
    - Added `Disk.Size` in Linux
- 100.0.0.1
    - Added `HardwareInfo.snk` to sign the assembly with a strong name key
- 100.0.0.0
    - Fixed `GetCpuList` in Linux - thanks to [@inelisoni](https://github.com/inelisoni)
- 11.1.1.1
    - Fixed `GetMonitorList` in Windows - by [@Geevo](https://github.com/Geevo)
- 11.1.1.0
    - Fixed `GetMonitorList` in Windows - by [@Geevo](https://github.com/Geevo)
- 11.1.0.1
    - Fixed `GetNetworkAdapterList` in Linux - thanks to [@Nihlus](https://github.com/Nihlus)
    - Fixed `GetCpuList` in Windows - by [@Frooxius](https://github.com/Frooxius)
- 11.1.0.0
    - Fixed `NetworkAdapter.Speed` in Windows - by [@isenmann](https://github.com/isenmann)
- 11.0.1.1
    - Added `Keyboard` info in Linux
    - Added `Mouse` info in Linux
    - Added `SoundDevice` info in Linux
    - Added `VideoController.CurrentHorizontalResolution` in Linux
    - Added `VideoController.CurrentVerticalResolution` in Linux
    - Added `VideoController.CurrentRefreshRate` in Linux
- 11.0.1.0
    - Fixed `VideoController.AdapterRAM` in Windows - by [@jesperll](https://github.com/jesperll)
- 11.0.0.1
    - Added `L1DataCacheSize` and `L1InstructionCacheSize` in Windows, macOS, Linux
    - Fixed `L2CacheSize` and `L3CacheSize` in Windows, Linux
- 11.0.0.0
    - Fixed `GetNetworkAdapterList` in Windows - thanks to [@isenmann](https://github.com/isenmann)
- 10.1.1.1:
    - Fixed `CurrentClockSpeed` in Windows - thanks to [@jason-c-daniels](https://github.com/jason-c-daniels)
- 10.1.1.0:
    - Fixed `GetCpuUsage` in Linux - thanks to [@glebov21](https://github.com/glebov21)
- 10.1.0.1:
    - Fixed `CPU.Name` and `CPU.CurrentClockSpeed` in macOS - by [@davidaramant](https://github.com/davidaramant)
    - Added `CPU.MaxClockSpeed` in macOS - by [@davidaramant](https://github.com/davidaramant)
- 10.1.0.0:
    - Fixed `PercentProcessorTime` in Windows - thanks to [@C6OI](https://github.com/C6OI)
- 10.0.1.1:
    - Added `GetOperatingSystem()` in Windows, macOS, Linux - thanks to [@adhip94](https://github.com/adhip94)
- 10.0.1.0:
    - Added `GetBatteryList()` in macOS - by [@Tadelsucht](https://github.com/Tadelsucht)
- 10.0.0.1:
    - Fixed `GetBatteryList()` in Linux - by [@Tadelsucht](https://github.com/Tadelsucht)
- 10.0.0.0:
    - Fixed `GetDriveList()` and `GetMemoryList()` in Linux - thanks to [@misaka00251](https://github.com/misaka00251)
- 1.1.1.1:
    - Added `Memory.BankLabel`, `Memory.MinVoltage`, `Memory.MaxVoltage` in Windows - by [@AathifMahir](https://github.com/AathifMahir)
    - Added `CPU.SocketDesignation`, `CPU.SecondLevelAddressTranslationExtensions` in Windows - by [@AathifMahir](https://github.com/AathifMahir)
    - Added Windows version check for WMI properties that require at least Windows 8
    - Added Windows version check for WMI properties that require at least Windows 10
    - Added XML summary for public properties in every class.
- 1.1.1.0:
    - Added `IHardwareInfo` so that `HardwareInfo` can be mocked - by [@240026763](https://github.com/240026763)
- 1.1.0.1:
    - Added two settings for WMI queries in Windows
    - Added three settings to exclude slow queries in Windows, macOS, Linux
- 1.1.0.0:
    - Fixed reading `MemAvailable` instead of `MemFree` in Linux - by [@schotime](https://github.com/schotime)
- 1.0.1.1:
    - Added `CpuCore` info in Linux - by [@isenmann](https://github.com/isenmann)
    - Added `CPU.PercentProcessorTime`, `CPU.CpuCoreList` in Linux - by [@isenmann](https://github.com/isenmann)
- 1.0.1.0:
    - Added `CpuCore` info in Windows - by [@isenmann](https://github.com/isenmann)
    - Added `CPU.PercentProcessorTime`, `CPU.CpuCoreList` in Windows - by [@isenmann](https://github.com/isenmann)
    - Added `NetworkAdapter.BytesSentPersec`, `NetworkAdapter.BytesReceivedPersec` in Windows - by [@isenmann](https://github.com/isenmann)
- 1.0.0.1:
    - Added `Battery.EstimatedChargeRemaining` in Windows, Linux - by [@reptail](https://github.com/reptail)
- 1.0.0.0:
    - Added `Battery.ExpectedLife` in Linux
    - Added `Battery.EstimatedRunTime` in Linux
    - Added `Battery.MaxRechargeTime` in Linux
    - Added `Battery.TimeToFullCharge` in Linux
- 0.1.1.1:
    - Added `Battery.DesignCapacity` in Linux
    - Added `Battery.FullChargeCapacity` in Linux
- 0.1.1.0:
    - Added `Battery.BatteryStatusDescription` in Linux
- 0.1.0.1:
    - Added `Monitor` info in macOS
    - Added `VideoController` info in macOS
- 0.1.0.0:
    - Added `CPU.L2CacheSize` in macOS
    - Added `CPU.L3CacheSize` in macOS
    - Added `Memory` info in macOS
- 0.0.1.1:
    - Added `BIOS.ReleaseDate` in Linux
    - Added `CPU.Manufacturer` in Linux
    - Added `CPU.L3CacheSize` in Linux
    - Added `Motherboard.SerialNumber` in Linux
    - Fixed `NetworkAdapter` info in Linux
    - Fixed `GetLocalIPv4Addresses()` in macOS
- 0.0.1.0:
    - Added `GetLocalIPv4Addresses()` in Windows, macOS, Linux
    - Added `Motherboard.SerialNumber` in Windows
    - Added `Drive`, `NetworkAdapter` info in macOS, Linux
- 0.0.0.1:
    - All hardware info in Windows
    - CPU, RAM info in macOS, Linux