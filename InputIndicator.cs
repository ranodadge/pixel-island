using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace DynamicIsland;

/// <summary>
/// 한/영 키나 Caps Lock을 누르는 순간을 알아채서, 지금 입력 상태(한글/영어, Caps Lock 켜짐/꺼짐)를 알려 준다.
/// 키보드 전체를 지켜보는 저수준 훅을 쓰지만, 이 두 키가 눌렸는지만 보고 다른 키 입력은 읽지도 저장하지도 않는다.
/// 훅은 전용 스레드에서 돌려서 화면이 바빠도 다른 앱의 키 입력이 느려지지 않게 한다.
/// </summary>
public sealed class InputIndicator
{
    public enum State { Korean, English, CapsOn, CapsOff }

    const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104, WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105, WM_QUIT = 0x12;
    const int VK_HANGUL = 0x15, VK_CAPITAL = 0x14;

    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    HookProc? proc; // 가비지 수집되지 않게 들고 있는다
    IntPtr hook;
    uint threadId;
    bool capsHeld, hangulHeld;

    public event Action<State>? Changed;

    public void Start()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "keyboard-indicator" };
        thread.Start();
    }

    public void Stop()
    {
        if (threadId != 0) PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    void Run()
    {
        try
        {
            threadId = GetCurrentThreadId();
            proc = OnKey;
            hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) return;
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex) { App.Log(ex); }
        finally
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        }
    }

    IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int vk = Marshal.ReadInt32(lParam);
            int msg = wParam.ToInt32();
            bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN, up = msg is WM_KEYUP or WM_SYSKEYUP;
            // 누르고 있으면 같은 키가 계속 들어오므로 처음 눌린 순간만 본다
            if (vk == VK_CAPITAL)
            {
                if (down && !capsHeld) { capsHeld = true; Report(true); }
                else if (up) capsHeld = false;
            }
            else if (vk == VK_HANGUL)
            {
                // 한/영 키는 떼는 신호가 오지 않는 키보드도 있어서, 오래 지나면 새로 누른 것으로 본다
                if (down && (!hangulHeld || Environment.TickCount64 - hangulAt > 400)) { hangulHeld = true; hangulAt = Environment.TickCount64; Report(false); }
                else if (up) hangulHeld = false;
            }
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    long hangulAt;

    /// <summary>키가 실제로 처리된 뒤에 상태를 읽어야 하므로 잠깐 기다렸다가 다른 스레드에서 읽는다.</summary>
    void Report(bool caps) => ThreadPool.QueueUserWorkItem(_ =>
    {
        Thread.Sleep(caps ? 60 : 140);
        State? state = caps ? ((GetKeyState(VK_CAPITAL) & 1) != 0 ? State.CapsOn : State.CapsOff) : ReadHangul();
        if (state is State s) ui.BeginInvoke(() => Changed?.Invoke(s));
    });

    /// <summary>지금 입력하는 창이 한국어 입력기에서 한글 모드인지. 한국어 입력기가 아니면 null.</summary>
    public static State? ReadHangul()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return null;
            uint tid = GetWindowThreadProcessId(fg, out _);
            long layout = GetKeyboardLayout(tid).ToInt64();
            if ((layout & 0xFFFF) != 0x0412) return null; // 한국어 키보드가 아님

            var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
            IntPtr focus = GetGUIThreadInfo(tid, ref info) && info.hwndFocus != IntPtr.Zero ? info.hwndFocus : fg;
            IntPtr ime = ImmGetDefaultIMEWnd(focus);
            if (ime == IntPtr.Zero) return null;
            const uint WM_IME_CONTROL = 0x283, SMTO_ABORTIFHUNG = 2;
            if (SendMessageTimeout(ime, WM_IME_CONTROL, new IntPtr(0x5 /* IMC_GETOPENSTATUS */), IntPtr.Zero, SMTO_ABORTIFHUNG, 200, out var open) == IntPtr.Zero) return null;
            if (open == IntPtr.Zero) return State.English;
            if (SendMessageTimeout(ime, WM_IME_CONTROL, new IntPtr(0x1 /* IMC_GETCONVERSIONMODE */), IntPtr.Zero, SMTO_ABORTIFHUNG, 200, out var mode) == IntPtr.Zero) return null;
            return (mode.ToInt64() & 1) != 0 ? State.Korean : State.English;
        }
        catch { return null; }
    }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public RECT rcCaret;
    }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
    [DllImport("imm32.dll")] static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
