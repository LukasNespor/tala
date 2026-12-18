using NAudio.Wave;
using Tala.Core.Abstractions;

namespace Tala.App.Audio;

/// <summary>Capture from the default microphone, 16 kHz mono PCM, 50 ms blocks.</summary>
public sealed class NAudioCapture : IAudioCapture
{
    private readonly WaveInEvent _waveIn;
    private bool _running;

    public NAudioCapture(int deviceNumber = 0)
    {
        Format = AudioFormat.Pcm16kMono;
        _waveIn = new WaveInEvent
        {
            DeviceNumber = deviceNumber,
            WaveFormat = new WaveFormat(Format.SampleRate, Format.BitsPerSample, Format.Channels),
            BufferMilliseconds = 50,
            NumberOfBuffers = 4,
        };
        _waveIn.DataAvailable += OnDataAvailable;
    }

    public AudioFormat Format { get; }

    public event EventHandler<AudioDataEventArgs>? DataAvailable;

    public void Start()
    {
        if (_running) return;
        _waveIn.StartRecording();
        _running = true;
    }

    public Task StopAsync()
    {
        if (!_running) return Task.CompletedTask;
        _running = false;

        // RecordingStopped arrives only after the last DataAvailable.
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? s, StoppedEventArgs e)
        {
            _waveIn.RecordingStopped -= Handler;
            tcs.TrySetResult();
        }
        _waveIn.RecordingStopped += Handler;
        _waveIn.StopRecording();
        return tcs.Task;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var data = new ReadOnlyMemory<byte>(e.Buffer, 0, e.BytesRecorded);
        DataAvailable?.Invoke(this, new AudioDataEventArgs(data, Peak(data.Span)));
    }

    private static float Peak(ReadOnlySpan<byte> pcm16)
    {
        var max = 0;
        for (var i = 0; i + 1 < pcm16.Length; i += 2)
        {
            var sample = Math.Abs((int)(short)(pcm16[i] | (pcm16[i + 1] << 8)));
            if (sample > max) max = sample;
        }
        return max / 32768f;
    }

    public void Dispose()
    {
        if (_running)
        {
            _running = false;
            _waveIn.StopRecording();
        }
        _waveIn.DataAvailable -= OnDataAvailable;
        _waveIn.Dispose();
    }
}
