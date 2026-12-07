using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TrayMemo.Native;

namespace TrayMemo;

public partial class App : Application
{
    private const string MutexName = @"Local\TrayMemo_SingleInstance";
    private const string ShowEventName = @"Local\TrayMemo_ShowRequest";

    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private readonly ManualResetEvent _stopListening = new(false);
    private Thread? _listener;

    private MemoStore? _store;
    private MemoWindow? _window;
    private WindowController? _controller;
    private TrayIconService? _tray;
    private HotkeyService? _hotkey;
    private bool _cleanedUp;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ConfigureTrace(e.Args);

        // 단일 인스턴스 판정은 저장소를 열기 전에
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            Log.Write("second instance → signal existing");
            SignalExistingInstance();
            _mutex.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }
        _ownsMutex = true;
        // 이 이벤트는 신호 상태를 유지하므로, 리스너가 뜨기 전에 온 요청도 나중에 처리된다
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _store = new MemoStore(MemoStore.DefaultDirectory);
        var load = _store.Load();

        _window = new MemoWindow();
        _window.LoadText(load.Text, readOnly: _store.IsWriteBlocked);
        // 창을 띄우지 않고 HWND만 먼저 만든다 → 첫 표시 전에도 단축키 동작
        IntPtr hwnd = new WindowInteropHelper(_window).EnsureHandle();

        _controller = new WindowController(_window, _store, hwnd);
        var startup = new StartupRegistration();
        string? exePath = GetLaunchableExePath();
        if (exePath is not null) startup.RepairIfMoved(exePath);
        _tray = new TrayIconService(_controller, RequestExit, startup, exePath);
        _hotkey = new HotkeyService(hwnd, _controller.ToggleFromHotkey);

        var notices = new List<string>();
        if (load.Notice is not null) notices.Add(load.Notice);
        if (!_hotkey.TryRegister(out int err))
            notices.Add($"{_hotkey.DisplayName}를 다른 프로그램이 사용 중입니다(오류 {err}). 트레이 아이콘을 클릭해 메모를 여세요.");

        if (notices.Count > 0)
            _tray.ShowNotice("TrayMemo", string.Join("\n", notices), isError: true);

        SessionEnding += (_, _) =>
        {
            // 로그오프/재부팅: 제한 시간 안에 최종 저장 후, HWND가 살아 있을 때 정리(단축키 해제 등)
            bool ok = _store.FlushNow(TimeSpan.FromSeconds(3));
            Log.Write($"SessionEnding flush ok={ok}");
            Cleanup(flushTimeout: TimeSpan.FromSeconds(1));
        };

        StartShowRequestListener();
        Log.Write("started");
    }

    /// <summary>트레이 메뉴 → 종료. 최신 메모 저장을 확인한 뒤에만 종료한다.</summary>
    private void RequestExit()
    {
        if (_store is null || _cleanedUp) return;

        while (!_store.FlushNow())
        {
            var answer = MessageBox.Show(
                $"메모를 저장하지 못했습니다.\n{_store.LastError}\n\n" +
                "[예] 다시 시도\n[아니요] 저장하지 않고 종료\n[취소] 종료하지 않음",
                "TrayMemo", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes) continue;
            if (answer == MessageBoxResult.No) break;
            return;
        }

        Cleanup();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 세션 종료 등 다른 경로의 종료에서도 트레이 아이콘을 반드시 정리
        Cleanup();
        base.OnExit(e);
    }

    private void Cleanup(TimeSpan? flushTimeout = null)
    {
        if (_cleanedUp) return;
        _cleanedUp = true;

        _controller?.PrepareExit();
        _store?.FlushNow(flushTimeout ?? TimeSpan.FromSeconds(3));
        _hotkey?.Dispose();        // 단축키 해제 → 훅 제거 (HWND 파괴 전)
        _tray?.Dispose();          // 유령 아이콘 방지
        _window?.Close();          // HWND 정리
        _store?.Dispose();         // 잠금 해제는 마지막 쓰기 후

        // 리스너가 끝난 것을 확인한 뒤에 대기 핸들을 폐기(폐기된 핸들로 WaitAny → 예외 방지)
        _stopListening.Set();
        if (_listener is { } t && !t.Join(TimeSpan.FromSeconds(1)))
            Log.Write("listener did not stop in time");
        else
            _showEvent?.Dispose();
        if (_ownsMutex)
        {
            _mutex?.ReleaseMutex();
            _ownsMutex = false;
        }
        _mutex?.Dispose();
        Log.Write("cleaned up");
    }

    private void StartShowRequestListener()
    {
        var showEvent = _showEvent!;
        _listener = new Thread(() =>
        {
            var handles = new WaitHandle[] { _stopListening, showEvent };
            while (WaitHandle.WaitAny(handles) == 1)
            {
                Log.Write("show request from second instance");
                Dispatcher.BeginInvoke(() => _controller?.ShowFromSecondInstance());
            }
        })
        {
            IsBackground = true,
            Name = "TrayMemo show-request listener",
        };
        _listener.Start();
    }

    private static void SignalExistingInstance()
    {
        // 지금 포그라운드인 이 프로세스가 기존 인스턴스에 포그라운드 권한을 넘긴다
        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);

        // 기존 인스턴스가 이벤트를 만들기 전일 수 있으므로 잠시 재시도
        var deadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(100);
            }
        }
        Log.Write("existing instance did not respond");
    }

    /// <summary>
    /// 시작 프로그램에 등록할 수 있는 exe 경로. `dotnet TrayMemo.dll`로 실행되면
    /// ProcessPath가 dotnet.exe이므로 등록하면 안 된다 → null.
    /// </summary>
    private static string? GetLaunchableExePath()
    {
        string? path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path)) return null;
        return Path.GetFileName(path).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    private static void ConfigureTrace(string[] args)
    {
        bool enabled = args.Contains("--trace", StringComparer.OrdinalIgnoreCase)
                       || Environment.GetEnvironmentVariable("TRAYMEMO_TRACE") == "1";
        if (!enabled) return;
        Directory.CreateDirectory(MemoStore.DefaultDirectory);
        Log.FilePath = Path.Combine(MemoStore.DefaultDirectory, "trace.log");
        Log.Write("──── trace start ────");
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Write($"unhandled: {e.Exception}");
        _store?.FlushNow();
        MessageBox.Show($"예기치 않은 오류가 발생했습니다.\n{e.Exception.Message}", "TrayMemo",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
