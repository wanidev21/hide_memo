using System.Text;
using System.Text.Json;

namespace TrayMemo.Tests;

public sealed class MemoStoreTests : IDisposable
{
    private readonly string _directory =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;

    private string MemoPath => Path.Combine(_directory, MemoStore.MemoFileName);

    [Fact]
    public void Load_WithoutAMemoFile_ReturnsEmptyAndAllowsSaving()
    {
        using var store = CreateStore();

        var result = store.Load();

        Assert.Empty(result.Text);
        Assert.Null(result.Notice);
        Assert.False(store.IsWriteBlocked);
        Assert.False(File.Exists(MemoPath));
    }

    [Fact]
    public void SaveAndReload_PreservesKoreanEmojiAndLineBreaks()
    {
        const string text = "한글 메모 📝\r\n두 번째 줄\n마지막 줄";
        using (var store = CreateStore())
        {
            store.Load();
            store.Submit(text);
            Assert.True(store.FlushNow());
        }

        using var reloaded = CreateStore();
        var result = reloaded.Load();

        Assert.Equal(text, result.Text);
        Assert.Null(result.Notice);
    }

    [Fact]
    public async Task Submit_SavesAfterTheDebounceWithoutAnExplicitFlush()
    {
        using var store = CreateStore(TimeSpan.FromMilliseconds(50));
        store.Load();
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.StateChanged += state =>
        {
            if (state == SaveState.Saved)
                saved.TrySetResult();
        };

        store.Submit("자동 저장");
        await saved.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("자동 저장", ReadSavedText());
        Assert.False(store.HasUnsavedChanges);
    }

    [Fact]
    public void FlushNow_SavesPendingTextBeforeTheDebounce()
    {
        using var store = CreateStore();
        store.Load();
        store.Submit("즉시 저장");
        Assert.False(File.Exists(MemoPath));

        Assert.True(store.FlushNow());

        Assert.Equal("즉시 저장", ReadSavedText());
        Assert.Equal(SaveState.Saved, store.State);
        Assert.False(store.HasUnsavedChanges);
    }

    [Fact]
    public void ConsecutiveSubmissions_SaveTheLatestText()
    {
        using var store = CreateStore();
        store.Load();
        store.Submit("기존 메모");
        Assert.True(store.FlushNow());

        store.Submit("첫 번째 변경");
        store.Submit("두 번째 변경");
        store.Submit("최종 변경");
        Assert.True(store.FlushNow());

        Assert.Equal("최종 변경", ReadSavedText());
    }

    [Fact]
    public void Load_WithCorruptJson_BacksUpTheOriginalAndReturnsAnEmptyMemoWithNotice()
    {
        byte[] original = Encoding.UTF8.GetBytes("{ malformed");
        File.WriteAllBytes(MemoPath, original);
        using var store = CreateStore();

        var result = store.Load();

        Assert.Empty(result.Text);
        Assert.False(store.IsWriteBlocked);
        Assert.False(File.Exists(MemoPath));
        string backup = Assert.Single(Directory.GetFiles(_directory, "memo.corrupt-*.json"));
        Assert.Equal(original, File.ReadAllBytes(backup));
        Assert.Contains(Path.GetFileName(backup), result.Notice);
    }

    [Theory]
    [InlineData(MemoStore.CurrentVersion + 1)]
    [InlineData(0)]
    public void Load_WithUnsupportedVersion_BlocksWritesAndPreservesOriginalBytes(int version)
    {
        byte[] original = Encoding.UTF8.GetBytes($"{{ \"version\": {version}, \"text\": \"원본\" }}\r\n");
        File.WriteAllBytes(MemoPath, original);
        using var store = CreateStore();

        var result = store.Load();

        AssertBlockedAndPreserved(store, result, original);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_WithAnExclusivelyHeldLock_BlocksWritesAndPreservesOriginalBytes(bool corrupt)
    {
        string json = corrupt
            ? "{ malformed"
            : $"{{ \"version\": {MemoStore.CurrentVersion}, \"text\": \"원본\" }}";
        byte[] original = Encoding.UTF8.GetBytes(json);
        File.WriteAllBytes(MemoPath, original);
        string lockPath = Path.Combine(_directory, MemoStore.LockFileName);
        using var lockedFile = new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var store = CreateStore();

        var result = store.Load();

        Assert.Equal(corrupt ? "" : "원본", result.Text);
        AssertBlockedAndPreserved(store, result, original);
    }

    [Fact]
    public void FlushNow_AfterDispose_DoesNotSavePendingText()
    {
        using var store = CreateStore();
        store.Load();
        store.Submit("저장된 메모");
        Assert.True(store.FlushNow());
        byte[] original = File.ReadAllBytes(MemoPath);
        store.Submit("미저장 변경");
        Assert.True(store.HasUnsavedChanges);

        store.Dispose();
        Assert.False(store.FlushNow());

        Assert.Equal(original, File.ReadAllBytes(MemoPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Save_LeavesNoTemporaryFileAfterCreatingOrReplacingMemo()
    {
        using var store = CreateStore();
        store.Load();
        store.Submit("첫 저장");
        Assert.True(store.FlushNow());
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));

        store.Submit("다시 저장");
        Assert.True(store.FlushNow());
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Save_RecordsTheCurrentVersion()
    {
        using var store = CreateStore();
        store.Load();
        store.Submit("버전 확인");
        Assert.True(store.FlushNow());

        using var json = JsonDocument.Parse(File.ReadAllBytes(MemoPath));
        Assert.Equal(MemoStore.CurrentVersion, json.RootElement.GetProperty("version").GetInt32());
    }

    private MemoStore CreateStore(TimeSpan? debounce = null)
        => new(_directory, debounce ?? TimeSpan.FromMinutes(1));

    private string? ReadSavedText()
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(MemoPath));
        return json.RootElement.GetProperty("text").GetString();
    }

    private void AssertBlockedAndPreserved(MemoStore store, LoadResult result, byte[] original)
    {
        Assert.True(store.IsWriteBlocked);
        Assert.False(string.IsNullOrWhiteSpace(result.Notice));
        Assert.Equal(original, File.ReadAllBytes(MemoPath));

        store.Submit("차단된 변경");
        store.FlushNow();

        Assert.Equal(SaveState.Blocked, store.State);
        Assert.False(store.HasUnsavedChanges);
        Assert.Equal(original, File.ReadAllBytes(MemoPath));
        Assert.Empty(Directory.GetFiles(_directory, "memo.corrupt-*.json"));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
