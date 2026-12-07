using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using TrayMemo.Native;

namespace TrayMemo;

/// <summary>메모 창 UI. 표시/숨김 결정은 WindowController가 한다.</summary>
public partial class MemoWindow : Window
{
    public MemoWindow()
    {
        InitializeComponent();
    }

    /// <summary>Esc, X 버튼 등 사용자가 숨기기를 요청함.</summary>
    public event Action? HideRequested;

    public void LoadText(string text, bool readOnly)
    {
        Editor.Text = text;
        Editor.CaretIndex = text.Length;
        Editor.IsReadOnly = readOnly;
    }

    public void SetStatus(string text, bool isProblem)
    {
        StatusText.Text = text;
        StatusText.Foreground = isProblem
            ? System.Windows.Media.Brushes.Firebrick
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8A, 0x70, 0x20));
    }

    public void FocusEditor()
    {
        Editor.Focus();
        Keyboard.Focus(Editor);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Windows 11 둥근 모서리 (Windows 10에서는 무시됨)
        var hwnd = new WindowInteropHelper(this).Handle;
        int pref = NativeMethods.DWMWCP_ROUND;
        _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // IME 조합 중의 Esc는 Key.ImeProcessed로 오므로 여기 걸리지 않는다 → 조합 취소만 되고 창은 유지
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideRequested?.Invoke();
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke();
}
