using System;
using System.Runtime.InteropServices;

namespace Tether.App.Media.Control;

/// <summary>Snapshot of live Windows PC health (CPU, RAM, battery/AC, uptime).</summary>
public readonly record struct SystemTelemetrySnapshot(
    int CpuPercent,
    int RamPercent,
    double RamUsedGb,
    double RamTotalGb,
    int BatteryPercent,
    bool OnAcPower,
    int UptimeMinutes);

/// <summary>
/// Ultra-lightweight pure Win32 system monitor (<c>GetSystemTimes</c>,
/// <c>GlobalMemoryStatusEx</c>, <c>GetSystemPowerStatus</c>) with sub-millisecond reads
/// and zero WMI / PerformanceCounter overhead.
/// </summary>
public sealed class SystemMonitor
{
    private readonly object _gate = new();
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasSample;
    private int _lastCpuPercent;
    private long _lastReadTick;
    private SystemTelemetrySnapshot _cached;

    /// <summary>Reads live PC telemetry, caching briefly (800 ms) so rapid /status polls stay free.</summary>
    public SystemTelemetrySnapshot Read()
    {
        lock (_gate)
        {
            long now = Environment.TickCount64;
            if (_hasSample && now - _lastReadTick < 800)
            {
                return _cached;
            }

            int cpu = ReadCpuPercentLocked();
            (int ramPct, double ramUsedGb, double ramTotalGb) = ReadMemory();
            (int battPct, bool onAc) = ReadPower();
            int uptimeMin = (int)Math.Min(int.MaxValue, Environment.TickCount64 / 60000L);

            _cached = new SystemTelemetrySnapshot(cpu, ramPct, ramUsedGb, ramTotalGb, battPct, onAc, uptimeMin);
            _lastReadTick = now;
            return _cached;
        }
    }

    private int ReadCpuPercentLocked()
    {
        if (!GetSystemTimes(out FILETIME idleFt, out FILETIME kernelFt, out FILETIME userFt))
        {
            return _lastCpuPercent;
        }

        ulong idle = ToUInt64(idleFt);
        ulong kernel = ToUInt64(kernelFt);
        ulong user = ToUInt64(userFt);

        if (!_hasSample)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasSample = true;
            return _lastCpuPercent;
        }

        ulong dIdle = idle >= _prevIdle ? idle - _prevIdle : 0;
        ulong dKernel = kernel >= _prevKernel ? kernel - _prevKernel : 0;
        ulong dUser = user >= _prevUser ? user - _prevUser : 0;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        ulong total = dKernel + dUser;
        if (total == 0) return _lastCpuPercent;

        ulong busy = total > dIdle ? total - dIdle : 0;
        _lastCpuPercent = Math.Clamp((int)Math.Round(busy * 100.0 / total), 0, 100);
        return _lastCpuPercent;
    }

    private static (int Percent, double UsedGb, double TotalGb) ReadMemory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
        {
            return (0, 0, 0);
        }

        double totalGb = status.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        ulong usedBytes = status.ullTotalPhys >= status.ullAvailPhys
            ? status.ullTotalPhys - status.ullAvailPhys
            : 0;
        double usedGb = usedBytes / (1024.0 * 1024.0 * 1024.0);
        int pct = Math.Clamp((int)status.dwMemoryLoad, 0, 100);
        return (pct, Math.Round(usedGb, 1), Math.Round(totalGb, 1));
    }

    private static (int BatteryPercent, bool OnAcPower) ReadPower()
    {
        if (!GetSystemPowerStatus(out SYSTEM_POWER_STATUS s))
        {
            return (-1, true);
        }

        bool ac = s.ACLineStatus != 0;
        int pct = s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : -1;
        return (pct, ac);
    }

    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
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
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
}
