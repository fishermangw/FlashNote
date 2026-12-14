using System;
using System.Windows;
using System.Windows.Interop;

namespace FlashNote.Services;

public sealed class GlobalHotkeyService
{
    private const int FirstId = 9000;
    private const uint NoRepeat = 0x4000;
    private HwndSource? _source;
    private Action? _onHotkeyPressed;
    private int _id;
    private (uint Modifiers, uint Key) _current;

    public static bool IsValidShortcut(string? shortcut) => TryParse(shortcut, out _);

    private static bool TryParse(string? shortcut, out (uint Modifiers, uint Key) result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(shortcut)) return false;
        var parts = shortcut.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || parts.Length > 4) return false;

        uint modifiers = 0;
        foreach (var part in parts[..^1])
        {
            uint flag = part.ToUpperInvariant() switch
            {
                "ALT" => 1,
                "CTRL" or "CONTROL" => 2,
                "SHIFT" => 4,
                _ => 0
            };
            if (flag == 0 || (modifiers & flag) != 0) return false;
            modifiers |= flag;
        }

        var name = parts[^1].ToUpperInvariant();
        uint key = name switch
        {
            "SPACE" => 0x20,
            { Length: 1 } when name[0] is >= 'A' and <= 'Z' or >= '0' and <= '9' => name[0],
            _ => 0
        };
        if (key == 0 || (modifiers == 4 && key != 0x20)) return false;
        result = (modifiers, key);
        return true;
    }

    public bool Register(Window window, Action action, string shortcut = "Shift+Space")
    {
        if (!TryParse(shortcut, out var next)) return false;
        var handle = new WindowInteropHelper(window).EnsureHandle();
        var source = HwndSource.FromHwnd(handle);
        if (source == null) return false;
        if (_source == source && next == _current)
        {
            _onHotkeyPressed = action;
            return true;
        }

        // 先注册新组合，失败时保留原快捷键。
        var nextId = _id == FirstId ? FirstId + 1 : FirstId;
        if (!NativeMethods.RegisterHotKey(handle, nextId, next.Modifiers | NoRepeat, next.Key))
            return false;

        Unregister();
        _id = nextId;
        _current = next;
        _onHotkeyPressed = action;
        _source = source;
        _source.AddHook(HwndHook);
        return true;
    }

    public void Unregister()
    {
        if (_source is { IsDisposed: false })
        {
            NativeMethods.UnregisterHotKey(_source.Handle, _id);
            _source.RemoveHook(HwndHook);
        }
        _source = null;
        _onHotkeyPressed = null;
    }

    private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == _id)
        {
            _onHotkeyPressed?.Invoke();
            handled = true;
        }
        return IntPtr.Zero;
    }
}
