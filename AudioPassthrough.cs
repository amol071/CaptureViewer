using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CaptureViewer;

/// <summary>
/// WASAPI capture -> small buffer -> WASAPI render, event driven.
/// Buffer level is held at the chosen delay (+ small slack), so latency never creeps up
/// even though the capture card and the sound card run on slightly different clocks.
/// </summary>
public sealed class AudioPassthrough : IDisposable
{
    public const int DefaultCaptureBufferMs = 10;  // WASAPI capture buffer
    public const int DefaultOutputLatencyMs = 20;  // WASAPI render buffer (shared mode)
    const int MaxSlackMs = 40;       // allowed drift before correcting

    static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    readonly object gate = new();
    WasapiCapture? capture;
    WasapiOut? output;
    BufferedWaveProvider? buffer;
    VolumeSampleProvider? volumeProvider;
    int delayMs;
    bool floatSamples;
    int bitsPerSample;
    float peak;

    /// <summary>Raw capture audio (before volume/mute), raised on the capture thread. The buffer is reused: copy it.</summary>
    public event Action<byte[], int>? SamplesCaptured;

    /// <summary>Format of the data passed to <see cref="SamplesCaptured"/>; null when audio is not running.</summary>
    public AudioFormatInfo? CaptureFormat { get; private set; }

    /// <summary>Highest input sample level (0..1) since the last call. Used for the level meter.</summary>
    public float TakePeak()
    {
        float p = peak;
        peak = 0f;
        return Math.Min(1f, p);
    }

    public static List<MMDevice> GetInputs()
    {
        using var e = new MMDeviceEnumerator();
        return e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
    }

    public static List<MMDevice> GetOutputs()
    {
        using var e = new MMDeviceEnumerator();
        return e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
    }

    public static string? DefaultOutputId()
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            return e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
        }
        catch { return null; }
    }

    public void Start(MMDevice input, MMDevice outputDevice, int delay, float volume,
                      int captureBufferMs = DefaultCaptureBufferMs, int outputLatencyMs = DefaultOutputLatencyMs)
    {
        Stop();
        try
        {
            capture = new WasapiCapture(input, true, captureBufferMs);

            // Normalise WAVE_FORMAT_EXTENSIBLE to a plain format (same byte layout) so NAudio converts it correctly.
            var cf = capture.WaveFormat;
            bool isFloat = cf.Encoding == WaveFormatEncoding.IeeeFloat ||
                           (cf is WaveFormatExtensible ext && ext.SubFormat == FloatSubFormat);
            var bufferFormat = isFloat
                ? WaveFormat.CreateIeeeFloatWaveFormat(cf.SampleRate, cf.Channels)
                : new WaveFormat(cf.SampleRate, cf.BitsPerSample, cf.Channels);
            floatSamples = isFloat;
            bitsPerSample = bufferFormat.BitsPerSample;
            CaptureFormat = new AudioFormatInfo(bufferFormat.SampleRate, bufferFormat.Channels, bufferFormat.BitsPerSample, isFloat);

            buffer = new BufferedWaveProvider(bufferFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(2),
                DiscardOnBufferOverflow = true,
                ReadFully = true // output silence instead of stopping on underrun
            };

            lock (gate)
            {
                delayMs = delay;
                AddSilence(buffer, delay);
            }

            volumeProvider = new VolumeSampleProvider(buffer.ToSampleProvider()) { Volume = volume };

            output = new WasapiOut(outputDevice, AudioClientShareMode.Shared, true, outputLatencyMs);
            output.Init(volumeProvider.ToWaveProvider());

            capture.DataAvailable += OnDataAvailable;
            output.Play();
            capture.StartRecording();
        }
        catch (Exception ex)
        {
            Log.Error("Audio passthrough failed to start", ex);
            Stop();
            throw;
        }
    }

    public void SetDelay(int ms)
    {
        lock (gate)
        {
            delayMs = ms;
            if (buffer == null) return;
            buffer.ClearBuffer();
            AddSilence(buffer, ms);
        }
    }

    public float Volume
    {
        set { if (volumeProvider != null) volumeProvider.Volume = value; }
    }

    void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded == 0) return;
        UpdatePeak(e.Buffer, e.BytesRecorded);
        try { SamplesCaptured?.Invoke(e.Buffer, e.BytesRecorded); } catch { }
        lock (gate)
        {
            var b = buffer;
            if (b == null) return;

            double buffered = b.BufferedDuration.TotalMilliseconds;

            // Capture clock running ahead of output clock: drop this chunk (~10 ms) to pull latency back.
            if (buffered > delayMs + MaxSlackMs) return;

            // Capture clock running behind: top the buffer back up to the chosen delay.
            if (delayMs > MaxSlackMs && buffered < delayMs - MaxSlackMs)
                AddSilence(b, delayMs - (int)buffered);

            b.AddSamples(e.Buffer, 0, e.BytesRecorded);
        }
    }

    void UpdatePeak(byte[] data, int count)
    {
        float p = 0f;
        if (floatSamples && bitsPerSample == 32)
        {
            for (int i = 0; i + 3 < count; i += 4)
            {
                float v = Math.Abs(BitConverter.ToSingle(data, i));
                if (v > p) p = v;
            }
        }
        else if (bitsPerSample == 16)
        {
            for (int i = 0; i + 1 < count; i += 2)
            {
                float v = Math.Abs(BitConverter.ToInt16(data, i) / 32768f);
                if (v > p) p = v;
            }
        }
        if (p > peak) peak = p;
    }

    static void AddSilence(BufferedWaveProvider b, int ms)
    {
        if (ms <= 0) return;
        var f = b.WaveFormat;
        int bytes = (int)((long)f.AverageBytesPerSecond * ms / 1000);
        bytes -= bytes % f.BlockAlign;
        if (bytes > 0) b.AddSamples(new byte[bytes], 0, bytes);
    }

    public void Stop()
    {
        if (capture != null)
        {
            capture.DataAvailable -= OnDataAvailable;
            try { capture.StopRecording(); } catch { }
            capture.Dispose();
            capture = null;
        }
        if (output != null)
        {
            try { output.Stop(); } catch { }
            output.Dispose();
            output = null;
        }
        lock (gate) { buffer = null; }
        CaptureFormat = null;
        volumeProvider = null;
    }

    public void Dispose() => Stop();
}

/// <summary>Raw PCM layout of captured audio.</summary>
public sealed record AudioFormatInfo(int SampleRate, int Channels, int BitsPerSample, bool IsFloat)
{
    public int BlockAlign => Channels * BitsPerSample / 8;

    /// <summary>FFmpeg raw input format name.</summary>
    public string FfmpegFormat => IsFloat ? (BitsPerSample == 64 ? "f64le" : "f32le") : BitsPerSample switch
    {
        8 => "u8",
        24 => "s24le",
        32 => "s32le",
        _ => "s16le"
    };
}
