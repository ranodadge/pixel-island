using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace DynamicIsland;

/// <summary>CPU·메모리·네트워크 사용량과 배터리 상태. 네트워크 장치 목록 읽기가 느릴 수 있어서 Update는 화면 스레드 밖에서 부른다.</summary>
public static class SystemStats
{
    static ulong lastIdle, lastTotal;

    /// <summary>0~1. 직전에 읽은 뒤로 CPU가 일한 비율.</summary>
    public static double Cpu { get; private set; }
    /// <summary>0~1. 쓰고 있는 메모리 비율.</summary>
    public static double Memory { get; private set; }
    public static double MemoryUsedGb { get; private set; }
    public static double MemoryTotalGb { get; private set; }

    /// <summary>배터리가 있는 기기(노트북)인지.</summary>
    public static bool HasBattery { get; private set; }
    /// <summary>0~1.</summary>
    public static double Battery { get; private set; }
    /// <summary>전원 어댑터가 꽂혀 있는지.</summary>
    public static bool PluggedIn { get; private set; }

    /// <summary>초당 내려받기·올리기 바이트 수 (모든 실제 네트워크 장치 합계).</summary>
    public static double DownBps { get; private set; }
    public static double UpBps { get; private set; }
    static long lastRx = -1, lastTx;
    static long lastNetTick;

    public static void Update()
    {
        UpdateNetwork();
        if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
        {
            ulong total = kernel + user; // 커널 시간에는 쉬는 시간(idle)이 포함돼 있다
            if (lastTotal != 0 && total > lastTotal)
                Cpu = Math.Clamp(1.0 - (double)(idle - lastIdle) / (total - lastTotal), 0, 1);
            lastIdle = idle;
            lastTotal = total;
        }

        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref mem) && mem.TotalPhys > 0)
        {
            const double gb = 1024.0 * 1024 * 1024;
            MemoryTotalGb = mem.TotalPhys / gb;
            MemoryUsedGb = (mem.TotalPhys - mem.AvailPhys) / gb;
            Memory = Math.Clamp(MemoryUsedGb / MemoryTotalGb, 0, 1);
        }

        if (GetSystemPowerStatus(out var power))
        {
            const byte noBattery = 128, unknown = 255;
            HasBattery = (power.BatteryFlag & noBattery) == 0 && power.BatteryFlag != unknown && power.BatteryLifePercent != unknown;
            if (HasBattery) Battery = Math.Clamp(power.BatteryLifePercent / 100.0, 0, 1);
            PluggedIn = power.ACLineStatus == 1;
        }
    }

    static void UpdateNetwork()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = nic.GetIPStatistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }
        }
        catch { return; }
        long now = Environment.TickCount64;
        if (lastRx >= 0 && now > lastNetTick)
        {
            double sec = (now - lastNetTick) / 1000.0;
            DownBps = Math.Max(0, (rx - lastRx) / sec);
            UpBps = Math.Max(0, (tx - lastTx) / sec);
        }
        lastRx = rx;
        lastTx = tx;
        lastNetTick = now;
    }

    /// <summary>1.2M, 340K, 0K 처럼 짧게.</summary>
    public static string ShortRate(double bps) =>
        bps >= 1024 * 1024 * 10 ? $"{bps / 1024 / 1024:0}M" :
        bps >= 1024 * 1024 ? $"{bps / 1024 / 1024:0.0}M" :
        $"{bps / 1024:0}K";

    [DllImport("kernel32.dll")]
    static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
