using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DynamicIsland;

/// <summary>꽂혀 있는 USB 메모리·외장 디스크·SD 카드 하나.</summary>
public sealed record ExternalDrive(string Root, string Name, long Total, long Free)
{
    public string Letter => Root[..2];
    public string Title => $"{Name} ({Letter})";
}

/// <summary>
/// USB·외장 디스크를 찾고, "안전하게 꺼내기"를 한다.
/// 꺼내기는 탐색기에서 드라이브를 오른쪽 클릭해 "꺼내기"를 누르는 것과 같은 동작을 부른다
/// (쓰는 중인 파일이 있으면 윈도우가 막고 알려 준다).
/// </summary>
public static class DriveService
{
    [DllImport("kernel32.dll")] static extern uint GetLogicalDrives();

    /// <summary>드라이브 문자들이 꽂혀 있는지를 비트로 (A=1, B=2, C=4 …). 아주 가벼워서 1초마다 불러도 된다.</summary>
    public static uint Mask() => GetLogicalDrives();

    /// <summary>개발·확인용: 환경 변수 DYNAMICISLAND_TEST_DRIVE=X 이면 X: 드라이브도 외장으로 친다.</summary>
    static readonly string? TestLetter = Environment.GetEnvironmentVariable("DYNAMICISLAND_TEST_DRIVE") is { Length: > 0 } t ? t[..1].ToUpperInvariant() : null;

    public static List<ExternalDrive> List()
    {
        var list = new List<ExternalDrive>();
        string system = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (string.Equals(d.Name, system, StringComparison.OrdinalIgnoreCase)) continue;
                bool test = TestLetter != null && d.Name.StartsWith(TestLetter, StringComparison.OrdinalIgnoreCase);
                bool external = test || d.DriveType == DriveType.Removable ||
                                (d.DriveType == DriveType.Fixed && IsExternalBus(d.Name[..2]));
                if (!external || !d.IsReady) continue;
                string label = d.VolumeLabel;
                if (string.IsNullOrWhiteSpace(label)) label = d.DriveType == DriveType.Removable ? "USB 드라이브" : "외장 디스크";
                list.Add(new ExternalDrive(d.Name, label, d.TotalSize, d.AvailableFreeSpace));
            }
            catch { } // 읽는 중에 뽑힌 드라이브 등
        }
        return list;
    }

    // ── 고정 디스크처럼 보이지만 실제로는 USB·SD·IEEE1394로 붙은 외장 디스크인지 ──

    [StructLayout(LayoutKind.Sequential)]
    struct STORAGE_PROPERTY_QUERY { public int PropertyId, QueryType; public byte Extra; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref STORAGE_PROPERTY_QUERY input, int inSize, byte[] output, int outSize, out int returned, IntPtr overlapped);

    static bool IsExternalBus(string letter)
    {
        try
        {
            // 읽기·쓰기 권한 없이(0) 열면 관리자가 아니어도 장치 정보를 물어볼 수 있다
            using var h = CreateFile(@"\\.\" + letter, 0, 3 /* 읽기·쓰기 공유 */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
            if (h.IsInvalid) return false;
            var query = new STORAGE_PROPERTY_QUERY(); // StorageDeviceProperty, PropertyStandardQuery
            var buffer = new byte[1024];
            if (!DeviceIoControl(h, 0x2D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, ref query, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(), buffer, buffer.Length, out int got, IntPtr.Zero) || got < 32)
                return false;
            int bus = BitConverter.ToInt32(buffer, 28); // STORAGE_DEVICE_DESCRIPTOR.BusType
            return bus is 4 /* 1394 */ or 7 /* USB */ or 12 /* SD */ or 13 /* MMC */;
        }
        catch { return false; }
    }

    // ───────────────────────── 꺼내기 ─────────────────────────

    /// <summary>
    /// 탐색기의 "꺼내기"를 부르고, 드라이브가 실제로 사라질 때까지 최대 8초 기다린다.
    /// 사라지면 true (이제 뽑아도 된다), 아니면 false (쓰는 중인 파일이 있거나 꺼낼 수 없는 장치).
    /// </summary>
    public static async Task<bool> EjectAsync(string root)
    {
        var invoked = RunSta(() =>
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return false;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic? folder = shell.NameSpace(17); // 내 PC
                dynamic? item = folder?.ParseName(root);
                if (item == null) return false;
                foreach (dynamic verb in item.Verbs())
                {
                    string name = ((string)verb.Name ?? "").Replace("&", "");
                    if (name.Contains("꺼내기") || name.Contains("Eject", StringComparison.OrdinalIgnoreCase))
                    {
                        verb.DoIt();
                        return true;
                    }
                }
                item.InvokeVerb("Eject");
                return true;
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        });
        // 탐색기 명령이 늦게 돌아올 때도 있어서, 기다리는 동안 드라이브가 사라졌는지 같이 본다 (최대 10초)
        int bit = 1 << (char.ToUpperInvariant(root[0]) - 'A');
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            if ((Mask() & bit) == 0) return true;
            if (invoked.IsCompleted && !invoked.Result) return false;
        }
        return false;
    }

    static Task<bool> RunSta(Func<bool> work)
    {
        var done = new TaskCompletionSource<bool>();
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { App.Log(ex); done.SetResult(false); }
        }) { IsBackground = true, Name = "eject" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    public static string Size(long bytes) =>
        bytes >= 1L << 40 ? $"{bytes / (double)(1L << 40):0.#}TB"
        : bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#}GB"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0}MB"
        : $"{Math.Max(1, bytes / 1024)}KB";
}
