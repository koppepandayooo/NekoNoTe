using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NekoNoTe.Recorder;

/// <summary>
/// ほかのアプリが前にある時でも、キーとマウスのボタン・ホイールを «Raw Input» で受け取る(専用のスレッドで)。
///
/// 前は低レベルフック(WH_MOUSE_LL / WH_KEYBOARD_LL)を UI スレッドで入れていた。フックは Windows が
/// «NekoNoTe が返事をするまで» マウスやキーの入力を止めて待つので、マウスを動かすたび(1 秒に数百〜数千回)
/// NekoNoTe を待つことになり、PC 全体が重く感じた。Raw Input は入力のコピーが後から届くだけで、
/// ほかのアプリの入力を待たせない。
///
/// Raw Input は «1 つのプロセスで、種類ごとに受け取る窓は 1 つ» なので、ここで 1 つにまとめて、
/// InputHook ごとに配る。
/// </summary>
internal static class RawInputListener
{
    public readonly record struct KeyEvent(int Vk, bool Down);
    public readonly record struct MouseEvent(ushort ButtonFlags, short WheelDelta);

    private static readonly object Gate = new();
    private static readonly List<Action<KeyEvent>> KeySubscribers = new();
    private static readonly List<Action<MouseEvent>> MouseSubscribers = new();
    private static Dispatcher? _dispatcher;
    private static HwndSource? _window;
    private static bool _keyboardOn, _mouseOn;

    public static void Subscribe(Action<KeyEvent> key, Action<MouseEvent>? mouse)
    {
        lock (Gate)
        {
            KeySubscribers.Add(key);
            if (mouse != null) MouseSubscribers.Add(mouse);
        }
        UpdateRegistration();
    }

    public static void Unsubscribe(Action<KeyEvent> key, Action<MouseEvent>? mouse)
    {
        lock (Gate)
        {
            KeySubscribers.Remove(key);
            if (mouse != null) MouseSubscribers.Remove(mouse);
        }
        UpdateRegistration();
    }

    /// <summary>受け取る人がいる種類だけ登録する(マウスは見る人がいない時は受け取らない)</summary>
    private static void UpdateRegistration()
    {
        bool wantKeys, wantMouse;
        lock (Gate)
        {
            wantKeys = KeySubscribers.Count > 0;
            wantMouse = MouseSubscribers.Count > 0;
        }
        var dispatcher = EnsureThread();
        dispatcher.Invoke(() =>
        {
            var hwnd = _window!.Handle;
            if (wantKeys != _keyboardOn) { Register(0x06, wantKeys ? hwnd : IntPtr.Zero, wantKeys); _keyboardOn = wantKeys; }
            if (wantMouse != _mouseOn) { Register(0x02, wantMouse ? hwnd : IntPtr.Zero, wantMouse); _mouseOn = wantMouse; }
        });
    }

    private static void Register(ushort usage, IntPtr hwnd, bool on)
    {
        var dev = new RAWINPUTDEVICE
        {
            UsagePage = 0x01,
            Usage = usage,
            Flags = on ? RIDEV_INPUTSINK : RIDEV_REMOVE,
            Target = hwnd,
        };
        RegisterRawInputDevices(new[] { dev }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    private static Dispatcher EnsureThread()
    {
        lock (Gate)
        {
            if (_dispatcher != null) return _dispatcher;
            using var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                // 入力を受け取るだけの見えない窓(メッセージ専用)
                var p = new HwndSourceParameters("NekoNoTe.RawInput") { ParentWindow = new IntPtr(-3), WindowStyle = 0 };
                _window = new HwndSource(p);
                _window.AddHook(WndProc);
                _dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "NekoNoTe raw input",
                Priority = ThreadPriority.AboveNormal,
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            return _dispatcher!;
        }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_INPUT) return IntPtr.Zero;
        uint size = 0;
        var headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size == 0 || size > 256) return IntPtr.Zero;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(lParam, RID_INPUT, buffer, ref size, headerSize) != size) return IntPtr.Zero;
            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
            var body = buffer + (int)headerSize;
            if (header.Type == RIM_TYPEKEYBOARD)
            {
                var kb = Marshal.PtrToStructure<RAWKEYBOARD>(body);
                if (kb.VKey is 0 or 0xFF) return IntPtr.Zero;
                var e = new KeyEvent(kb.VKey, (kb.Flags & RI_KEY_BREAK) == 0);
                Action<KeyEvent>[] subs;
                lock (Gate) subs = KeySubscribers.ToArray();
                foreach (var s in subs) s(e);
            }
            else if (header.Type == RIM_TYPEMOUSE)
            {
                // マウスを動かしただけ(ボタンもホイールも変わっていない)の時は何もしない
                var flags = (ushort)Marshal.ReadInt16(body, MouseButtonFlagsOffset);
                if (flags == 0) return IntPtr.Zero;
                var data = Marshal.ReadInt16(body, MouseButtonFlagsOffset + 2);
                var e = new MouseEvent(flags, data);
                Action<MouseEvent>[] subs;
                lock (Gate) subs = MouseSubscribers.ToArray();
                foreach (var s in subs) s(e);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return IntPtr.Zero;
    }

    // RAWMOUSE: usFlags(2) + 余白(2) + usButtonFlags(2) + usButtonData(2) + ...
    private const int MouseButtonFlagsOffset = 4;

    public const ushort RI_MOUSE_MIDDLE_DOWN = 0x0010, RI_MOUSE_MIDDLE_UP = 0x0020;
    public const ushort RI_MOUSE_BUTTON_4_DOWN = 0x0040, RI_MOUSE_BUTTON_4_UP = 0x0080;
    public const ushort RI_MOUSE_BUTTON_5_DOWN = 0x0100, RI_MOUSE_BUTTON_5_UP = 0x0200;
    public const ushort RI_MOUSE_WHEEL = 0x0400;

    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEMOUSE = 0, RIM_TYPEKEYBOARD = 1;
    private const ushort RI_KEY_BREAK = 1;
    private const uint RIDEV_REMOVE = 0x00000001, RIDEV_INPUTSINK = 0x00000100;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER { public uint Type, Size; public IntPtr Device, WParam; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWKEYBOARD { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, ExtraInformation; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data, ref uint size, uint headerSize);
}
