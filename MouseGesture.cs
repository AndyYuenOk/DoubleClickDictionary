using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DoubleClickDictionary;

internal readonly record struct MouseHit(Native.Point Point, nint Root);
internal readonly record struct MouseClick(Native.Point Point, nint Window, uint Time);

internal sealed class DoubleClickGesture(uint maxTime, int doubleX, int doubleY, int dragX, int dragY)
{
    private MouseClick? _pressed;
    private MouseClick? _first;

    internal void Down(MouseClick click, bool plain)
    {
        if (!plain || click.Window == 0)
        {
            Reset();
            return;
        }
        _pressed = click;
    }

    internal void Move(Native.Point point)
    {
        if (_pressed is { } start && !Near(start.Point, point, dragX, dragY))
            Reset();
    }

    internal bool Up(MouseClick click, bool plain)
    {
        Move(click.Point);
        var start = _pressed;
        _pressed = null;

        if (!plain || start is not { } down || down.Window != click.Window ||
            unchecked(click.Time - down.Time) > maxTime)
        {
            _first = null;
            return false;
        }

        if (_first is { } first && first.Window == down.Window &&
            unchecked(down.Time - first.Time) <= maxTime &&
            Near(first.Point, down.Point, doubleX, doubleY) &&
            Near(first.Point, click.Point, doubleX, doubleY))
        {
            _first = null;
            return true;
        }

        _first = down;
        return false;
    }

    internal void Reset() => (_pressed, _first) = (null, null);

    private static bool Near(Native.Point first, Native.Point second, int x, int y) =>
        Math.Abs(first.X - second.X) <= x && Math.Abs(first.Y - second.Y) <= y;
}

internal sealed class MouseHook : IDisposable
{
    private readonly Native.HookProcedure _procedure;
    private readonly DoubleClickGesture _gesture;
    private nint _hook;

    internal event Action? OutsideInput;
    internal event Action<MouseHit>? DoubleClick;
    internal nint PopupHandle { get; set; }

    internal MouseHook()
    {
        _gesture = new DoubleClickGesture(
            Native.GetDoubleClickTime(),
            Math.Max(1, Native.GetSystemMetrics(36) / 2),   // SM_CXDOUBLECLK
            Math.Max(1, Native.GetSystemMetrics(37) / 2),   // SM_CYDOUBLECLK
            Math.Clamp(Native.GetSystemMetrics(68) / 2, 1, 3),   // SM_CXDRAG
            Math.Clamp(Native.GetSystemMetrics(69) / 2, 1, 3));  // SM_CYDRAG

        _procedure = HandleMouse;
        _hook = Native.SetWindowsHookEx(14, _procedure, Native.GetModuleHandle(null), 0); // WH_MOUSE_LL
        if (_hook == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private nint HandleMouse(int code, nint message, nint data)
    {
        if (code == 0)
        {
            var kind = (int)message;
            var mouse = Marshal.PtrToStructure<Native.MouseData>(data);
            switch (kind)
            {
                case Native.MouseMove:
                    _gesture.Move(mouse.Point);
                    break;
                case Native.LeftDown:
                case Native.LeftUp:
                    HandleLeftButton(kind, mouse);
                    break;
                case Native.RightDown:
                case Native.MiddleDown:
                case Native.ExtraButtonDown:
                case Native.MouseWheel:
                case Native.MouseHorizontalWheel:
                    _gesture.Reset();
                    var root = Native.RootOf(Native.WindowFromPoint(mouse.Point));
                    if (root == 0 || root != PopupHandle)
                        OutsideInput?.Invoke();
                    break;
            }
        }
        return Native.CallNextHookEx(_hook, code, message, data);
    }

    private void HandleLeftButton(int kind, Native.MouseData mouse)
    {
        var point = mouse.Point;
        var window = Native.WindowFromPoint(point);
        var root = Native.RootOf(window);
        if (root != 0 && root == PopupHandle)
        {
            _gesture.Reset();
            return;
        }

        var click = new MouseClick(point, window, mouse.Time);
        var plain = root != 0 && Native.IsClientPoint(window, point) && !Native.HasModifier();
        if (kind == Native.LeftDown)
        {
            OutsideInput?.Invoke();
            _gesture.Down(click, plain);
        }
        else if (_gesture.Up(click, plain))
        {
            DoubleClick?.Invoke(new MouseHit(point, root));
        }
    }

    public void Dispose()
    {
        if (_hook == 0)
            return;
        Native.UnhookWindowsHookEx(_hook);
        _hook = 0;
        GC.KeepAlive(_procedure);
    }
}
