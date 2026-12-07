namespace TrayMemo.Tests;

public sealed class WindowPlacementTests
{
    [Theory]
    [InlineData(TaskbarEdge.Bottom, 630, 570)]
    [InlineData(TaskbarEdge.Top, 630, 70)]
    [InlineData(TaskbarEdge.Left, 110, 570)]
    [InlineData(TaskbarEdge.Right, 630, 570)]
    [InlineData(TaskbarEdge.Unknown, 630, 570)]
    public void Compute_AnchorsToTheExpectedCorner(TaskbarEdge edge, int left, int top)
    {
        var workArea = new PixelRect(100, 60, 900, 760);

        var result = WindowPlacement.Compute(workArea, edge, 260, 180, 10);

        Assert.Equal(new PixelRect(left, top, left + 260, top + 180), result);
    }

    [Fact]
    public void Compute_PreservesNegativeCoordinatesOnASecondaryMonitor()
    {
        var workArea = new PixelRect(-1920, -1080, 0, -40);

        var result = WindowPlacement.Compute(workArea, TaskbarEdge.Unknown, 320, 240, 12);

        Assert.Equal(new PixelRect(-332, -292, -12, -52), result);
    }

    [Fact]
    public void Compute_ShrinksAnOversizedWindowToFitWithinTheMargins()
    {
        var workArea = new PixelRect(20, 30, 220, 150);

        var result = WindowPlacement.Compute(workArea, TaskbarEdge.Bottom, 500, 400, 8);

        Assert.Equal(new PixelRect(28, 38, 212, 142), result);
    }

    [Theory]
    [InlineData(96, 200)]
    [InlineData(120, 250)]
    [InlineData(144, 300)]
    public void DipToPixels_ScalesAtTheRequestedDpi(int dpi, int expectedPixels)
    {
        Assert.Equal(expectedPixels, WindowPlacement.DipToPixels(200, (uint)dpi));
    }

    [Fact]
    public void ResolveEdge_ReturnsTheReportedEdgeOnTheTargetMonitor()
    {
        var monitor = new PixelRect(0, 0, 1920, 1080);
        var taskbar = new PixelRect(0, 0, 1920, 40);

        Assert.Equal(TaskbarEdge.Top, WindowPlacement.ResolveEdge(monitor, taskbar, TaskbarEdge.Top));
    }

    [Fact]
    public void ResolveEdge_ReturnsUnknownWhenTheTaskbarIsOnAnotherMonitor()
    {
        var monitor = new PixelRect(-1920, 0, 0, 1080);
        var taskbar = new PixelRect(0, 1040, 1920, 1080);

        Assert.Equal(TaskbarEdge.Unknown, WindowPlacement.ResolveEdge(monitor, taskbar, TaskbarEdge.Bottom));
    }

    [Fact]
    public void ResolveEdge_ReturnsUnknownWhenTheTaskbarIsMissing()
    {
        var monitor = new PixelRect(0, 0, 1920, 1080);

        Assert.Equal(TaskbarEdge.Unknown, WindowPlacement.ResolveEdge(monitor, null, TaskbarEdge.Bottom));
    }
}
