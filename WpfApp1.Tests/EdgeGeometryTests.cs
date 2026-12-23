using System.Windows;
using WpfApp1.Models;
using WpfApp1.Services;

namespace WpfApp1.Tests;

public sealed class EdgeGeometryTests
{
    private static readonly Rect WorkArea = new(0, 0, 1920, 1080);

    [Theory]
    [InlineData(4, 100, SnapEdge.Left)]
    [InlineData(1556, 100, SnapEdge.Right)]
    [InlineData(600, 100, SnapEdge.None)]
    public void DetectSnapEdge_DetectsNearestHorizontalEdge(
        double left,
        double top,
        SnapEdge expected)
    {
        var window = new Rect(left, top, 360, 480);

        var result = EdgeGeometry.DetectSnapEdge(window, WorkArea, snapMargin: 20);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void DetectSnapEdge_WhenBothEdgesAreWithinMargin_UsesClosestEdge()
    {
        var window = new Rect(-30, 100, 1980, 480);

        var result = EdgeGeometry.DetectSnapEdge(window, WorkArea, snapMargin: 20);

        Assert.Equal(SnapEdge.Left, result);
    }

    [Fact]
    public void ClampToWorkArea_OffscreenWindow_IsMovedFullyIntoView()
    {
        var clamped = EdgeGeometry.ClampToWorkArea(
            new Rect(2500, 900, 360, 480),
            WorkArea);

        Assert.Equal(new Rect(1560, 600, 360, 480), clamped);
    }

    [Fact]
    public void ClampToWorkArea_OversizedWindow_IsLimitedToWorkArea()
    {
        var clamped = EdgeGeometry.ClampToWorkArea(
            new Rect(-50, -50, 3000, 2000),
            WorkArea);

        Assert.Equal(WorkArea, clamped);
    }

    [Theory]
    [InlineData(-100, 40)]
    [InlineData(10000, 560)]
    [InlineData(300, 300)]
    public void ClampTop_KeepsDockInsideWorkArea(double candidate, double expected)
    {
        var top = EdgeGeometry.ClampTop(candidate, 480, 40, 1040);

        Assert.Equal(expected, top);
    }

    [Theory]
    [InlineData(0, 200, true)]
    [InlineData(40, 200, false)]
    [InlineData(0, 700, false)]
    public void IsMouseNearDockEdge_RespectsEdgeAndDockRange(
        int x,
        int y,
        bool expected)
    {
        var result = EdgeGeometry.IsMouseNearDockEdge(
            new NativePoint { X = x, Y = y },
            SnapEdge.Left,
            WorkArea,
            dockTop: 100,
            dockHeight: 480,
            threshold: 20);

        Assert.Equal(expected, result);
    }
}
