using System;
using System.Runtime.InteropServices;
using System.Text;

namespace XHotspot.Services;

/// <summary>
/// 在窗口显示前抓取桌面壁纸层（暂时隐藏桌面图标后 PrintWindow Progman），
/// 只包含壁纸，不包含任何窗口与图标；缩小并模糊后作为「云母」背景的底图。
/// </summary>
public static class DesktopBackdropCapture
{
    /// <summary>缩小倍数：原图像素 / 背景图像素。</summary>
    private const int Downscale = 10;

    public sealed class Result
    {
        /// <summary>BGRA（已置不透明）像素，尺寸为 Width x Height。</summary>
        public byte[] Pixels = Array.Empty<byte>();
        public int Width;
        public int Height;

        /// <summary>该图覆盖的屏幕区域（物理像素）。</summary>
        public int ScreenLeft;
        public int ScreenTop;
        public int ScreenWidth;
        public int ScreenHeight;

        public bool Ok => Width > 0 && Height > 0 && Pixels.Length >= Width * Height * 4;
    }

    public static Result? Capture()
    {
        try
        {
            var progman = FindProgman();
            if (progman == IntPtr.Zero) return null;

            if (!GetWindowRect(progman, out var rect)) return null;
            var left = rect.Left;
            var top = rect.Top;
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return null;

            var pixels = GrabWallpaper(progman, width, height);
            if (pixels is null) return null;

            var smallWidth = Math.Max(1, width / Downscale);
            var smallHeight = Math.Max(1, height / Downscale);
            var small = Downscale32(pixels, width, height, smallWidth, smallHeight);
            if (small is null) return null;

            // 多遍盒式模糊，进一步柔化色块
            BoxBlur(small, smallWidth, smallHeight, 3);
            BoxBlur(small, smallWidth, smallHeight, 3);
            BoxBlur(small, smallWidth, smallHeight, 3);

            return new Result
            {
                Pixels = small,
                Width = smallWidth,
                Height = smallHeight,
                ScreenLeft = left,
                ScreenTop = top,
                ScreenWidth = width,
                ScreenHeight = height
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 抓取桌面壁纸层（PrintWindow Progman，不包含任何窗口）。
    /// 直接抓取即可：桌面图标经 1/10 缩放 + 多遍模糊 + 深色蒙版后已不可见，
    /// 因此不再隐藏图标，避免启动时桌面图标闪烁。
    /// </summary>
    private static byte[]? GrabWallpaper(IntPtr progman, int width, int height)
    {
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;

        var memoryDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, width, height);
        var previous = SelectObject(memoryDc, bitmap);

        try
        {
            if (!PrintWindow(progman, memoryDc, PwRenderFullContent)) return null;

            var buffer = new byte[width * height * 4];
            var info = new BitmapInfo
            {
                Size = 40,
                Width = width,
                Height = -height, // 负数 = 自上而下
                Planes = 1,
                BitCount = 32,
                Compression = 0
            };

            var lines = GetDIBits(memoryDc, bitmap, 0, (uint)height, buffer, ref info, 0);
            return lines == height ? buffer : null;
        }
        finally
        {
            SelectObject(memoryDc, previous);
            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static IntPtr FindProgman()
    {
        var found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            var name = new StringBuilder(64);
            if (GetClassName(hwnd, name, name.Capacity) > 0 && name.ToString() == "Progman")
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static byte[]? Downscale32(byte[] source, int width, int height, int targetWidth, int targetHeight)
    {
        var target = new byte[targetWidth * targetHeight * 4];
        var scaleX = (double)width / targetWidth;
        var scaleY = (double)height / targetHeight;

        for (var y = 0; y < targetHeight; y++)
        {
            var y0 = (int)(y * scaleY);
            var y1 = Math.Min(height, Math.Max(y0 + 1, (int)((y + 1) * scaleY)));
            for (var x = 0; x < targetWidth; x++)
            {
                var x0 = (int)(x * scaleX);
                var x1 = Math.Min(width, Math.Max(x0 + 1, (int)((x + 1) * scaleX)));

                long b = 0, g = 0, r = 0, count = 0;
                for (var sy = y0; sy < y1; sy++)
                {
                    var row = sy * width * 4;
                    for (var sx = x0; sx < x1; sx++)
                    {
                        var index = row + sx * 4;
                        b += source[index];
                        g += source[index + 1];
                        r += source[index + 2];
                        count++;
                    }
                }

                var targetIndex = (y * targetWidth + x) * 4;
                if (count > 0)
                {
                    target[targetIndex] = (byte)(b / count);
                    target[targetIndex + 1] = (byte)(g / count);
                    target[targetIndex + 2] = (byte)(r / count);
                }
                target[targetIndex + 3] = 255;
            }
        }

        return target;
    }

    /// <summary>原地盒式模糊（水平+垂直），radius 为半径像素。</summary>
    private static void BoxBlur(byte[] pixels, int width, int height, int radius)
    {
        if (radius <= 0) return;

        var temp = new byte[pixels.Length];
        var window = radius * 2 + 1;

        // 水平
        for (var y = 0; y < height; y++)
        {
            for (var c = 0; c < 3; c++)
            {
                int sum = 0;
                for (var i = -radius; i <= radius; i++)
                {
                    var x = Math.Clamp(i, 0, width - 1);
                    sum += pixels[(y * width + x) * 4 + c];
                }

                for (var x = 0; x < width; x++)
                {
                    temp[(y * width + x) * 4 + c] = (byte)(sum / window);
                    var addX = Math.Clamp(x + radius + 1, 0, width - 1);
                    var removeX = Math.Clamp(x - radius, 0, width - 1);
                    sum += pixels[(y * width + addX) * 4 + c] - pixels[(y * width + removeX) * 4 + c];
                }
            }
        }

        // 垂直
        for (var x = 0; x < width; x++)
        {
            for (var c = 0; c < 3; c++)
            {
                int sum = 0;
                for (var i = -radius; i <= radius; i++)
                {
                    var y = Math.Clamp(i, 0, height - 1);
                    sum += temp[(y * width + x) * 4 + c];
                }

                for (var y = 0; y < height; y++)
                {
                    pixels[(y * width + x) * 4 + c] = (byte)(sum / window);
                    var addY = Math.Clamp(y + radius + 1, 0, height - 1);
                    var removeY = Math.Clamp(y - radius, 0, height - 1);
                    sum += temp[(addY * width + x) * 4 + c] - temp[(removeY * width + x) * 4 + c];
                }
            }
        }

        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
    }

    private const uint PwRenderFullContent = 2;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ColorsUsed;
        public int ColorsImportant;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);

    [DllImport("gdi32.dll")]
    private static extern IntPtr DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr DeleteObject(IntPtr obj);
}
