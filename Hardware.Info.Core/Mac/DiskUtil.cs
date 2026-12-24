using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Hardware.Info.Mac
{
    /// <summary>
    /// Builds the drive, partition and volume tree from <c>diskutil list -plist</c>, <c>diskutil info -plist</c> and
    /// <c>ioreg -r -c IOBlockStorageDevice -a -l</c>.
    /// </summary>
    internal static class DiskUtil
    {
        /// <summary>
        /// Returns the entries of <c>diskutil list -plist</c>, one for every whole disk.
        /// </summary>
        public static List<Dictionary<string, object?>> ParseList(string xml)
        {
            return Plist.Parse(xml) is Dictionary<string, object?> root
                ? root.GetDicts("AllDisksAndPartitions").ToList()
                : new List<Dictionary<string, object?>>();
        }

        /// <summary>
        /// Returns the disks, partitions and volumes whose <c>diskutil info -plist</c> output <see cref="GetDrives"/> uses.
        /// </summary>
        public static List<string> GetInfoIdentifiers(List<Dictionary<string, object?>> disks)
        {
            List<string> identifiers = new List<string>();

            foreach (Dictionary<string, object?> disk in disks)
            {
                if (!IsApfsContainer(disk))
                {
                    identifiers.Add(disk.GetString("DeviceIdentifier"));
                    identifiers.AddRange(disk.GetDicts("Partitions").Select(partition => partition.GetString("DeviceIdentifier")));
                }

                identifiers.AddRange(disk.GetDicts("APFSVolumes").Where(IsVisibleVolume).Select(volume => volume.GetString("DeviceIdentifier")));
            }

            return identifiers.Where(identifier => identifier.Length > 0).Distinct().ToList();
        }

        /// <summary>
        /// Builds the drives. An APFS container is a disk of its own in diskutil's list; its volumes go to the partition that stores it.
        /// </summary>
        /// <param name="disks">The result of <see cref="ParseList"/></param>
        /// <param name="info">The parsed <c>diskutil info -plist</c> output by device identifier</param>
        /// <param name="devices">The result of <see cref="ParseStorageDevices"/></param>
        public static List<Drive> GetDrives(
            List<Dictionary<string, object?>> disks,
            IDictionary<string, Dictionary<string, object?>> info,
            IDictionary<string, Dictionary<string, object?>> devices)
        {
            List<Drive> driveList = new List<Drive>();
            Dictionary<string, Partition> partitionByIdentifier = new Dictionary<string, Partition>();

            foreach (Dictionary<string, object?> disk in disks)
            {
                if (IsApfsContainer(disk))
                    continue;

                string identifier = disk.GetString("DeviceIdentifier");
                uint diskIndex = ParseNumberAfter(identifier, "disk");

                Dictionary<string, object?> diskInfo = GetOrEmpty(info, identifier);
                Dictionary<string, object?> device = GetOrEmpty(devices, identifier);

                string name = diskInfo.GetString("MediaName").Trim();

                if (name.Length == 0)
                    name = device.GetString("Product Name").Trim();

                Drive drive = new Drive
                {
                    Caption = name,
                    Model = name,
                    Name = name,
                    Description = diskInfo.GetString("BusProtocol"),
                    Index = diskIndex,
                    Size = disk.GetUInt64("Size"),
                    MediaType = !diskInfo.ContainsKey("SolidState") ? string.Empty : diskInfo.GetBool("SolidState") ? "SSD" : "Rotational",
                    Manufacturer = device.GetString("Vendor Name").Trim(),
                    SerialNumber = device.GetString("Serial Number").Trim(),
                    FirmwareRevision = device.GetString("Product Revision Level").Trim()
                };

                foreach (Dictionary<string, object?> item in disk.GetDicts("Partitions"))
                {
                    string partitionIdentifier = item.GetString("DeviceIdentifier");
                    uint number = ParseNumberAfter(partitionIdentifier, identifier + "s");

                    Partition partition = new Partition
                    {
                        Caption = "/dev/" + partitionIdentifier,
                        Name = "/dev/" + partitionIdentifier,
                        Description = item.GetString("Content"),
                        DiskIndex = diskIndex,
                        Index = number > 0 ? number - 1 : 0,
                        Size = item.GetUInt64("Size"),
                        StartingOffset = GetOrEmpty(info, partitionIdentifier).GetUInt64("PartitionMapPartitionOffset")
                    };

                    if (IsVisibleVolume(item))
                        partition.VolumeList.Add(CreateVolume(item, GetOrEmpty(info, partitionIdentifier)));

                    drive.PartitionList.Add(partition);
                    partitionByIdentifier[partitionIdentifier] = partition;
                }

                drive.Partitions = (uint)drive.PartitionList.Count;

                // A disk without a partition map holds its volume, or its APFS container, directly.
                if (drive.PartitionList.Count == 0)
                {
                    Partition partition = new Partition
                    {
                        Caption = "/dev/" + identifier,
                        Name = "/dev/" + identifier,
                        Description = disk.GetString("Content"),
                        DiskIndex = diskIndex,
                        Size = drive.Size
                    };

                    if (IsVisibleVolume(disk))
                        partition.VolumeList.Add(CreateVolume(disk, diskInfo));

                    drive.PartitionList.Add(partition);
                    partitionByIdentifier[identifier] = partition;
                }

                driveList.Add(drive);
            }

            foreach (Dictionary<string, object?> container in disks.Where(IsApfsContainer))
            {
                // A Fusion Drive's container has two stores; its volumes are listed once.
                Partition? store = container.GetDicts("APFSPhysicalStores")
                    .Select(item => partitionByIdentifier.TryGetValue(item.GetString("DeviceIdentifier"), out Partition? partition) ? partition : null)
                    .FirstOrDefault(partition => partition != null);

                if (store == null)
                    continue;

                foreach (Dictionary<string, object?> volume in container.GetDicts("APFSVolumes").Where(IsVisibleVolume))
                    store.VolumeList.Add(CreateVolume(volume, GetOrEmpty(info, volume.GetString("DeviceIdentifier"))));
            }

            return driveList;
        }

        /// <summary>
        /// Returns the "Device Characteristics" (vendor, product, revision and serial number) of every storage device, by the name of its whole disk.
        /// </summary>
        public static Dictionary<string, Dictionary<string, object?>> ParseStorageDevices(string xml)
        {
            Dictionary<string, Dictionary<string, object?>> devices = new Dictionary<string, Dictionary<string, object?>>();

            if (!(Plist.Parse(xml) is List<object?> list))
                return devices;

            foreach (object? item in list)
            {
                if (item is Dictionary<string, object?> device
                    && device.GetDict("Device Characteristics") is Dictionary<string, object?> characteristics
                    && FindBsdName(device) is string bsdName)
                {
                    devices[bsdName] = characteristics;
                }
            }

            return devices;
        }

        // The first media below the device is the whole disk; its partitions and APFS containers are below it.
        private static string? FindBsdName(Dictionary<string, object?> entry)
        {
            string name = entry.GetString("BSD Name");

            if (name.Length > 0)
                return name;

            foreach (Dictionary<string, object?> child in entry.GetDicts("IORegistryEntryChildren"))
            {
                if (FindBsdName(child) is string childName)
                    return childName;
            }

            return null;
        }

        private static bool IsApfsContainer(Dictionary<string, object?> disk) => disk.ContainsKey("APFSPhysicalStores");

        /// <summary>
        /// Mounted volumes, without the ones macOS keeps for itself below /System/Volumes (Preboot, VM, Update and others) and hides from the user.
        /// </summary>
        private static bool IsVisibleVolume(Dictionary<string, object?> volume)
        {
            string mountPoint = volume.GetString("MountPoint");

            return mountPoint.Length > 0
                && (mountPoint == "/System/Volumes/Data" || !mountPoint.StartsWith("/System/Volumes/", StringComparison.Ordinal));
        }

        private static Volume CreateVolume(Dictionary<string, object?> volume, Dictionary<string, object?> info)
        {
            string mountPoint = volume.GetString("MountPoint");
            string uuid = volume.GetString("VolumeUUID");

            return new Volume
            {
                Caption = mountPoint,
                Name = mountPoint,
                VolumeName = volume.GetString("VolumeName"),
                VolumeSerialNumber = uuid.Length > 0 ? uuid : info.GetString("VolumeUUID"),
                FileSystem = info.GetString("FilesystemUserVisibleName"),
                Size = volume.GetUInt64("Size")
            };
        }

        private static Dictionary<string, object?> GetOrEmpty(IDictionary<string, Dictionary<string, object?>> dictionary, string key)
        {
            return dictionary.TryGetValue(key, out Dictionary<string, object?>? value) ? value : new Dictionary<string, object?>();
        }

        private static uint ParseNumberAfter(string text, string prefix)
        {
            return text.StartsWith(prefix, StringComparison.Ordinal)
                && uint.TryParse(text.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out uint number) ? number : 0;
        }
    }
}
