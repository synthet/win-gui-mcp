using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using WinGuiMcp.Common;
using WinGuiMcp.Overlay;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Capture;

public sealed class WindowCapture
{
    public const string MethodWgc = "wgc";
    public const string MethodPrintWindow = "printWindow";
    public const string MethodDesktop = "desktop";

    public CaptureResult Capture(nint? handle, CaptureRegion? region, double scale) =>
        Capture(handle, region, scale, forceMethod: null);

    /// <param name="forceMethod">Tests only: use just this method, <see cref="MethodWgc"/> or <see cref="MethodDesktop"/>. A failing
    /// <see cref="MethodWgc"/> then throws instead of falling back.</param>
    internal CaptureResult Capture(nint? handle, CaptureRegion? region, double scale, string? forceMethod)
    {
        try
        {
            if (handle is 0)
                throw new ToolException(ErrorCodes.InvalidArgument, "handle must be a non-zero HWND integer.");

            var source = CaptureBitmap(handle, forceMethod);
            using var bitmap = source.Bitmap;
            var (originX, originY) = ImageOrigin(source.OriginX, source.OriginY, region, bitmap.Width, bitmap.Height);
            using var cropped = ApplyRegion(bitmap, region);
            using var scaled = ApplyScale(cropped, scale, out var finalWidth, out var finalHeight);

            using var ms = new MemoryStream();
            scaled.Save(ms, ImageFormat.Png);

            return new CaptureResult
            {
                ImageBase64 = Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length),
                MimeType = "image/png",
                Width = finalWidth,
                Height = finalHeight,
                OriginX = originX,
                OriginY = originY,
                Scale = EffectiveScale(scale),
                CaptureMethod = source.Method,
                WindowRect = source.WindowRect,
                Occluded = source.Occluded,
                FrameHash = FrameHash.Of(scaled).Hash,
                View = source.ViewOf(originX, originY, cropped)
            };
        }
        catch (ToolException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ToolException(ErrorCodes.CaptureFailed, $"Screenshot capture failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Captures like <see cref="Capture"/> but writes a PNG to <paramref name="outputPath"/> instead of
    /// returning base64 (large captures overflow MCP tool results). Returns path, size, SHA-256 and the same metadata.
    /// Callers check the path first (<see cref="CapturePaths"/>).
    /// </summary>
    public CaptureFileResult CaptureToFile(nint? handle, CaptureRegion? region, double scale, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ToolException(ErrorCodes.InvalidArgument, "outputPath is required.");
        try
        {
            if (handle is 0)
                throw new ToolException(ErrorCodes.InvalidArgument, "handle must be a non-zero HWND integer.");

            var source = CaptureBitmap(handle, forceMethod: null);
            using var bitmap = source.Bitmap;
            var (originX, originY) = ImageOrigin(source.OriginX, source.OriginY, region, bitmap.Width, bitmap.Height);
            using var cropped = ApplyRegion(bitmap, region);
            using var scaled = ApplyScale(cropped, scale, out var finalWidth, out var finalHeight);

            UiaCall.ThrowIfAbandoned();
            var full = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using (var ms = new MemoryStream())
            {
                scaled.Save(ms, ImageFormat.Png);
                File.WriteAllBytes(full, ms.ToArray());
                var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ms.ToArray())).ToLowerInvariant();
                return new CaptureFileResult
                {
                    Path = full,
                    Width = finalWidth,
                    Height = finalHeight,
                    Sha256 = sha,
                    Bytes = ms.Length,
                    OriginX = originX,
                    OriginY = originY,
                    Scale = EffectiveScale(scale),
                    CaptureMethod = source.Method,
                    WindowRect = source.WindowRect,
                    Occluded = source.Occluded,
                    FrameHash = FrameHash.Of(scaled).Hash,
                    View = source.ViewOf(originX, originY, cropped)
                };
            }
        }
        catch (ToolException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ToolException(ErrorCodes.CaptureFailed, $"Screenshot capture failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Looks at a window, or at a part of it, without making a PNG. The hash is the one that <see cref="Capture"/> returns
    /// for the same window and region at scale 1, unless the image is translucent.
    /// </summary>
    internal FrameLook Look(nint handle, CaptureRegion? region)
    {
        if (!NativeMethods.IsWindow(handle))
            throw new ToolException(ErrorCodes.WindowGone, "Window handle is no longer valid.");
        // It draws nothing, and the desktop at its place shows something else: that would look like a window at rest.
        if (NativeMethods.IsIconic(handle) || !NativeMethods.IsWindowVisible(handle))
            throw new ToolException(ErrorCodes.CaptureFailed, "The window is minimized or hidden, so there is no image to compare. Restore it first.");

        try
        {
            var source = CaptureBitmap(handle, forceMethod: null);
            using var bitmap = source.Bitmap;
            if (region is not null && (region.X >= bitmap.Width || region.Y >= bitmap.Height))
                throw new ToolException(ErrorCodes.InvalidArgument,
                    $"The region starts at ({region.X}, {region.Y}), outside the image of the window ({bitmap.Width} x {bitmap.Height}).");
            using var cropped = ApplyRegion(bitmap, region);
            // A cloaked window, for example on another virtual desktop, is not in a copy of the desktop.
            var occluded = source.Occluded || (source.Method == MethodDesktop && WindowEnumerator.IsCloaked(handle));
            return new FrameLook(FrameHash.Of(cropped), cropped.Width, cropped.Height, source.Method, occluded);
        }
        catch (Exception ex) when (ex is not ToolException)
        {
            throw new ToolException(ErrorCodes.CaptureFailed, $"Capture failed: {ex.Message}");
        }
    }

    /// <summary>A captured bitmap plus where its pixel (0, 0) sits on the screen, in physical pixels.</summary>
    /// <param name="Before">The windows in the image, read before the capture; <paramref name="After"/> after it. Null when they could not be read.</param>
    private sealed record CaptureSource(Bitmap Bitmap, string Method, int OriginX, int OriginY, ScreenRect? WindowRect, bool Occluded,
        IReadOnlyList<SeenWindow>? Before, IReadOnlyList<SeenWindow>? After)
    {
        public ScreenView? ViewOf(int x, int y, Bitmap image) => ScreenView.From(new ScreenRect(x, y, image.Width, image.Height), Before, After);
    }

    /// <summary>The window that an image of <paramref name="hwnd"/> itself shows; null when it is not on the screen.</summary>
    private static IReadOnlyList<SeenWindow>? OnlyWindow(nint hwnd)
    {
        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        return ScreenViews.Read(root != 0 ? root : hwnd) is { } window ? [window] : null;
    }

    private static CaptureSource CaptureBitmap(nint? handle, string? forceMethod)
    {
        if (handle is not null) // a high HWND is negative as an int
        {
            var hwnd = (nint)handle.Value;
            if (!NativeMethods.IsWindow(hwnd))
                throw new ToolException(ErrorCodes.WindowGone, "Window handle is no longer valid.");

            var windowRect = NativeMethods.GetWindowRect(hwnd, out var wr) ? wr : default;
            var screenRect = new ScreenRect(windowRect.Left, windowRect.Top, windowRect.Width, windowRect.Height);
            var itself = OnlyWindow(hwnd);

            if (forceMethod is null or MethodWgc)
            {
                try
                {
                    var wgcBitmap = GraphicsCaptureProvider.TryCaptureWindow(hwnd);
                    if (wgcBitmap is not null)
                    {
                        if (!IsBlankBitmap(wgcBitmap))
                        {
                            var (ox, oy) = WgcOrigin(wgcBitmap.Width, wgcBitmap.Height, ExtendedFrameBounds(hwnd), windowRect);
                            return new CaptureSource(wgcBitmap, MethodWgc, ox, oy, screenRect, false, itself, OnlyWindow(hwnd));
                        }
                        wgcBitmap.Dispose();
                    }
                }
                catch when (forceMethod is null)
                {
                    // Fall back to PrintWindow / Desktop BitBlt when WGC fails.
                }

                if (forceMethod is not null)
                    throw new ToolException(ErrorCodes.CaptureFailed, "wgc returned no image.");

                var printBitmap = TryPrintWindow(hwnd);
                if (printBitmap is not null)
                {
                    if (!IsBlankBitmap(printBitmap))
                        return new CaptureSource(printBitmap, MethodPrintWindow, windowRect.Left, windowRect.Top, screenRect, false, itself, OnlyWindow(hwnd));
                    printBitmap.Dispose();
                }
            }

            // Asked before and after the copy: a window that closes in between is in the image, one that opens may be.
            var listed = ScreenViews.VisibleWindows();
            if (NativeMethods.GetWindowRect(hwnd, out var now)) // it may have moved during the attempts above
            {
                windowRect = now;
                screenRect = new ScreenRect(now.Left, now.Top, now.Width, now.Height);
            }
            var covered = Overlaps(windowRect, WindowsAbove(hwnd));
            var desktopBitmap = CaptureWindowFromDesktop(hwnd);
            return new CaptureSource(desktopBitmap, MethodDesktop, windowRect.Left, windowRect.Top, screenRect,
                covered || Overlaps(windowRect, WindowsAbove(hwnd)), listed, ScreenViews.VisibleWindows());
        }

        var before = ScreenViews.VisibleWindows();
        return new CaptureSource(CaptureFullDesktop(), MethodDesktop, 0, 0, null, false, before, ScreenViews.VisibleWindows());
    }

    internal static NativeMethods.RECT? ExtendedFrameBounds(nint hwnd)
    {
        var hr = NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out NativeMethods.RECT rect,
            System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.RECT>());
        return hr == 0 && rect.Width > 0 && rect.Height > 0 ? rect : null;
    }

    /// <summary>
    /// Origin of a WGC window capture. WGC normally captures the window's visible frame (DWM extended frame
    /// bounds), which on Windows 10/11 sits inside GetWindowRect's invisible resize border; pick whichever
    /// rectangle matches the frame's size, preferring the visible frame.
    /// </summary>
    internal static (int X, int Y) WgcOrigin(int width, int height, NativeMethods.RECT? frame, NativeMethods.RECT windowRect)
    {
        if (frame is { } f && f.Width == width && f.Height == height)
            return (f.Left, f.Top);
        if (windowRect.Width == width && windowRect.Height == height)
            return (windowRect.Left, windowRect.Top);
        var best = frame ?? windowRect;
        return (best.Left, best.Top);
    }

    /// <summary>Rectangles of the visible, uncloaked top-level windows above <paramref name="hwnd"/> in Z-order.</summary>
    private static IEnumerable<NativeMethods.RECT> WindowsAbove(nint hwnd)
    {
        for (var above = NativeMethods.GetWindow(hwnd, NativeMethods.GW_HWNDPREV); above != 0;
             above = NativeMethods.GetWindow(above, NativeMethods.GW_HWNDPREV))
        {
            if (!NativeMethods.IsWindowVisible(above) || NativeMethods.IsIconic(above) || CursorOverlay.Owns(above))
                continue;
            if (NativeMethods.DwmGetWindowAttribute(above, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                continue;
            if (NativeMethods.GetWindowRect(above, out var rect) && rect.Width > 0 && rect.Height > 0)
                yield return ExtendedFrameBounds(above) ?? rect;
        }
    }

    /// <summary>True when any of <paramref name="above"/> intersects <paramref name="target"/> (shared edges don't count).</summary>
    internal static bool Overlaps(NativeMethods.RECT target, IEnumerable<NativeMethods.RECT> above) =>
        above.Any(r => r.Left < target.Right && r.Right > target.Left && r.Top < target.Bottom && r.Bottom > target.Top);

    /// <summary>Screen position of the returned image's pixel (0, 0): the source origin plus the clamped region offset.</summary>
    internal static (int X, int Y) ImageOrigin(int sourceX, int sourceY, CaptureRegion? region, int sourceWidth, int sourceHeight)
    {
        if (region is null)
            return (sourceX, sourceY);
        var (x, y, _, _) = ClampRegion(region, sourceWidth, sourceHeight);
        return (sourceX + x, sourceY + y);
    }

    /// <summary>The downscale factor <see cref="ApplyScale"/> really applies.</summary>
    internal static double EffectiveScale(double scale) => scale >= 0.999 ? 1.0 : scale;

    private static (int X, int Y, int Width, int Height) ClampRegion(CaptureRegion region, int sourceWidth, int sourceHeight)
    {
        var x = Math.Clamp(region.X, 0, Math.Max(0, sourceWidth - 1));
        var y = Math.Clamp(region.Y, 0, Math.Max(0, sourceHeight - 1));
        var width = Math.Clamp(region.Width, 1, sourceWidth - x);
        var height = Math.Clamp(region.Height, 1, sourceHeight - y);
        return (x, y, width, height);
    }

    private static Bitmap? TryPrintWindow(nint hwnd)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out var rect))
            return null;

        var width = rect.Width;
        var height = rect.Height;
        if (width <= 0 || height <= 0)
            return null;

        var hdcWindow = NativeMethods.GetDC(hwnd);
        if (hdcWindow == 0)
            return null;

        var hdcMem = NativeMethods.CreateCompatibleDC(hdcWindow);
        var hBitmap = NativeMethods.CreateCompatibleBitmap(hdcWindow, width, height);
        var hOld = NativeMethods.SelectObject(hdcMem, hBitmap);

        try
        {
            if (!NativeMethods.PrintWindow(hwnd, hdcMem, NativeMethods.PW_RENDERFULLCONTENT))
                return null;

            return Image.FromHbitmap(hBitmap);
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.SelectObject(hdcMem, hOld);
            NativeMethods.DeleteObject(hBitmap);
            NativeMethods.DeleteDC(hdcMem);
            NativeMethods.ReleaseDC(hwnd, hdcWindow);
        }
    }

    private static Bitmap CaptureWindowFromDesktop(nint hwnd)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out var rect))
            throw new ToolException(ErrorCodes.CaptureFailed, "Could not read window bounds.");

        return CaptureDesktopRect(rect);
    }

    private static Bitmap CaptureFullDesktop()
    {
        var width = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
        var height = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
        var rect = new NativeMethods.RECT { Left = 0, Top = 0, Right = width, Bottom = height };
        return CaptureDesktopRect(rect);
    }

    private static Bitmap CaptureDesktopRect(NativeMethods.RECT rect)
    {
        var captureWidth = rect.Width;
        var captureHeight = rect.Height;
        if (captureWidth <= 0 || captureHeight <= 0)
            throw new ToolException(ErrorCodes.CaptureFailed, "Capture region has zero size.");

        var desktopHandle = NativeMethods.GetDesktopWindow();
        var hdcDesktop = NativeMethods.GetDC(desktopHandle);
        var hdcMem = NativeMethods.CreateCompatibleDC(hdcDesktop);
        var hBitmap = NativeMethods.CreateCompatibleBitmap(hdcDesktop, captureWidth, captureHeight);
        var hOld = NativeMethods.SelectObject(hdcMem, hBitmap);

        try
        {
            if (!NativeMethods.BitBlt(hdcMem, 0, 0, captureWidth, captureHeight, hdcDesktop, rect.Left, rect.Top, NativeMethods.SRCCOPY))
                throw new ToolException(ErrorCodes.CaptureFailed, "BitBlt desktop capture failed.");

            return Image.FromHbitmap(hBitmap);
        }
        finally
        {
            NativeMethods.SelectObject(hdcMem, hOld);
            NativeMethods.DeleteObject(hBitmap);
            NativeMethods.DeleteDC(hdcMem);
            NativeMethods.ReleaseDC(desktopHandle, hdcDesktop);
        }
    }

    public static bool IsBlankBitmap(Bitmap bitmap)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
            return true;

        var stepX = Math.Max(1, bitmap.Width / 16);
        var stepY = Math.Max(1, bitmap.Height / 16);

        for (var y = stepY / 2; y < bitmap.Height; y += stepY)
        {
            for (var x = stepX / 2; x < bitmap.Width; x += stepX)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.R != 0 || pixel.G != 0 || pixel.B != 0)
                    return false;
            }
        }

        return true;
    }

    private static Bitmap ApplyRegion(Bitmap source, CaptureRegion? region)
    {
        if (region is null)
            return new Bitmap(source);

        var (x, y, width, height) = ClampRegion(region, source.Width, source.Height);

        var cropped = new Bitmap(width, height);
        using var g = Graphics.FromImage(cropped);
        g.DrawImage(source, new Rectangle(0, 0, width, height), x, y, width, height, GraphicsUnit.Pixel);
        return cropped;
    }

    /// <summary>
    /// Downscales by exactly <paramref name="scale"/>. The image size is rounded down to whole pixels, so only the
    /// part of the source those pixels cover is drawn: stretching the whole source to fit would break the documented
    /// mapping <c>origin + px / scale</c>. The fraction goes in the source rectangle because GDI+ may round a
    /// fractional destination; the high-quality modes keep small images from shifting.
    /// </summary>
    internal static Bitmap ApplyScale(Bitmap source, double scale, out int width, out int height)
    {
        if (EffectiveScale(scale) >= 1.0)
        {
            width = source.Width;
            height = source.Height;
            return new Bitmap(source);
        }

        width = Math.Max(1, (int)(source.Width * scale));
        height = Math.Max(1, (int)(source.Height * scale));
        var scaled = new Bitmap(width, height);
        using var g = Graphics.FromImage(scaled);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);   // no dark fringe where the filter reaches past the edge
        g.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, (float)(width / scale), (float)(height / scale),
            GraphicsUnit.Pixel, attributes);
        return scaled;
    }
}

public sealed class CaptureRegion
{
    public required int X { get; init; }
    public required int Y { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
}

public sealed class CaptureResult
{
    public required string ImageBase64 { get; init; }
    public required string MimeType { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public int OriginX { get; init; }
    public int OriginY { get; init; }
    public double Scale { get; init; } = 1.0;
    public string CaptureMethod { get; init; } = WindowCapture.MethodDesktop;
    public ScreenRect? WindowRect { get; init; }
    public bool Occluded { get; init; }
    public required string FrameHash { get; init; }

    /// <summary>Null when it is not known which windows the image shows.</summary>
    internal ScreenView? View { get; init; }
}

/// <summary>A screen rectangle in physical pixels.</summary>
public sealed record ScreenRect(int X, int Y, int Width, int Height);

/// <summary>A screen point in physical pixels.</summary>
public sealed record ScreenPoint(int X, int Y);

/// <summary>
/// The <c>screenshot</c> result. In-process callers (scenarios, tests) get the PNG as <see cref="ImageBase64"/>;
/// the MCP layer sends it as an image block and leaves it out of the JSON.
/// </summary>
public sealed record ScreenshotResponse
{
    public bool Ok { get; } = true;
    public required string ImageBase64 { get; init; }
    public required string MimeType { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required ScreenPoint Origin { get; init; }
    public required double Scale { get; init; }
    public ScreenRect? WindowRect { get; init; }
    public required string CaptureMethod { get; init; }
    public required bool Occluded { get; init; }
    public required string FrameHash { get; init; }
}

/// <summary>The <c>screenshot</c> result with <c>outputPath</c>: the file instead of the pixels.</summary>
public sealed class ScreenshotFileResponse
{
    public bool Ok { get; } = true;
    public required string Path { get; init; }
    public required long Bytes { get; init; }
    public required string Sha256 { get; init; }
    public required string MimeType { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required ScreenPoint Origin { get; init; }
    public required double Scale { get; init; }
    public ScreenRect? WindowRect { get; init; }
    public required string CaptureMethod { get; init; }
    public required bool Occluded { get; init; }
    public required string FrameHash { get; init; }
}

public sealed class CaptureFileResult
{
    public required string Path { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required string Sha256 { get; init; }
    public required long Bytes { get; init; }
    public required int OriginX { get; init; }
    public required int OriginY { get; init; }
    public required double Scale { get; init; }
    public required string CaptureMethod { get; init; }
    public ScreenRect? WindowRect { get; init; }
    public required bool Occluded { get; init; }
    public required string FrameHash { get; init; }

    /// <summary>Null when it is not known which windows the image shows.</summary>
    internal ScreenView? View { get; init; }
}
