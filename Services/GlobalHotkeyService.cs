using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FlashNote.Services;

public class GlobalHotkeyService
{
    private const int HOTKEY_ID = 9000;
    private IntPtr _windowHandle;
    private HwndSource? _source;
    private Action? _onHotkeyPressed;

    private const uint MOD_SHIFT = 0x0004; 
    private const uint VK_SPACE = 0x20;    

    public bool Register(Window window, Action action)
    {
        _onHotkeyPressed = action;
        var helper = new WindowInteropHelper(window);
        _windowHandle = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_windowHandle);
        _source?.AddHook(HwndHook);
        return NativeMethods.RegisterHotKey(_windowHandle, HOTKEY_ID, MOD_SHIFT, VK_SPACE);
    }

    public void Unregister()
    {
        if (_windowHandle != IntPtr.Zero)
        {
            NativeMethods.UnregisterHotKey(_windowHandle, HOTKEY_ID);
            _source?.RemoveHook(HwndHook);
            _source = null;
            _windowHandle = IntPtr.Zero;
        }
    }

    private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
        {
            _onHotkeyPressed?.Invoke();
            handled = true;
        }
        return IntPtr.Zero;
    }
}
