using System;
using System.Collections.Generic;

namespace Hardware.Info.Linux
{
    /// <summary>
    /// A display connector of a GPU, from <c>/sys/class/drm/cardN-NAME</c>, or a monitor's connector as xrandr names it.
    /// </summary>
    internal sealed class DrmConnector
    {
        private const int EdidBaseBlockLength = 128;

        public DrmConnector(string name, byte[] edid)
        {
            Name = name;
            Edid = edid;
        }

        public string Name { get; }

        public byte[] Edid { get; }

        /// <summary>
        /// Finds the kernel connector of each monitor. Returns one index into <paramref name="connectors"/> per monitor, or -1.
        /// </summary>
        /// <remarks>
        /// The EDID decides, not the name: the X drivers number connectors differently from the kernel. The amdgpu X driver
        /// counts from 0, so its <c>HDMI-A-1</c> is the kernel's <c>HDMI-A-2</c>, while the kernel's <c>HDMI-A-1</c> can be on another GPU.
        /// The name only chooses between identical monitors, and is used alone when the kernel has no EDID for the connector.
        /// </remarks>
        public static int[] Match(IReadOnlyList<DrmConnector> monitors, IReadOnlyList<DrmConnector> connectors)
        {
            int[] result = new int[monitors.Count];
            bool[] used = new bool[connectors.Count];

            for (int i = 0; i < result.Length; i++)
                result[i] = -1;

            MatchBy((monitor, connector) => SameEdid(monitor, connector) && SameName(monitor, connector));
            MatchBy(SameEdid);
            MatchBy((monitor, connector) => connector.Edid.Length == 0 && SameName(monitor, connector));

            return result;

            void MatchBy(Func<DrmConnector, DrmConnector, bool> isMatch)
            {
                for (int m = 0; m < monitors.Count; m++)
                {
                    for (int c = 0; c < connectors.Count && result[m] < 0; c++)
                    {
                        if (!used[c] && isMatch(monitors[m], connectors[c]))
                        {
                            result[m] = c;
                            used[c] = true;
                        }
                    }
                }
            }
        }

        private static bool SameName(DrmConnector a, DrmConnector b)
        {
            return string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }

        private static bool SameEdid(DrmConnector a, DrmConnector b)
        {
            if (a.Edid.Length < EdidBaseBlockLength || b.Edid.Length < EdidBaseBlockLength)
                return false;

            for (int i = 0; i < EdidBaseBlockLength; i++)
            {
                if (a.Edid[i] != b.Edid[i])
                    return false;
            }

            return true;
        }
    }
}
