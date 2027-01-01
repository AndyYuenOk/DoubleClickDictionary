using System;
using System.ComponentModel;
using SystemIcons = System.Drawing.SystemIcons;
using System.IO;
using System.Net.Http;
using System.Security;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DoubleClickDictionary;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        using var instance = new Mutex(false, @"Local\DoubleClickDictionary", out var firstInstance);
        if (!firstInstance)
            return 0;

        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            using var dictionary = new DictionaryApp(application);
            return application.Run();
        }
        catch (Win32Exception error)
        {
            MessageBox.Show($"无法启动双击查词。\n{error.Message}", "双击查词", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }
}

internal sealed class DictionaryApp : IDisposable
{
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValue = "DoubleClickDictionary";

    private readonly Application _application;
    private readonly SelectedWordReader _selection = new();
    private readonly YoudaoClient _youdao = new();
    private readonly PronunciationPlayer _audio;
    private readonly MouseHook _mouse;
    private readonly WordPopup _popup = new();
    private readonly DispatcherTimer _dismissTimer = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private readonly Forms.NotifyIcon _tray;
    private readonly Forms.ContextMenuStrip _trayMenu;
    private CancellationTokenSource? _request;
    private SelectedWord? _visibleWord;
    private nint _sourceWindow;
    private long? _leftAt;
    private bool _paused;
    private bool _autoPronounce = true;

    internal DictionaryApp(Application application)
    {
        _application = application;
        _audio = new PronunciationPlayer(_youdao.GetAudioAsync);
        _mouse = new MouseHook();
        _mouse.OutsideInput += () =>
        {
            if (_request is not null || _visibleWord is not null)
                Queue(Dismiss);
        };
        _mouse.DoubleClick += hit =>
        {
            if (!_paused)
                Queue(() => _ = ShowDefinitionAsync(hit));
        };

        _popup.Pronounce += accent =>
        {
            if (_visibleWord is not null)
                _audio.Play(accent);
        };
        _dismissTimer.Tick += (_, _) => CheckDismissal();

        _trayMenu = new Forms.ContextMenuStrip();
        _tray = new Forms.NotifyIcon { Icon = SystemIcons.Information, Text = "双击查词" };
        var pause = new Forms.ToolStripMenuItem("暂停查词");
        pause.Click += (_, _) =>
        {
            _paused = !_paused;
            pause.Text = _paused ? "恢复查词" : "暂停查词";
            _tray.Text = _paused ? "双击查词（已暂停）" : "双击查词";
            Dismiss();
            if (_paused)
                _audio.Stop();
        };

        var auto = new Forms.ToolStripMenuItem("自动播放美音") { CheckOnClick = true, Checked = true };
        auto.CheckedChanged += (_, _) => _autoPronounce = auto.Checked;
        var startup = new Forms.ToolStripMenuItem("开机自动启动");
        _trayMenu.Opening += (_, _) =>
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupKey);
                startup.Checked = key?.GetValue(StartupValue) is string;
                startup.Enabled = true;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or SecurityException or IOException)
            {
                startup.Enabled = false;
            }
        };
        startup.Click += (_, _) => ToggleStartup(startup);
        var exit = new Forms.ToolStripMenuItem("退出");
        exit.Click += (_, _) => _application.Shutdown();
        _trayMenu.Items.AddRange([pause, auto, startup, new Forms.ToolStripSeparator(), exit]);
        _tray.ContextMenuStrip = _trayMenu;
        _tray.Visible = true;
    }

    private static void ToggleStartup(Forms.ToolStripMenuItem startup)
    {
        try
        {
            if (startup.Checked)
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupKey, writable: true);
                key?.DeleteValue(StartupValue, throwOnMissingValue: false);
                startup.Checked = false;
                return;
            }

            var executable = Environment.ProcessPath ?? throw new IOException("无法确定程序路径。");
            var command = $"\"{executable}\"";
            if (string.Equals(Path.GetFileName(executable), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                var assemblyPath = Path.GetFullPath(Environment.GetCommandLineArgs()[0]);
                command += $" \"{assemblyPath}\"";
            }
            if (command.Length > 260)
                throw new IOException("程序路径过长，请将程序移到路径较短的文件夹中。");

            using var runKey = Registry.CurrentUser.CreateSubKey(StartupKey);
            runKey.SetValue(StartupValue, command, RegistryValueKind.String);
            startup.Checked = true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or SecurityException or IOException)
        {
            MessageBox.Show($"无法更改开机自动启动设置。\n{error.Message}", "双击查词", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Queue(Action action)
    {
        if (!_application.Dispatcher.HasShutdownStarted)
            _application.Dispatcher.BeginInvoke(DispatcherPriority.Input, action);
    }

    private async Task ShowDefinitionAsync(MouseHit hit)
    {
        Dismiss();
        if (_paused)
            return;

        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            var selected = await _selection.ReadAsync(hit, request.Token);
            if (selected is null || request.IsCancellationRequested || !Native.IsForeground(hit.Root))
                return;

            _sourceWindow = hit.Root;
            _visibleWord = selected;
            _audio.Prepare(selected.Text, _autoPronounce);
            _popup.Open(selected, hit.Point);
            _mouse.PopupHandle = _popup.Handle;
            _dismissTimer.Start();

            try
            {
                var entry = await _youdao.LookupAsync(selected.Text, request.Token);
                if (!request.IsCancellationRequested)
                    _popup.Fill(entry);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException)
            {
                if (!request.IsCancellationRequested)
                    _popup.Fill(null, "有道词典查询失败，请重试");
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // A newer gesture or dismissal took precedence.
        }
        finally
        {
            if (_request == request)
                _request = null;
        }
    }

    private void CheckDismissal()
    {
        if (_visibleWord is not { } word)
            return;

        if (!Native.IsForeground(_sourceWindow) || Native.IsDown(Native.Escape))
        {
            Dismiss();
            return;
        }

        if (Native.GetCursorPos(out var cursor) &&
            (word.Bounds.Contains(new Point(cursor.X, cursor.Y)) ||
             Native.GetWindowRect(_popup.Handle, out var card) && card.Contains(cursor)))
        {
            _leftAt = null;
            return;
        }

        var now = Environment.TickCount64;
        _leftAt ??= now;
        if (now - _leftAt >= 150)
            Dismiss();
    }

    private void Dismiss()
    {
        _request?.Cancel();
        _request = null;
        _visibleWord = null;
        _leftAt = null;
        _dismissTimer.Stop();
        _mouse.PopupHandle = 0;
        if (_popup.IsVisible)
            _popup.Hide();
    }

    public void Dispose()
    {
        Dismiss();
        _mouse.Dispose();
        _tray.Dispose();
        _trayMenu.Dispose();
        _audio.Dispose();
        _youdao.Dispose();
    }
}
