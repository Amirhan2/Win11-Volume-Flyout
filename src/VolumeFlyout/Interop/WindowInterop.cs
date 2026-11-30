using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using VolumeFlyout.Services;

namespace VolumeFlyout.Interop;

internal static class WindowInterop
{
    /// <summary>Настоящий acrylic (DWM system backdrop) появился в Win11 22H2.</summary>
    public static bool IsBackdropSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    /// <summary>
    /// Включает DWM-acrylic для не-layered окна. Требует AllowsTransparency=false
    /// и прозрачного фона композиции. Возвращает false, если ОС отказала.
    /// </summary>
    public static bool TryEnableAcrylic(IntPtr hwnd, HwndSource source)
    {
        if (hwnd == IntPtr.Zero || !IsBackdropSupported)
        {
            return false;
        }

        try
        {
            source.CompositionTarget!.BackgroundColor = Colors.Transparent;

            var margins = new NativeMethods.MARGINS
            {
                cxLeftWidth = -1,
                cxRightWidth = -1,
                cyTopHeight = -1,
                cyBottomHeight = -1
            };

            if (NativeMethods.DwmExtendFrameIntoClientArea(hwnd, ref margins) != 0)
            {
                return false;
            }

            var backdrop = NativeMethods.DWMSBT_TRANSIENTWINDOW;
            if (NativeMethods.DwmSetWindowAttribute(
                    hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) != 0)
            {
                return false;
            }

            var dark = 1;
            NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            var round = NativeMethods.DWMWCP_ROUND;
            NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

            return true;
        }
        catch (Exception ex)
        {
            Log.Error("TryEnableAcrylic", ex);
            return false;
        }
    }
    /// <summary>
    /// WS_EX_NOACTIVATE — окно не получает активацию при клике;
    /// WS_EX_TOOLWINDOW — не появляется в Alt+Tab и на панели задач.
    /// </summary>
    public static void MakeNonActivatingOverlay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
    }

    /// <summary>Позиция в физических пикселях, размер не трогаем, окно не активируем.</summary>
    public static void SetPositionPx(IntPtr hwnd, int left, int top)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            left,
            top,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Рабочая область монитора, на котором находится активное окно
    /// (для игр/полноэкранных приложений это важнее, чем основной монитор).
    /// </summary>
    public static Rect GetActiveWorkArea(out double scale)
    {
        scale = 1.0;

        IntPtr monitor = IntPtr.Zero;
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground != IntPtr.Zero)
        {
            monitor = NativeMethods.MonitorFromWindow(foreground, NativeMethods.MONITOR_DEFAULTTONEAREST);
        }

        if (monitor == IntPtr.Zero)
        {
            var origin = new NativeMethods.POINT();
            monitor = NativeMethods.MonitorFromPoint(origin, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        }

        if (monitor == IntPtr.Zero)
        {
            return new Rect(0, 0, 1920, 1080);
        }

        try
        {
            if (NativeMethods.GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX > 0)
            {
                scale = dpiX / 96.0;
            }
        }
        catch (Exception ex)
        {
            Log.Error("GetDpiForMonitor", ex);
        }

        var info = new NativeMethods.MONITORINFO
        {
            cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>()
        };

        if (!NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            return new Rect(0, 0, 1920, 1080);
        }

        var work = info.rcWork;
        return new Rect(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
    }
}
