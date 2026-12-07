using WinForms = System.Windows.Forms;

namespace TrayMemo;

/// <summary>
/// 트레이 아이콘. WinForms 타입은 이 파일에서만 사용한다.
/// WPF UI 스레드에서 생성·정리해야 한다(WPF Dispatcher가 메시지를 펌프함).
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly System.Drawing.Icon _iconImage;

    private readonly WinForms.ToolStripMenuItem _startupItem;

    /// <param name="startup">Windows 시작 시 실행 등록기</param>
    /// <param name="exePath">등록할 exe 경로. null이면 메뉴 항목을 비활성화(예: dotnet.exe로 실행된 경우)</param>
    public TrayIconService(WindowController controller, Action requestExit, StartupRegistration startup, string? exePath)
    {
        var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/tray.ico"))
                  ?? throw new InvalidOperationException("tray.ico 리소스가 없습니다.");
        using (var stream = res.Stream)
        {
            _iconImage = new System.Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize);
        }

        _menu = new WinForms.ContextMenuStrip();
        _menu.Items.Add("메모 열기", null, (_, _) => controller.ShowFromMenu());
        _menu.Items.Add(new WinForms.ToolStripSeparator());

        _startupItem = new WinForms.ToolStripMenuItem("Windows 시작 시 실행") { Enabled = exePath is not null };
        if (exePath is null) _startupItem.ToolTipText = "TrayMemo.exe로 실행했을 때만 설정할 수 있습니다.";
        _startupItem.Click += (_, _) =>
        {
            if (exePath is null) return;
            bool target = !startup.IsEnabled();
            if (!startup.TrySetEnabled(target, exePath, out string? error))
                ShowNotice("시작 시 실행 설정 실패", error ?? "레지스트리에 쓸 수 없습니다.", isError: true);
        };
        _menu.Items.Add(_startupItem);
        // 사용자가 Windows 설정에서 바꿨을 수 있으므로 메뉴를 열 때마다 실제 상태를 읽는다
        _menu.Opening += (_, _) => _startupItem.Checked = startup.IsEnabled();

        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add("종료", null, (_, _) => requestExit());

        _icon = new WinForms.NotifyIcon
        {
            Icon = _iconImage,
            Text = "TrayMemo",
            ContextMenuStrip = _menu,
            Visible = true,
        };

        _icon.MouseDown += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) controller.OnTrayMouseDown();
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) controller.OnTrayLeftClick();
        };
    }

    public void ShowNotice(string title, string text, bool isError = false)
    {
        Log.Write($"balloon: {title} / {text}");
        _icon.ShowBalloonTip(5000, title, text, isError ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        // Dispose가 트레이에서 아이콘을 제거한다(안 하면 유령 아이콘)
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _iconImage.Dispose();
    }
}
