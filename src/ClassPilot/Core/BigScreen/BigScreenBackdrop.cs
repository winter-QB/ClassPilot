using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Core.BigScreen;

/// <summary>
/// v1.16.0 教室大屏背景：在窗口显示前抓取物理主屏（BitBlt），缩小到 0.5 倍并冻结；
/// 高斯模糊（半径 24）由窗口的 BlurEffect 负责（与 RemoteDecreeWindow 的截屏+模糊方案一致）。
/// 任何失败都返回 null，由窗口回退到深色渐变/纯深蓝背景。
/// </summary>
public static class BigScreenBackdrop
{
    public const double Scale = 0.5;
    public const double BlurRadius = 24;

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const uint SRCCOPY = 0x00CC0020;

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hDc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr destDc, int x, int y, int width, int height,
        IntPtr srcDc, int srcX, int srcY, uint rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDc);

    /// <summary>主屏物理像素尺寸（抓屏与窗口铺满时共用）。</summary>
    public static (int Width, int Height) PrimaryPhysicalSize()
    {
        try { return (GetSystemMetrics(SM_CXSCREEN), GetSystemMetrics(SM_CYSCREEN)); }
        catch { return (0, 0); }
    }

    /// <summary>抓取物理主屏当前画面并缩到 0.5 倍；失败返回 null（不抛异常）。</summary>
    public static BitmapSource? CapturePrimaryScreen()
    {
        var screenDc = IntPtr.Zero;
        var memoryDc = IntPtr.Zero;
        var hBitmap = IntPtr.Zero;
        try
        {
            var (width, height) = PrimaryPhysicalSize();
            if (width <= 0 || height <= 0) return null;
            screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;
            memoryDc = CreateCompatibleDC(screenDc);
            hBitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memoryDc == IntPtr.Zero || hBitmap == IntPtr.Zero) return null;

            var old = SelectObject(memoryDc, hBitmap);
            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, 0, 0, SRCCOPY)) return null;

            var source = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            var scaled = new TransformedBitmap(source, new ScaleTransform(Scale, Scale));
            scaled.Freeze();
            return scaled;
        }
        catch (Exception ex)
        {
            Log.Warn($"大屏背景抓取失败（将回退深色渐变）：{ex.Message}");
            return null;
        }
        finally
        {
            try
            {
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (memoryDc != IntPtr.Zero) DeleteDC(memoryDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
            catch { /* ignore */ }
        }
    }

    /// <summary>与 RemoteDecreeWindow 一致的 Gaussian 模糊（Radius 24，Performance 渲染偏好）。</summary>
    public static BlurEffect CreateBlur() => new()
    {
        Radius = BlurRadius,
        KernelType = KernelType.Gaussian,
        RenderingBias = RenderingBias.Performance
    };
}
