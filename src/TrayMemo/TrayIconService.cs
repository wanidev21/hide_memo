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

    public TrayIconService(WindowController controller, Action requestExit)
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
