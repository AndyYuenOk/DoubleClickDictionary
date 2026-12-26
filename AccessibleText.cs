using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Accessibility;

namespace DoubleClickDictionary;

internal static class AccessibleText
{
    private const int Self = 0;
    private const int ScreenRelative = 0;
    private const int Password = 0x20000000; // STATE_SYSTEM_PROTECTED
    private static readonly Guid MsaaId = typeof(IAccessible).GUID;
    private static readonly Guid Accessible2Id = new("E89F726E-C4F4-4C19-BB19-B647D7FA8478");
    private static readonly Guid TextId = typeof(IAccessibleText).GUID;

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromPoint(Native.Point point,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible,
        [MarshalAs(UnmanagedType.Struct)] out object child);

    internal static SelectedWord? Read(Native.Point point, CancellationToken token)
    {
        if (AccessibleObjectFromPoint(point, out var node, out var child) != 0 || node is null)
            return null;

        var childId = child is int id ? id : Self;
        if (IsProtected(node, childId))
            return null;
        if (childId != Self && node.get_accChild(childId) is IAccessible childNode)
            node = childNode;

        for (var depth = 0; node is not null && depth < 20; depth++)
        {
            token.ThrowIfCancellationRequested();
            if (IsProtected(node, Self))
                return null;

            if (GetTextInterface(node) is { } text && ReadSelection(text, point) is { } selected)
                return selected;

            node = node.accParent as IAccessible;
        }

        return null;
    }

    private static bool IsProtected(IAccessible element, int child) =>
        element.get_accState(child) is int state && (state & Password) != 0;

    private static IAccessibleText? GetTextInterface(IAccessible accessible)
    {
        // MSAA can wrap the provider in a proxy. QueryService asks for its IA2 text interface.
        if (accessible is IServiceProvider services)
        {
            if (services.QueryService(MsaaId, TextId, out var text) == 0 && text is not null)
                return text;
            if (services.QueryService(Accessible2Id, TextId, out text) == 0 && text is not null)
                return text;
        }

        return accessible as IAccessibleText;
    }

    private static SelectedWord? ReadSelection(IAccessibleText text, Native.Point point)
    {
        if (text.GetSelectionCount(out var count) != 0 || count != 1 ||
            text.GetSelection(0, out var start, out var end) != 0 ||
            start < 0 || end <= start || end - start >= WordText.SelectionLimit ||
            text.GetOffsetAtPoint(point.X, point.Y, ScreenRelative, out var offset) != 0 ||
            offset < start || offset >= end)
            return null;

        var bounds = CharacterBounds(text, offset);
        if (!bounds.Contains(new Point(point.X, point.Y)) ||
            text.GetText(start, end, out var contents) != 0 ||
            WordText.Normalize(contents) is not { } word)
            return null;

        var first = CharacterBounds(text, start);
        var last = CharacterBounds(text, end - 1);
        if (!first.IsEmpty && !last.IsEmpty && first.Top == last.Top)
            bounds = Rect.Union(first, last);

        return new SelectedWord(word, bounds);
    }

    private static Rect CharacterBounds(IAccessibleText text, int offset) =>
        text.GetCharacterExtents(offset, ScreenRelative, out var x, out var y, out var width, out var height) == 0 &&
        width > 0 && height > 0 ? new Rect(x, y, width, height) : Rect.Empty;

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(in Guid service, in Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out IAccessibleText? text);
    }

    // The method order follows IAccessibleText's COM vtable, including the unused leading slots.
    [ComImport, Guid("24FD2FFB-3AAD-4A08-8335-A3AD89C0FB4B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAccessibleText
    {
        [PreserveSig] int AddSelection(int start, int end);
        [PreserveSig] int GetAttributes(int offset, out int start, out int end, [MarshalAs(UnmanagedType.BStr)] out string value);
        [PreserveSig] int GetCaretOffset(out int offset);
        [PreserveSig] int GetCharacterExtents(int offset, int coordinates, out int x, out int y, out int width, out int height);
        [PreserveSig] int GetSelectionCount(out int count);
        [PreserveSig] int GetOffsetAtPoint(int x, int y, int coordinates, out int offset);
        [PreserveSig] int GetSelection(int index, out int start, out int end);
        [PreserveSig] int GetText(int start, int end, [MarshalAs(UnmanagedType.BStr)] out string value);
    }
}
