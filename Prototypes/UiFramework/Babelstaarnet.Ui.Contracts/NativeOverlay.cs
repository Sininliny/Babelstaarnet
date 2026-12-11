using System.Runtime.InteropServices;

namespace Babelstaarnet.Ui;

/// Thin native layer for the hover bubble. This mirrors what the current apps
/// already do: WS_EX_LAYERED|TRANSPARENT|NOACTIVATE|TOOLWINDOW on Windows,
/// NSPanel-like ignoresMouseEvents + status-bar level on macOS.
public sealed class NativeOverlay : IOverlayPlatform
{
    public void MakeOverlay(nint window, bool clickThrough)
    {
        if (window == 0) return;
        if (OperatingSystem.IsWindows()) Windows(window, clickThrough);
        else if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()) Mac(window, clickThrough);
    }

    private const int GwlExStyle = -20;
    private const long Layered = 0x80000, Transparent = 0x20, NoActivate = 0x08000000, ToolWindow = 0x80, TopMost = 0x8;

    private static void Windows(nint hwnd, bool clickThrough)
    {
        long style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() | Layered | NoActivate | ToolWindow | TopMost;
        style = clickThrough ? style | Transparent : style & ~Transparent;
        SetWindowLongPtr(hwnd, GwlExStyle, new nint(style));
        // HWND_TOPMOST, SWP_NOMOVE|NOSIZE|NOACTIVATE|FRAMECHANGED
        SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0020);
    }

    private static void Mac(nint nsWindow, bool clickThrough)
    {
        Send(nsWindow, "setIgnoresMouseEvents:", clickThrough);
        Send(nsWindow, "setOpaque:", false);
        Send(nsWindow, "setHasShadow:", false);
        SendLong(nsWindow, "setLevel:", 25);                    // NSStatusWindowLevel, same as the Swift NSPanel
        SendULong(nsWindow, "setCollectionBehavior:", 1 | 256 | 64); // all spaces | full-screen auxiliary | ignores cycle
        nint clear = objc_msgSend(objc_getClass("NSColor"), sel_registerName("clearColor"));
        objc_msgSend(nsWindow, sel_registerName("setBackgroundColor:"), clear);
    }

    /// Hide the Dock icon when run unbundled (a bundled app sets LSUIElement).
    public static void MacAccessoryApp()
    {
        if (!OperatingSystem.IsMacOS()) return;
        nint app = objc_msgSend(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        SendLong(app, "setActivationPolicy:", 1);
    }

    private static void Send(nint target, string selector, bool value) => objc_msgSend_bool(target, sel_registerName(selector), value);
    private static void SendLong(nint target, string selector, long value) => objc_msgSend_long(target, sel_registerName(selector), value);
    private static void SendULong(nint target, string selector, ulong value) => objc_msgSend_ulong(target, sel_registerName(selector), value);

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC)] public static extern nint objc_msgSend(nint target, nint selector);
    [DllImport(ObjC)] private static extern nint objc_msgSend(nint target, nint selector, nint arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void objc_msgSend_bool(nint target, nint selector, [MarshalAs(UnmanagedType.I1)] bool arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void objc_msgSend_long(nint target, nint selector, long arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void objc_msgSend_ulong(nint target, nint selector, ulong arg);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
}
