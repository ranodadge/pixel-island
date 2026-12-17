using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DynamicIsland;

/// <summary>
/// 제어 센터의 빠른 설정: 다크 모드, 야간 조명, 방해 금지, 전원 모드.
/// 모두 윈도우 설정 앱의 같은 스위치를 바꾸는 것과 같고, 관리자 권한은 필요 없다.
/// 바꾸지 못하면 false를 돌려주고, 부르는 쪽에서 윈도우 설정 화면을 열어 준다.
/// </summary>
public static class QuickSettings
{
    // ───────────────────────── 다크 모드 ─────────────────────────

    const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool DarkMode
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
                return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }
    }

    /// <summary>앱과 윈도우(작업 표시줄·시작 메뉴)를 함께 어둡게/밝게 — 설정 > 개인 설정 > 색 > "모드 선택"과 같다.</summary>
    public static bool SetDarkMode(bool dark)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(PersonalizeKey);
            k.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            k.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
        }
        catch (Exception ex) { App.Log(ex); return false; }
        // 열려 있는 앱들에 "색 설정이 바뀌었다"고 알린다 (응답 없는 창은 기다리지 않는다)
        Task.Run(() =>
        {
            try { SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 300, out _); } catch { }
        });
        return true;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    // ───────────────────────── 야간 조명 ─────────────────────────

    // 윈도우가 야간 조명 켜짐/꺼짐을 적어 두는 곳. 공식 API가 없어 설정 앱과 같은 값을 직접 고친다.
    // 모양이 예상과 다르면(윈도우 버전이 달라졌으면) 건드리지 않고 false를 돌려준다.
    const string NightLightKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\" +
        @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    static byte[]? NightLightData()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(NightLightKey);
            return k?.GetValue("Data") as byte[];
        }
        catch { return null; }
    }

    static bool Header(byte[] d) =>
        d.Length >= 27 && d[0] == 0x43 && d[1] == 0x42 && d[2] == 0x01 && d[3] == 0x00 &&
        d[19] == 0x43 && d[20] == 0x42 && d[21] == 0x01 && d[22] == 0x00;

    static bool IsOn(byte[] d) => d[18] == 0x15 && d[23] == 0x10 && d[24] == 0x00;
    static bool IsOff(byte[] d) => d[18] == 0x13;

    /// <summary>켜져 있으면 true, 꺼져 있으면 false, 읽을 수 없으면 null.</summary>
    public static bool? NightLight
    {
        get
        {
            var d = NightLightData();
            if (d == null || !Header(d)) return null;
            return IsOn(d) ? true : IsOff(d) ? false : null;
        }
    }

    public static bool SetNightLight(bool on)
    {
        var d = NightLightData();
        if (d == null || !Header(d)) return false;
        byte[] next;
        if (on)
        {
            if (IsOn(d)) return true;
            if (!IsOff(d)) return false;
            next = new byte[d.Length + 2];
            Array.Copy(d, 0, next, 0, 23);
            Array.Copy(d, 23, next, 25, d.Length - 23);
            next[18] = 0x15;
            next[23] = 0x10;
            next[24] = 0x00;
        }
        else
        {
            if (IsOff(d)) return true;
            if (!IsOn(d)) return false;
            next = new byte[d.Length - 2];
            Array.Copy(d, 0, next, 0, 23);
            Array.Copy(d, 25, next, 23, d.Length - 25);
            next[18] = 0x13;
        }
        // 바뀐 시각(앞쪽 타임스탬프)을 조금 올려 줘야 윈도우가 새 값으로 알아본다
        for (int i = 10; i < 15; i++)
            if (next[i] != 0xFF) { next[i]++; break; }
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(NightLightKey, true);
            if (k == null) return false;
            k.SetValue("Data", next, RegistryValueKind.Binary);
            return true;
        }
        catch (Exception ex) { App.Log(ex); return false; }
    }

    // ───────────────────────── 방해 금지 ─────────────────────────

    // 알림 센터의 "방해 금지"(집중 지원)는 문서에 없는 윈도우 COM 개체(QuietHoursSettings)로 바꾼다.
    // 상태는 윈도우가 바뀔 때마다 알리는 값(WNF)으로 가볍게 읽는다: 0 꺼짐, 1 우선 순위만, 2 알람만.
    const string OffProfile = "Microsoft.QuietHoursProfile.Unrestricted";
    const string PriorityProfile = "Microsoft.QuietHoursProfile.PriorityOnly";

    [ComImport, Guid("6bff4732-81ec-4ffb-ae67-b6c1bc29631f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IQuietHoursSettings
    {
        [return: MarshalAs(UnmanagedType.LPWStr)] string get_UserSelectedProfile();
        void put_UserSelectedProfile([MarshalAs(UnmanagedType.LPWStr)] string id);
    }

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr obj);

    [DllImport("ntdll.dll")]
    static extern int NtQueryWnfStateData(ref ulong name, IntPtr type, IntPtr scope, out uint stamp, out uint buffer, ref uint size);

    /// <summary>방해 금지(우선 순위만/알람만)가 켜져 있는지.</summary>
    public static bool DoNotDisturb
    {
        get
        {
            try
            {
                ulong name = 0x0D83063EA3BF1C75; // WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED
                uint size = 4;
                return NtQueryWnfStateData(ref name, IntPtr.Zero, IntPtr.Zero, out _, out uint level, ref size) == 0 && level != 0;
            }
            catch { return false; }
        }
    }

    public static bool SetDoNotDisturb(bool on)
    {
        // 다른 프로세스에 있는 개체라 어느 스레드에서 불러도 되지만, 혹시 오래 걸려도 화면이 멈추지 않게 따로 돌린다
        var task = Task.Run(() =>
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                var clsid = new Guid("f53321fa-34f8-4b7f-b9a3-361877cb94cf");
                var iid = typeof(IQuietHoursSettings).GUID;
                if (CoCreateInstance(ref clsid, IntPtr.Zero, 4 /* CLSCTX_LOCAL_SERVER */, ref iid, out p) != 0 || p == IntPtr.Zero) return false;
                var settings = (IQuietHoursSettings)Marshal.GetObjectForIUnknown(p);
                settings.put_UserSelectedProfile(on ? PriorityProfile : OffProfile);
                Marshal.ReleaseComObject(settings);
                return true;
            }
            catch (Exception ex) { App.Log(ex); return false; }
            finally { if (p != IntPtr.Zero) Marshal.Release(p); }
        });
        return task.Wait(3000) && task.Result;
    }

    // ───────────────────────── 전원 모드 ─────────────────────────

    // 설정 > 시스템 > 전원 > "전원 모드"와 같은 값 (전원 관리 옵션이 '균형 조정'일 때만 바꿀 수 있다)
    public static readonly Guid Efficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid Balanced = Guid.Empty;
    public static readonly Guid Performance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    [DllImport("powrprof.dll")] static extern uint PowerGetEffectiveOverlayScheme(out Guid scheme);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveOverlayScheme(Guid scheme);

    public static Guid? PowerMode
    {
        get
        {
            try { return PowerGetEffectiveOverlayScheme(out var g) == 0 ? g : null; }
            catch { return null; }
        }
    }

    public static bool SetPowerMode(Guid mode)
    {
        try { return PowerSetActiveOverlayScheme(mode) == 0; }
        catch (Exception ex) { App.Log(ex); return false; }
    }

    public static string PowerModeName(Guid? mode) =>
        mode == Efficiency ? "절약" : mode == Performance ? "성능" : mode == Balanced ? "균형" : "전원";
}
