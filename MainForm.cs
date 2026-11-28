namespace CaptureViewer;

internal sealed class MainForm : Form
{
    readonly VideoSurface videoPanel = new() { Dock = DockStyle.Fill };
    readonly BarSurface bar = new() { Visible = false };
    readonly System.Windows.Forms.Timer pollTimer = new() { Interval = 60 };
    readonly System.Windows.Forms.Timer meterTimer = new() { Interval = 40 };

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
        bar.BringToFront();

        ApplyInitialBounds();
        TopMost = settings.AlwaysOnTop;

        // Bar
        Ui.Volume = settings.Volume;
        Ui.Muted = settings.Muted;
        Ui.DelayMs = Math.Clamp(settings.DelayMs, 0, 500);
        Ui.Pinned = settings.AlwaysOnTop;

        Ui.PlayClicked += (_, _) => TogglePreview();
        Ui.MuteClicked += (_, _) => ToggleMute();
        Ui.VolumeChanged += (_, _) => SetVolume(Ui.Volume);
        Ui.DelayMinusClicked += (_, _) => SetDelay(settings.DelayMs - 10);
        Ui.DelayPlusClicked += (_, _) => SetDelay(settings.DelayMs + 10);
        Ui.PinClicked += (_, _) => SetAlwaysOnTop(!settings.AlwaysOnTop);
        Ui.SettingsClicked += (_, _) => OpenSettings();
        Ui.InfoClicked += (_, _) => ShowAbout(this);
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
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
        Native.CaptionColor(Handle, Theme.Background);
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
    }

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        settings.WindowX = normalBounds.X;
        settings.WindowY = normalBounds.Y;
        settings.WindowWidth = normalBounds.Width;
        settings.WindowHeight = normalBounds.Height;
        settings.WasMaximized = fullscreen ? prevState == FormWindowState.Maximized : WindowState == FormWindowState.Maximized;
        settings.Save();

        pollTimer.Stop();
        meterTimer.Stop();
        audio.Stop();
        video.Stop();
    }

    void OnBoundsChanged()
    {
        if (WindowState == FormWindowState.Normal && !fullscreen) normalBounds = Bounds;
        PositionBar();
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
            lastError = null;
            UpdateUiState();
            return;
        }

        try
        {
            lastError = null;
            activeFormat = ResolveFormat(videoName!);
            video.Start(device, activeFormat, videoPanel, settings.KeepAspectRatio);
            activeVideo = videoName;

            activeAudioIn = catalog.ResolveAudioIn(settings.AudioIn);
            activeAudioOut = catalog.ResolveAudioOut(settings.AudioOut);
            var input = catalog.Inputs.FirstOrDefault(d => d.FriendlyName == activeAudioIn);
            var output = catalog.Outputs.FirstOrDefault(d => d.FriendlyName == activeAudioOut);
            if (input != null && output != null)
            {
                var (captureMs, outputMs) = settings.LatencyBuffers();
                audio.Start(input, output, settings.DelayMs, settings.Muted ? 0f : settings.Volume / 100f, captureMs, outputMs);
            }

            running = true;
        }
        catch (Exception ex)
        {
            audio.Stop();
            video.Stop();
            running = false;
            lastError = ex.Message;
        }
        UpdateUiState();
    }

    void StopPreview()
    {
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

    void OpenSettings()
    {
        var before = settings;
        using var dlg = new SettingsDialog(settings.Clone(), catalog, ShowAbout);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        var next = dlg.Result;
        // Keep window/runtime fields that the dialog does not edit
        next.Muted = before.Muted;
        next.WindowX = before.WindowX; next.WindowY = before.WindowY;
        next.WindowWidth = before.WindowWidth; next.WindowHeight = before.WindowHeight;
        next.WasMaximized = before.WasMaximized;

        bool restart = next.VideoDevice != before.VideoDevice || next.Format != before.Format ||
                       next.AudioIn != before.AudioIn || next.AudioOut != before.AudioOut ||
                       next.LatencyMode != before.LatencyMode || next.KeepAspectRatio != before.KeepAspectRatio;

        settings = next;
        settings.Save();

        SetAlwaysOnTop(settings.AlwaysOnTop);
        SetVolume(settings.Volume);
        SetDelay(settings.DelayMs);

        if (running && restart)
        {
            StopPreview();
            StartPreview();
        }
        else UpdateUiState();
    }

    void ShowAbout(IWin32Window owner)
    {
        var session = new List<InfoRow>
        {
            new("Status", running ? "Live" : lastError != null ? "Error: " + lastError : "Stopped"),
            new("Video device", (running ? activeVideo : settings.VideoDevice) ?? "None"),
            new("Capture format", running
                ? activeFormat?.ToString() ?? "Device default"
                : settings.Format == AppSettings.FormatAuto ? "Auto (best for this display)" : settings.Format ?? "Auto"),
            new("Audio input", (running ? activeAudioIn : settings.AudioIn) ?? "None"),
            new("Audio output", (running ? activeAudioOut : settings.AudioOut) ?? "None"),
            new("Audio latency", settings.LatencyShortName),
            new("Audio sync", $"{settings.DelayMs} ms"),
            new("Settings file", AppSettings.FilePath, Path.GetDirectoryName(AppSettings.FilePath))
        };

        var screen = Screen.FromControl(this);
        var display = new List<InfoRow>
        {
            new("Display", $"{screen.Bounds.Width}×{screen.Bounds.Height}  at {DeviceDpi * 100 / 96}% scale"),
            new("Window", $"{ClientSize.Width}×{ClientSize.Height}{(fullscreen ? "  (fullscreen)" : "")}{(TopMost ? "  (always on top)" : "")}")
        };

        using var dlg = new AboutDialog(session, display);
        dlg.ShowDialog(owner);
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
        switch (keyData)
        {
            case Keys.Space: TogglePreview(); return true;
            case Keys.F11:
            case Keys.F: ToggleFullscreen(); return true;
            case Keys.Escape when fullscreen: ToggleFullscreen(); return true;
            case Keys.M: ToggleMute(); return true;
            case Keys.T: SetAlwaysOnTop(!settings.AlwaysOnTop); return true;
            case Keys.Up: SetVolume(settings.Volume + 5); return true;
            case Keys.Down: SetVolume(settings.Volume - 5); return true;
            case Keys.F1: ShowAbout(this); return true;
            case Keys.Control | Keys.Oemcomma: OpenSettings(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
