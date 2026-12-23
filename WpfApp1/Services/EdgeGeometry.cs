using System.Windows;
using WpfApp1.Models;

namespace WpfApp1.Services;

public static class EdgeGeometry
{
    public static Rect ClampToWorkArea(Rect windowBounds, Rect workArea)
    {
        var workWidth = Math.Max(0, workArea.Width);
        var workHeight = Math.Max(0, workArea.Height);
        var width = Math.Min(Math.Max(0, windowBounds.Width), workWidth);
        var height = Math.Min(Math.Max(0, windowBounds.Height), workHeight);

        var maxLeft = workArea.Left + workWidth - width;
        var maxTop = workArea.Top + workHeight - height;
        var left = Math.Clamp(windowBounds.Left, workArea.Left, maxLeft);
        var top = Math.Clamp(windowBounds.Top, workArea.Top, maxTop);

        return new Rect(left, top, width, height);
    }

    public static SnapEdge DetectSnapEdge(
        Rect windowBounds,
        Rect workArea,
        double snapMargin)
    {
        var nearLeft = windowBounds.Left <= workArea.Left + snapMargin;
        var nearRight = windowBounds.Right >= workArea.Right - snapMargin;

        if (!nearLeft && !nearRight)
        {
            return SnapEdge.None;
        }

        if (nearLeft && !nearRight)
        {
            return SnapEdge.Left;
        }

        if (nearRight && !nearLeft)
        {
            return SnapEdge.Right;
        }

        var leftScore = workArea.Left + snapMargin - windowBounds.Left;
        var rightScore = windowBounds.Right - (workArea.Right - snapMargin);
        return leftScore >= rightScore ? SnapEdge.Left : SnapEdge.Right;
    }

    public static bool IsMouseNearDockEdge(
        NativePoint mousePosition,
        SnapEdge edge,
        Rect workArea,
        double dockTop,
        double dockHeight,
        double threshold)
    {
        var dockBottom = dockTop + dockHeight;
        if (mousePosition.Y < dockTop || mousePosition.Y > dockBottom)
        {
            return false;
        }

        return edge switch
        {
            SnapEdge.Left => mousePosition.X <= workArea.Left + threshold,
            SnapEdge.Right => mousePosition.X >= workArea.Right - threshold,
            _ => false
        };
    }

    public static double ClampTop(double candidateTop, double height, double workTop, double workBottom)
    {
        var maxTop = workBottom - height;
        if (maxTop < workTop)
        {
            return workTop;
        }

        if (!double.IsFinite(candidateTop))
        {
            return workTop;
        }

        return Math.Clamp(candidateTop, workTop, maxTop);
    }
}
