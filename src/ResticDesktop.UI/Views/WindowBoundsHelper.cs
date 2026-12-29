using System.Windows;

namespace ResticDesktop.UI.Views;

/// <summary>
/// Ensures desktop and modal dialog windows fit safely within the active monitor work area across DPI scales.
/// </summary>
public static class WindowBoundsHelper
{
    public readonly record struct ClampedWindowDimensions(
        double Width,
        double Height,
        double MinWidth,
        double MinHeight,
        double Left,
        double Top
    );

    public static void Attach(Window window, double marginDip = 24)
    {
        window.Loaded += (_, _) => ClampToWorkArea(window, marginDip);
    }

    public static void ClampToWorkArea(Window window, double marginDip = 24)
    {
        var workArea = SystemParameters.WorkArea;
        if (workArea.Width <= 0 || workArea.Height <= 0) return;

        var clamped = ComputeClampedDimensions(
            window.Width,
            window.Height,
            window.MinWidth,
            window.MinHeight,
            workArea,
            marginDip);

        window.MinWidth = clamped.MinWidth;
        window.MinHeight = clamped.MinHeight;
        window.Width = clamped.Width;
        window.Height = clamped.Height;

        if (window.WindowStartupLocation == WindowStartupLocation.CenterScreen)
        {
            window.Left = clamped.Left;
            window.Top = clamped.Top;
        }
        else
        {
            // Keep CenterOwner dialogs inside work area bounds as well
            if (window.Left + window.Width > workArea.Right)
                window.Left = Math.Max(workArea.Left, workArea.Right - window.Width - (marginDip / 2));
            if (window.Top + window.Height > workArea.Bottom)
                window.Top = Math.Max(workArea.Top, workArea.Bottom - window.Height - (marginDip / 2));
            if (window.Left < workArea.Left) window.Left = workArea.Left;
            if (window.Top < workArea.Top) window.Top = workArea.Top;
        }
    }

    public static ClampedWindowDimensions ComputeClampedDimensions(
        double desiredWidth,
        double desiredHeight,
        double minWidth,
        double minHeight,
        Rect workArea,
        double marginDip = 24)
    {
        double maxAvailW = Math.Max(480, workArea.Width - marginDip);
        double maxAvailH = Math.Max(420, workArea.Height - marginDip);

        double effectiveMinW = double.IsNaN(minWidth) ? 480 : Math.Min(minWidth, maxAvailW);
        double effectiveMinH = double.IsNaN(minHeight) ? 420 : Math.Min(minHeight, maxAvailH);

        double finalW = double.IsNaN(desiredWidth) ? maxAvailW : Math.Clamp(desiredWidth, effectiveMinW, maxAvailW);
        double finalH = double.IsNaN(desiredHeight) ? maxAvailH : Math.Clamp(desiredHeight, effectiveMinH, maxAvailH);

        double left = workArea.Left + Math.Max(0, (workArea.Width - finalW) / 2.0);
        double top = workArea.Top + Math.Max(0, (workArea.Height - finalH) / 2.0);

        return new ClampedWindowDimensions(finalW, finalH, effectiveMinW, effectiveMinH, left, top);
    }
}
