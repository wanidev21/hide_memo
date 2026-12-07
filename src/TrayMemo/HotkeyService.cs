using System.Runtime.InteropServices;
using System.Windows.Interop;
using TrayMemo.Native;

namespace TrayMemo;

/// <summary>
/// 전역 단축키. 창을 띄우기 전에 EnsureHandle로 만든 HWND에 등록해야
/// 앱 시작 직후(창을 한 번도 안 연 상태)에도 동작한다.
/// </summary>
internal sealed class HotkeyService : IDisposable
{
    private const int HotkeyId = 0x4D01;
    private const uint VK_M = 0x4D;

    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;
    private readonly Action _onHotkey;
    private bool _registered;
    private bool _hooked;

    public HotkeyService(IntPtr hwnd, Action onHotkey)
    {
        _hwnd = hwnd;
        _onHotkey = onHotkey;
        _source = HwndSource.FromHwnd(hwnd) ?? throw new InvalidOperationException("HwndSource를 얻을 수 없습니다.");
    }

    public string DisplayName => "Ctrl+Alt+M";

    /// <summary>등록 실패 시 Win32 오류 코드를 돌려준다(크래시하지 않음).</summary>
    public bool TryRegister(out int win32Error)
    {
        // 훅 먼저 → 등록
        _source.AddHook(WndProc);
        _hooked = true;

        _registered = NativeMethods.RegisterHotKey(_hwnd, HotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, VK_M);
        win32Error = _registered ? 0 : Marshal.GetLastWin32Error();
        Log.Write(_registered ? "hotkey registered" : $"hotkey register failed: {win32Error}");
        return _registered;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            Log.Write("WM_HOTKEY");
            handled = true;
            _onHotkey();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        // 해제 → 훅 제거 순서
        if (_registered)
        {
            NativeMethods.UnregisterHotKey(_hwnd, HotkeyId);
            _registered = false;
        }
        if (_hooked)
        {
            _source.RemoveHook(WndProc);
            _hooked = false;
        }
    }
}
