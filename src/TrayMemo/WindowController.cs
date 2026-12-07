using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using TrayMemo.Native;

namespace TrayMemo;

/// <summary>
/// 메모 창 표시 상태의 단일 관리자. 모든 호출은 UI Dispatcher 스레드에서 한다.
/// </summary>
internal sealed class WindowController
{
    private enum MonitorBasis { Cursor, ForegroundWindow }

    /// <summary>
    /// Deactivated가 트레이 MouseDown보다 먼저 오는 경우를 위한 연결 창.
    /// "작업표시줄 위에서 왼쪽 버튼이 눌린 채로" 창이 비활성화된 직후에만 적용되므로
    /// 다른 앱을 클릭해 숨긴 뒤 트레이로 다시 여는 정상 입력은 막지 않는다.
    /// 판정은 MouseDown 시점에 하므로 아이콘을 길게 눌렀다 놓아도 영향이 없다.
    /// 실제 이벤트 순서 계측(--trace) 후 값/방식을 확정한다(CLAUDE.md 참고).
    /// </summary>
    private const long TaskbarHideGraceMs = 400;

    private static readonly HashSet<string> TaskbarClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd",                         // 주 작업표시줄
        "Shell_SecondaryTrayWnd",                // 보조 모니터 작업표시줄
        "NotifyIconOverflowWindow",              // Windows 10 숨겨진 아이콘(^)
        "TopLevelWindowForOverflowXamlIsland",   // Windows 11 숨겨진 아이콘(^)
    };

    private readonly MemoWindow _window;
    private readonly MemoStore _store;
    private readonly IntPtr _hwnd;

    private bool _activatedSinceShow;
    private bool _exiting;
    private long _taskbarHideTick = long.MinValue / 2;
    private bool? _trayHideIntent; // MouseDown에서 결정, Click에서 소비

    public WindowController(MemoWindow window, MemoStore store, IntPtr hwnd)
    {
        _window = window;
        _store = store;
        _hwnd = hwnd;

        _window.Activated += OnActivated;
        _window.Deactivated += OnDeactivated;
        _window.Closing += OnClosing;
        _window.HideRequested += Hide;
        _window.Editor.TextChanged += (_, _) => _store.Submit(_window.Editor.Text);
        _store.StateChanged += _ => _window.Dispatcher.BeginInvoke(UpdateStatus);
        UpdateStatus();
    }

    // ───────── 진입점 ─────────

    public void OnTrayMouseDown()
    {
        long sinceTaskbarHide = Environment.TickCount64 - _taskbarHideTick;
        _trayHideIntent = _window.IsVisible || sinceTaskbarHide < TaskbarHideGraceMs;
        Log.Write($"tray MouseDown visible={_window.IsVisible} sinceTaskbarHide={sinceTaskbarHide}ms → hideIntent={_trayHideIntent}");
    }

    public void OnTrayLeftClick()
    {
        // MouseDown을 못 받은 경우(이론상 없음) 현재 상태로 판단
        bool hideIntent = _trayHideIntent ?? _window.IsVisible;
        _trayHideIntent = null;
        _taskbarHideTick = long.MinValue / 2;
        Log.Write($"tray Click hideIntent={hideIntent}");

        if (hideIntent) Hide();
        else Show(MonitorBasis.Cursor);
    }

    public void ToggleFromHotkey()
    {
        // 활성화가 거부돼 비활성인 채로 보이는 창도 단축키로 숨길 수 있어야 한다
        if (_window.IsVisible) Hide();
        else Show(MonitorBasis.ForegroundWindow);
    }

    public void ShowFromMenu() => Show(MonitorBasis.Cursor);

    public void ShowFromSecondInstance() => Show(MonitorBasis.Cursor);

    public void PrepareExit() => _exiting = true;

    // ───────── 표시 / 숨김 ─────────

    private void Show(MonitorBasis basis)
    {
        if (_exiting) return;

        if (!_window.IsVisible)
        {
            IntPtr monitor = PickMonitor(basis);
            _activatedSinceShow = false;
            Place(monitor);      // 숨긴 상태에서 먼저 옮겨 깜빡임 방지
            _window.Show();
            Place(monitor);      // 모니터 DPI가 달라 WM_DPICHANGED로 크기가 바뀐 경우 재계산
        }

        _window.Activate();
        if (!NativeMethods.SetForegroundWindow(_hwnd))
            Log.Write("SetForegroundWindow refused");
        Log.Write($"show basis={basis} active={_window.IsActive}");
    }

    public void Hide()
    {
        if (!_window.IsVisible) return;
        _window.Hide();
        bool ok = _store.FlushNow();
        Log.Write($"hide (flush ok={ok})");
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        _activatedSinceShow = true;
        // 활성화가 실제로 된 뒤에 입력 포커스
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, _window.FocusEditor);
        Log.Write("Activated");
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (_exiting || !_window.IsVisible) return;

        // 활성화된 적 없는 창(포그라운드 거부)은 숨기지 않는다 — 클릭해서 쓸 수 있게
        if (!_activatedSinceShow)
        {
            Log.Write("Deactivated ignored (never activated)");
            return;
        }

        bool taskbar = IsTaskbarInteraction(out string detail);
        if (taskbar) _taskbarHideTick = Environment.TickCount64;
        Log.Write($"Deactivated → hide (taskbar={taskbar}; {detail})");
        Hide();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true; // X / Alt+F4는 종료가 아니라 숨김
        Hide();
    }

    private void UpdateStatus()
    {
        switch (_store.State)
        {
            case SaveState.Blocked:
                _window.SetStatus($"읽기 전용 — {_store.BlockReason}", isProblem: true);
                break;
            case SaveState.Failed:
                _window.SetStatus($"저장 실패 — 계속 입력하면 다시 시도합니다 ({_store.LastError})", isProblem: true);
                break;
            case SaveState.Pending:
                _window.SetStatus("저장 중…", isProblem: false);
                break;
            default:
                _window.SetStatus("", isProblem: false);
                break;
        }
    }

    // ───────── 위치 ─────────

    private static IntPtr PickMonitor(MonitorBasis basis)
    {
        if (basis == MonitorBasis.ForegroundWindow)
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            IntPtr mon = fg == IntPtr.Zero ? IntPtr.Zero : NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONULL);
            if (mon != IntPtr.Zero) return mon;
        }
        else if (NativeMethods.GetCursorPos(out var pt))
        {
            IntPtr mon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONULL);
            if (mon != IntPtr.Zero) return mon;
        }
        return NativeMethods.MonitorFromPoint(default, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
    }

    private void Place(IntPtr monitor)
    {
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref mi))
        {
            Log.Write("GetMonitorInfo failed");
            return;
        }
        if (NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint dpi, out _) != 0)
            dpi = 96;

        var monitorRect = NativeMethods.ToPixelRect(mi.rcMonitor);
        var workArea = NativeMethods.ToPixelRect(mi.rcWork);
        var edge = WindowPlacement.ResolveEdge(monitorRect, GetTaskbar(out var reported), reported);

        double dipW = _window.ActualWidth > 0 ? _window.ActualWidth : _window.Width;
        double dipH = _window.ActualHeight > 0 ? _window.ActualHeight : _window.Height;
        var rect = WindowPlacement.Compute(workArea, edge,
            WindowPlacement.DipToPixels(dipW, dpi),
            WindowPlacement.DipToPixels(dipH, dpi),
            WindowPlacement.DipToPixels(8, dpi));

        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        Log.Write($"place work={workArea} edge={edge} dpi={dpi} → {rect}");
    }

    private static PixelRect? GetTaskbar(out TaskbarEdge edge)
    {
        var abd = new NativeMethods.APPBARDATA { cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>() };
        edge = TaskbarEdge.Unknown;
        if (NativeMethods.SHAppBarMessage(NativeMethods.ABM_GETTASKBARPOS, ref abd) == UIntPtr.Zero)
            return null;

        edge = abd.uEdge switch
        {
            NativeMethods.ABE_LEFT => TaskbarEdge.Left,
            NativeMethods.ABE_TOP => TaskbarEdge.Top,
            NativeMethods.ABE_RIGHT => TaskbarEdge.Right,
            NativeMethods.ABE_BOTTOM => TaskbarEdge.Bottom,
            _ => TaskbarEdge.Unknown,
        };
        return NativeMethods.ToPixelRect(abd.rc);
    }

    // ───────── 작업표시줄 클릭 판정 ─────────

    private static bool IsTaskbarInteraction(out string detail)
    {
        string fgClass = NativeMethods.GetClassNameOf(
            NativeMethods.GetAncestor(NativeMethods.GetForegroundWindow(), NativeMethods.GA_ROOT));
        string cursorClass = "";
        if (NativeMethods.GetCursorPos(out var pt))
        {
            cursorClass = NativeMethods.GetClassNameOf(
                NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(pt), NativeMethods.GA_ROOT));
        }
        bool leftDown = NativeMethods.IsLeftButtonDown();
        detail = $"fg={fgClass} cursor={cursorClass} lbutton={leftDown}";
        return leftDown && (TaskbarClasses.Contains(fgClass) || TaskbarClasses.Contains(cursorClass));
    }
}
