using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hardware.Info
{
    internal class PlatformHardwareInfoBase
    {
        protected ILogger _logger = NullLogger.Instance;

        internal const int ProcessTimeoutMilliseconds = 60_000;

        internal static Process StartProcess(string cmd, string args)
        {
            ProcessStartInfo processStartInfo = new ProcessStartInfo(cmd, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true
            };

            // Untranslated output: tools such as lshw, aplay and lpstat translate their output into the user's language.
            // If C.UTF-8 does not exist, the process falls back to the C locale, which is also untranslated.
            processStartInfo.Environment["LC_ALL"] = "C.UTF-8";

            return Process.Start(processStartInfo);
        }

        /// <summary>
        /// Runs a process and returns its standard output, unchanged.
        /// Returns an empty string if the process cannot be started or does not exit within the timeout.
        /// </summary>
        internal string ReadProcessOutputRaw(string cmd, string args, int millisecondsTimeout = ProcessTimeoutMilliseconds)
        {
            try
            {
                using Process process = StartProcess(cmd, args);

                process.StandardInput.Close();

                // Both pipes are read while the process runs: a process that fills a pipe nobody reads blocks forever.
                Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
                Task<string> standardError = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(millisecondsTimeout) || !standardOutput.Wait(millisecondsTimeout))
                {
                    _logger.LogWarning("Process did not exit within {timeout} ms: {cmd} {args}", millisecondsTimeout, cmd, args);

                    try
                    {
                        process.Kill();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed to kill process: {cmd} {args}", cmd, args);
                    }

                    return string.Empty;
                }

                if (standardError.Wait(millisecondsTimeout) && !string.IsNullOrWhiteSpace(standardError.Result))
                {
                    _logger.LogTrace("Process wrote to stderr: {cmd} {args}: {stderr}", cmd, args, standardError.Result);
                }

                return standardOutput.Result;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read process output: {cmd} {args}", cmd, args);
                return string.Empty;
            }
        }

        internal string ReadProcessOutput(string cmd, string args)
        {
            return ReadProcessOutputRaw(cmd, args).Trim();
        }

        /// <summary>
        /// Runs a process and passes each line of its standard output, unchanged, to <paramref name="onLine"/>.
        /// </summary>
        internal void ReadProcessOutputLines(string cmd, string args, Action<string> onLine)
        {
            string output = ReadProcessOutputRaw(cmd, args);

            if (output.Length == 0)
                return;

            string[] lines = output.Split('\n');

            // A trailing newline does not start another line.
            int count = output.EndsWith("\n") ? lines.Length - 1 : lines.Length;

            for (int i = 0; i < count; i++)
            {
                onLine(lines[i].TrimEnd('\r'));
            }
        }

        internal string TryReadTextFromFile(string path)
        {
            try
            {
                return File.ReadAllText(path).Trim();
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogTrace(ex, "File not found: {path}", path);
                return string.Empty;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to read file: {path}", path);
                return string.Empty;
            }
        }

        internal byte[] TryReadBytesFromFile(string path)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogTrace(ex, "File not found: {path}", path);
                return Array.Empty<byte>();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to read file: {path}", path);
                return Array.Empty<byte>();
            }
        }

        internal uint TryReadIntegerFromFile(params string[] possiblePaths)
        {
            foreach (string path in possiblePaths)
            {
                string text = TryReadTextFromFile(path);

                if (uint.TryParse(text, out uint integer))
                {
                    return integer;
                }
            }

            return 0;
        }

        internal string[] TryReadLinesFromFile(string path)
        {
            try
            {
                return File.ReadAllLines(path);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogTrace(ex, "File not found: {path}", path);
                return Array.Empty<string>();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to read file: {path}", path);
                return Array.Empty<string>();
            }
        }

        public virtual List<Drive> GetDriveList()
        {
            List<Drive> driveList = new List<Drive>();

            Drive drive = new Drive();

            Partition partition = new Partition();

            foreach (DriveInfo driveInfo in DriveInfo.GetDrives())
            {
                string driveName = string.Empty;

                try
                {
                    driveName = driveInfo.Name;

                    Volume volume = new Volume
                    {
                        FileSystem = driveInfo.DriveFormat,
                        Description = driveInfo.DriveType.ToString(),
                        Name = driveInfo.Name,
                        Caption = driveInfo.RootDirectory.FullName,
                        FreeSpace = (ulong)driveInfo.TotalFreeSpace,
                        Size = (ulong)driveInfo.TotalSize,
                        VolumeName = driveInfo.VolumeLabel
                    };

                    partition.VolumeList.Add(volume);
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogDebug(ex, "Unauthorized access to drive: {drive}", driveName);
                }
            }

            drive.PartitionList.Add(partition);

            driveList.Add(drive);

            return driveList;
        }

        public virtual List<NetworkAdapter> GetNetworkAdapterList(bool includeBytesPersec = true, bool includeNetworkAdapterConfiguration = true, int millisecondsDelayBetweenTwoMeasurements = 1000)
        {
            List<NetworkAdapter> networkAdapterList = new List<NetworkAdapter>();

            foreach (NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                NetworkAdapter networkAdapter = new NetworkAdapter
                {
                    MACAddress = networkInterface.GetPhysicalAddress().ToString().Trim(),
                    Description = networkInterface.Description.Trim(),
                    Name = networkInterface.Name.Trim()
                };

                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    networkAdapter.Speed = (ulong)networkInterface.Speed;
                }

                if (includeNetworkAdapterConfiguration)
                {
                    foreach (UnicastIPAddressInformation addressInformation in networkInterface.GetIPProperties().UnicastAddresses)
                    {
                        if (addressInformation.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            networkAdapter.IPAddressList.Add(addressInformation.Address);
                        }
                    }
                }

                networkAdapterList.Add(networkAdapter);
            }

            return networkAdapterList;
        }
    }
}
