using Microsoft.Win32;

namespace TrayMemo.Tests;

public sealed class StartupRegistrationTests : IDisposable
{
    private const string ExePath = @"C:\Program Files\TrayMemo\TrayMemo.exe";
    private const string OldExePath = @"C:\Old Location\TrayMemo.exe";
    private const string ValueName = "TrayMemo";

    private readonly RegistryKey _root = Registry.CurrentUser;
    private readonly string _testKeyPath = $@"Software\TrayMemoTests\{Guid.NewGuid():N}";
    private readonly string _runPath;
    private readonly string _approvedPath;
    private readonly StartupRegistration _registration;

    public StartupRegistrationTests()
    {
        using var testKey = _root.CreateSubKey(_testKeyPath);
        _runPath = _testKeyPath + @"\Run";
        _approvedPath = _testKeyPath + @"\StartupApproved";
        _registration = new StartupRegistration(_root, _runPath, _approvedPath, ValueName);
    }

    public void Dispose()
    {
        _root.DeleteSubKeyTree(_testKeyPath, throwOnMissingSubKey: false);

        // 마지막 테스트라면 빈 상위 키도 지워 레지스트리에 흔적을 남기지 않는다
        const string parentPath = @"Software\TrayMemoTests";
        using (var parent = _root.OpenSubKey(parentPath))
        {
            if (parent is null || parent.SubKeyCount > 0 || parent.ValueCount > 0) return;
        }
        _root.DeleteSubKey(parentPath, throwOnMissingSubKey: false);
    }

    [Theory]
    [InlineData(@"C:\TrayMemo.exe")]
    [InlineData(ExePath)]
    public void BuildCommand_QuotesExecutablePath(string path)
    {
        Assert.Equal($"\"{path}\"", StartupRegistration.BuildCommand(path));
    }

    [Theory]
    [InlineData("\"" + ExePath + "\"", ExePath)]
    [InlineData("  \"" + ExePath + "\" --trace  ", ExePath)]
    [InlineData(@"C:\TrayMemo.exe", @"C:\TrayMemo.exe")]
    [InlineData(@"C:\TrayMemo.exe --trace", @"C:\TrayMemo.exe")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" \t ", null)]
    public void ParseExePath_ExtractsExecutablePath(string? command, string? expected)
    {
        Assert.Equal(expected, StartupRegistration.ParseExePath(command));
    }

    [Fact]
    public void ParseExePath_RecognizesTabBeforeUnquotedArguments()
    {
        Assert.Equal(@"C:\TrayMemo.exe", StartupRegistration.ParseExePath("C:\\TrayMemo.exe\t--trace"));
    }

    [Fact]
    public void IsEnabled_IsFalseWhenUnregistered()
    {
        Assert.False(_registration.IsEnabled());
    }

    [Fact]
    public void IsEnabled_IsFalseWhenRunCommandIsEmpty()
    {
        WriteRunCommand("");

        Assert.False(_registration.IsEnabled());
    }

    [Fact]
    public void TrySetEnabled_WritesQuotedRunValueWhenEnabled()
    {
        Assert.True(_registration.TrySetEnabled(true, ExePath, out string? error), error);
        Assert.Null(error);
        using var run = _root.OpenSubKey(_runPath);
        Assert.NotNull(run);
        Assert.Equal($"\"{ExePath}\"", run.GetValue(ValueName));
        Assert.Equal(RegistryValueKind.String, run.GetValueKind(ValueName));
        Assert.True(_registration.IsEnabled());
    }

    [Fact]
    public void TrySetEnabled_RejectsCommandOverWindowsRunLimit()
    {
        string path = @"C:\" + new string('a', 130) + @"\" + new string('b', 122) + ".exe";
        Assert.True(StartupRegistration.BuildCommand(path).Length > 260);

        Assert.False(_registration.TrySetEnabled(true, path, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Null(ReadValue(_runPath));
    }

    [Fact]
    public void TrySetEnabled_DeletesRunValueWhenDisabled()
    {
        WriteRunCommand($"\"{ExePath}\"");

        Assert.True(_registration.TrySetEnabled(false, ExePath, out string? error), error);
        Assert.Null(ReadValue(_runPath));
        Assert.False(_registration.IsEnabled());
    }

    [Theory]
    [InlineData(0x03, false)]
    [InlineData(0x07, false)]
    [InlineData(0x02, true)]
    [InlineData(0x06, true)]
    public void IsEnabled_ReflectsStartupApprovedState(int firstByte, bool expected)
    {
        WriteRunCommand($"\"{ExePath}\"");
        WriteApproval((byte)firstByte);

        Assert.Equal(expected, _registration.IsEnabled());
    }

    [Theory]
    [InlineData(0x03)]
    [InlineData(0x07)]
    public void TrySetEnabled_ClearsDisabledApprovalWhenEnabled(int firstByte)
    {
        WriteRunCommand($"\"{ExePath}\"");
        WriteApproval((byte)firstByte);
        Assert.False(_registration.IsEnabled());

        Assert.True(_registration.TrySetEnabled(true, ExePath, out string? error), error);
        Assert.Null(ReadValue(_approvedPath));
        Assert.True(_registration.IsEnabled());
    }

    [Fact]
    public void TrySetEnabled_PreservesStartupApprovedValueWhenDisabled()
    {
        WriteRunCommand($"\"{ExePath}\"");
        byte[] approval = WriteApproval(0x03);

        Assert.True(_registration.TrySetEnabled(false, ExePath, out string? error), error);
        Assert.Null(ReadValue(_runPath));
        Assert.Equal(approval, Assert.IsType<byte[]>(ReadValue(_approvedPath)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepairIfMoved_UpdatesRunOnlyWhenRegisteredFileIsMissing(bool exists)
    {
        string oldCommand = $"\"{OldExePath}\" --trace";
        WriteRunCommand(oldCommand);

        bool repaired = _registration.RepairIfMoved(ExePath, path =>
        {
            Assert.Equal(OldExePath, path);
            return exists;
        });

        Assert.Equal(!exists, repaired);
        Assert.Equal(exists ? oldCommand : $"\"{ExePath}\"", ReadValue(_runPath));
    }

    [Fact]
    public void RepairIfMoved_PreservesCommandForSamePathIgnoringCase()
    {
        string command = $"\"{ExePath.ToUpperInvariant()}\" --trace";
        WriteRunCommand(command);

        Assert.False(_registration.RepairIfMoved(ExePath, _ => throw new InvalidOperationException()));
        Assert.Equal(command, ReadValue(_runPath));
    }

    [Fact]
    public void RepairIfMoved_DoesNothingWhenUnregistered()
    {
        Assert.False(_registration.RepairIfMoved(ExePath, _ => throw new InvalidOperationException()));
        using var run = _root.OpenSubKey(_runPath);
        Assert.Null(run);
    }

    [Theory]
    [InlineData(0x03)]
    [InlineData(0x07)]
    public void RepairIfMoved_PreservesDisabledApproval(int firstByte)
    {
        WriteRunCommand($"\"{OldExePath}\"");
        byte[] approval = WriteApproval((byte)firstByte);

        Assert.True(_registration.RepairIfMoved(ExePath, _ => false));
        Assert.Equal($"\"{ExePath}\"", ReadValue(_runPath));
        Assert.Equal(approval, Assert.IsType<byte[]>(ReadValue(_approvedPath)));
        Assert.False(_registration.IsEnabled());
    }

    private void WriteRunCommand(string command)
    {
        using var run = _root.CreateSubKey(_runPath);
        run.SetValue(ValueName, command, RegistryValueKind.String);
    }

    private byte[] WriteApproval(byte firstByte)
    {
        byte[] approval = [firstByte, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
        using var approved = _root.CreateSubKey(_approvedPath);
        approved.SetValue(ValueName, approval, RegistryValueKind.Binary);
        return approval;
    }

    private object? ReadValue(string subKeyPath)
    {
        using var key = _root.OpenSubKey(subKeyPath);
        return key?.GetValue(ValueName);
    }
}
