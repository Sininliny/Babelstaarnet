using System.Runtime.InteropServices;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace Babelstaarnet.Ui.MauiProto;

/// Mac Catalyst is UIKit, not AppKit. There is no supported NSStatusItem or
/// NSWindow access, so both are reached through the Objective-C runtime. This
/// works today but uses private bridging (hostWindowForUIWindow:) that Apple
/// can change; that risk is part of the comparison.
internal static partial class TrayHost
{
    private static nint statusItem;
    private static MenuTarget? target;

    public static partial void Install(IShellModel model)
    {
        if (statusItem != 0) return;
        nint bar = Msg(Class("NSStatusBar"), "systemStatusBar");
        statusItem = MsgD(bar, "statusItemWithLength:", -1); // NSVariableStatusItemLength
        Msg(statusItem, "retain");
        nint button = Msg(statusItem, "button");
        MsgP(button, "setTitle:", new NSString("Bt").Handle);
        target = new MenuTarget(model);
        nint menu = Msg(Msg(Class("NSMenu"), "alloc"), "init");
        int tag = 0;
        foreach (var entry in ShellLayout.TrayMenu)
        {
            if (entry.Kind == ShellLayout.MenuKind.Separator) { MsgP(menu, "addItem:", Msg(Class("NSMenuItem"), "separatorItem")); tag++; continue; }
            nint item = MsgPPP(Msg(Class("NSMenuItem"), "alloc"), "initWithTitle:action:keyEquivalent:", new NSString(entry.Title(model)).Handle, Selector.GetHandle("menuClicked:"), new NSString("").Handle);
            MsgP(item, "setTarget:", target.Handle); MsgL(item, "setTag:", tag++); MsgP(menu, "addItem:", item);
        }
        MsgP(statusItem, "setMenu:", menu);
    }

    private sealed class MenuTarget(IShellModel model) : NSObject
    {
        [Export("menuClicked:")]
        public void MenuClicked(NSObject sender)
        {
            long tag = MsgLong(sender.Handle, "tag");
            ShellLayout.TrayMenu[(int)tag].Run(model);
        }
    }

    internal static nint Class(string name) => objc_getClass(name);
    internal static nint Msg(nint t, string s) => objc_msgSend(t, Selector.GetHandle(s));
    internal static nint MsgP(nint t, string s, nint a) => objc_msgSend(t, Selector.GetHandle(s), a);
    private static nint MsgPPP(nint t, string s, nint a, nint b, nint c) => objc_msgSend(t, Selector.GetHandle(s), a, b, c);
    private static nint MsgD(nint t, string s, double a) => objc_msgSend_d(t, Selector.GetHandle(s), a);
    private static void MsgL(nint t, string s, long a) => objc_msgSend_l(t, Selector.GetHandle(s), a);
    private static long MsgLong(nint t, string s) => objc_msgSend_rl(t, Selector.GetHandle(s));
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint objc_msgSend(nint t, nint s);
    [DllImport(ObjC)] private static extern nint objc_msgSend(nint t, nint s, nint a);
    [DllImport(ObjC)] private static extern nint objc_msgSend(nint t, nint s, nint a, nint b, nint c);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint objc_msgSend_d(nint t, nint s, double a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void objc_msgSend_l(nint t, nint s, long a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern long objc_msgSend_rl(nint t, nint s);
}

internal sealed partial class OverlayPage
{
    public partial void MakeOverlay(Window window)
    {
        if (window.Handler?.PlatformView is not UIWindow ui) return;
        ui.BackgroundColor = UIColor.Clear;
        if (ui.WindowScene?.Titlebar is { } bar) { bar.TitleVisibility = UITitlebarTitleVisibility.Hidden; bar.Toolbar = null; }
        // Private bridge: NSApplication.delegate hostWindowForUIWindow: returns the backing NSWindow.
        nint app = TrayHost.Msg(TrayHost.Class("NSApplication"), "sharedApplication");
        nint del = TrayHost.Msg(app, "delegate");
        nint ns = TrayHost.MsgP(del, "hostWindowForUIWindow:", ui.Handle);
        if (ns == 0) return;
        TrayHost.MsgP(ns, "setStyleMask:", 0); // borderless; Catalyst may restore it on resize
        new NativeOverlay().MakeOverlay(ns, clickThrough: true);
    }
}
