using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace DoubleClickDictionary;

internal sealed class PronunciationPlayer : IDisposable
{
    private readonly YoudaoClient _client;
    private readonly MediaPlayer _player = new();
    private CancellationTokenSource? _download;
    private string? _playingFile;

    internal PronunciationPlayer(YoudaoClient client)
    {
        _client = client;
        _player.MediaEnded += (_, _) => CloseMedia();
        _player.MediaFailed += (_, _) => CloseMedia();
    }

    internal void Play(string word, Accent accent) => _ = PlayAsync(word, accent);

    private async Task PlayAsync(string word, Accent accent)
    {
        Stop();
        using var download = new CancellationTokenSource();
        _download = download;
        string? file = null;

        try
        {
            var data = await _client.GetAudioAsync(word, accent, download.Token);
            file = Path.Combine(Path.GetTempPath(), $"DoubleClickDictionary-{Guid.NewGuid():N}.mp3");
            await File.WriteAllBytesAsync(file, data, download.Token);
            download.Token.ThrowIfCancellationRequested();

            _player.Open(new Uri(file));
            _player.Play();
            _playingFile = file;
            file = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException
            or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            // A failed pronunciation does not affect the definition.
        }
        finally
        {
            DeleteTempFile(file);
            if (_download == download)
                _download = null;
        }
    }

    internal void Stop()
    {
        _download?.Cancel();
        CloseMedia();
    }

    private void CloseMedia()
    {
        _player.Close();
        DeleteTempFile(_playingFile);
        _playingFile = null;
    }

    private static void DeleteTempFile(string? file)
    {
        if (file is null)
            return;
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The media subsystem can briefly hold the file as it closes.
        }
    }

    public void Dispose() => Stop();
}
