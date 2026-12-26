using System.Runtime.InteropServices;

namespace ClassPilot.Core.Infrastructure;

/// <summary>窗口置顶 / 点击穿透 / 无焦点等 Win32 辅助。</summary>
public static class NativeMethods
{
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT pt);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    /// <summary>v1.15 U11：等待 DWM 完成一帧合成（用于隐藏气泡后截取“不含气泡自身”的背景）。</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string? className, string? windowName);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
        => IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value)
        => IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, value) : new IntPtr(SetWindowLong32(hWnd, nIndex, value.ToInt32()));

    /// <summary>把窗口重新压到最顶层，且不激活窗口。</summary>
    public static void ReassertTopmost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
    }

    public static void SetClickThrough(IntPtr hwnd, bool enable)
    {
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        style = enable ? style | WS_EX_TRANSPARENT | WS_EX_LAYERED : style & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    public static void SetToolWindow(IntPtr hwnd, bool enable)
    {
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        style = enable ? style | WS_EX_TOOLWINDOW : style & ~WS_EX_TOOLWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    public static void SetNoActivate(IntPtr hwnd, bool enable)
    {
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        style = enable ? style | WS_EX_NOACTIVATE : style & ~WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    // =========================================================================
    // v1.15 U13：多显示器 / DPI 适配辅助
    // 坐标口径：WPF 的 Window.Left/Top = 物理屏幕坐标 ÷ 窗口所在显示器的 DPI 缩放。
    // 显示器工作区同时保留物理像素与按该显示器缩放换算的 DIP；纯换算函数不依赖窗口，便于单测。
    // =========================================================================

    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int MONITORINFOF_PRIMARY = 0x00000001;
    private const int MDT_EFFECTIVE_DPI = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", EntryPoint = "MonitorFromPoint")]
    private static extern IntPtr MonitorFromPointNative(POINT pt, uint dwFlags);

    [DllImport("user32.dll", EntryPoint = "MonitorFromWindow")]
    private static extern IntPtr MonitorFromWindowNative(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoNative(IntPtr hMonitor, ref MONITORINFO lpmi);

    // v1.16 修复：此前缺少 EntryPoint，托管方法名 GetDpiForMonitorNative 在 shcore.dll 中不存在，
    // 每次调用都抛 EntryPointNotFoundException 并被 catch 吞掉 → 缩放恒按 1.0 处理。
    // 在 175% 缩放的屏幕上，宠物窗把 2520 DIP 当成工作区右缘，WPF 再乘 1.75 → 窗口落到物理 (4172,2517) 屏外。
    [DllImport("shcore.dll", EntryPoint = "GetDpiForMonitor")]
    private static extern int GetDpiForMonitorNative(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", EntryPoint = "GetDpiForSystem")]
    private static extern uint GetDpiForSystemNative();

    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint GetDpiForWindowNative(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    private static extern bool GetWindowRectNative(IntPtr hWnd, out RECT lpRect);

    /// <summary>显示器有效工作区（物理像素 + DPI 缩放）；DIP 为物理坐标 ÷ 该显示器缩放。</summary>
    public readonly record struct MonitorWorkArea(
        IntPtr Handle,
        bool IsPrimary,
        double PhysLeft,
        double PhysTop,
        double PhysRight,
        double PhysBottom,
        double ScaleX,
        double ScaleY)
    {
        public double DipLeft => PhysLeft / ScaleX;
        public double DipTop => PhysTop / ScaleY;
        public double DipRight => PhysRight / ScaleX;
        public double DipBottom => PhysBottom / ScaleY;
        public double DipWidth => DipRight - DipLeft;
        public double DipHeight => DipBottom - DipTop;
        public double PhysWidth => PhysRight - PhysLeft;
        public double PhysHeight => PhysBottom - PhysTop;
        public bool IsValid => ScaleX > 0.01 && ScaleY > 0.01 && PhysRight > PhysLeft && PhysBottom > PhysTop;
    }

    /// <summary>物理工作区 + DPI 缩放 → 显示器工作区（纯函数；非法缩放按 1.0 处理）。</summary>
    public static MonitorWorkArea CreateMonitorWorkArea(
        IntPtr handle, bool isPrimary,
        double physLeft, double physTop, double physRight, double physBottom,
        double scaleX, double scaleY)
        => new(handle, isPrimary, physLeft, physTop, physRight, physBottom,
            scaleX > 0.01 ? scaleX : 1.0, scaleY > 0.01 ? scaleY : 1.0);

    /// <summary>物理像素 → DIP（物理 ÷ 缩放；缩放非法按 1.0）。</summary>
    public static double PhysicalToDip(double physical, double scale)
        => physical / (scale > 0.01 ? scale : 1.0);

    /// <summary>DIP → 物理像素（DIP × 缩放；缩放非法按 1.0）。</summary>
    public static double DipToPhysical(double dip, double scale)
        => dip * (scale > 0.01 ? scale : 1.0);

    /// <summary>
    /// 拖动：以“窗口当前物理左上角 + 本次物理光标位移”得到目标物理位置，再按窗口当前所在显示器缩放换成 WPF Left/Top（DIP）。
    /// 每次都以窗口真实位置为基准，跨不同缩放显示器拖动不跳变、不累计舍入误差。
    /// </summary>
    public static (double Left, double Top) ComputeDragDip(
        double windowPhysLeft, double windowPhysTop,
        double lastCursorPhysX, double lastCursorPhysY,
        double cursorPhysX, double cursorPhysY,
        double scaleX, double scaleY)
        => (PhysicalToDip(windowPhysLeft + (cursorPhysX - lastCursorPhysX), scaleX),
            PhysicalToDip(windowPhysTop + (cursorPhysY - lastCursorPhysY), scaleY));

    /// <summary>
    /// 把窗口 DIP 左上角夹进显示器 DIP 工作区；窗口比工作区大时贴工作区右/下边（沿用原 ApplyLayout 语义）。
    /// </summary>
    public static (double Left, double Top) ClampWindowDipPosition(
        double leftDip, double topDip, double windowDipWidth, double windowDipHeight, MonitorWorkArea work)
    {
        var clampedLeft = windowDipWidth <= work.DipWidth
            ? Math.Clamp(leftDip, work.DipLeft, Math.Max(work.DipLeft, work.DipRight - windowDipWidth))
            : work.DipRight - windowDipWidth;
        var clampedTop = windowDipHeight <= work.DipHeight
            ? Math.Clamp(topDip, work.DipTop, Math.Max(work.DipTop, work.DipBottom - windowDipHeight))
            : work.DipBottom - windowDipHeight;
        return (clampedLeft, clampedTop);
    }

    /// <summary>
    /// 按目标显示器工作区（物理 + 缩放）与 DIP 右边距/下边距（相对工作区右/下边）还原窗口左上角 DIP。
    /// 返回值未取整、已夹进工作区，由调用方决定取整方式。
    /// </summary>
    public static (double Left, double Top) ComputeWindowDipFromMargins(
        double windowDipWidth, double windowDipHeight,
        double rightMarginDip, double bottomMarginDip,
        double workPhysLeft, double workPhysTop, double workPhysRight, double workPhysBottom,
        double scaleX, double scaleY)
    {
        var work = CreateMonitorWorkArea(IntPtr.Zero, false, workPhysLeft, workPhysTop, workPhysRight, workPhysBottom, scaleX, scaleY);
        var desiredLeft = work.DipRight - rightMarginDip - windowDipWidth;
        var desiredTop = work.DipBottom - bottomMarginDip - windowDipHeight;
        return ClampWindowDipPosition(desiredLeft, desiredTop, windowDipWidth, windowDipHeight, work);
    }

    /// <summary>
    /// 把窗口（以“左上角 + 右缘/底缘在窗口内的 DIP 偏移”描述）换算为相对目标显示器工作区右/下边的 DIP 边距。
    /// 用于 PetWindow 保存位置：同一显示器内往返换算能还原到同一位置。
    /// </summary>
    public static (double RightMargin, double BottomMargin) ComputeRightBottomMargins(
        double windowDipLeft, double windowDipTop, double rightEdgeInWindowDip, double bottomEdgeInWindowDip,
        double workPhysLeft, double workPhysTop, double workPhysRight, double workPhysBottom,
        double scaleX, double scaleY)
    {
        var work = CreateMonitorWorkArea(IntPtr.Zero, false, workPhysLeft, workPhysTop, workPhysRight, workPhysBottom, scaleX, scaleY);
        return (work.DipRight - (windowDipLeft + rightEdgeInWindowDip),
            work.DipBottom - (windowDipTop + bottomEdgeInWindowDip));
    }

    /// <summary>持久化边距上限（DIP），与 AppSettings.Normalize 的 [0,4000] 一致。</summary>
    public const double MaxPersistedMarginDip = 4000;

    /// <summary>
    /// v1.16：清洗持久化/外部传入的边距——NaN/Infinity 回退到 <paramref name="fallback"/>（默认 0），再限制到 [0, max]。
    /// 旧版（v1.15 的 DPI 换算回归）或手改 settings.json 可能留下非法/超大边距，启动时必须先经过这里。
    /// </summary>
    public static double SanitizeMarginDip(double value, double fallback = 0, double max = MaxPersistedMarginDip)
    {
        var safeFallback = double.IsNaN(fallback) || double.IsInfinity(fallback) ? 0 : Math.Clamp(fallback, 0, max);
        if (double.IsNaN(value) || double.IsInfinity(value)) return safeFallback;
        return Math.Clamp(value, 0, max);
    }

    /// <summary>
    /// v1.16：宠物窗（可见态）左上角的 DIP 位置 = 清洗边距 + 按目标显示器工作区（物理 + DPI 缩放）还原 + 夹回工作区。
    /// <paramref name="petRightInWindowDip"/> / <paramref name="petBottomInWindowDip"/> 是宠物主体右缘/下缘在窗口内的 DIP 偏移
    /// （窗口四周还有 24 DIP 透明留白）。边距超过工作区尺寸视为坏值（旧 DPI 语义/换屏/手改），按 0 贴右下角；
    /// 其余任何值经 ClampWindowDipPosition 后都保证宠物主体完整落在工作区内。
    /// </summary>
    public static (double Left, double Top) ComputePetWindowDipPosition(
        double petRightInWindowDip, double petBottomInWindowDip,
        double rawRightMarginDip, double rawBottomMarginDip,
        MonitorWorkArea work)
    {
        // 非法/未初始化的显示器信息（例如 default 结构体，Scale=0 → Dip 为 NaN）：退回原点，绝不返回 NaN。
        if (!work.IsValid) return (0, 0);
        var bodyW = Math.Max(1, petRightInWindowDip);
        var bodyH = Math.Max(1, petBottomInWindowDip);
        var right = SanitizeMarginDip(rawRightMarginDip);
        var bottom = SanitizeMarginDip(rawBottomMarginDip);
        if (right > work.DipWidth - 1) right = 0;
        if (bottom > work.DipHeight - 1) bottom = 0;
        var (left, top) = ComputeWindowDipFromMargins(bodyW, bodyH, right, bottom,
            work.PhysLeft, work.PhysTop, work.PhysRight, work.PhysBottom, work.ScaleX, work.ScaleY);
        return ClampWindowDipPosition(left, top, bodyW, bodyH, work);
    }

    /// <summary>把窗口物理左上角夹进显示器物理工作区（窗口比工作区大时贴右/下边，与 ClampWindowDipPosition 同语义）。</summary>
    public static (double Left, double Top) ClampWindowPhysicalPosition(
        double leftPhys, double topPhys, double windowPhysWidth, double windowPhysHeight, MonitorWorkArea work)
    {
        var clampedLeft = windowPhysWidth <= work.PhysWidth
            ? Math.Clamp(leftPhys, work.PhysLeft, Math.Max(work.PhysLeft, work.PhysRight - windowPhysWidth))
            : work.PhysRight - windowPhysWidth;
        var clampedTop = windowPhysHeight <= work.PhysHeight
            ? Math.Clamp(topPhys, work.PhysTop, Math.Max(work.PhysTop, work.PhysBottom - windowPhysHeight))
            : work.PhysBottom - windowPhysHeight;
        return (clampedLeft, clampedTop);
    }

    /// <summary>读取显示器工作区（物理工作区 + 有效 DPI）；任一系统 API 失败返回 false，由调用方回退主屏逻辑。</summary>
    public static bool TryGetMonitorWorkArea(IntPtr hMonitor, out MonitorWorkArea area)
    {
        area = default;
        if (hMonitor == IntPtr.Zero) return false;
        try
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfoNative(hMonitor, ref info)) return false;
            var sx = 1.0;
            var sy = 1.0;
            try
            {
                if (GetDpiForMonitorNative(hMonitor, MDT_EFFECTIVE_DPI, out var dpiX, out var dpiY) == 0 && dpiX > 0 && dpiY > 0)
                {
                    sx = dpiX / 96.0;
                    sy = dpiY / 96.0;
                }
            }
            catch
            {
                // shcore.dll / GetDpiForMonitor 不可用时按 100% 处理
            }
            area = CreateMonitorWorkArea(hMonitor, (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom, sx, sy);
            return area.IsValid;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>取屏幕物理坐标处的显示器工作区（取不到/失败返回 false）。</summary>
    public static bool TryGetMonitorWorkAreaAtPoint(int physX, int physY, out MonitorWorkArea area)
    {
        area = default;
        try
        {
            var hmon = MonitorFromPointNative(new POINT { X = physX, Y = physY }, MONITOR_DEFAULTTONEAREST);
            return TryGetMonitorWorkArea(hmon, out area);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>取窗口所在（最近）显示器的工作区；失败返回 false。</summary>
    public static bool TryGetMonitorWorkAreaAtWindow(IntPtr hwnd, out MonitorWorkArea area)
    {
        area = default;
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            var hmon = MonitorFromWindowNative(hwnd, MONITOR_DEFAULTTONEAREST);
            if (!TryGetMonitorWorkArea(hmon, out area)) return false;
            // v1.16：WPF 的 Window.Left/Top 按“窗口自身 DPI”换算物理坐标，优先用 GetDpiForWindow 与 WPF 口径严格对齐；
            // 失败时保留 GetDpiForMonitor 的结果（两者在 PerMonitorV2 下对同一窗口所在屏应一致）。
            try
            {
                var dpi = GetDpiForWindowNative(hwnd);
                if (dpi > 0)
                {
                    var s = dpi / 96.0;
                    area = CreateMonitorWorkArea(area.Handle, area.IsPrimary, area.PhysLeft, area.PhysTop,
                        area.PhysRight, area.PhysBottom, s, s);
                }
            }
            catch
            {
                // user32 GetDpiForWindow 不可用（Win10 1607 之前）时沿用 GetDpiForMonitor 的缩放
            }
            return area.IsValid;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>取主显示器工作区（主屏左上角物理坐标恒为 0,0）；失败返回 false。</summary>
    public static bool TryGetPrimaryMonitorWorkArea(out MonitorWorkArea area)
    {
        area = default;
        try
        {
            var hmon = MonitorFromPointNative(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTONEAREST);
            return TryGetMonitorWorkArea(hmon, out area);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>取屏幕物理坐标处显示器的 DPI 缩放（原生 API 失败时回退 GetDpiForSystem，再失败按 1.0）。</summary>
    public static bool TryGetDpiScaleAtPoint(int physX, int physY, out double scaleX, out double scaleY)
    {
        scaleX = scaleY = 1.0;
        if (TryGetMonitorWorkAreaAtPoint(physX, physY, out var area))
        {
            scaleX = area.ScaleX;
            scaleY = area.ScaleY;
            return true;
        }
        return false;
    }

    /// <summary>主显示器（系统）DPI 缩放；API 不可用时按 1.0。</summary>
    public static void GetPrimaryDpiScale(out double scaleX, out double scaleY)
    {
        scaleX = scaleY = 1.0;
        try
        {
            var dpi = GetDpiForSystemNative();
            if (dpi > 0)
            {
                scaleX = dpi / 96.0;
                scaleY = dpi / 96.0;
            }
        }
        catch
        {
            // 保持 1.0，等同于旧版按 96 DPI 的换算
        }
    }

    /// <summary>读取窗口当前物理矩形（屏幕物理像素）；失败返回 false。</summary>
    public static bool TryGetWindowRect(IntPtr hwnd, out RECT rect)
    {
        rect = default;
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            return GetWindowRectNative(hwnd, out rect);
        }
        catch
        {
            return false;
        }
    }
}
