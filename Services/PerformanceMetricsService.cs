using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NekoNoTe.Services;

public sealed record PerformanceMetricsSnapshot(
    double CpuPercent,
    double? GpuPercent,
    double MemoryPercent,
    ulong UsedMemoryBytes,
    ulong TotalMemoryBytes,
    double? DiskPercent,
    double? DiskReadMbps,
    double? DiskWriteMbps,
    double? NetworkReceiveMbps,
    double? NetworkSendMbps,
    double? VramUsedBytes,
    TimeSpan Uptime,
    int LogicalProcessorCount,
    string CpuName,
    string GpuName);

public sealed class PerformanceMetricsService : IDisposable
{
    private readonly object _counterLock = new();
    private readonly PerformanceCounter? _cpuCounter;
    private readonly PerformanceCounter? _diskCounter;
    private readonly PerformanceCounter? _diskReadCounter;
    private readonly PerformanceCounter? _diskWriteCounter;
    // GPU の使用率は «GPU Engine» の項目(ゲームなどのプロセスごとにあり、100 個以上になる)を合計する。
    // PerformanceCounter で 1 個ずつ読むと、そのたびに全部を読み直すので 1 回 100ms 前後かかっていた。
    // ReadCategory で全部を 1 回で読み、前回との差から使用率を出す(1ms ほど)。
    private PerformanceCounterCategory? _gpuCategory;
    private readonly Dictionary<string, CounterSample> _gpuPrevious = new();
    private readonly List<PerformanceCounter> _vramCounters = [];
    private readonly List<PerformanceCounter> _networkReceiveCounters = [];
    private readonly List<PerformanceCounter> _networkSendCounters = [];
    private DateTimeOffset _nextGpuRefresh = DateTimeOffset.MinValue;
    private DateTimeOffset _nextNetworkRefresh = DateTimeOffset.MinValue;
    private readonly string _cpuName = ReadCpuName();
    private readonly string _gpuName = ReadGpuName();

    public PerformanceMetricsService()
    {
        try
        {
            _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
            _ = SafeNextValue(_cpuCounter);
        }
        catch (Exception)
        {
            // パフォーマンスカウンターが無効なWindowsでもアプリ自体は起動できるようにする。
        }
        try
        {
            _diskCounter = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total", true);
            _diskReadCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
            _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
            _ = SafeNextValue(_diskCounter);
            _ = SafeNextValue(_diskReadCounter);
            _ = SafeNextValue(_diskWriteCounter);
        }
        catch (Exception)
        {
            // ディスクカウンター非対応環境ではnullとして表示する。
        }
        RefreshGpuCounters();
        RefreshNetworkCounters();
        _ = SampleGpu();   // 次の 1 回目から使用率が出るように、今の値を覚えておく
    }

    public PerformanceMetricsSnapshot Sample()
    {
        lock (_counterLock)
            return SampleCore();
    }

    private PerformanceMetricsSnapshot SampleCore()
    {
        if (DateTimeOffset.Now >= _nextGpuRefresh)
            RefreshGpuCounters();
        if (DateTimeOffset.Now >= _nextNetworkRefresh)
            RefreshNetworkCounters();

        var cpu = _cpuCounter is null ? 0 : Math.Clamp(SafeNextValue(_cpuCounter), 0, 100);
        var gpu = SampleGpu();

        var memory = new MemoryStatusEx();
        var hasMemory = GlobalMemoryStatusEx(memory);
        var total = hasMemory ? memory.TotalPhysical : 0;
        var available = hasMemory ? memory.AvailablePhysical : 0;
        var used = total >= available ? total - available : 0;
        var memoryPercent = total > 0 ? used * 100.0 / total : 0;
        double? disk = _diskCounter is null ? null : Math.Clamp(SafeNextValue(_diskCounter), 0, 100);
        double? diskReadMbps = _diskReadCounter is null ? null : SafeNextValue(_diskReadCounter) / 1_000_000d;
        double? diskWriteMbps = _diskWriteCounter is null ? null : SafeNextValue(_diskWriteCounter) / 1_000_000d;
        double? networkReceiveMbps = _networkReceiveCounters.Count == 0 ? null
            : _networkReceiveCounters.Sum(counter => (double)Math.Max(0, SafeNextValue(counter))) * 8 / 1_000_000;
        double? networkSendMbps = _networkSendCounters.Count == 0 ? null
            : _networkSendCounters.Sum(counter => (double)Math.Max(0, SafeNextValue(counter))) * 8 / 1_000_000;
        double? vramUsedBytes = _vramCounters.Count == 0 ? null
            : _vramCounters.Sum(counter => (double)Math.Max(0, SafeNextValue(counter)));
        return new PerformanceMetricsSnapshot(
            cpu, gpu, memoryPercent, used, total, disk,
            diskReadMbps, diskWriteMbps, networkReceiveMbps, networkSendMbps,
            vramUsedBytes, TimeSpan.FromMilliseconds(Environment.TickCount64), Environment.ProcessorCount,
            _cpuName, _gpuName);
    }

    private void RefreshNetworkCounters()
    {
        foreach (var counter in _networkReceiveCounters)
            counter.Dispose();
        foreach (var counter in _networkSendCounters)
            counter.Dispose();
        _networkReceiveCounters.Clear();
        _networkSendCounters.Clear();
        _nextNetworkRefresh = DateTimeOffset.Now.AddSeconds(30);

        try
        {
            var category = new PerformanceCounterCategory("Network Interface");
            foreach (var instance in category.GetInstanceNames().Where(name =>
                         !name.Contains("Loopback", StringComparison.OrdinalIgnoreCase) &&
                         !name.Contains("isatap", StringComparison.OrdinalIgnoreCase) &&
                         !name.Contains("Teredo", StringComparison.OrdinalIgnoreCase)))
            {
                var receive = new PerformanceCounter("Network Interface", "Bytes Received/sec", instance, true);
                var send = new PerformanceCounter("Network Interface", "Bytes Sent/sec", instance, true);
                _ = SafeNextValue(receive);
                _ = SafeNextValue(send);
                _networkReceiveCounters.Add(receive);
                _networkSendCounters.Add(send);
            }
        }
        catch (Exception)
        {
            // ネットワークカウンター非対応環境ではnullとして表示する。
        }
    }

    private void RefreshGpuCounters()
    {
        foreach (var counter in _vramCounters)
            counter.Dispose();
        _vramCounters.Clear();
        _nextGpuRefresh = DateTimeOffset.Now.AddSeconds(30);

        try
        {
            var category = new PerformanceCounterCategory("GPU Adapter Memory");
            foreach (var instance in category.GetInstanceNames())
            {
                var counter = new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", instance, true);
                _ = SafeNextValue(counter);
                _vramCounters.Add(counter);
            }
        }
        catch (Exception)
        {
            // VRAMカウンター非対応環境ではnullとして表示する。
        }
    }

    /// <summary>GPU の使用率(3D エンジンの合計)。最初の 1 回は前回の値がないので null</summary>
    private double? SampleGpu()
    {
        try
        {
            _gpuCategory ??= new PerformanceCounterCategory("GPU Engine");
            if (_gpuCategory.ReadCategory()["utilization percentage"] is not { } data)
                return null;
            var sum = 0.0;
            var any = false;
            var seen = new HashSet<string>();
            foreach (InstanceData item in data.Values)
            {
                if (!item.InstanceName.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                    continue;
                seen.Add(item.InstanceName);
                var current = item.Sample;
                if (_gpuPrevious.TryGetValue(item.InstanceName, out var previous))
                {
                    sum += Math.Max(0, CounterSample.Calculate(previous, current));
                    any = true;
                }
                _gpuPrevious[item.InstanceName] = current;
            }
            // 終わったプロセスの分は覚えておかない
            foreach (var name in _gpuPrevious.Keys.Where(n => !seen.Contains(n)).ToList())
                _gpuPrevious.Remove(name);
            return any ? Math.Clamp(sum, 0, 100) : null;
        }
        catch (Exception)
        {
            // GPUカウンター非対応環境ではnullとして表示する。
            return null;
        }
    }

    private static float SafeNextValue(PerformanceCounter counter)
    {
        try { return counter.NextValue(); }
        catch (Exception) { return 0; }
    }

    private static string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var value = key?.GetValue("ProcessorNameString")?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        catch (Exception)
        {
            // レジストリを読めない環境では識別子へフォールバックする。
        }
        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "CPU名を取得できません";
    }

    private static string ReadGpuName()
    {
        var names = new List<string>();
        for (uint index = 0; ; index++)
        {
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, index, ref device, 0))
                break;
            if ((device.StateFlags & DisplayDeviceActive) == 0 ||
                (device.StateFlags & DisplayDeviceMirroringDriver) != 0 ||
                string.IsNullOrWhiteSpace(device.DeviceString))
                continue;
            if (!names.Contains(device.DeviceString, StringComparer.OrdinalIgnoreCase))
                names.Add(device.DeviceString);
        }
        return names.Count > 0 ? string.Join(" / ", names) : "GPU名を取得できません";
    }

    public void Dispose()
    {
        lock (_counterLock)
        {
            _cpuCounter?.Dispose();
            _diskCounter?.Dispose();
            _diskReadCounter?.Dispose();
            _diskWriteCounter?.Dispose();
            foreach (var counter in _vramCounters)
                counter.Dispose();
            _vramCounters.Clear();
            foreach (var counter in _networkReceiveCounters)
                counter.Dispose();
            foreach (var counter in _networkSendCounters)
                counter.Dispose();
            _networkReceiveCounters.Clear();
            _networkSendCounters.Clear();
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MemoryStatusEx
    {
        public uint Length = (uint)Marshal.SizeOf<MemoryStatusEx>();
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx buffer);

    private const int DisplayDeviceActive = 0x1;
    private const int DisplayDeviceMirroringDriver = 0x8;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint deviceNumber, ref DisplayDevice displayDevice, uint flags);
}
