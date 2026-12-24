using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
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

            // Tools such as lshw, aplay and lpstat translate their messages into the user's language, and some print numbers
            // with the user's decimal separator. LC_MESSAGES and LC_NUMERIC set to C make both fixed, while LC_CTYPE stays
            // the user's, so non-ASCII device names keep their characters. LC_ALL would override all three, so it is removed.
            processStartInfo.Environment.Remove("LC_ALL");
            processStartInfo.Environment["LC_MESSAGES"] = "C";
            processStartInfo.Environment["LC_NUMERIC"] = "C";

            return Process.Start(processStartInfo);
        }

        // How long to wait for the output pipe to close after the process exited or was killed.
        private const int PipeCloseTimeoutMilliseconds = 5_000;

        /// <summary>
        /// Runs a process and returns its standard output, unchanged.
        /// A process that does not exit within the timeout is killed, and the output it wrote until then is returned.
        /// Returns an empty string if the process cannot be started.
        /// </summary>
        internal string ReadProcessOutputRaw(string cmd, string args, int millisecondsTimeout = ProcessTimeoutMilliseconds)
        {
            try
            {
                using Process process = StartProcess(cmd, args);

                process.StandardInput.Close();

                // Both pipes are read while the process runs: a process that fills a pipe nobody reads blocks forever.
                // stdout is collected as it arrives, so the output written so far can be returned even if the pipe never closes.
                StringBuilder output = new StringBuilder();
                Task standardOutput = ReadAllAsync(process.StandardOutput, output);
                Task<string> standardError = process.StandardError.ReadToEndAsync();

                bool exited = process.WaitForExit(millisecondsTimeout);

                if (!exited)
                {
                    _logger.LogWarning("Process did not exit within {timeout} ms, returning its partial output: {cmd} {args}", millisecondsTimeout, cmd, args);

                    try
                    {
                        process.Kill();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed to kill process: {cmd} {args}", cmd, args);
                    }
                }

                // Once the process is gone its pipe closes and reading finishes, unless a child process still holds the pipe open.
                // Kill only ends the process itself (netstandard2.0 has no Kill(entireProcessTree)), so a child can outlive it.
                if (!standardOutput.Wait(exited ? millisecondsTimeout : PipeCloseTimeoutMilliseconds))
                {
                    _logger.LogWarning("Output pipe did not close, returning the output read so far: {cmd} {args}", cmd, args);

                    lock (output)
                        return output.ToString();
                }

                // stderr is only logged, so it never delays the result.
                if (standardError.Wait(PipeCloseTimeoutMilliseconds) && !string.IsNullOrWhiteSpace(standardError.Result))
                {
                    _logger.LogTrace("Process wrote to stderr: {cmd} {args}: {stderr}", cmd, args, standardError.Result);
                }

                lock (output)
                    return output.ToString();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read process output: {cmd} {args}", cmd, args);
                return string.Empty;
            }
        }

        private static async Task ReadAllAsync(StreamReader reader, StringBuilder output)
        {
            char[] buffer = new char[4096];
            int count;

            while ((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                lock (output)
                    output.Append(buffer, 0, count);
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

            foreach ((Volume volume, DriveInfo _) in GetVolumeList())
            {
                partition.VolumeList.Add(volume);
            }

            drive.PartitionList.Add(partition);

            driveList.Add(drive);

            return driveList;
        }

        /// <summary>
        /// Returns a volume for every mounted file system, with the <see cref="DriveInfo"/> it came from.
        /// </summary>
        internal List<(Volume Volume, DriveInfo DriveInfo)> GetVolumeList()
        {
            List<(Volume, DriveInfo)> volumeList = new List<(Volume, DriveInfo)>();

            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                DriveInfo driveInfo = UnescapeMountPoint(drive);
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

                    volumeList.Add((volume, driveInfo));
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogDebug(ex, "Unauthorized access to drive: {drive}", driveName);
                }
                catch (IOException ex)
                {
                    // e.g. unmounted in the meantime, or a network mount whose server is gone; the other volumes are still listed
                    _logger.LogDebug(ex, "Failed to read drive: {drive}", driveName);
                }
            }

            return volumeList;
        }

        /// <summary>
        /// On Linux, .NET 10 returns mount points as the kernel escapes them, e.g. <c>/media/user/My\040Stick</c>, and then doesn't find them.
        /// .NET 8 returns the real path.
        /// </summary>
        private static DriveInfo UnescapeMountPoint(DriveInfo driveInfo)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || driveInfo.Name.IndexOf('\\') < 0 || Directory.Exists(driveInfo.Name))
                return driveInfo;

            string mountPoint = Linux.MountInfo.Unescape(driveInfo.Name);

            return Directory.Exists(mountPoint) ? new DriveInfo(mountPoint) : driveInfo;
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
