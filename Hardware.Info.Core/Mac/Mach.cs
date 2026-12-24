using System;
using System.Runtime.InteropServices;

namespace Hardware.Info.Mac
{
    /// <summary>
    /// Memory and CPU load from the Mach host interface, which needs no privileges.
    /// </summary>
    internal static class Mach
    {
        private const int HOST_VM_INFO64 = 4;
        private const int PROCESSOR_CPU_LOAD_INFO = 2;

        // Indexes into vm_statistics64 as 32-bit integers
        private const int FreeCount = 0;
        private const int InactiveCount = 2;

        // Order of the ticks in processor_cpu_load_info
        private const int CpuStateIdle = 2;
        private const int CpuStateMax = 4;

        [DllImport("libc")]
        private static extern uint mach_host_self();

        [DllImport("libc")]
        private static extern uint mach_task_self();

        [DllImport("libc")]
        private static extern int host_statistics64(uint host, int flavor, [Out] uint[] info, ref uint count);

        [DllImport("libc")]
        private static extern int host_processor_info(uint host, int flavor, out uint processorCount, out IntPtr info, out uint infoCount);

        [DllImport("libc")]
        private static extern int vm_deallocate(uint task, UIntPtr address, UIntPtr size);

        // Every mach_host_self call adds a reference to the port, so it is called once.
        private static readonly Lazy<uint> Host = new Lazy<uint>(() => mach_host_self());

        /// <summary>
        /// Returns the number of free and inactive pages, or 0 if the call fails.
        /// </summary>
        public static ulong GetAvailablePages()
        {
            // Larger than HOST_VM_INFO64_COUNT; the kernel sets how much it filled in.
            uint[] info = new uint[128];
            uint count = (uint)info.Length;

            if (host_statistics64(Host.Value, HOST_VM_INFO64, info, ref count) != 0 || count <= InactiveCount)
                return 0;

            // free_count includes the speculative pages, which vm_stat subtracts and prints separately.
            return (ulong)info[FreeCount] + info[InactiveCount];
        }

        /// <summary>
        /// Returns the busy and total ticks of every logical processor since boot, or an empty array if the call fails.
        /// The counters are 32-bit and wrap around, so only their differences are meaningful.
        /// </summary>
        public static uint[][] GetCpuTicks()
        {
            if (host_processor_info(Host.Value, PROCESSOR_CPU_LOAD_INFO, out uint processorCount, out IntPtr info, out uint infoCount) != 0 || info == IntPtr.Zero)
                return Array.Empty<uint[]>();

            try
            {
                uint[][] ticks = new uint[Math.Min(processorCount, infoCount / CpuStateMax)][];

                for (int i = 0; i < ticks.Length; i++)
                {
                    ticks[i] = new uint[CpuStateMax];

                    for (int state = 0; state < CpuStateMax; state++)
                        ticks[i][state] = unchecked((uint)Marshal.ReadInt32(info, (i * CpuStateMax + state) * sizeof(int)));
                }

                return ticks;
            }
            finally
            {
                vm_deallocate(mach_task_self(), new UIntPtr(unchecked((ulong)info.ToInt64())), new UIntPtr(infoCount * sizeof(int)));
            }
        }

        /// <summary>
        /// Returns the load between two measurements, of every logical processor and of all together, in percent.
        /// </summary>
        public static ulong[] GetCpuLoad(uint[][] first, uint[][] second, out ulong total)
        {
            ulong[] load = new ulong[Math.Min(first.Length, second.Length)];
            ulong busySum = 0;
            ulong allSum = 0;

            for (int i = 0; i < load.Length; i++)
            {
                ulong busy = 0;
                ulong all = 0;

                for (int state = 0; state < CpuStateMax; state++)
                {
                    uint delta = unchecked(second[i][state] - first[i][state]);

                    all += delta;

                    if (state != CpuStateIdle)
                        busy += delta;
                }

                load[i] = all > 0 ? busy * 100 / all : 0;
                busySum += busy;
                allSum += all;
            }

            total = allSum > 0 ? busySum * 100 / allSum : 0;

            return load;
        }
    }
}
