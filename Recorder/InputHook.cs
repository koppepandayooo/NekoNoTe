using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NekoNoTe.Recorder;

/// <summary>
/// ゲームなど別のウィンドウが前にある時でも、キーとマウス(真ん中・サイドボタン・ホイール)を受け取る。
/// 受け取るだけで横取りはしない(ゲームにもそのまま届く)。UI スレッドで作ること(イベントも UI スレッドで呼ぶ)。
/// 中身は Raw Input(<see cref="RawInputListener"/>)。前の低レベルフックは、マウスを動かすたびに
/// Windows が NekoNoTe の返事を待つので、PC 全体が重くなっていた。
/// </summary>
public sealed class InputHook : IDisposable
{
    public const int VkMButton = 0x04, VkXButton1 = 0x05, VkXButton2 = 0x06;

    private readonly Action<RawInputListener.KeyEvent> _onKey;
    private readonly Action<RawInputListener.MouseEvent>? _onMouse;
    private readonly System.Windows.Threading.Dispatcher _ui;
    private readonly HashSet<int> _down = new();   // 入力のスレッドだけで触る
    private bool _disposed;

    /// <summary>キー(またはマウスのボタン)が押された。今押されているキー全部も渡す</summary>
    public event Action<int, IReadOnlyCollection<int>>? KeyDown;
    public event Action<int, IReadOnlyCollection<int>>? KeyUp;
    /// <summary>ホイール(上が +1、下が -1)。今押されているキーも渡す</summary>
    public event Action<int, IReadOnlyCollection<int>>? Wheel;

    public InputHook(bool mouse = true)
    {
        _ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _onKey = OnKey;
        _onMouse = mouse ? OnMouse : null;
        RawInputListener.Subscribe(_onKey, _onMouse);
    }

    /// <summary>入力のスレッドから、作った UI スレッドへ渡す</summary>
    private void Raise(Action<int, IReadOnlyCollection<int>>? handler, int value)
    {
        if (handler == null) return;
        var down = _down.ToArray();
        _ui.BeginInvoke(() => { if (!_disposed) handler(value, down); });
    }

    /// <summary>左右の区別をなくす(左 Shift も右 Shift も «Shift»)</summary>
    public static int Normalize(int vk) => vk switch
    {
        0xA0 or 0xA1 => 0x10,
        0xA2 or 0xA3 => 0x11,
        0xA4 or 0xA5 => 0x12,
        _ => vk,
    };

    public static bool IsModifier(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C;

    /// <summary>押されたキーが組み合わせと合っているか(余計な修飾キーが押されていたら別の組み合わせとみなす: Ctrl+R と R を区別する)</summary>
    public static bool Matches(List<int> combo, int vk, IReadOnlyCollection<int> down) =>
        combo.Count > 0 && combo.Contains(vk) && combo.All(down.Contains)
        && down.Where(IsModifier).All(combo.Contains);

    private void OnKey(RawInputListener.KeyEvent e)
    {
        var vk = Normalize(e.Vk);
        if (e.Down)
        {
            if (_down.Add(vk)) Raise(KeyDown, vk);   // 押しっぱなしのくり返しは無視
        }
        else if (_down.Remove(vk))
        {
            Raise(KeyUp, vk);
        }
    }

    private void OnMouse(RawInputListener.MouseEvent e)
    {
        var f = e.ButtonFlags;
        if ((f & RawInputListener.RI_MOUSE_WHEEL) != 0 && e.WheelDelta != 0) Raise(Wheel, e.WheelDelta > 0 ? 1 : -1);
        if ((f & RawInputListener.RI_MOUSE_MIDDLE_DOWN) != 0) Press(VkMButton);
        if ((f & RawInputListener.RI_MOUSE_MIDDLE_UP) != 0) _down.Remove(VkMButton);
        if ((f & RawInputListener.RI_MOUSE_BUTTON_4_DOWN) != 0) Press(VkXButton1);
        if ((f & RawInputListener.RI_MOUSE_BUTTON_4_UP) != 0) _down.Remove(VkXButton1);
        if ((f & RawInputListener.RI_MOUSE_BUTTON_5_DOWN) != 0) Press(VkXButton2);
        if ((f & RawInputListener.RI_MOUSE_BUTTON_5_UP) != 0) _down.Remove(VkXButton2);
    }

    private void Press(int vk)
    {
        _down.Add(vk);
        Raise(KeyDown, vk);
    }

    /// <summary>キーの組み合わせを «Ctrl + V» のような文字にする</summary>
    public static string Describe(IReadOnlyCollection<int> keys)
    {
        if (keys.Count == 0) return "なし";
        return string.Join(" + ", keys.OrderBy(k => IsModifier(k) ? 0 : 1).Select(Name));
    }

    public static string Name(int vk) => vk switch
    {
        0x10 => "Shift", 0x11 => "Ctrl", 0x12 => "Alt", 0x5B or 0x5C => "Win",
        VkMButton => "マウス中", VkXButton1 => "マウス戻る", VkXButton2 => "マウス進む",
        0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓",
        0x20 => "Space", 0x0D => "Enter", 0x1B => "Esc", 0x09 => "Tab", 0x08 => "BackSpace",
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => "テンキー" + (vk - 0x60),
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        _ => ((System.Windows.Forms.Keys)vk).ToString(),
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RawInputListener.Unsubscribe(_onKey, _onMouse);
    }
}
