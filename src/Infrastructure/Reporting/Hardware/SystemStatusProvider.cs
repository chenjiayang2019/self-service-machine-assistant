using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Net;
using System.Net.Sockets;
using ThisDLL.Core.Models;

namespace ThisDLL.Infrastructure.Reporting.Hardware
{
    /// <summary>系统资源采集：CPU（GetSystemTimes 采样差值）、内存、磁盘、运行时长、IP 列表</summary>
    public class SystemStatusProvider : IHardwareStatusProvider
    {
        public string ModuleName => "system";

        private static long _lastIdle;
        private static long _lastKernel;
        private static long _lastUser;
        private static bool _hasLast;

        public ReportModuleStatus Collect()
        {
            var detail = new Dictionary<string, object>();
            try
            {
                var (cpu, mem) = SampleCpuAndMem();
                detail["cpuUsage"] = Math.Round(cpu, 1);
                detail["memUsage"] = Math.Round(mem, 1);
                detail["osVersion"] = Environment.OSVersion.VersionString;
                detail["uptimeSec"] = Environment.TickCount64 / 1000;
                detail["ips"] = GetIpv4Addresses();

                return new ReportModuleStatus
                {
                    Name = ModuleName,
                    Status = "online",
                    Detail = detail
                };
            }
            catch (Exception ex)
            {
                return new ReportModuleStatus
                {
                    Name = ModuleName,
                    Status = "error",
                    Detail = new Dictionary<string, object> { ["error"] = ex.Message }
                };
            }
        }

        private (double Cpu, double Mem) SampleCpuAndMem()
        {
            // CPU：两次采样间隔的忙碌时间占比
            double cpu = 0;
            if (GetSystemTimes(out var idle, out var kernel, out var user) && _hasLast)
            {
                var idleDelta = idle - _lastIdle;
                var totalDelta = (kernel - _lastKernel) + (user - _lastUser);
                if (totalDelta > 0)
                {
                    cpu = 100.0 * (totalDelta - idleDelta) / totalDelta;
                }
            }
            _lastIdle = idle;
            _lastKernel = kernel;
            _lastUser = user;
            _hasLast = true;

            // 内存：GlobalMemoryStatusEx 的 MemoryLoad 即使用率百分比
            var memStatus = new MemoryStatusEx { DwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            double mem = 0;
            if (GlobalMemoryStatusEx(memStatus))
            {
                mem = memStatus.DwMemoryLoad;
            }

            return (cpu, mem);
        }

        private static List<string> GetIpv4Addresses()
        {
            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                return host.AddressList
                    .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork)
                    .Select(ip => ip.ToString())
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out long lpIdleTime, out long lpKernelTime, out long lpUserTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx lpBuffer);

        [StructLayout(LayoutKind.Sequential)]
        private class MemoryStatusEx
        {
            public uint DwLength;
            public uint DwMemoryLoad;
            public ulong UllTotalPhys;
            public ulong UllAvailPhys;
            public ulong UllTotalPageFile;
            public ulong UllAvailPageFile;
            public ulong UllTotalVirtual;
            public ulong UllAvailVirtual;
            public ulong UllAvailExtendedVirtual;
        }
    }

    /// <summary>磁盘剩余空间采集（独立轻量实现，避免 WMI 开销）</summary>
    public class DiskStatusProvider : IHardwareStatusProvider
    {
        public string ModuleName => "disk";

        public ReportModuleStatus Collect()
        {
            try
            {
                var drive = new DriveInfo(AppContext.BaseDirectory);
                var freeGb = drive.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0;

                return new ReportModuleStatus
                {
                    Name = ModuleName,
                    Status = freeGb < 1 ? "warning" : "online",
                    Detail = new Dictionary<string, object>
                    {
                        ["drive"] = drive.Name,
                        ["freeGB"] = Math.Round(freeGb, 1),
                        ["totalGB"] = Math.Round(drive.TotalSize / 1024.0 / 1024.0 / 1024.0, 1)
                    }
                };
            }
            catch (Exception ex)
            {
                return new ReportModuleStatus
                {
                    Name = ModuleName,
                    Status = "error",
                    Detail = new Dictionary<string, object> { ["error"] = ex.Message }
                };
            }
        }
    }
}