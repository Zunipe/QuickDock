using System.Runtime.InteropServices;
using System.Windows;
using WpfApp1.Models;

namespace WpfApp1.Services;

public class EdgeSnapManager
{
    private const int SnapMargin = 20;
    private const int CollapsedThickness = 6;
    private const double ItemColumnWidth = 100;
    private const double WindowChromeWidth = 110;
    private const int MinimumItemColumns = 2;

    public void ApplySnap(Window window, AppSettings settings, bool collapse = false)
    {
        var workArea = GetWorkAreaForWindow(window);
        var dpiScale = GetDpiScale(window);
        var workAreaDip = ToDipRect(workArea, dpiScale);
        var useEdgeSnap = settings.EnableEdgeSnap && settings.SnapEdge != SnapEdge.None;
        var expandedWidth = useEdgeSnap
            ? GetSnappedExpandedWidth(settings.ExpandedWidth, workAreaDip.Width)
            : Math.Min(settings.ExpandedWidth, workAreaDip.Width);
        var expandedHeight = Math.Min(settings.ExpandedHeight, workAreaDip.Height);
        var dockTop = GetDockTop(window, settings, workArea, dpiScale);

        if (!settings.EnableEdgeSnap || settings.SnapEdge == SnapEdge.None)
        {
            var requestedLeft = settings.WindowLeft ?? window.Left;
            var requestedTop = settings.WindowTop ?? window.Top;
            var clamped = EdgeGeometry.ClampToWorkArea(
                new Rect(requestedLeft, requestedTop, expandedWidth, expandedHeight),
                workAreaDip);

            window.Left = clamped.Left;
            window.Top = clamped.Top;
            window.Width = clamped.Width;
            window.Height = clamped.Height;
            return;
        }

        double left, top, width, height;

        switch (settings.SnapEdge)
        {
            case SnapEdge.Left:
                left = workAreaDip.Left;
                top = dockTop;
                width = collapse ? CollapsedThickness : expandedWidth;
                height = expandedHeight;
                break;
            case SnapEdge.Right:
                width = collapse ? CollapsedThickness : expandedWidth;
                height = expandedHeight;
                left = workAreaDip.Right - width;
                top = dockTop;
                break;
            default:
                left = window.Left;
                top = window.Top;
                width = expandedWidth;
                height = expandedHeight;
                break;
        }

        window.Left = left;
        window.Top = top;
        window.Width = width;
        window.Height = height;
    }

    private static double GetSnappedExpandedWidth(double preferredWidth, double availableWidth)
    {
        var usableWidth = Math.Min(preferredWidth, availableWidth);
        var availableColumns = (int)Math.Floor(
            Math.Max(0, usableWidth - WindowChromeWidth) / ItemColumnWidth);
        var columns = Math.Max(MinimumItemColumns, availableColumns);

        return Math.Min(
            WindowChromeWidth + columns * ItemColumnWidth,
            availableWidth);
    }

    public SnapEdge DetectSnapEdge(Window window)
    {
        var workArea = GetWorkAreaForWindow(window);
        var dpiScale = GetDpiScale(window);
        var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;

        return EdgeGeometry.DetectSnapEdge(
            new Rect(
                window.Left * dpiScale,
                window.Top * dpiScale,
                width * dpiScale,
                height * dpiScale),
            ToRect(workArea),
            SnapMargin * dpiScale);
    }

    public bool IsMouseNearDockEdge(Window window, AppSettings settings, NativePoint mousePos)
    {
        if (!settings.EnableEdgeSnap || settings.SnapEdge == SnapEdge.None)
        {
            return false;
        }

        var workArea = GetWorkAreaForWindow(window);
        var dpiScale = GetDpiScale(window);
        var threshold = settings.ProximityThreshold;
        var dockTop = (int)(GetDockTop(window, settings, workArea, dpiScale) * dpiScale);
        var dockHeight = (int)(Math.Min(settings.ExpandedHeight, workArea.Height / dpiScale) * dpiScale);

        return EdgeGeometry.IsMouseNearDockEdge(
            mousePos,
            settings.SnapEdge,
            ToRect(workArea),
            dockTop,
            dockHeight,
            threshold);
    }

    private static double GetDockTop(Window window, AppSettings settings, WorkAreaRect workArea, double dpiScale)
    {
        var height = settings.ExpandedHeight;
        var minTop = workArea.Top / dpiScale;
        var maxBottom = workArea.Bottom / dpiScale;
        var effectiveHeight = Math.Min(height, maxBottom - minTop);
        var preferredTop = settings.WindowTop ?? window.Top;
        return EdgeGeometry.ClampTop(preferredTop, effectiveHeight, minTop, maxBottom);
    }

    private static Rect ToRect(WorkAreaRect workArea)
    {
        return new Rect(workArea.Left, workArea.Top, workArea.Width, workArea.Height);
    }

    private static Rect ToDipRect(WorkAreaRect workArea, double dpiScale)
    {
        return new Rect(
            workArea.Left / dpiScale,
            workArea.Top / dpiScale,
            workArea.Width / dpiScale,
            workArea.Height / dpiScale);
    }

    private static WorkAreaRect GetWorkAreaForWindow(Window window)
    {
        var dpiScale = GetDpiScale(window);
        var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        var centerX = (int)((window.Left + width / 2) * dpiScale);
        var centerY = (int)((window.Top + height / 2) * dpiScale);
        var hMonitor = MonitorFromPoint(new MonitorNativePoint { X = centerX, Y = centerY }, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(hMonitor, ref info);
        return info.WorkArea;
    }

    private static double GetDpiScale(Window window)
    {
        var source = PresentationSource.FromVisual(window);
        if (source?.CompositionTarget != null)
        {
            return source.CompositionTarget.TransformToDevice.M11;
        }

        return 1.0;
    }

    private const uint MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(MonitorNativePoint pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorNativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public WorkAreaRect Monitor;
        public WorkAreaRect WorkArea;
        public uint Flags;
    }

    internal struct WorkAreaRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }
}
