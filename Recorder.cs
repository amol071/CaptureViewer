using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;

namespace CaptureViewer;

public enum RecordingContainer { MkvThenMp4 = 0, Mkv = 1, FragmentedMp4 = 2 }
public enum RecordingEncoder { Auto = 0, NvencH264 = 1, NvencHevc = 2, CpuX264 = 3 }

internal sealed class RecordingOptions
{
    public string FfmpegPath { get; init; } = "";
    public string Folder { get; init; } = "";
    public RecordingContainer Container { get; init; }
    public string Codec { get; init; } = "h264_nvenc";
    public int TargetHeight { get; init; } = 1080;   // 0 = keep source size
    public int Fps { get; init; } = 60;
    public int Quality { get; init; } = 0;            // 0 high, 1 balanced, 2 small
    public int AudioDelayMs { get; init; }
}

internal sealed record RecordingResult(bool Success, string? Path, string? Error, TimeSpan Duration, long Dropped, long Duplicated);

/// <summary>
/// Records raw frames and PCM audio through FFmpeg.
/// Video is written at a constant frame rate: each captured frame is placed in its time slot,
/// gaps are filled by repeating the previous frame and extra frames are dropped.
/// Audio is aligned to the same clock (with drift correction), so audio and video stay in sync
/// for any length of recording.
/// </summary>
internal sealed class Recorder
{
    readonly RecordingOptions options;
    readonly FrameFormat video;
    readonly AudioFormatInfo? audio;
    readonly int frameSize;

    readonly Process process;
    readonly Stream videoStream;
    readonly NamedPipeServerStream? audioPipe;
    readonly Thread videoThread;
    readonly Thread? audioThread;

    readonly BlockingCollection<(byte[] Data, double Time)> frames = new(boundedCapacity: 8);
    readonly BlockingCollection<byte[]> audioChunks = new();
    readonly ConcurrentBag<byte[]> pool = new();
    readonly object audioLock = new();
    readonly Queue<string> log = new();
    readonly object ffmpegLogLock = new();
    StreamWriter? ffmpegLog;

    long origin;              // Stopwatch timestamp of the first frame (0 = not started)
    long audioFramesQueued;
    bool audioStarted;
    long framesWritten, duplicated, dropped;
    volatile bool stopping;
    volatile string? failure;

    public string OutputPath { get; }
    public string Codec => options.Codec;
    public bool HasAudio => audio != null;
    public string? Failure => failure;
    public string? FfmpegLogPath { get; private set; }
    public long FramesWritten => Interlocked.Read(ref framesWritten);
    public long DuplicatedFrames => Interlocked.Read(ref duplicated);
    public long DroppedFrames => Interlocked.Read(ref dropped);
    public double AudioSeconds
    {
        get { lock (audioLock) return audio == null ? 0 : audioFramesQueued / (double)audio.SampleRate; }
    }

    public TimeSpan Elapsed
    {
        get
        {
            long o = Volatile.Read(ref origin);
            return o == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - o) / (double)Stopwatch.Frequency);
        }
    }

    public Recorder(RecordingOptions options, FrameFormat video, AudioFormatInfo? audio)
    {
        this.options = options;
        this.video = video;
        this.audio = audio;
        frameSize = video.FrameSize;

        Directory.CreateDirectory(options.Folder);
        string ext = options.Container == RecordingContainer.FragmentedMp4 ? ".mp4" : ".mkv";
        OutputPath = FrameTools.UniquePath(options.Folder, $"CaptureViewer_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}", ext);

        string? pipeName = null;
        if (audio != null)
        {
            pipeName = "CaptureViewer_audio_" + Guid.NewGuid().ToString("N");
            audioPipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.None, 0, 1 << 20);
        }

        string arguments = BuildArguments(pipeName);
        OpenFfmpegLog(arguments);
        Log.Info($"Recording -> {OutputPath}");
        Log.Info($"Recording video: {video}  {video.Fps:0.##} fps source, stride {video.Stride}, bottom-up {video.BottomUp}");
        Log.Info(audio != null
            ? $"Recording audio: {audio.SampleRate} Hz, {audio.Channels} ch, {audio.BitsPerSample}-bit {(audio.IsFloat ? "float" : "PCM")} ({audio.FfmpegFormat}), delay {options.AudioDelayMs} ms"
            : "Recording audio: none (no audio input running)");
        Log.Info($"FFmpeg: {options.FfmpegPath}");
        Log.Info($"FFmpeg args: {arguments}");

        var psi = new ProcessStartInfo(options.FfmpegPath, arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) AddLog(e.Data); };
        process.Exited += (_, _) =>
        {
            int code = -1;
            try { code = process.ExitCode; } catch { }
            if (!stopping)
            {
                failure ??= "FFmpeg stopped unexpectedly. " + LogTail();
                Log.Error($"FFmpeg exited unexpectedly with code {code}. Last output: {LogTail()}");
            }
            else Log.Info($"FFmpeg exited with code {code}");
        };

        try
        {
            process.Start();
            Log.Info($"FFmpeg started (pid {process.Id})");
        }
        catch (Exception ex)
        {
            Log.Error("Could not start FFmpeg", ex);
            audioPipe?.Dispose();
            CloseFfmpegLog();
            throw;
        }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        try { process.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }

        videoStream = process.StandardInput.BaseStream;

        videoThread = new Thread(VideoLoop) { IsBackground = true, Name = "Recorder video", Priority = ThreadPriority.AboveNormal };
        videoThread.Start();

        if (audioPipe != null)
        {
            audioThread = new Thread(AudioLoop) { IsBackground = true, Name = "Recorder audio", Priority = ThreadPriority.AboveNormal };
            audioThread.Start();
        }
    }

    // ---------------- FFmpeg command line ----------------

    string BuildArguments(string? pipeName)
    {
        var v = video;
        var sb = new StringBuilder("-hide_banner -nostats -loglevel info -y ");

        string pix = v.PixelFormat == FramePixelFormat.Yuy2 ? "yuyv422" : "bgra";
        int rawWidth = v.Stride / v.BytesPerPixel;
        sb.Append($"-f rawvideo -pix_fmt {pix} -video_size {rawWidth}x{v.Height} -framerate {options.Fps} -i pipe:0 ");

        if (pipeName != null && audio != null)
            sb.Append($"-f {audio.FfmpegFormat} -ar {audio.SampleRate} -ac {audio.Channels} -i \\\\.\\pipe\\{pipeName} ");

        sb.Append("-map 0:v ");
        if (pipeName != null) sb.Append("-map 1:a ");

        var filters = new List<string>();
        if (v.BottomUp) filters.Add("vflip");
        if (rawWidth != v.Width) filters.Add($"crop={v.Width}:{v.Height}:0:0");

        int outHeight = options.TargetHeight > 0 ? options.TargetHeight : v.Height;
        string rgbMatrix = v.PixelFormat == FramePixelFormat.Bgra32 ? ":out_color_matrix=bt709:out_range=tv" : "";
        if (outHeight != v.Height) filters.Add($"scale=-2:{outHeight}:flags=lanczos{rgbMatrix}");
        else if (rgbMatrix.Length > 0) filters.Add("scale=out_color_matrix=bt709:out_range=tv");
        filters.Add("format=yuv420p");
        sb.Append($"-vf \"{string.Join(",", filters)}\" ");

        int q = Math.Clamp(options.Quality, 0, 2);
        switch (options.Codec)
        {
            case "hevc_nvenc":
                sb.Append($"-c:v hevc_nvenc -preset p5 -tune hq -rc vbr -cq {new[] { 21, 25, 29 }[q]} -b:v 0 -maxrate 80M -bufsize 160M -spatial-aq 1 ");
                if (options.Container == RecordingContainer.FragmentedMp4) sb.Append("-tag:v hvc1 ");
                break;
            case "libx264":
                sb.Append($"-c:v libx264 -preset veryfast -crf {new[] { 18, 21, 26 }[q]} -profile:v high ");
                break;
            default:
                sb.Append($"-c:v h264_nvenc -preset p5 -tune hq -rc vbr -cq {new[] { 19, 23, 28 }[q]} -b:v 0 -maxrate 80M -bufsize 160M -bf 2 -spatial-aq 1 -profile:v high ");
                break;
        }

        sb.Append($"-g {options.Fps * 2} -colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv ");
        if (pipeName != null) sb.Append("-c:a aac -b:a 192k ");
        if (options.Container == RecordingContainer.FragmentedMp4)
            sb.Append("-movflags +frag_keyframe+empty_moov+default_base_moof ");
        sb.Append($"\"{OutputPath}\"");
        return sb.ToString();
    }

    // ---------------- Input (called from capture threads) ----------------

    double Now => (Stopwatch.GetTimestamp() - Volatile.Read(ref origin)) / (double)Stopwatch.Frequency;

    public void PushFrame(IntPtr data, int length)
    {
        if (stopping || length < frameSize) return;
        Interlocked.CompareExchange(ref origin, Stopwatch.GetTimestamp(), 0);

        double t = Now + 0.5 / options.Fps; // half-slot phase so frames land mid-slot, avoiding jitter at boundaries
        var buf = Rent();
        Marshal.Copy(data, buf, 0, frameSize);
        try
        {
            if (!frames.TryAdd((buf, t)))
            {
                pool.Add(buf);
                Interlocked.Increment(ref dropped); // encoder is behind; the slot gets filled by a repeat
            }
        }
        catch (InvalidOperationException) { pool.Add(buf); }
    }

    public void PushAudio(byte[] data, int count)
    {
        if (audio == null || stopping || Volatile.Read(ref origin) == 0) return;
        int block = audio.BlockAlign;
        int framesIn = count / block;
        if (framesIn <= 0) return;

        int rate = audio.SampleRate;
        double chunkStart = Now - framesIn / (double)rate + options.AudioDelayMs / 1000.0;
        long expected = (long)Math.Round(chunkStart * rate);

        lock (audioLock)
        {
            try
            {
                int skip = 0;
                if (!audioStarted)
                {
                    audioStarted = true;
                    if (expected > 0) EnqueueSilence(expected);
                    else if (expected < 0) skip = (int)Math.Min(framesIn, -expected);
                }
                else
                {
                    long drift = expected - audioFramesQueued;
                    long tolerance = rate / 25; // 40 ms
                    if (drift > tolerance) EnqueueSilence(drift);
                    else if (drift < -tolerance) return;
                }

                int bytes = (framesIn - skip) * block;
                if (bytes <= 0) return;
                var copy = new byte[bytes];
                Buffer.BlockCopy(data, skip * block, copy, 0, bytes);
                audioChunks.Add(copy);
                audioFramesQueued += framesIn - skip;
            }
            catch (InvalidOperationException) { }
        }
    }

    void EnqueueSilence(long frameCount)
    {
        var a = audio!;
        byte fill = a.FfmpegFormat == "u8" ? (byte)128 : (byte)0;
        long total = frameCount * a.BlockAlign;
        while (total > 0)
        {
            int n = (int)Math.Min(total, 1 << 20);
            n -= n % a.BlockAlign;
            if (n <= 0) break;
            var z = new byte[n];
            if (fill != 0) Array.Fill(z, fill);
            audioChunks.Add(z);
            total -= n;
        }
        audioFramesQueued += frameCount;
    }

    byte[] Rent() => pool.TryTake(out var b) ? b : new byte[frameSize];

    // ---------------- Writers ----------------

    void VideoLoop()
    {
        byte[]? previous = null;
        long next = 0;
        try
        {
            foreach (var (data, time) in frames.GetConsumingEnumerable())
            {
                long slot = (long)Math.Floor(time * options.Fps);
                if (slot < next)
                {
                    pool.Add(data);
                    Interlocked.Increment(ref dropped);
                    continue;
                }
                while (next < slot && previous != null)
                {
                    videoStream.Write(previous, 0, frameSize);
                    next++;
                    Interlocked.Increment(ref duplicated);
                }
                videoStream.Write(data, 0, frameSize);
                next = slot + 1;
                Interlocked.Increment(ref framesWritten);

                if (previous != null) pool.Add(previous);
                previous = data;
            }
        }
        catch (Exception ex)
        {
            if (!stopping)
            {
                failure ??= "Encoder stopped: " + ex.Message + " " + LogTail();
                Log.Error("Video writer stopped", ex);
            }
            while (frames.TryTake(out _)) { }
        }
        finally
        {
            try { videoStream.Flush(); } catch { }
            try { videoStream.Close(); } catch { }
        }
    }

    void AudioLoop()
    {
        var pipe = audioPipe!;
        try
        {
            pipe.WaitForConnection();
            foreach (var chunk in audioChunks.GetConsumingEnumerable())
                pipe.Write(chunk, 0, chunk.Length);
            pipe.Flush();
        }
        catch (Exception ex)
        {
            if (!stopping)
            {
                failure ??= "Audio recording stopped: " + ex.Message;
                Log.Error("Audio writer stopped", ex);
            }
        }
        finally
        {
            try { pipe.Dispose(); } catch { }
        }
    }

    // ---------------- Stop ----------------

    public async Task<RecordingResult> StopAsync()
    {
        stopping = true;
        var duration = Elapsed;
        frames.CompleteAdding();
        lock (audioLock) audioChunks.CompleteAdding();

        await Task.Run(() =>
        {
            videoThread.Join(15000);
            if (audioThread != null && !audioThread.Join(5000))
            {
                try { audioPipe?.Dispose(); } catch { }
                audioThread.Join(2000);
            }
        });

        bool exited = await Task.Run(() => process.WaitForExit(120000));
        if (!exited)
        {
            Log.Error("FFmpeg did not finish within 2 minutes; killing it");
            try { process.Kill(); } catch { }
            CloseFfmpegLog();
            return new RecordingResult(false, OutputPath, "FFmpeg did not finish in time. " + LogTail(), duration, dropped, duplicated);
        }
        process.WaitForExit();

        bool fileOk = File.Exists(OutputPath) && new FileInfo(OutputPath).Length > 0;
        bool success = fileOk && (process.ExitCode == 0 || failure == null);
        string? error = success ? null : failure ?? $"FFmpeg exited with code {process.ExitCode}. {LogTail()}";
        Log.Info($"Recording finished: success={success}, exit code {process.ExitCode}, duration {duration:hh\\:mm\\:ss}, " +
                 $"frames written {FramesWritten}, repeated {DuplicatedFrames}, dropped {DroppedFrames}, audio {AudioSeconds:0.0} s, " +
                 $"file {(fileOk ? new FileInfo(OutputPath).Length / 1048576.0 : 0):0.0} MB");
        if (!success) Log.Error("Recording failed: " + error);
        process.Dispose();
        CloseFfmpegLog();
        return new RecordingResult(success, fileOk ? OutputPath : null, error, duration,
            Interlocked.Read(ref dropped), Interlocked.Read(ref duplicated));
    }

    void AddLog(string line)
    {
        lock (log)
        {
            log.Enqueue(line);
            while (log.Count > 12) log.Dequeue();
        }
        lock (ffmpegLogLock)
        {
            try { ffmpegLog?.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  {line}"); } catch { }
        }
    }

    void OpenFfmpegLog(string arguments)
    {
        try
        {
            FfmpegLogPath = Log.NewFilePath("ffmpeg_recording");
            ffmpegLog = new StreamWriter(FfmpegLogPath, append: false) { AutoFlush = true };
            ffmpegLog.WriteLine($"Output: {OutputPath}");
            ffmpegLog.WriteLine($"Command: \"{options.FfmpegPath}\" {arguments}");
            ffmpegLog.WriteLine(new string('-', 80));
        }
        catch (Exception ex)
        {
            Log.Warn("Could not create FFmpeg log file", ex);
            ffmpegLog = null;
        }
    }

    void CloseFfmpegLog()
    {
        lock (ffmpegLogLock)
        {
            try { ffmpegLog?.Dispose(); } catch { }
            ffmpegLog = null;
        }
    }

    string LogTail()
    {
        lock (log) return string.Join(" | ", log.Where(l => l.Trim().Length > 0).TakeLast(3));
    }

    // ---------------- Helpers ----------------

    static readonly ConcurrentDictionary<string, bool> EncoderCache = new();

    /// <summary>Picks the codec for a setting. Auto prefers NVIDIA NVENC and falls back to the CPU.</summary>
    public static async Task<(string Codec, string Name, string? Error)> ResolveEncoderAsync(string ffmpeg, RecordingEncoder choice)
    {
        switch (choice)
        {
            case RecordingEncoder.CpuX264:
                return ("libx264", "CPU (x264)", null);
            case RecordingEncoder.NvencHevc:
                return await IsEncoderWorkingAsync(ffmpeg, "hevc_nvenc")
                    ? ("hevc_nvenc", "NVIDIA NVENC HEVC", null)
                    : ("", "", "NVIDIA HEVC encoding is not available. Update the NVIDIA driver or choose another encoder.");
            case RecordingEncoder.NvencH264:
                return await IsEncoderWorkingAsync(ffmpeg, "h264_nvenc")
                    ? ("h264_nvenc", "NVIDIA NVENC H.264", null)
                    : ("", "", "NVIDIA NVENC is not available. Update the NVIDIA driver or choose another encoder.");
            default:
                return await IsEncoderWorkingAsync(ffmpeg, "h264_nvenc")
                    ? ("h264_nvenc", "NVIDIA NVENC H.264", null)
                    : ("libx264", "CPU (x264)", null);
        }
    }

    public static async Task<bool> IsEncoderWorkingAsync(string ffmpeg, string codec)
    {
        string key = ffmpeg + "|" + codec;
        if (EncoderCache.TryGetValue(key, out bool cached)) return cached;
        var (code, output) = await RunAsync(ffmpeg,
            $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=256x256:r=30 -frames:v 3 -c:v {codec} -f null -", 30000);
        bool ok = code == 0;
        if (ok) Log.Info($"Encoder check: {codec} works");
        else Log.Warn($"Encoder check: {codec} NOT available (exit {code}): {output.Trim()}");
        EncoderCache[key] = ok;
        return ok;
    }

    /// <summary>Copies MKV into MP4 without re-encoding (a few seconds). Deletes the MKV on success.</summary>
    public static async Task<string?> RemuxToMp4Async(string ffmpeg, string mkvPath, bool hevc)
    {
        string folder = Path.GetDirectoryName(mkvPath)!;
        string mp4 = FrameTools.UniquePath(folder, Path.GetFileNameWithoutExtension(mkvPath), ".mp4");
        Log.Info($"Converting to MP4: {mkvPath} -> {mp4}");
        var (code, output) = await RunAsync(ffmpeg,
            $"-hide_banner -loglevel error -y -i \"{mkvPath}\" -map 0 -c copy {(hevc ? "-tag:v hvc1 " : "")}-movflags +faststart \"{mp4}\"",
            30 * 60 * 1000);
        if (code != 0) Log.Error($"MP4 conversion failed (exit {code}), keeping MKV: {output.Trim()}");
        else Log.Info("MP4 conversion done");

        if (code == 0 && File.Exists(mp4) && new FileInfo(mp4).Length > 0)
        {
            try { File.Delete(mkvPath); } catch { }
            return mp4;
        }
        try { if (File.Exists(mp4)) File.Delete(mp4); } catch { }
        return null;
    }

    public static Task<(int ExitCode, string Output)> RunAsync(string exe, string args, int timeoutMs) => Task.Run(() =>
    {
        var output = new StringBuilder();
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                }
            };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { }
                return (-1, output.ToString());
            }
            p.WaitForExit();
            return (p.ExitCode, output.ToString());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    });
}

/// <summary>Finds ffmpeg.exe, or downloads it into %LocalAppData%\CaptureViewer\ffmpeg.</summary>
internal static class FfmpegLocator
{
    public const string DownloadUrl =
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

    public static string ManagedFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureViewer", "ffmpeg");

    public static string? Find(string? configured)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
        string baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "ffmpeg.exe"));
        candidates.Add(Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe"));
        candidates.Add(Path.Combine(baseDir, "ffmpeg", "bin", "ffmpeg.exe"));
        candidates.Add(Path.Combine(ManagedFolder, "ffmpeg.exe"));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var d = dir.Trim().Trim('"');
            if (d.Length > 0) candidates.Add(Path.Combine(d, "ffmpeg.exe"));
        }
        var found = candidates.FirstOrDefault(p =>
        {
            try { return File.Exists(p); } catch { return false; }
        });
        if (found != lastFound)
        {
            lastFound = found;
            if (found != null) Log.Info($"FFmpeg found: {found}");
            else Log.Warn("FFmpeg not found. Looked in: " + string.Join("; ", candidates.Take(5)));
        }
        return found;
    }

    static string? lastFound;

    /// <summary>True if the path is the copy shipped with the app.</summary>
    public static bool IsBundled(string path) =>
        path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase);

    public static async Task<string?> GetVersionAsync(string exe)
    {
        var (code, output) = await Recorder.RunAsync(exe, "-hide_banner -version", 15000);
        if (code != 0) return null;
        var first = output.Split('\n').FirstOrDefault(l => l.StartsWith("ffmpeg version", StringComparison.OrdinalIgnoreCase));
        if (first == null) return "unknown version";
        var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 2 ? parts[2] : "unknown version";
    }

    public static async Task<string> DownloadAsync(IProgress<(long Done, long? Total)> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(ManagedFolder);
        string zipPath = Path.Combine(ManagedFolder, "ffmpeg-download.zip");

        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
        using (var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            await using var src = await response.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zipPath);
            var buffer = new byte[1 << 16];
            long done = 0;
            var lastReport = DateTime.MinValue;
            int n;
            while ((n = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                done += n;
                if ((DateTime.Now - lastReport).TotalMilliseconds > 150)
                {
                    progress.Report((done, total));
                    lastReport = DateTime.Now;
                }
            }
            progress.Report((done, total));
        }

        string exe = Path.Combine(ManagedFolder, "ffmpeg.exe");
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("ffmpeg.exe was not found in the download.");
            entry.ExtractToFile(exe, overwrite: true);
        }
        try { File.Delete(zipPath); } catch { }
        return exe;
    }
}
