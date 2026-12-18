using System.Diagnostics;

namespace CaptureViewer;

internal sealed class MainForm : Form
{
    readonly VideoSurface videoPanel = new() { Dock = DockStyle.Fill };
    readonly BarSurface bar = new() { Visible = false };
    readonly System.Windows.Forms.Timer pollTimer = new() { Interval = 60 };
    readonly System.Windows.Forms.Timer meterTimer = new() { Interval = 40 };
    readonly System.Windows.Forms.Timer recTimer = new() { Interval = 250 };
    readonly Toast toast = new();
    readonly RecordingBadge badge = new();

    readonly VideoPreview video = new();
    readonly AudioPassthrough audio = new();
    readonly DeviceCatalog catalog = new();
    AppSettings settings;
    SplashForm? splash;

    bool running, fullscreen, cursorHidden;
    string? lastError;
    VideoFormat? activeFormat;
    string? activeVideo, activeAudioIn, activeAudioOut;
    FormWindowState prevState;
    Rectangle normalBounds;
    DateTime lastClick, lastInZone, lastMove = DateTime.Now;
    Point lastMouse;
    float meterLevel;
    Recorder? recorder;
    bool recordingBusy, closeAfterSave, globalHotkeysRegistered;
    bool updateCheckRunning;
    string? pendingInstaller;
    UpdateInfo? availableUpdate;
    DateTime lastStatsLog;

    BarSurface Ui => bar;

    public MainForm(AppSettings settings, SplashForm? splash)
    {
        this.settings = settings;
        this.splash = splash;

        Text = AppInfo.Name;
        Icon = AppInfo.LoadIcon();
        BackColor = Theme.Background;
        Font = Theme.Ui(9.5f);
        Controls.Add(videoPanel);
        Controls.Add(bar);   // child of the window, drawn above the video
        Controls.Add(toast);
        Controls.Add(badge);
        bar.BringToFront();
        toast.BringToFront();
        badge.BringToFront();

        ApplyInitialBounds();
        TopMost = settings.AlwaysOnTop;

        // Bar
        Ui.Volume = settings.Volume;
        Ui.Muted = settings.Muted;
        Ui.DelayMs = Math.Clamp(settings.DelayMs, 0, 500);
        Ui.Pinned = settings.AlwaysOnTop;

        Ui.HotkeyText = a => Hotkeys.Format(this.settings.GetHotkey(a));
        Ui.PlayClicked += (_, _) => TogglePreview();
        Ui.ScreenshotClicked += async (_, _) => await TakeScreenshotAsync();
        Ui.RecordClicked += async (_, _) => await ToggleRecordingAsync();
        Ui.MuteClicked += (_, _) => ToggleMute();
        Ui.VolumeChanged += (_, _) => SetVolume(Ui.Volume);
        Ui.DelayMinusClicked += (_, _) => SetDelay(settings.DelayMs - 10);
        Ui.DelayPlusClicked += (_, _) => SetDelay(settings.DelayMs + 10);
        Ui.PinClicked += (_, _) => SetAlwaysOnTop(!settings.AlwaysOnTop);
        Ui.SettingsClicked += (_, _) => OpenSettings();
        Ui.InfoClicked += (_, _) => ShowAbout(this);
        recTimer.Tick += (_, _) => OnRecordingTick();
        Ui.FullScreenClicked += (_, _) => ToggleFullscreen();
        bar.LayoutChanged += (_, _) => FitBar();

        // Video surface
        videoPanel.Resize += (_, _) => video.Resize(videoPanel.ClientSize);
        videoPanel.MouseDown += OnVideoMouseDown;

        pollTimer.Tick += (_, _) => PollCursor();
        meterTimer.Tick += (_, _) =>
        {
            meterLevel = Math.Max(audio.TakePeak(), meterLevel * 0.82f);
            Ui.Level = running && !settings.Muted ? meterLevel : 0f;
        };

        Load += OnLoad;
        Shown += OnShown;
        Move += (_, _) => OnBoundsChanged();
        Resize += (_, _) => OnBoundsChanged();
        DpiChanged += (_, _) => Ui.UiScale = DeviceDpi / 96f;
        FormClosing += OnClosing;
        FormClosed += (_, _) =>
        {
            if (pendingInstaller == null) return;
            try { Updater.RunInstaller(pendingInstaller); }
            catch (Exception ex)
            {
                Log.Error("Could not start the installer", ex);
                MessageBox.Show("The update was downloaded but could not be started:\n\n" + ex.Message +
                    "\n\nYou can run it yourself from:\n" + pendingInstaller, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
        Native.CaptionColor(Handle, Theme.Background);
        if (globalHotkeysRegistered) RegisterGlobalHotkeys(); // handle was recreated
    }

    // ---------------- Startup / shutdown ----------------

    /// <summary>Restores the last window position, or sizes a 16:9 window to ~72% of the current screen.</summary>
    void ApplyInitialBounds()
    {
        StartPosition = FormStartPosition.Manual;

        Rectangle? saved = settings.WindowX is int x && settings.WindowY is int y &&
                           settings.WindowWidth is int w && settings.WindowHeight is int h
            ? new Rectangle(x, y, w, h) : null;

        if (saved is Rectangle r && r.Width >= 320 && r.Height >= 200 &&
            Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(r)))
        {
            Bounds = r;
        }
        else
        {
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int cw = (int)(wa.Width * 0.72), ch = cw * 9 / 16;
            if (ch > wa.Height * 0.8) { ch = (int)(wa.Height * 0.8); cw = ch * 16 / 9; }
            ClientSize = new Size(cw, ch);
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
        }

        normalBounds = Bounds;
        var area = Screen.FromRectangle(Bounds).WorkingArea;
        MinimumSize = new Size(Math.Min(Theme.S(720), area.Width), Math.Min(Theme.S(420), area.Height));
        if (settings.WasMaximized) WindowState = FormWindowState.Maximized;
    }

    void OnLoad(object? sender, EventArgs e)
    {
        Ui.UiScale = DeviceDpi / 96f;
        FitBar();

        splash?.SetStatus("Finding capture devices...");
        catalog.Refresh();
        settings.VideoDevice = catalog.ResolveVideo(settings.VideoDevice);
        settings.AudioIn = catalog.ResolveAudioIn(settings.AudioIn);
        settings.AudioOut = catalog.ResolveAudioOut(settings.AudioOut);

        splash?.SetStatus("Reading video formats...");
        catalog.Formats(settings.VideoDevice);

        UpdateUiState();
        meterTimer.Start();
        pollTimer.Start();
        RegisterGlobalHotkeys();

        if (settings.StartOnLaunch && catalog.Video.Count > 0)
        {
            splash?.SetStatus("Starting preview...");
            StartPreview();
        }
        splash?.SetStatus("Ready");
    }

    async void OnShown(object? sender, EventArgs e)
    {
        if (settings.StartFullscreen && !fullscreen) ToggleFullscreen();
        PositionBar();

        if (splash != null)
        {
            var s = splash;
            splash = null;
            await s.FinishAsync(1600);
        }
        Activate();

        if (settings.CheckForUpdates)
        {
            await Task.Delay(2500);
            if (!IsDisposed) await CheckForUpdatesAsync(this, manual: false);
        }
    }

    // ---------------- Updates ----------------

    /// <summary>
    /// Asks the website for a newer version. Automatic checks never interrupt: a normal update only shows a
    /// short in-app notice and a dot on the About button. Only a release marked critical opens the update
    /// window by itself. Manual checks always report the result.
    /// </summary>
    async Task CheckForUpdatesAsync(IWin32Window owner, bool manual)
    {
        if (updateCheckRunning) return;
        updateCheckRunning = true;
        UpdateInfo? info;
        try
        {
            info = await Updater.CheckAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("Update check failed", ex);
            if (manual)
                Modal(() => MessageBox.Show(owner, "Could not check for updates. Check your internet connection and try again.\n\n" + ex.Message,
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning));
            return;
        }
        finally
        {
            updateCheckRunning = false;
        }

        if (IsDisposed) return;
        availableUpdate = info;
        Ui.UpdateDot = info != null && (manual || info.Critical || settings.SkippedVersion != info.Version.ToString());

        if (info == null)
        {
            if (manual)
                Modal(() => MessageBox.Show(owner, $"You have the latest version ({AppInfo.Version}).", AppInfo.Name,
                    MessageBoxButtons.OK, MessageBoxIcon.Information));
            return;
        }

        if (manual) { ShowUpdate(owner, info); return; }

        if (!info.Critical && settings.SkippedVersion == info.Version.ToString())
        {
            Log.Info($"Update {info.Version} available but skipped by the user");
            return;
        }

        // Critical: open the update window, unless a recording is running or another window (Settings, About) is open
        if (info.Critical && recorder == null && !recordingBusy && OwnedForms.Length == 0)
        {
            ShowUpdate(this, info);
            return;
        }

        toast.Show(Glyphs.Download,
            (info.Critical ? "Important update: version " : "Update available: version ") + info.Version,
            "Click here or on About to see what's new.", Theme.Accent, () => ShowUpdate(this, info), 8000);
    }

    void ShowUpdate(IWin32Window owner, UpdateInfo info)
    {
        if (OwnedForms.Any(f => f is UpdateDialog)) return;
        if (fullscreen && owner == this) ToggleFullscreen();

        Log.Info($"Showing update popup for {info.Version}");
        using var dlg = new UpdateDialog(info);
        Modal(() => dlg.ShowDialog(owner));
        Log.Info("Update popup closed: " + (dlg.Skipped ? "skip this version" : dlg.InstallerPath != null ? "install" : "later"));

        if (dlg.Skipped)
        {
            settings.SkippedVersion = info.Version.ToString();
            settings.Save();
            Ui.UpdateDot = false;
            return;
        }
        if (dlg.InstallerPath == null) return;

        if (recorder != null || recordingBusy)
        {
            Modal(() => MessageBox.Show(owner, "Stop the recording first. The update will be installed when you check again.",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information));
            return;
        }

        // Close every open window (Settings, About), then the app; the installer starts once the app has closed.
        pendingInstaller = dlg.InstallerPath;
        Log.Info($"Closing to install update {info.Version}");
        BeginInvoke(() =>
        {
            foreach (var f in Application.OpenForms.Cast<Form>().Where(f => f != this).ToList()) f.Close();
            BeginInvoke(Close);
        });
    }

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        // Never lose a recording: finish (and convert) it first, then close.
        if (recorder != null || recordingBusy)
        {
            e.Cancel = true;
            closeAfterSave = true;
            if (recorder != null && !recordingBusy) _ = StopRecordingAsync();
            return;
        }

        Log.Info("Closing window");
        UnregisterGlobalHotkeys();
        settings.WindowX = normalBounds.X;
        settings.WindowY = normalBounds.Y;
        settings.WindowWidth = normalBounds.Width;
        settings.WindowHeight = normalBounds.Height;
        settings.WasMaximized = fullscreen ? prevState == FormWindowState.Maximized : WindowState == FormWindowState.Maximized;
        settings.Save();

        pollTimer.Stop();
        meterTimer.Stop();
        recTimer.Stop();
        audio.Stop();
        video.Stop();
    }

    void OnBoundsChanged()
    {
        if (WindowState == FormWindowState.Normal && !fullscreen) normalBounds = Bounds;
        PositionBar();
        toast.Reposition();
    }

    // ---------------- Preview ----------------

    void TogglePreview()
    {
        if (running) StopPreview();
        else StartPreview();
    }

    void StartPreview()
    {
        var videoName = catalog.ResolveVideo(settings.VideoDevice);
        var device = catalog.Video.FirstOrDefault(d => d.Name == videoName);
        if (device == null)
        {
            Log.Warn("Start requested but no video capture device was found");
            lastError = null;
            UpdateUiState();
            return;
        }

        try
        {
            lastError = null;
            activeFormat = ResolveFormat(videoName!);
            Log.Info($"Starting preview: '{videoName}', format {(activeFormat?.ToString() ?? "device default")} (setting: {settings.Format}), keep aspect {settings.KeepAspectRatio}");
            video.Start(device, activeFormat, videoPanel, settings.KeepAspectRatio);
            activeVideo = videoName;
            Log.Info(video.Frame != null
                ? $"Frame capture ready: {video.Frame} stride {video.Frame.Stride} ({video.Frame.Fps:0.##} fps)"
                : "Frame capture unavailable on this device (screenshots and recording disabled)");

            activeAudioIn = catalog.ResolveAudioIn(settings.AudioIn);
            activeAudioOut = catalog.ResolveAudioOut(settings.AudioOut);
            var input = catalog.Inputs.FirstOrDefault(d => d.FriendlyName == activeAudioIn);
            var output = catalog.Outputs.FirstOrDefault(d => d.FriendlyName == activeAudioOut);
            if (input != null && output != null)
            {
                var (captureMs, outputMs) = settings.LatencyBuffers();
                Log.Info($"Starting audio: in '{activeAudioIn}', out '{activeAudioOut}', buffers {captureMs}/{outputMs} ms, delay {settings.DelayMs} ms");
                audio.Start(input, output, settings.DelayMs, settings.Muted ? 0f : settings.Volume / 100f, captureMs, outputMs);
                var af = audio.CaptureFormat;
                if (af != null) Log.Info($"Audio running: {af.SampleRate} Hz, {af.Channels} ch, {af.BitsPerSample}-bit {(af.IsFloat ? "float" : "PCM")}");
            }
            else Log.Warn($"Audio not started: input '{activeAudioIn ?? "none"}' or output '{activeAudioOut ?? "none"}' not found");

            running = true;
        }
        catch (Exception ex)
        {
            Log.Error("Preview failed to start", ex);
            audio.Stop();
            video.Stop();
            running = false;
            lastError = ex.Message;
        }
        UpdateUiState();
    }

    void StopPreview()
    {
        Log.Info("Stopping preview");
        if (recorder != null) _ = StopRecordingAsync(); // detaches immediately, finishes the file in the background
        audio.Stop();
        video.Stop();
        running = false;
        cursorHidden = false;
        UpdateUiState();
    }

    VideoFormat? ResolveFormat(string videoName)
    {
        if (settings.Format == AppSettings.FormatDefault) return null;
        var formats = catalog.Formats(videoName);
        var exact = formats.FirstOrDefault(f => f.ToString() == settings.Format);
        return exact ?? DeviceCatalog.PickForDisplay(formats, Screen.FromControl(this).Bounds.Size);
    }

    void UpdateUiState()
    {
        Ui.Running = running;
        if (running)
        {
            string detail = activeFormat != null
                ? $"{activeFormat.Width}×{activeFormat.Height}  ·  {activeFormat.MaxFps:0} fps"
                : "Device default";
            Ui.SetStatus("LIVE", detail, Theme.Live);
        }
        else if (lastError != null) Ui.SetStatus("ERROR", "", Theme.Warning);
        else if (catalog.Video.Count == 0) Ui.SetStatus("NO DEVICE", "", Theme.TextDim);
        else Ui.SetStatus("READY", "", Theme.TextDim);

        videoPanel.ShowIdle = !running;
        videoPanel.Error = lastError;
        videoPanel.HasDevice = catalog.Video.Count > 0;
        videoPanel.Invalidate();

        if (!running) ShowBar();
    }

    // ---------------- Audio controls ----------------

    void ApplyVolume() => audio.Volume = settings.Muted ? 0f : settings.Volume / 100f;

    void SetVolume(int value)
    {
        settings.Volume = Math.Clamp(value, 0, 100);
        Ui.Volume = settings.Volume;
        if (settings.Muted && settings.Volume > 0) { settings.Muted = false; Ui.Muted = false; }
        ApplyVolume();
    }

    void ToggleMute()
    {
        settings.Muted = !settings.Muted;
        // Unmuting at 0 % would still be silent: bring the level back to something audible
        if (!settings.Muted && settings.Volume == 0) { settings.Volume = 50; Ui.Volume = 50; }
        Ui.Muted = settings.Muted;
        ApplyVolume();
    }

    void SetDelay(int ms)
    {
        settings.DelayMs = Math.Clamp(ms, 0, 500);
        audio.SetDelay(settings.DelayMs);
        Ui.DelayMs = settings.DelayMs;
    }

    // ---------------- Window behaviour ----------------

    void SetAlwaysOnTop(bool value)
    {
        settings.AlwaysOnTop = value;
        TopMost = value;
        Ui.Pinned = value;
    }

    void ToggleFullscreen()
    {
        if (!fullscreen)
        {
            prevState = WindowState;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;    // needed so Maximized covers the taskbar
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            WindowState = prevState;
            if (WindowState == FormWindowState.Normal) Bounds = normalBounds;
        }
        fullscreen = !fullscreen;
        Ui.FullScreen = fullscreen;
        if (!fullscreen) SetCursorHidden(false);
        PositionBar();
    }

    void FitBar()
    {
        var size = bar.MeasureContent();
        if (bar.Size != size) bar.Size = size;
        PositionBar();
    }

    void PositionBar()
    {
        if (WindowState == FormWindowState.Minimized) return;
        var c = ClientSize;
        int margin = Math.Max(Theme.S(16), c.Height / 28); // scales with window/screen size
        bar.Location = new Point((c.Width - bar.Width) / 2, c.Height - bar.Height - margin);
    }

    void ShowBar()
    {
        if (WindowState == FormWindowState.Minimized) return;
        PositionBar();
        if (!bar.Visible)
        {
            bar.Visible = true;
            bar.BringToFront();
        }
    }

    /// <summary>
    /// While live the bar only appears when the pointer is near the bottom of the window (or over the bar).
    /// When stopped it stays visible so Start is always reachable.
    /// </summary>
    void PollCursor()
    {
        if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;

        var now = DateTime.Now;
        var p = Cursor.Position;
        bool moved = p != lastMouse;
        if (moved) { lastMouse = p; lastMove = now; }

        var zone = Rectangle.FromLTRB(
            Math.Max(0, bar.Left - Theme.S(80)),
            bar.Top - Theme.S(70),
            Math.Min(ClientSize.Width, bar.Right + Theme.S(80)),
            ClientSize.Height);
        bool inZone = zone.Contains(PointToClient(p)) && Native.RootWindowAt(p) == Handle;

        if (!running)
        {
            ShowBar();
        }
        else if (inZone || Ui.IsInteracting)
        {
            lastInZone = now;
            ShowBar();
        }
        else if (bar.Visible && (now - lastInZone).TotalMilliseconds > 350)
        {
            bar.Hide();
        }

        bool hide = running && fullscreen && settings.HideCursorInFullscreen && !bar.Visible &&
                    (now - lastMove).TotalMilliseconds > 2000;
        SetCursorHidden(hide);
    }

    void SetCursorHidden(bool hide)
    {
        if (hide == cursorHidden) return;
        cursorHidden = hide;
        video.HideCursor(hide);
    }

    // ---------------- Dialogs ----------------

    /// <summary>
    /// Runs a modal window (dialog or message box). "Always on top" is paused while it is open: otherwise the
    /// main window can cover the dialog, and since a modal dialog disables the main window the app looks frozen.
    /// </summary>
    T Modal<T>(Func<T> show)
    {
        bool paused = TopMost;
        if (paused) TopMost = false;
        try { return show(); }
        finally { if (paused && !IsDisposed) TopMost = settings.AlwaysOnTop; }
    }

    void Modal(Action show) => Modal(() => { show(); return 0; });

    void OpenSettings(int page = 0)
    {
        var before = settings;
        using var dlg = new SettingsDialog(settings.Clone(), catalog, ShowAbout, page,
            o => _ = CheckForUpdatesAsync(o, manual: true));
        if (Modal(() => dlg.ShowDialog(this)) != DialogResult.OK) return;

        var next = dlg.Result;
        // Keep window/runtime fields that the dialog does not edit
        next.Muted = before.Muted;
        next.WindowX = before.WindowX; next.WindowY = before.WindowY;
        next.WindowWidth = before.WindowWidth; next.WindowHeight = before.WindowHeight;
        next.WasMaximized = before.WasMaximized;
        next.SkippedVersion = before.SkippedVersion;

        bool restart = next.VideoDevice != before.VideoDevice || next.Format != before.Format ||
                       next.AudioIn != before.AudioIn || next.AudioOut != before.AudioOut ||
                       next.LatencyMode != before.LatencyMode || next.KeepAspectRatio != before.KeepAspectRatio;

        settings = next;
        settings.Save();
        Log.Info("Settings saved: " + System.Text.Json.JsonSerializer.Serialize(settings));

        SetAlwaysOnTop(settings.AlwaysOnTop);
        Ui.Volume = settings.Volume;   // not SetVolume: that would unmute
        Ui.Muted = settings.Muted;
        ApplyVolume();
        SetDelay(settings.DelayMs);
        if (settings.ThemeName != before.ThemeName) ApplyTheme();
        RegisterGlobalHotkeys();
        badge.Visible = recorder != null && settings.ShowRecordingIndicator;

        if (running && restart)
        {
            StopPreview();
            StartPreview();
        }
        else UpdateUiState();
    }

    void ShowAbout(IWin32Window owner)
    {
        using var dlg = new AboutDialog(o =>
        {
            if (availableUpdate != null) ShowUpdate(o, availableUpdate);
            else _ = CheckForUpdatesAsync(o, manual: true);
        }, availableUpdate?.Version.ToString());
        Modal(() => dlg.ShowDialog(owner));
    }

    void ApplyTheme()
    {
        Theme.Apply(ThemePalette.Find(settings.ThemeName));
        Log.Info($"Theme changed to {Theme.Current.Name}");
        BackColor = Theme.Background;
        videoPanel.BackColor = Theme.Background;
        bar.BackColor = Theme.Bar;
        Native.DarkTitleBar(Handle);
        Native.CaptionColor(Handle, Theme.Background);
        videoPanel.Invalidate();
        bar.Invalidate();
        toast.Invalidate();
    }

    // ---------------- Screenshots ----------------

    async Task TakeScreenshotAsync()
    {
        if (!running)
        {
            toast.Show(Glyphs.Camera, "Nothing to capture", "Start the preview first.", Theme.Warning);
            return;
        }
        if (video.Frame is not FrameFormat format)
        {
            toast.Show(Glyphs.Camera, "Screenshots unavailable", "This capture device does not allow frame capture.", Theme.Warning);
            return;
        }

        var data = await video.GrabFrameAsync();
        if (data == null)
        {
            Log.Warn("Screenshot: no frame received within the timeout");
            toast.Show(Glyphs.Camera, "No frame received", "Check that the capture card has a signal.", Theme.Warning);
            return;
        }

        string folder = settings.ScreenshotFolder, fileFormat = settings.ScreenshotFormat;
        bool clipboard = settings.ScreenshotToClipboard;
        try
        {
            using var bmp = await Task.Run(() => FrameTools.ToBitmap(data, format));
            if (clipboard) Clipboard.SetImage(bmp);
            string path = await Task.Run(() => FrameTools.SaveImage(bmp, folder, fileFormat));
            Log.Info($"Screenshot saved: {path} ({format.Width}x{format.Height} {format.PixelFormat}){(clipboard ? ", copied to clipboard" : "")}");
            toast.Show(Glyphs.Camera, "Screenshot saved" + (clipboard ? " and copied" : ""),
                Path.GetFileName(path) + "  -  click to show", Theme.Accent, () => ShowInExplorer(path));
        }
        catch (Exception ex)
        {
            Log.Error("Screenshot failed", ex);
            toast.Show(Glyphs.Camera, "Screenshot failed", Short(ex.Message) + "  -  click for logs", Theme.Warning, OpenLogFolder, 6000);
        }
    }

    static void ShowInExplorer(string path)
    {
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
    }

    // ---------------- Recording ----------------

    async Task ToggleRecordingAsync()
    {
        if (recordingBusy) return;
        if (recorder != null) await StopRecordingAsync();
        else await StartRecordingAsync();
    }

    async Task StartRecordingAsync()
    {
        if (!running)
        {
            toast.Show(Glyphs.Record, "Nothing to record", "Start the preview first.", Theme.Warning);
            return;
        }
        if (video.Frame == null)
        {
            toast.Show(Glyphs.Record, "Recording unavailable", "This capture device does not allow frame capture.", Theme.Warning);
            return;
        }
        var ffmpeg = FfmpegLocator.Find(settings.FfmpegPath);
        if (ffmpeg == null)
        {
            toast.Show(Glyphs.Download, "FFmpeg is needed for recording", "Click here to download it in Settings > Recording.",
                Theme.Warning, () => OpenSettings(3), 7000);
            return;
        }

        recordingBusy = true;
        Log.Info($"Record requested: folder {settings.RecordingFolder}, container {settings.RecordingContainer}, encoder {settings.RecordingEncoder}, " +
                 $"height {(settings.RecordingHeight == 0 ? "source" : settings.RecordingHeight.ToString())}, {settings.RecordingFps} fps, quality {settings.RecordingQuality}");
        try
        {
            if (LowDiskSpace(settings.RecordingFolder))
                toast.Show(Glyphs.Record, "Low disk space", "Less than 5 GB free where recordings are saved.", Theme.Warning, null, 4000);

            var (codec, encoderName, error) = await Recorder.ResolveEncoderAsync(ffmpeg, settings.RecordingEncoder);
            if (error != null)
            {
                Log.Error("Can't record: " + error);
                toast.Show(Glyphs.Record, "Can't record", error, Theme.Warning, () => OpenSettings(3), 7000);
                return;
            }
            if (!running || video.Frame is not FrameFormat frame) return; // preview stopped meanwhile

            var options = new RecordingOptions
            {
                FfmpegPath = ffmpeg,
                Folder = settings.RecordingFolder,
                Container = settings.RecordingContainer,
                Codec = codec,
                TargetHeight = settings.RecordingHeight,
                Fps = settings.RecordingFps,
                Quality = settings.RecordingQuality,
                AudioDelayMs = settings.DelayMs
            };

            var rec = new Recorder(options, frame, audio.CaptureFormat);
            recorder = rec;
            video.FrameSink = rec.PushFrame;
            audio.SamplesCaptured += rec.PushAudio;

            Ui.Recording = true;
            badge.Elapsed = TimeSpan.Zero;
            badge.Visible = settings.ShowRecordingIndicator;
            badge.BringToFront();
            recTimer.Start();

            string size = options.TargetHeight > 0 ? options.TargetHeight + "p" : frame.Height + "p";
            toast.Show(Glyphs.Record, "Recording started", $"{size}{options.Fps}  -  {encoderName}" + (rec.HasAudio ? "" : "  -  no audio"),
                Theme.Live, null, 2500);
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't start recording", ex);
            DetachRecorder();
            toast.Show(Glyphs.Record, "Couldn't start recording", Short(ex.Message) + "  -  click for logs", Theme.Warning, OpenLogFolder, 8000);
        }
        finally
        {
            recordingBusy = false;
            if (closeAfterSave)
            {
                if (recorder != null) _ = StopRecordingAsync();
                else BeginInvoke(new Action(Close));
            }
        }
    }

    /// <summary>Disconnects the recorder from the capture streams and resets the UI.</summary>
    Recorder? DetachRecorder()
    {
        var rec = recorder;
        recorder = null;
        video.FrameSink = null;
        if (rec != null) audio.SamplesCaptured -= rec.PushAudio;
        recTimer.Stop();
        Ui.Recording = false;
        badge.Visible = false;
        return rec;
    }

    async Task StopRecordingAsync()
    {
        var rec = DetachRecorder();
        if (rec == null) return;
        recordingBusy = true;
        try
        {
            toast.Show(Glyphs.Save, "Saving recording...", "Finishing the file", Theme.Accent, null, 120000);
            var result = await rec.StopAsync();
            string? final = result.Path;

            if (result.Success && final != null && settings.RecordingContainer == RecordingContainer.MkvThenMp4)
            {
                toast.Show(Glyphs.Save, "Converting to MP4...", Path.GetFileName(final), Theme.Accent, null, 600000);
                var ffmpeg = FfmpegLocator.Find(settings.FfmpegPath);
                var mp4 = ffmpeg == null ? null : await Recorder.RemuxToMp4Async(ffmpeg, final, rec.Codec == "hevc_nvenc");
                if (mp4 != null) final = mp4;
            }

            if (result.Success && final != null)
            {
                string saved = final;
                Log.Info($"Recording saved: {saved}");
                toast.Show(Glyphs.Record, "Recording saved", $"{Path.GetFileName(saved)}  -  {FormatTime(result.Duration)}  -  click to show",
                    Theme.Meter, () => ShowInExplorer(saved), 7000);
            }
            else
            {
                string? ffLog = rec.FfmpegLogPath;
                toast.Show(Glyphs.Record, "Recording failed", Short(result.Error ?? "Unknown error") + "  -  click for the log",
                    Theme.Warning, () => { if (ffLog != null && File.Exists(ffLog)) ShowInExplorer(ffLog); else OpenLogFolder(); }, 12000);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Stopping the recording failed", ex);
            toast.Show(Glyphs.Record, "Recording failed", Short(ex.Message) + "  -  click for logs", Theme.Warning, OpenLogFolder, 12000);
        }
        finally
        {
            recordingBusy = false;
            if (closeAfterSave) BeginInvoke(new Action(Close));
        }
    }

    void OnRecordingTick()
    {
        var rec = recorder;
        if (rec == null) return;
        Ui.RecordingTime = rec.Elapsed;
        badge.Elapsed = rec.Elapsed;

        if ((DateTime.Now - lastStatsLog).TotalSeconds >= 10)
        {
            lastStatsLog = DateTime.Now;
            Log.Info($"Recording {rec.Elapsed:hh\\:mm\\:ss}: frames {rec.FramesWritten}, repeated {rec.DuplicatedFrames}, dropped {rec.DroppedFrames}, audio {rec.AudioSeconds:0.0} s");
        }

        if (rec.Failure != null)
        {
            Log.Error("Recording failure detected: " + rec.Failure);
            _ = StopRecordingAsync();
        }
    }

    static string Short(string text)
    {
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length > 110 ? text[..110] + "..." : text;
    }

    static void OpenLogFolder()
    {
        try { Process.Start(new ProcessStartInfo(Log.Folder) { UseShellExecute = true }); } catch { }
    }

    static string FormatTime(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";

    static bool LowDiskSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return root != null && new DriveInfo(root).AvailableFreeSpace < 5L * 1024 * 1024 * 1024;
        }
        catch { return false; }
    }

    // ---------------- Hotkeys ----------------

    void Execute(HotkeyAction action)
    {
        Log.Debug($"Action: {action}");
        switch (action)
        {
            case HotkeyAction.StartStop: TogglePreview(); break;
            case HotkeyAction.Fullscreen: ToggleFullscreen(); break;
            case HotkeyAction.Mute: ToggleMute(); break;
            case HotkeyAction.VolumeUp: SetVolume(settings.Volume + 5); break;
            case HotkeyAction.VolumeDown: SetVolume(settings.Volume - 5); break;
            case HotkeyAction.DelayDown: SetDelay(settings.DelayMs - 10); break;
            case HotkeyAction.DelayUp: SetDelay(settings.DelayMs + 10); break;
            case HotkeyAction.AlwaysOnTop: SetAlwaysOnTop(!settings.AlwaysOnTop); break;
            case HotkeyAction.Screenshot:
            case HotkeyAction.GlobalScreenshot: _ = TakeScreenshotAsync(); break;
            case HotkeyAction.Record:
            case HotkeyAction.GlobalRecord: _ = ToggleRecordingAsync(); break;
            case HotkeyAction.Settings: OpenSettings(); break;
            case HotkeyAction.About: ShowAbout(this); break;
        }
    }

    void RegisterGlobalHotkeys()
    {
        UnregisterGlobalHotkeys();
        if (!settings.GlobalHotkeys || !IsHandleCreated) return;

        var failed = new List<string>();
        foreach (var def in Hotkeys.Definitions.Where(d => d.Global))
        {
            var keys = settings.GetHotkey(def.Action);
            bool ok = Hotkeys.RegisterGlobal(Handle, def.Action, keys);
            Log.Info($"Global hotkey {def.Action} = {Hotkeys.Format(keys)}: {(ok ? "registered" : "FAILED (in use by another app)")}");
            if (!ok) failed.Add(Hotkeys.Format(keys));
        }
        globalHotkeysRegistered = true;
        if (failed.Count > 0)
            toast.Show(Glyphs.Keyboard, "Global hotkey unavailable", string.Join(", ", failed) + " is already used by another app.", Theme.Warning, null, 6000);
    }

    void UnregisterGlobalHotkeys()
    {
        if (!IsHandleCreated) return;
        foreach (var def in Hotkeys.Definitions.Where(d => d.Global)) Hotkeys.UnregisterGlobal(Handle, def.Action);
        globalHotkeysRegistered = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Hotkeys.WM_HOTKEY && Hotkeys.ActionFromId((int)m.WParam) is HotkeyAction action)
        {
            Execute(action);
            return;
        }
        base.WndProc(ref m);
    }

    // ---------------- Input ----------------

    void OnVideoMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var now = DateTime.Now;
        if (e.Clicks >= 2 || (now - lastClick).TotalMilliseconds <= SystemInformation.DoubleClickTime)
        {
            ToggleFullscreen();
            lastClick = DateTime.MinValue;
        }
        else lastClick = now;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && fullscreen) { ToggleFullscreen(); return true; }
        if (keyData != Keys.None)
        {
            foreach (var def in Hotkeys.Definitions)
            {
                if (def.Global || settings.GetHotkey(def.Action) != keyData) continue;
                Execute(def.Action);
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
