using System.Diagnostics;
using System.Runtime.InteropServices;
using static SkeinLink.App.UI.StartPanel.StartPanelNative;

namespace SkeinLink.App.UI.StartPanel;

internal enum PlacementSide { None, Right, Left }

internal readonly record struct PlacementResult(
    PlacementSide Side,
    RECT PanelRect,
    RECT StartVisualRect,
    RECT WorkArea,
    uint Dpi,
    string GeometrySource);

internal static class StartPanelGeometry
{
    public const int DefaultPanelWidthDip = 280;
    public const int Win11GapDip = 12;
    public const int Win10GapDip = 4;
    public const int DefaultEdgeMarginDip = 12;
    public const int StartRgnOuterPadDip = 12;

    public static bool TryGetMonitorWorkAreaAndDpi(IntPtr hwnd, out RECT workArea, out uint dpi)
    {
        workArea = default;
        dpi = 96;
        IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return false;
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(hMon, ref mi)) return false;
        workArea = mi.rcWork;
        if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dx, out _) == 0 && dx > 0)
            dpi = dx;
        else
        {
            uint wd = GetDpiForWindow(hwnd);
            if (wd > 0) dpi = wd;
        }
        return workArea.Width > 0 && workArea.Height > 0;
    }

    public static bool TryResolveStartVisualRect(
        IntPtr startHwnd,
        RECT workArea,
        uint dpi,
        out RECT visualRect,
        out string source)
    {
        visualRect = default;
        source = "unknown";
        if (startHwnd == IntPtr.Zero || !IsWindow(startHwnd) || !IsWindowVisible(startHwnd))
            return false;
        if (GetCloaked(startHwnd) != 0)
            return false;
        if (!GetWindowRect(startHwnd, out RECT winRect) || winRect.Width <= 0 || winRect.Height <= 0)
            return false;

        double scale = dpi / 96.0;
        int padPx = (int)Math.Round(StartRgnOuterPadDip * scale);
        int rgnType = GetWindowRgnBox(startHwnd, out RECT rgnBox);
        if (rgnType is 2 or 3 && rgnBox.Width > padPx * 4 && rgnBox.Height > padPx * 4)
        {
            var screenRgn = new RECT
            {
                Left = winRect.Left + rgnBox.Left,
                Top = winRect.Top + rgnBox.Top,
                Right = winRect.Left + rgnBox.Right,
                Bottom = winRect.Top + rgnBox.Bottom
            };
            if (screenRgn.Top >= workArea.Bottom || screenRgn.Bottom <= workArea.Top
                || screenRgn.Left >= workArea.Right || screenRgn.Right <= workArea.Left)
            {
                return false;
            }
            visualRect = new RECT
            {
                Left = Math.Max(workArea.Left, screenRgn.Left + padPx),
                Top = Math.Max(workArea.Top, screenRgn.Top + padPx),
                Right = Math.Min(workArea.Right, screenRgn.Right - padPx),
                Bottom = Math.Min(workArea.Bottom, screenRgn.Bottom - padPx)
            };
            source = $"WindowRgn(type={rgnType})";
            ExpandForSeparatePhoneLinkWindow(ref visualRect, workArea, ref source);
            return visualRect.Width >= (int)Math.Round(200 * scale) && visualRect.Height >= (int)Math.Round(200 * scale);
        }

        if (DwmGetWindowAttribute(startHwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT dwmRect, Marshal.SizeOf<RECT>()) == 0
            && dwmRect.Width > 0 && dwmRect.Height > 0
            && dwmRect.Width < workArea.Width - padPx * 2)
        {
            visualRect = dwmRect;
            source = "DwmExtendedFrameBounds";
            ExpandForSeparatePhoneLinkWindow(ref visualRect, workArea, ref source);
            return true;
        }
        return false;
    }

    private static void ExpandForSeparatePhoneLinkWindow(ref RECT visualRect, RECT workArea, ref string source)
    {
        RECT current = visualRect;
        bool expanded = false;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetCloaked(hwnd) != 0) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return true;
            string proc;
            try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { return true; }
            if (!proc.Equals("PhoneExperienceHost", StringComparison.OrdinalIgnoreCase)) return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT pr, Marshal.SizeOf<RECT>()) != 0)
                GetWindowRect(hwnd, out pr);
            if (pr.Width < 120 || pr.Height < 200) return true;
            bool verticalOverlap = Math.Min(pr.Bottom, current.Bottom) - Math.Max(pr.Top, current.Top) > current.Height / 2;
            bool insideWork = pr.Left >= workArea.Left && pr.Right <= workArea.Right;
            if (verticalOverlap && insideWork)
            {
                current.Left = Math.Min(current.Left, pr.Left);
                current.Right = Math.Max(current.Right, pr.Right);
                expanded = true;
            }
            return true;
        }, IntPtr.Zero);
        if (expanded)
        {
            visualRect = current;
            source += "+PhoneExperienceHost";
        }
    }

    public static PlacementResult ComputePlacement(
        RECT startVisual,
        RECT workArea,
        uint dpi,
        int panelWidthDip,
        string geometrySource,
        int gapDip = Win11GapDip)
    {
        double scale = dpi / 96.0;
        int widthPx = (int)Math.Round(panelWidthDip * scale);
        int gapPx = (int)Math.Round(gapDip * scale);
        int edgePx = (int)Math.Round(DefaultEdgeMarginDip * scale);
        int top = Math.Clamp(startVisual.Top, workArea.Top + edgePx, workArea.Bottom - edgePx);
        int bottom = Math.Clamp(startVisual.Bottom, top + 1, workArea.Bottom - edgePx);
        int height = bottom - top;
        if (height < (int)Math.Round(160 * scale) || widthPx <= 0)
        {
            return new PlacementResult(PlacementSide.None, default, startVisual, workArea, dpi, geometrySource);
        }

        int rightX = startVisual.Right + gapPx;
        if (rightX + widthPx + edgePx <= workArea.Right)
        {
            var rect = new RECT { Left = rightX, Top = top, Right = rightX + widthPx, Bottom = bottom };
            return new PlacementResult(PlacementSide.Right, rect, startVisual, workArea, dpi, geometrySource);
        }

        int leftX = startVisual.Left - gapPx - widthPx;
        if (leftX >= workArea.Left + edgePx)
        {
            var rect = new RECT { Left = leftX, Top = top, Right = leftX + widthPx, Bottom = bottom };
            return new PlacementResult(PlacementSide.Left, rect, startVisual, workArea, dpi, geometrySource);
        }

        return new PlacementResult(PlacementSide.None, default, startVisual, workArea, dpi, geometrySource);
    }
}
