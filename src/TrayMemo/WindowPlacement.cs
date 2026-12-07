namespace TrayMemo;

/// <summary>물리 픽셀 기준 사각형. 가상 화면 좌표라 음수일 수 있다.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public static PixelRect FromSize(int left, int top, int width, int height)
        => new(left, top, left + width, top + height);

    public bool Intersects(PixelRect other)
        => Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;
}

public enum TaskbarEdge { Unknown, Bottom, Top, Left, Right }

/// <summary>메모 창 위치 계산. Win32 호출 없는 순수 함수만 둔다(단위 테스트 대상).</summary>
public static class WindowPlacement
{
    /// <summary>DIP 크기를 대상 모니터 DPI의 물리 픽셀로 환산.</summary>
    public static int DipToPixels(double dip, uint dpi) => (int)Math.Round(dip * dpi / 96.0);

    /// <summary>
    /// 작업표시줄 쪽 모서리에 창을 붙인다. 방향을 모르면 작업 영역 우하단.
    /// 창이 작업 영역보다 크면 작업 영역 크기로 줄이고, 항상 작업 영역 안으로 클램프한다.
    /// </summary>
    public static PixelRect Compute(PixelRect workArea, TaskbarEdge edge, int width, int height, int margin)
    {
        margin = Math.Max(0, margin);
        int w = Math.Clamp(width, 1, Math.Max(1, workArea.Width - 2 * margin));
        int h = Math.Clamp(height, 1, Math.Max(1, workArea.Height - 2 * margin));

        int left, top;
        switch (edge)
        {
            case TaskbarEdge.Top:
                left = workArea.Right - margin - w;
                top = workArea.Top + margin;
                break;
            case TaskbarEdge.Left:
                left = workArea.Left + margin;
                top = workArea.Bottom - margin - h;
                break;
            default: // Bottom, Right, Unknown → 우하단
                left = workArea.Right - margin - w;
                top = workArea.Bottom - margin - h;
                break;
        }

        left = Math.Clamp(left, workArea.Left, Math.Max(workArea.Left, workArea.Right - w));
        top = Math.Clamp(top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - h));
        return PixelRect.FromSize(left, top, w, h);
    }

    /// <summary>
    /// 작업표시줄이 대상 모니터에 있을 때만 그 방향을 믿는다.
    /// (작업표시줄 없는 보조 모니터, 정보를 못 얻은 경우 → Unknown)
    /// </summary>
    public static TaskbarEdge ResolveEdge(PixelRect monitor, PixelRect? taskbar, TaskbarEdge reportedEdge)
        => taskbar is { } tb && tb.Intersects(monitor) ? reportedEdge : TaskbarEdge.Unknown;
}
