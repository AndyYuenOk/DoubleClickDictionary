using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace DoubleClickDictionary;

public partial class WordPopup : Window
{
    private static readonly Geometry Speaker = Geometry.Parse(
        "M11,4 L6,9 2,9 2,15 6,15 11,20 Z M15,8 A6,6 0 0 1 15,16 M18,5 A10,10 0 0 1 18,19");
    private nint _handle;
    private Native.ScreenRect _workArea;
    private Rect _anchor;
    private Brush _muted = Brushes.DimGray;

    internal event Action<Accent>? Pronounce;
    internal nint Handle => _handle;

    internal WordPopup()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            Native.KeepFocusInSource(_handle);
            HwndSource.FromHwnd(_handle)?.AddHook(WindowMessage);
        };
    }

    internal void Open(SelectedWord word, Native.Point point)
    {
        _anchor = word.Bounds;
        var (area, scale) = Native.MonitorAt(point);
        _workArea = area;
        Width = Math.Min(410, Math.Max(1, area.Width / scale - 12));
        Card.MaxHeight = Math.Min(360, Math.Max(1, area.Height / scale - 36));
        ApplyColors();

        WordTitle.Text = word.Text;
        Phonetics.Children.Clear();
        Definitions.Children.Clear();
        ShowStatus("正在查询有道词典…");
        ContentScroll.ScrollToTop();

        if (!IsVisible)
        {
            Opacity = 0;
            new WindowInteropHelper(this).EnsureHandle();
            var initialLeft = Math.Clamp(point.X - (int)(Width * scale / 2),
                area.Left, Math.Max(area.Left, area.Right - (int)(Width * scale)));
            Native.Move(_handle, initialLeft, Math.Clamp(point.Y, area.Top, Math.Max(area.Top, area.Bottom - 80)));
            Show();
        }

        PositionCard();
        Opacity = 1;
    }

    internal void Fill(DictionaryEntry? entry, string? status = null)
    {
        Definitions.Children.Clear();
        if (entry is null)
        {
            ShowStatus(status ?? "有道词典未找到释义");
        }
        else
        {
            WordTitle.Text = entry.Word;
            AddPhonetic("英", entry.British, Accent.British);
            AddPhonetic("美", entry.American, Accent.American);
            foreach (var definition in entry.Definitions)
                AddDefinition(definition);
        }

        PositionCard();
    }

    private void ApplyColors()
    {
        if (SystemParameters.HighContrast)
        {
            Card.Background = SystemColors.WindowBrush;
            Card.BorderBrush = SystemColors.WindowTextBrush;
            TextElement.SetForeground(Card, SystemColors.WindowTextBrush);
            _muted = SystemColors.WindowTextBrush;
            return;
        }

        var dark = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is int light && light == 0;
        Card.Background = dark ? ColorBrush(20, 19, 18) : Brushes.White;
        Card.BorderBrush = dark ? ColorBrush(65, 63, 62) : ColorBrush(220, 218, 215);
        TextElement.SetForeground(Card, dark ? ColorBrush(250, 250, 250) : ColorBrush(36, 33, 31));
        _muted = dark ? ColorBrush(183, 180, 176) : ColorBrush(106, 101, 97);
    }

    private static Brush ColorBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private void ShowStatus(string text)
    {
        Definitions.Children.Add(new TextBlock
        {
            Text = text, Foreground = _muted, Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
    }

    private void AddPhonetic(string label, string phonetic, Accent accent)
    {
        if (phonetic.Length == 0)
            return;

        var text = $"{label} /{phonetic}/";
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = Math.Max(1, Width - 95) });
        row.Children.Add(new Path
        {
            Data = Speaker, Stroke = _muted, StrokeThickness = 1.6, Stretch = Stretch.Uniform,
            Width = 13, Height = 12, Margin = new Thickness(4, 0, 0, 0)
        });
        var button = new Button
        {
            Style = (Style)FindResource("PhoneticButton"), Content = row, Foreground = _muted
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"播放{label}音 {phonetic}");

        var hoveredAt = long.MinValue;
        button.MouseEnter += (_, _) =>
        {
            hoveredAt = Environment.TickCount64;
            Pronounce?.Invoke(accent);
        };
        button.Click += (_, _) =>
        {
            if (hoveredAt == long.MinValue || Environment.TickCount64 - hoveredAt > 350)
                Pronounce?.Invoke(accent);
        };
        Phonetics.Children.Add(button);
    }

    private void AddDefinition(Definition definition)
    {
        var meaning = new TextBlock { Text = definition.Meaning, TextWrapping = TextWrapping.Wrap };
        var row = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        if (definition.PartOfSpeech.Length > 0)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock
            {
                Text = definition.PartOfSpeech, Foreground = _muted, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 5, 0)
            });
            Grid.SetColumn(meaning, 1);
        }
        row.Children.Add(meaning);
        Definitions.Children.Add(row);
    }

    private void PositionCard()
    {
        UpdateLayout();
        if (!Native.GetWindowRect(_handle, out var bounds) || bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var below = (int)Math.Ceiling(_anchor.Bottom) + 5;
        var above = (int)Math.Floor(_anchor.Top) - bounds.Height - 5;
        var top = below + bounds.Height <= _workArea.Bottom ? below : above;
        var left = (int)Math.Round(_anchor.Left + (_anchor.Width - bounds.Width) / 2);

        Native.Move(_handle,
            Math.Clamp(left, _workArea.Left, Math.Max(_workArea.Left, _workArea.Right - bounds.Width)),
            Math.Clamp(top, _workArea.Top, Math.Max(_workArea.Top, _workArea.Bottom - bounds.Height)));
    }

    private static nint WindowMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != Native.MouseActivate)
            return 0;
        handled = true;
        return 3; // MA_NOACTIVATE, so the button click still reaches the card.
    }
}
