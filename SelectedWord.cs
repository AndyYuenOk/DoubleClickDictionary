using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;

namespace DoubleClickDictionary;

internal sealed record SelectedWord(string Text, Rect Bounds);

internal static partial class WordText
{
    internal const int MaxLength = 80;
    internal const int SelectionLimit = MaxLength + 16;

    [GeneratedRegex(@"\A[A-Za-z]+(?:['’‐‑-][A-Za-z]+)*\z")]
    private static partial Regex SingleWord();

    internal static string? Normalize(string? text)
    {
        if (text is null || text.Length >= SelectionLimit ||
            text.Contains('\r') || text.Contains('\n') || text.Contains('\u2028') || text.Contains('\u2029'))
            return null;

        var word = text.Trim();
        if (word.Length == 0 || word.Length > MaxLength || !SingleWord().IsMatch(word))
            return null;

        return word.Replace('’', '\'').Replace('‐', '-').Replace('‑', '-');
    }
}

internal sealed class SelectedWordReader
{
    private readonly SemaphoreSlim _provider = new(1, 1);

    internal async Task<SelectedWord?> ReadAsync(MouseHit hit, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(950));
        var token = deadline.Token;

        try
        {
            // The low-level hook receives the release before the target window does.
            await Task.Delay(45, token);
            await _provider.WaitAsync(token);
            try
            {
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    var result = await Task.Run(() => ReadAtPoint(hit, token), token);
                    token.ThrowIfCancellationRequested();
                    if (result.Word is not null || result.Protected)
                        return result.Word;

                    if (attempt < 2)
                        await Task.Delay(attempt == 0 ? 75 : 135, token);
                }
            }
            finally
            {
                _provider.Release();
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return null;
        }

        return null;
    }

    private static (SelectedWord? Word, bool Protected) ReadAtPoint(MouseHit hit, CancellationToken token)
    {
        if (!Native.IsForeground(hit.Root) || Native.RootOf(Native.WindowFromPoint(hit.Point)) != hit.Root)
            return default;

        var point = new Point(hit.Point.X, hit.Point.Y);
        try
        {
            var result = ReadUia(point, token);
            if (result.Word is not null || result.Protected)
                return result;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException)
        {
            // Some windows disappear or replace their accessibility provider during navigation.
        }

        token.ThrowIfCancellationRequested();
        try
        {
            return (AccessibleText.Read(hit.Point, token), false);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            return default;
        }
    }

    private static (SelectedWord? Word, bool Protected) ReadUia(Point point, CancellationToken token)
    {
        var cache = new CacheRequest();
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.Add(TextPattern.Pattern);

        using var scope = cache.Activate();
        var element = AutomationElement.FromPoint(point);
        for (var depth = 0; element is not null && depth < 20; depth++)
        {
            token.ThrowIfCancellationRequested();
            if (element.Cached.IsPassword)
                return (null, true);

            if (element.TryGetCachedPattern(TextPattern.Pattern, out var available) &&
                available is TextPattern textPattern &&
                ReadSelection(textPattern, point) is { } selected)
                return (selected, false);

            element = TreeWalker.RawViewWalker.GetParent(element, cache);
        }

        return default;
    }

    private static SelectedWord? ReadSelection(TextPattern pattern, Point point)
    {
        if (pattern.SupportedTextSelection == SupportedTextSelection.None)
            return null;

        var ranges = pattern.GetSelection();
        if (ranges.Length != 1)
            return null;

        foreach (var bounds in ranges[0].GetBoundingRectangles())
        {
            if (bounds.Width <= 0 || bounds.Height <= 0 || !bounds.Contains(point))
                continue;

            var word = WordText.Normalize(ranges[0].GetText(WordText.SelectionLimit));
            return word is null ? null : new SelectedWord(word, bounds);
        }

        return null;
    }
}
