using System;
using System.Runtime.InteropServices;

namespace DoubleClickDictionary;

internal static class Native
{
    internal const int LeftDown = 0x0201;
    internal const int LeftUp = 0x0202;
    internal const int MouseMove = 0x0200;
    internal const int RightDown = 0x0204;
    internal const int MiddleDown = 0x0207;
    internal const int MouseWheel = 0x020A;
    internal const int ExtraButtonDown = 0x020B;
    internal const int MouseHorizontalWheel = 0x020E;
    internal const int MouseActivate = 0x0021;
    internal const int Escape = 0x1B;

    private const uint Root = 2;
    private const int ExtendedStyle = -20;
    private const int NoActivate = 0x08000000;
    private const int ToolWindow = 0x00000080;
    private const uint MoveWithoutActivating = 0x0215;

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Point(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    internal struct ScreenRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;

        internal readonly int Width => Right - Left;
        internal readonly int Height => Bottom - Top;
        internal readonly bool Contains(Point point) =>
            point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseData
    {
        internal Point Point;
        internal uint WheelOrButton;
        internal uint Flags;
        internal uint Time;
        internal UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal ScreenRect Bounds;
        internal ScreenRect WorkArea;
        internal uint Flags;
    }

    internal delegate nint HookProcedure(int code, nint message, nint data);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    internal static extern nint SetWindowsHookEx(int id, HookProcedure procedure, nint module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    internal static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    internal static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    internal static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    internal static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    internal static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint window, out ScreenRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out ScreenRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y,
        int width, int height, uint flags);

    internal static nint RootOf(nint window) => window == 0 ? 0 : GetAncestor(window, Root);

    internal static bool IsForeground(nint root) => root != 0 && RootOf(GetForegroundWindow()) == root;

    internal static bool IsDown(int key) => GetAsyncKeyState(key) < 0;

    internal static bool HasModifier() => IsDown(0x10) || IsDown(0x11) ||
        IsDown(0x12) || IsDown(0x5B) || IsDown(0x5C);

    internal static bool IsClientPoint(nint window, Point point) =>
        window != 0 && ScreenToClient(window, ref point) &&
        GetClientRect(window, out var client) && client.Contains(point);

    internal static (ScreenRect WorkArea, double Scale) MonitorAt(Point point)
    {
        var monitor = MonitorFromPoint(point, 2);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(monitor, ref info);
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        return (info.WorkArea, scale);
    }

    internal static void KeepFocusInSource(nint window)
    {
        var style = GetWindowLongPtr(window, ExtendedStyle);
        SetWindowLongPtr(window, ExtendedStyle, style | (nint)(NoActivate | ToolWindow));
    }

    internal static void Move(nint window, int x, int y) =>
        SetWindowPos(window, 0, x, y, 0, 0, MoveWithoutActivating);
}
