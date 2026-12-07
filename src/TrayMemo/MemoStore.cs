using System.IO;
using System.Text;
using System.Text.Json;

namespace TrayMemo;

public enum SaveState { Saved, Pending, Failed, Blocked }

public sealed record LoadResult(string Text, string? Notice);

/// <summary>
/// 메모 저장소. 규칙(CLAUDE.md "저장"):
/// - 쓰기 잠금 → 로드/복구 → 저장 순서
/// - 모든 쓰기는 _writeLock으로 직렬화, 항상 최신 스냅샷만 기록
/// - 임시 파일 + Flush(true) + Replace/Move 원자적 교체
/// - 쓰기 차단 모드에서는 어떤 쓰기도 하지 않음
/// </summary>
public sealed class MemoStore : IDisposable
{
    public const int CurrentVersion = 1;
    public const string MemoFileName = "memo.json";
    public const string LockFileName = "memo.lock";

    private readonly string _directory;
    private readonly string _memoPath;
    private readonly string _tmpPath;
    private readonly TimeSpan _debounce;
    private readonly Func<DateTime> _now;
    private readonly object _writeLock = new();
    private readonly object _stateLock = new();
    private readonly Timer _timer;

    private FileStream? _lockStream;
    private string _latestText = "";
    private long _latestSeq;
    private long _savedSeq;
    private bool _loaded;
    private bool _disposed;

    public MemoStore(string directory, TimeSpan? debounce = null, Func<DateTime>? now = null)
    {
        _directory = directory;
        _memoPath = Path.Combine(directory, MemoFileName);
        _tmpPath = _memoPath + ".tmp";
        _debounce = debounce ?? TimeSpan.FromMilliseconds(500);
        _now = now ?? (() => DateTime.Now);
        _timer = new Timer(_ => FlushNow(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrayMemo");

    public bool IsWriteBlocked { get; private set; }
    public string? BlockReason { get; private set; }
    public SaveState State { get; private set; } = SaveState.Saved;
    public string? LastError { get; private set; }

    /// <summary>상태 변경 알림. 백그라운드 스레드에서 올 수 있다.</summary>
    public event Action<SaveState>? StateChanged;

    public LoadResult Load()
    {
        if (_loaded) throw new InvalidOperationException("Load는 한 번만 호출한다.");
        _loaded = true;

        try
        {
            Directory.CreateDirectory(_directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Block($"데이터 폴더를 만들 수 없습니다: {ex.Message}", "");
        }

        // 1) 쓰기 잠금을 로드/복구보다 먼저 획득
        bool locked = TryAcquireLock();

        // 2) 읽기 — File.Exists는 접근 오류에도 false를 돌려주므로 쓰지 않는다.
        //    "파일 없음"은 FileNotFoundException으로만 판정하고, 그 외 실패는 전부 쓰기 차단.
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(_memoPath);
        }
        catch (FileNotFoundException)
        {
            return locked
                ? Ok("", null)
                : Block("다른 세션에서 TrayMemo를 사용 중입니다. 읽기 전용으로 열립니다.", "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Block($"메모 파일을 읽을 수 없습니다: {ex.Message}", "");
        }

        MemoFile? file;
        try
        {
            file = JsonSerializer.Deserialize<MemoFile>(bytes, JsonOptions);
        }
        catch (JsonException)
        {
            file = null;
        }

        // version이 명시돼 있는데 지원하지 않는 값이면 손상이 아니라 "미지원" → 원본 보존, 쓰기 차단
        if (file is { Version: { } v } && v != CurrentVersion)
        {
            return Block($"지원하지 않는 메모 파일 버전입니다(version {v}). 파일을 보존하기 위해 저장을 중지합니다.", "");
        }

        bool valid = file is { Version: CurrentVersion, Text: not null };
        if (valid)
        {
            string text = file!.Text!;
            return locked
                ? Ok(text, null)
                : Block("다른 세션에서 TrayMemo를 사용 중입니다. 읽기 전용으로 열립니다.", text);
        }

        // 3) 손상: 잠금이 없으면 손상 파일 이동조차 하지 않는다
        if (!locked)
        {
            return Block("다른 세션에서 TrayMemo를 사용 중이고, 메모 파일이 손상되어 있습니다.", "");
        }

        string backup = Path.Combine(_directory, $"memo.corrupt-{_now():yyyyMMdd-HHmmss-fff}.json");
        try
        {
            File.Move(_memoPath, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Block($"메모 파일이 손상되었고 백업에도 실패했습니다. 원본 보존을 위해 저장을 중지합니다: {ex.Message}", "");
        }

        return Ok("", $"메모 파일이 손상되어 {Path.GetFileName(backup)}(으)로 백업하고 새로 시작합니다.");
    }

    /// <summary>텍스트 변경 제출. 디바운스 후 저장된다.</summary>
    public void Submit(string text)
    {
        if (!_loaded || IsWriteBlocked || _disposed) return;
        lock (_stateLock)
        {
            if (_latestText == text) return;
            _latestText = text;
            _latestSeq++;
            // 상태는 시퀀스와 같은 잠금 안에서 갱신(타이머 스레드의 Saved와 순서가 뒤집히지 않게)
            SetState(SaveState.Pending);
        }
        _timer.Change(_debounce, Timeout.InfiniteTimeSpan);
    }

    /// <summary>최신 스냅샷을 즉시 동기 저장. 저장할 것이 없거나 성공하면 true.</summary>
    /// <param name="timeout">다른 저장이 진행 중일 때 기다릴 최대 시간(세션 종료용). null이면 무제한.</param>
    public bool FlushNow(TimeSpan? timeout = null)
    {
        // 쓰기 차단 모드: Submit이 무시되므로 저장할 변경이 존재하지 않는다
        if (!_loaded || IsWriteBlocked) return true;

        bool entered = false;
        try
        {
            if (timeout is { } t) Monitor.TryEnter(_writeLock, t, ref entered);
            else Monitor.Enter(_writeLock, ref entered);
            if (!entered)
            {
                Log.Write("flush timed out waiting for another save");
                return false;
            }

            // Dispose 후에는 잠금 파일이 풀려 있으므로 절대 쓰지 않는다
            if (_disposed) return !HasUnsavedChanges;

            string text;
            long seq;
            lock (_stateLock)
            {
                if (_latestSeq <= _savedSeq) return true;
                text = _latestText;
                seq = _latestSeq;
            }

            try
            {
                WriteAtomically(text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastError = ex.Message;
                Log.Write($"save failed: {ex}");
                lock (_stateLock) SetState(SaveState.Failed);
                return false;
            }

            lock (_stateLock)
            {
                _savedSeq = seq;
                LastError = null;
                SetState(_latestSeq > _savedSeq ? SaveState.Pending : SaveState.Saved);
            }
            return true;
        }
        finally
        {
            if (entered) Monitor.Exit(_writeLock);
        }
    }

    public bool HasUnsavedChanges
    {
        get { lock (_stateLock) return _latestSeq > _savedSeq; }
    }

    private void WriteAtomically(string text)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new MemoFile { Version = CurrentVersion, Text = text }, JsonOptions);
        using (var fs = new FileStream(_tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(json);
            fs.Flush(flushToDisk: true);
        }

        if (File.Exists(_memoPath))
            File.Replace(_tmpPath, _memoPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
        else
            File.Move(_tmpPath, _memoPath);
    }

    private bool TryAcquireLock()
    {
        try
        {
            _lockStream = new FileStream(Path.Combine(_directory, LockFileName),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"lock failed: {ex.Message}");
            return false;
        }
    }

    private LoadResult Ok(string text, string? notice)
    {
        lock (_stateLock) _latestText = text;
        return new LoadResult(text, notice);
    }

    private LoadResult Block(string reason, string text)
    {
        IsWriteBlocked = true;
        BlockReason = reason;
        lock (_stateLock) _latestText = text;
        Log.Write($"write blocked: {reason}");
        SetState(SaveState.Blocked);
        return new LoadResult(text, reason);
    }

    private void SetState(SaveState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Dispose();
        lock (_writeLock)
        {
            _lockStream?.Dispose();
            _lockStream = null;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class MemoFile
    {
        public int? Version { get; set; }
        public string? Text { get; set; }
    }
}

/// <summary>--trace 인자나 TRAYMEMO_TRACE=1일 때만 %APPDATA%\TrayMemo\trace.log에 기록.</summary>
public static class Log
{
    private static readonly object Gate = new();
    public static string? FilePath { get; set; }

    public static void Write(string message)
    {
        if (FilePath is null) return;
        lock (Gate)
        {
            try
            {
                File.AppendAllText(FilePath,
                    $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}",
                    Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
