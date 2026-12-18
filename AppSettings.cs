using System.Text.Json;
using NAudio.CoreAudioApi;
using DsDevice = DirectShowLib.DsDevice;

namespace CaptureViewer;

public sealed class AppSettings
{
    public const string FormatAuto = "Auto";
    public const string FormatDefault = "Default";

    // Devices
    public string? VideoDevice { get; set; }
    public string? Format { get; set; } = FormatAuto;
    public string? AudioIn { get; set; }
    public string? AudioOut { get; set; }

    // Audio
    public int DelayMs { get; set; }
    public int Volume { get; set; } = 100;
    public bool Muted { get; set; }
    public int LatencyMode { get; set; } = 1; // 0 lowest, 1 balanced, 2 stable

    // Display
    public bool AlwaysOnTop { get; set; }
    public bool KeepAspectRatio { get; set; } = true;
    public bool StartFullscreen { get; set; }
    public bool HideCursorInFullscreen { get; set; } = true;

    // Startup
    public bool ShowSplash { get; set; } = true;
    public bool StartOnLaunch { get; set; } = true;

    // Updates
    public bool CheckForUpdates { get; set; } = true;
    public string? SkippedVersion { get; set; }

    // Appearance
    public string ThemeName { get; set; } = "Midnight";

    // Screenshots
    public string ScreenshotFolder { get; set; } = DefaultFolder(Environment.SpecialFolder.MyPictures);
    public string ScreenshotFormat { get; set; } = "PNG";
    public bool ScreenshotToClipboard { get; set; }

    // Recording
    public string RecordingFolder { get; set; } = DefaultFolder(Environment.SpecialFolder.MyVideos);
    public RecordingContainer RecordingContainer { get; set; } = RecordingContainer.MkvThenMp4;
    public RecordingEncoder RecordingEncoder { get; set; } = RecordingEncoder.Auto;
    public int RecordingHeight { get; set; } = 1080;   // 0 = same as source
    public int RecordingFps { get; set; } = 60;
    public int RecordingQuality { get; set; }          // 0 high, 1 balanced, 2 small
    public bool ShowRecordingIndicator { get; set; } = true;
    public string? FfmpegPath { get; set; }

    // Hotkeys (action name -> Keys value). Missing entries use the defaults.
    public Dictionary<string, int> Hotkeys { get; set; } = new();
    public bool GlobalHotkeys { get; set; }

    public Keys GetHotkey(HotkeyAction action) =>
        Hotkeys.TryGetValue(action.ToString(), out int k) ? (Keys)k : CaptureViewer.Hotkeys.Default(action);

    public void SetHotkey(HotkeyAction action, Keys keys) => Hotkeys[action.ToString()] = (int)keys;

    static string DefaultFolder(Environment.SpecialFolder root) =>
        Path.Combine(Environment.GetFolderPath(root), "Capture Viewer");

    // Window
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public bool WasMaximized { get; set; }

    public static readonly string[] LatencyNames =
    {
        "Lowest  (10 ms buffers, may crackle on some PCs)",
        "Balanced  (recommended)",
        "Stable  (more buffering, smoother on busy PCs)"
    };

    public (int captureMs, int outputMs) LatencyBuffers() => LatencyMode switch
    {
        0 => (10, 10),
        2 => (20, 50),
        _ => (AudioPassthrough.DefaultCaptureBufferMs, AudioPassthrough.DefaultOutputLatencyMs)
    };

    public string LatencyShortName => LatencyMode switch { 0 => "Lowest", 2 => "Stable", _ => "Balanced" };

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CaptureViewer", "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this)) ?? new();
}

/// <summary>Enumerated devices plus a per-device cache of supported capture formats.</summary>
internal sealed class DeviceCatalog
{
    static readonly string[] CaptureAudioHints =
        { "digital audio interface", "capture", "hdmi", "usb video", "elgato", "avermedia", "cam link", "game", "ezcap", "ugreen" };

    readonly Dictionary<string, List<VideoFormat>> formatCache = new();

    public List<DsDevice> Video { get; private set; } = new();
    public List<MMDevice> Inputs { get; private set; } = new();
    public List<MMDevice> Outputs { get; private set; } = new();
    public string? DefaultOutputName { get; private set; }

    public void Refresh()
    {
        try { Video = VideoPreview.GetDevices(); } catch { Video = new(); }
        try { Inputs = AudioPassthrough.GetInputs(); } catch { Inputs = new(); }
        try { Outputs = AudioPassthrough.GetOutputs(); } catch { Outputs = new(); }
        string? id = AudioPassthrough.DefaultOutputId();
        DefaultOutputName = Outputs.FirstOrDefault(o => o.ID == id)?.FriendlyName;

        Log.Info($"Video devices ({Video.Count}): " + string.Join(" | ", Video.Select(d => d.Name)));
        Log.Info($"Audio inputs ({Inputs.Count}): " + string.Join(" | ", Inputs.Select(d => d.FriendlyName)));
        Log.Info($"Audio outputs ({Outputs.Count}): " + string.Join(" | ", Outputs.Select(d => d.FriendlyName)) + $"  (default: {DefaultOutputName ?? "none"})");
    }

    /// <summary>Formats for a device. Cached, because a device that is already streaming may refuse to list them.</summary>
    public List<VideoFormat> Formats(string? deviceName)
    {
        if (deviceName == null) return new();
        if (formatCache.TryGetValue(deviceName, out var cached) && cached.Count > 0) return cached;

        var dev = Video.FirstOrDefault(d => d.Name == deviceName);
        if (dev == null) return new();
        List<VideoFormat> formats;
        try { formats = VideoPreview.GetFormats(dev); }
        catch (Exception ex) { Log.Warn($"Could not read formats for '{deviceName}'", ex); formats = new(); }
        formatCache[deviceName] = formats;
        Log.Info($"Formats for '{deviceName}' ({formats.Count}): " + string.Join(", ", formats));
        return formats;
    }

    public string? ResolveVideo(string? preferred) =>
        Video.Any(d => d.Name == preferred) ? preferred : Video.FirstOrDefault()?.Name;

    public string? ResolveAudioIn(string? preferred)
    {
        if (Inputs.Any(d => d.FriendlyName == preferred)) return preferred;
        var guess = Inputs.FirstOrDefault(d =>
            CaptureAudioHints.Any(h => d.FriendlyName.Contains(h, StringComparison.OrdinalIgnoreCase)));
        return (guess ?? Inputs.FirstOrDefault())?.FriendlyName;
    }

    public string? ResolveAudioOut(string? preferred) =>
        Outputs.Any(d => d.FriendlyName == preferred) ? preferred : DefaultOutputName ?? Outputs.FirstOrDefault()?.FriendlyName;

    /// <summary>
    /// "Auto": the largest format that fits the given display, then the highest frame rate,
    /// preferring uncompressed formats (no MJPEG decode delay).
    /// </summary>
    public static VideoFormat? PickForDisplay(List<VideoFormat> formats, Size display)
    {
        if (formats.Count == 0) return null;
        var fitting = formats.Where(f => f.Width <= display.Width && f.Height <= display.Height).ToList();
        var pool = fitting.Count > 0 ? fitting : formats.OrderBy(f => f.Width * f.Height).Take(1).ToList();
        return pool
            .OrderByDescending(f => f.Width * f.Height)
            .ThenByDescending(f => Math.Round(f.MaxFps))
            .ThenBy(f => f.Subtype == "MJPG" ? 1 : 0)
            .First();
    }
}
