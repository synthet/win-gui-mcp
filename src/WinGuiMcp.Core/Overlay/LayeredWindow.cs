using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Overlay;

/// <summary>
/// A topmost picture on the screen that takes no input and no focus, and that screen captures leave out. Belongs to the
/// thread that creates it, which must pump messages.
/// </summary>
internal sealed unsafe partial class LayeredWindow : IDisposable
{
    private readonly nint _hwnd;
    private nint _image;
    private SIZE _size;

    /// <exception cref="NotSupportedException">This Windows cannot leave the window out of screenshots.</exception>
    public LayeredWindow()
    {
        // Before version 2004 the window would be captured as a black rectangle.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            throw new NotSupportedException("it needs Windows 10 version 2004 or later, to keep it out of screenshots");

        fixed (char* name = CursorOverlay.WindowClass)
        {
            var windowClass = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = NativeLibrary.GetExport(NativeLibrary.Load("user32.dll"), "DefWindowProcW"),
                lpszClassName = name
            };
            if (RegisterClassExW(&windowClass) == 0 && Marshal.GetLastPInvokeError() != ErrorClassAlreadyExists)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        // Layered and transparent together let input and hit tests through to the windows below, also in other processes.
        _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            CursorOverlay.WindowClass, null, WS_POPUP, 0, 0, 0, 0, 0, 0, 0, 0);
        if (_hwnd == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        if (!SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE))
        {
            var error = Marshal.GetLastPInvokeError();
            DestroyWindow(_hwnd);
            throw new NotSupportedException($"Windows refused to keep it out of screenshots (error {error})");
        }
    }

    /// <summary>Replaces the picture; null only frees it.</summary>
    public void SetImage(Bitmap? bitmap)
    {
        if (_image != 0)
            NativeMethods.DeleteObject(_image);
        _image = bitmap?.GetHbitmap(Color.FromArgb(0)) ?? 0;
        _size = bitmap is null ? default : new SIZE { Width = bitmap.Width, Height = bitmap.Height };
    }

    /// <summary>Draws the picture at a screen position. A failure is ignored: the desktop may be locked just now.</summary>
    public void Draw(int x, int y, byte alpha)
    {
        if (_image == 0)
            return;
        var screen = NativeMethods.GetDC(0);
        var memory = NativeMethods.CreateCompatibleDC(screen);
        var old = NativeMethods.SelectObject(memory, _image);
        var position = new NativeMethods.POINT { X = x, Y = y };
        var source = default(NativeMethods.POINT);
        var size = _size;
        var blend = new BLENDFUNCTION { SourceConstantAlpha = alpha, AlphaFormat = AC_SRC_ALPHA };
        UpdateLayeredWindow(_hwnd, screen, &position, &size, memory, &source, 0, &blend, ULW_ALPHA);
        NativeMethods.SelectObject(memory, old);
        NativeMethods.DeleteDC(memory);
        NativeMethods.ReleaseDC(0, screen);
    }

    /// <summary>Shows the window above the other topmost ones, without activating it.</summary>
    public void Show() => SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW);

    public void Hide() => NativeMethods.ShowWindow(_hwnd, SW_HIDE);

    public void Dispose()
    {
        DestroyWindow(_hwnd);
        SetImage(null);
    }

    /// <summary>Waits for <paramref name="wake"/>, a window message or the timeout, then handles this thread's messages.</summary>
    public static void WaitAndPump(WaitHandle wake, int timeoutMs)
    {
        var handle = wake.SafeWaitHandle.DangerousGetHandle();
        MsgWaitForMultipleObjectsEx(1, &handle, unchecked((uint)timeoutMs), QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        while (PeekMessageW(out var message, 0, 0, 0, PM_REMOVE))
            DispatchMessageW(&message);
    }

    public static void UsePhysicalPixels() => SetThreadDpiAwarenessContext(-4); // per monitor v2

    public static float SystemScale => GetDpiForSystem() / 96f;

    public static Rectangle Screen => new(NativeMethods.GetSystemMetrics(76), NativeMethods.GetSystemMetrics(77),
        NativeMethods.GetSystemMetrics(78), NativeMethods.GetSystemMetrics(79)); // SM_XVIRTUALSCREEN and the next three

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    private const uint ULW_ALPHA = 2;
    private const byte AC_SRC_ALPHA = 1;
    private const nint HWND_TOPMOST = -1;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    private const int SW_HIDE = 0;
    private const uint QS_ALLINPUT = 0x04FF, MWMO_INPUTAVAILABLE = 0x4, PM_REMOVE = 0x1;
    private const int ErrorClassAlreadyExists = 1410;

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint Hwnd; public uint Message; public nint WParam, LParam; public uint Time; public NativeMethods.POINT Point; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public nint lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public char* lpszMenuName, lpszClassName;
        public nint hIconSm;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WNDCLASSEXW* windowClass);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint exStyle, string className, string? title, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateLayeredWindow(nint hwnd, nint screen, NativeMethods.POINT* position, SIZE* size, nint source,
        NativeMethods.POINT* sourcePosition, uint colorKey, BLENDFUNCTION* blend, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial uint MsgWaitForMultipleObjectsEx(uint count, nint* handles, uint milliseconds, uint wakeMask, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(out MSG message, nint hwnd, uint min, uint max, uint remove);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(MSG* message);

    [LibraryImport("user32.dll")]
    private static partial nint SetThreadDpiAwarenessContext(nint context);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();
}
