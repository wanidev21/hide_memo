using System.IO;
using System.Security;
using Microsoft.Win32;

namespace TrayMemo;

/// <summary>
/// Windows 시작 시 실행 등록. HKCU Run 키를 쓰므로 관리자 권한이 필요 없다.
///
/// 사용자가 "설정 → 앱 → 시작 프로그램"(또는 작업 관리자)에서 끄면 Run 값은 남아 있고
/// Explorer\StartupApproved\Run 에 "비활성" 표시만 생긴다. 그래서 켜짐 여부는 두 키를 함께 본다.
/// StartupApproved 값의 첫 바이트가 홀수(0x03, 0x07 등)면 비활성이다.
/// </summary>
public sealed class StartupRegistration
{
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string DefaultValueName = "TrayMemo";

    private readonly RegistryKey _root;
    private readonly string _runKeyPath;
    private readonly string _approvedKeyPath;
    private readonly string _valueName;

    public StartupRegistration()
        : this(Registry.CurrentUser, DefaultRunKeyPath, DefaultApprovedKeyPath, DefaultValueName) { }

    /// <summary>테스트용: 임시 하위 키를 주입할 수 있다.</summary>
    public StartupRegistration(RegistryKey root, string runKeyPath, string approvedKeyPath, string valueName)
    {
        _root = root;
        _runKeyPath = runKeyPath;
        _approvedKeyPath = approvedKeyPath;
        _valueName = valueName;
    }

    /// <summary>Run 값에 들어갈 명령줄. 공백 있는 경로를 위해 따옴표로 감싼다.</summary>
    public static string BuildCommand(string exePath) => $"\"{exePath}\"";

    /// <summary>명령줄에서 exe 경로만 꺼낸다(따옴표 유무 모두 처리).</summary>
    public static string? ParseExePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }
        int sep = command.IndexOfAny([' ', '\t']);
        return sep < 0 ? command : command[..sep];
    }

    /// <summary>Run/RunOnce 키 명령줄의 Windows 지원 최대 길이.</summary>
    public const int MaxCommandLength = 260;

    /// <summary>Run 키에 등록돼 있고, 시작 앱 설정에서 꺼져 있지 않으면 true.</summary>
    public bool IsEnabled()
    {
        try
        {
            // 실행할 exe 경로를 꺼낼 수 없는 값(빈 문자열 등)은 등록으로 보지 않는다
            return ParseExePath(GetRegisteredCommand()) is not null && !IsDisabledByUser();
        }
        catch (Exception ex) when (IsRegistryError(ex))
        {
            Log.Write($"startup read failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 켜기/끄기. 앱 메뉴에서 켜는 것은 사용자의 최신 명시적 선택이므로,
    /// 시작 앱 설정의 "비활성" 표시도 함께 지운다. 실패 시 오류 메시지를 돌려준다.
    /// </summary>
    public bool TrySetEnabled(bool enabled, string exePath, out string? error)
    {
        error = null;
        if (enabled && BuildCommand(exePath).Length > MaxCommandLength)
        {
            error = $"TrayMemo.exe 경로가 너무 깁니다(Windows 시작 프로그램은 {MaxCommandLength}자까지). 더 짧은 폴더로 옮긴 뒤 다시 시도하세요.";
            Log.Write($"startup path too long: {exePath.Length}");
            return false;
        }

        try
        {
            if (enabled)
            {
                using (var run = _root.CreateSubKey(_runKeyPath, writable: true))
                    run.SetValue(_valueName, BuildCommand(exePath), RegistryValueKind.String);

                using var approved = _root.OpenSubKey(_approvedKeyPath, writable: true);
                approved?.DeleteValue(_valueName, throwOnMissingValue: false);
            }
            else
            {
                using var run = _root.OpenSubKey(_runKeyPath, writable: true);
                run?.DeleteValue(_valueName, throwOnMissingValue: false);
            }
            Log.Write($"startup set enabled={enabled} path={exePath}");
            return true;
        }
        catch (Exception ex) when (IsRegistryError(ex))
        {
            error = ex.Message;
            Log.Write($"startup write failed: {ex}");
            return false;
        }
    }

    /// <summary>
    /// 등록된 exe가 더 이상 존재하지 않을 때만(앱을 옮긴 경우) 현재 경로로 갱신한다.
    /// 등록된 exe가 존재하면 건드리지 않는다 — 개발용 빌드를 실행했다고
    /// 배포본 등록을 빼앗으면 안 되기 때문. 시작 앱 설정에서 꺼둔 상태도 유지한다.
    /// </summary>
    public bool RepairIfMoved(string currentExePath, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        try
        {
            string? registered = ParseExePath(GetRegisteredCommand());
            if (registered is null) return false;
            if (string.Equals(registered, currentExePath, StringComparison.OrdinalIgnoreCase)) return false;
            if (fileExists(registered)) return false;
            if (BuildCommand(currentExePath).Length > MaxCommandLength) return false;

            using var run = _root.CreateSubKey(_runKeyPath, writable: true);
            run.SetValue(_valueName, BuildCommand(currentExePath), RegistryValueKind.String);
            Log.Write($"startup path repaired: {registered} → {currentExePath}");
            return true;
        }
        catch (Exception ex) when (IsRegistryError(ex))
        {
            Log.Write($"startup repair failed: {ex.Message}");
            return false;
        }
    }

    private string? GetRegisteredCommand()
    {
        using var run = _root.OpenSubKey(_runKeyPath, writable: false);
        return run?.GetValue(_valueName) as string;
    }

    private bool IsDisabledByUser()
    {
        using var approved = _root.OpenSubKey(_approvedKeyPath, writable: false);
        return approved?.GetValue(_valueName) is byte[] { Length: > 0 } data && (data[0] & 1) == 1;
    }

    private static bool IsRegistryError(Exception ex)
        => ex is SecurityException or UnauthorizedAccessException or IOException;
}
