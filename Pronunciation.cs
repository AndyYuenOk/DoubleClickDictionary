using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;

namespace DoubleClickDictionary;

internal sealed class PronunciationPlayer : IDisposable
{
    private readonly Func<string, Accent, CancellationToken, Task<byte[]>> _getAudio;
    private readonly Thread _thread;
    private readonly Dispatcher _dispatcher;
    private WordAudio? _word;
    private Clip? _requested;
    private Clip? _playing;

    internal PronunciationPlayer(Func<string, Accent, CancellationToken, Task<byte[]>> getAudio)
    {
        _getAudio = getAudio;
        var dispatcherReady = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() =>
        {
            dispatcherReady.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        {
            IsBackground = true, Name = "Dictionary pronunciation"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _dispatcher = dispatcherReady.Task.GetAwaiter().GetResult();
    }

    internal void Prepare(string word, bool autoPronounce)
    {
        _dispatcher.InvokeAsync(() =>
        {
            if (_word?.Word != word)
            {
                var previous = _word;
                var current = new WordAudio(word, CreateClip(Accent.British), CreateClip(Accent.American));
                _word = current;
                _requested = _playing = null;

                // Let the new downloads run while Windows releases the previous media.
                _ = LoadAsync(current, current.American);
                _ = LoadAsync(current, current.British);
                CloseWord(previous);
            }

            if (autoPronounce)
                RequestPlayback(Accent.American);
        });
    }

    internal void Play(Accent accent) => _dispatcher.InvokeAsync(() => RequestPlayback(accent));

    internal void Stop() => _dispatcher.InvokeAsync(Clear);

    private Clip CreateClip(Accent accent)
    {
        var clip = new Clip(accent);
        clip.Player.MediaOpened += (_, _) =>
        {
            if (clip.State != LoadState.Loading)
                return;

            clip.State = LoadState.Ready;
            if (_requested == clip)
                StartPlayback(clip);
        };
        clip.Player.MediaEnded += (_, _) =>
        {
            if (_playing == clip)
                _playing = null;
        };
        clip.Player.MediaFailed += (_, _) => ResetClip(clip);
        return clip;
    }

    private async Task LoadAsync(WordAudio word, Clip clip)
    {
        clip.State = LoadState.Loading;
        var cancellation = word.Cancellation.Token;
        try
        {
            var data = await _getAudio(word.Word, clip.Accent, cancellation);
            cancellation.ThrowIfCancellationRequested();

            clip.File = Path.Combine(Path.GetTempPath(), $"DoubleClickDictionary-{Guid.NewGuid():N}.mp3");
            File.WriteAllBytes(clip.File, data);
            clip.Player.Open(new Uri(clip.File));
            clip.Player.Pause();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The selection changed or the user stopped playback.
        }
        catch (Exception error) when (IsMediaError(error) || error is HttpRequestException
            or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            ResetClip(clip);
        }
    }

    private void RequestPlayback(Accent accent)
    {
        if (_word is not { } word)
            return;

        var clip = accent == Accent.British ? word.British : word.American;
        _requested = clip;

        if (_playing is { } previous && previous != clip)
        {
            _playing = null;
            try
            {
                previous.Player.Pause();
            }
            catch (Exception error) when (IsMediaError(error))
            {
                ResetClip(previous);
            }
        }

        if (clip.State == LoadState.Ready)
            StartPlayback(clip);
        else if (clip.State == LoadState.Empty)
            _ = LoadAsync(word, clip);
    }

    private void StartPlayback(Clip clip)
    {
        try
        {
            clip.Player.Position = TimeSpan.Zero;
            clip.Player.Play();
            _playing = clip;
        }
        catch (Exception error) when (IsMediaError(error))
        {
            ResetClip(clip);
        }
    }

    private void ResetClip(Clip clip)
    {
        if (_requested == clip)
            _requested = null;
        if (_playing == clip)
            _playing = null;

        clip.State = LoadState.Empty;
        if (clip.File is not { } file)
            return;

        clip.File = null;
        try
        {
            clip.Player.Close();
        }
        catch (Exception error) when (IsMediaError(error))
        {
            // The decoder may already have closed the file.
        }

        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Windows can briefly hold the file as the decoder closes.
        }
    }

    private static bool IsMediaError(Exception error) =>
        error is COMException or InvalidOperationException or NotSupportedException;

    private void CloseWord(WordAudio? word)
    {
        if (word is null)
            return;

        word.Cancellation.Cancel();
        ResetClip(word.American);
        ResetClip(word.British);
        word.Cancellation.Dispose();
    }

    private void Clear()
    {
        var previous = _word;
        _word = null;
        CloseWord(previous);
    }

    public void Dispose()
    {
        _dispatcher.InvokeAsync(() =>
        {
            Clear();
            _dispatcher.InvokeShutdown();
        });
        _thread.Join(TimeSpan.FromSeconds(3));
    }

    private enum LoadState { Empty, Loading, Ready }

    private sealed class Clip(Accent accent)
    {
        internal Accent Accent { get; } = accent;
        internal MediaPlayer Player { get; } = new();
        internal LoadState State { get; set; }
        internal string? File { get; set; }
    }

    private sealed class WordAudio(string word, Clip british, Clip american)
    {
        internal string Word { get; } = word;
        internal Clip British { get; } = british;
        internal Clip American { get; } = american;
        internal CancellationTokenSource Cancellation { get; } = new();
    }
}
