using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Hardware.Info.Windows
{
    /// <summary>
    /// What a battery device reports through IOCTL_BATTERY_QUERY_INFORMATION and IOCTL_BATTERY_QUERY_STATUS.
    /// </summary>
    internal class BatteryDeviceInfo
    {
        /// <summary>True if capacities are in relative units instead of mWh (BATTERY_CAPACITY_RELATIVE).</summary>
        public bool RelativeCapacity;

        public uint DesignedCapacity;
        public uint FullChargedCapacity;

        /// <summary>Remaining capacity, in the same units as <see cref="FullChargedCapacity"/>.</summary>
        public uint Capacity;

        /// <summary>Charge (positive) or discharge (negative) rate in mW; null if unknown.</summary>
        public int? Rate;

        public bool PowerOnline;
        public bool Discharging;
        public bool Charging;
        public bool Critical;

        /// <summary>Estimated seconds until empty at the current rate; null if unknown.</summary>
        public uint? EstimatedTimeSeconds;
    }

    /// <summary>
    /// Reads battery devices directly through the battery IOCTLs.
    /// Unlike Win32_Battery, which leaves most capacity and time properties NULL on many laptops, these return real values.
    /// The device needs only read access, so no administrator rights are required.
    /// </summary>
    /// <remarks>
    /// https://learn.microsoft.com/en-us/windows/win32/power/enumerating-battery-devices
    /// </remarks>
    internal static class BatteryDevice
    {
        private static readonly Guid GUID_DEVCLASS_BATTERY = new Guid("72631E54-78A4-11D0-BCF7-00AA00B7B32A");

        private const uint DIGCF_PRESENT = 0x02;
        private const uint DIGCF_DEVICEINTERFACE = 0x10;
        private const int ERROR_NO_MORE_ITEMS = 259;

        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x01;
        private const uint FILE_SHARE_WRITE = 0x02;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;

        // CTL_CODE(FILE_DEVICE_BATTERY, function, METHOD_BUFFERED, FILE_READ_ACCESS)
        private const uint IOCTL_BATTERY_QUERY_TAG = 0x294040;
        private const uint IOCTL_BATTERY_QUERY_INFORMATION = 0x294044;
        private const uint IOCTL_BATTERY_QUERY_STATUS = 0x29404C;

        private const int BatteryInformation = 0;
        private const int BatteryEstimatedTime = 3;

        private const uint BATTERY_CAPACITY_RELATIVE = 0x40000000;
        private const uint BATTERY_UNKNOWN_CAPACITY = 0xFFFFFFFF;
        private const uint BATTERY_UNKNOWN_TIME = 0xFFFFFFFF;
        private const int BATTERY_UNKNOWN_RATE = unchecked((int)0x80000000);

        private const uint BATTERY_POWER_ON_LINE = 0x01;
        private const uint BATTERY_DISCHARGING = 0x02;
        private const uint BATTERY_CHARGING = 0x04;
        private const uint BATTERY_CRITICAL = 0x08;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public uint cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_QUERY_INFORMATION
        {
            public uint BatteryTag;
            public int InformationLevel;
            public int AtRate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_INFORMATION
        {
            public uint Capabilities;
            public byte Technology;
            public byte Reserved1;
            public byte Reserved2;
            public byte Reserved3;
            public uint Chemistry;
            public uint DesignedCapacity;
            public uint FullChargedCapacity;
            public uint DefaultAlert1;
            public uint DefaultAlert2;
            public uint CriticalBias;
            public uint CycleCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_WAIT_STATUS
        {
            public uint BatteryTag;
            public uint Timeout;
            public uint PowerState;
            public uint LowCapacity;
            public uint HighCapacity;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_STATUS
        {
            public uint PowerState;
            public uint Capacity;
            public uint Voltage;
            public int Rate;
        }

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, ref uint inBuffer, int inBufferSize, out uint outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, ref BATTERY_QUERY_INFORMATION inBuffer, int inBufferSize, out BATTERY_INFORMATION outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, ref BATTERY_QUERY_INFORMATION inBuffer, int inBufferSize, out uint outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, ref BATTERY_WAIT_STATUS inBuffer, int inBufferSize, out BATTERY_STATUS outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

        /// <summary>
        /// Every battery device that is present, in device enumeration order.
        /// Returns an empty list on a machine without a battery, or if the devices cannot be read.
        /// </summary>
        public static List<BatteryDeviceInfo> Query(ILogger logger)
        {
            List<BatteryDeviceInfo> batteries = new List<BatteryDeviceInfo>();

            Guid batteryClass = GUID_DEVCLASS_BATTERY;

            IntPtr deviceInfoSet = SetupDiGetClassDevs(ref batteryClass, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);

            if (deviceInfoSet == new IntPtr(-1))
            {
                logger.LogDebug(new Win32Exception(Marshal.GetLastWin32Error()), "SetupDiGetClassDevs failed for the battery device class");
                return batteries;
            }

            try
            {
                for (uint index = 0; ; index++)
                {
                    SP_DEVICE_INTERFACE_DATA interfaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };

                    if (!SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref batteryClass, index, ref interfaceData))
                    {
                        int error = Marshal.GetLastWin32Error();

                        if (error != ERROR_NO_MORE_ITEMS)
                            logger.LogDebug(new Win32Exception(error), "SetupDiEnumDeviceInterfaces failed for battery {index}", index);

                        break;
                    }

                    string? devicePath = GetDevicePath(deviceInfoSet, ref interfaceData);

                    if (devicePath == null)
                        continue;

                    BatteryDeviceInfo? battery = QueryBattery(devicePath, logger);

                    if (battery != null)
                        batteries.Add(battery);
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(deviceInfoSet);
            }

            return batteries;
        }

        private static string? GetDevicePath(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA interfaceData)
        {
            SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, IntPtr.Zero, 0, out uint requiredSize, IntPtr.Zero);

            if (requiredSize == 0)
                return null;

            IntPtr detail = Marshal.AllocHGlobal((int)requiredSize);

            try
            {
                // SP_DEVICE_INTERFACE_DETAIL_DATA_W is a DWORD followed by the path; cbSize is the size of the fixed part.
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);

                if (!SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, detail, requiredSize, out _, IntPtr.Zero))
                    return null;

                return Marshal.PtrToStringUni(detail + 4);
            }
            finally
            {
                Marshal.FreeHGlobal(detail);
            }
        }

        private static BatteryDeviceInfo? QueryBattery(string devicePath, ILogger logger)
        {
            using SafeFileHandle device = CreateFile(devicePath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);

            if (device.IsInvalid)
            {
                logger.LogDebug(new Win32Exception(Marshal.GetLastWin32Error()), "Failed to open battery device {devicePath}", devicePath);
                return null;
            }

            uint wait = 0;

            // A tag of 0 means there is no battery in this slot.
            if (!DeviceIoControl(device, IOCTL_BATTERY_QUERY_TAG, ref wait, sizeof(uint), out uint tag, sizeof(uint), out _, IntPtr.Zero) || tag == 0)
                return null;

            BATTERY_QUERY_INFORMATION query = new BATTERY_QUERY_INFORMATION { BatteryTag = tag, InformationLevel = BatteryInformation };

            if (!DeviceIoControl(device, IOCTL_BATTERY_QUERY_INFORMATION, ref query, Marshal.SizeOf<BATTERY_QUERY_INFORMATION>(), out BATTERY_INFORMATION information, Marshal.SizeOf<BATTERY_INFORMATION>(), out _, IntPtr.Zero))
            {
                logger.LogDebug(new Win32Exception(Marshal.GetLastWin32Error()), "IOCTL_BATTERY_QUERY_INFORMATION failed for {devicePath}", devicePath);
                return null;
            }

            BatteryDeviceInfo battery = new BatteryDeviceInfo
            {
                RelativeCapacity = (information.Capabilities & BATTERY_CAPACITY_RELATIVE) != 0,
                DesignedCapacity = information.DesignedCapacity == BATTERY_UNKNOWN_CAPACITY ? 0 : information.DesignedCapacity,
                FullChargedCapacity = information.FullChargedCapacity == BATTERY_UNKNOWN_CAPACITY ? 0 : information.FullChargedCapacity
            };

            BATTERY_WAIT_STATUS waitStatus = new BATTERY_WAIT_STATUS { BatteryTag = tag };

            if (DeviceIoControl(device, IOCTL_BATTERY_QUERY_STATUS, ref waitStatus, Marshal.SizeOf<BATTERY_WAIT_STATUS>(), out BATTERY_STATUS status, Marshal.SizeOf<BATTERY_STATUS>(), out _, IntPtr.Zero))
            {
                battery.Capacity = status.Capacity == BATTERY_UNKNOWN_CAPACITY ? 0 : status.Capacity;
                battery.Rate = status.Rate == BATTERY_UNKNOWN_RATE ? (int?)null : status.Rate;
                battery.PowerOnline = (status.PowerState & BATTERY_POWER_ON_LINE) != 0;
                battery.Discharging = (status.PowerState & BATTERY_DISCHARGING) != 0;
                battery.Charging = (status.PowerState & BATTERY_CHARGING) != 0;
                battery.Critical = (status.PowerState & BATTERY_CRITICAL) != 0;
            }
            else
            {
                logger.LogDebug(new Win32Exception(Marshal.GetLastWin32Error()), "IOCTL_BATTERY_QUERY_STATUS failed for {devicePath}", devicePath);
            }

            // AtRate 0: the estimate uses the current discharge rate.
            query.InformationLevel = BatteryEstimatedTime;
            query.AtRate = 0;

            if (DeviceIoControl(device, IOCTL_BATTERY_QUERY_INFORMATION, ref query, Marshal.SizeOf<BATTERY_QUERY_INFORMATION>(), out uint estimatedTime, sizeof(uint), out _, IntPtr.Zero)
                && estimatedTime != BATTERY_UNKNOWN_TIME)
            {
                battery.EstimatedTimeSeconds = estimatedTime;
            }

            return battery;
        }
    }
}
