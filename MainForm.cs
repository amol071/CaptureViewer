using System.Text.Json;
using NAudio.CoreAudioApi;
using DsDevice = DirectShowLib.DsDevice;

namespace CaptureViewer;

public sealed class MainForm : Form
{
    readonly VideoSurface videoPanel = new() { Dock = DockStyle.Fill };
    readonly ControlBar bar = new();
    readonly SettingsFlyout flyout = new();
    readonly ToolTip tips = new() { ShowAlways = true, OwnerDraw = true, InitialDelay = 400 };
    readonly System.Windows.Forms.Timer hideTimer = new() { Interval = 2500 };
    readonly System.Windows.Forms.Timer meterTimer = new() { Interval = 40 };

    readonly VideoPreview video = new();
    readonly AudioPassthrough audio = new();
    readonly AppSettings settings = AppSettings.Load();

    List<DsDevice> videoDevices = new();
    List<MMDevice> audioInputs = new(), audioOutputs = new();

    bool running, fullscreen, muted, loading;
    int delayMs;
    string? lastError;
    VideoFormat? activeFormat;
    FormWindowState prevState;
    DateTime lastClick, flyoutClosedAt;
    Point lastMouse;
    float meterLevel;

    public MainForm()
    {
        Text = "Capture Viewer";
        ClientSize = new Size(Theme.S(1280), Theme.S(720));
        MinimumSize = new Size(Theme.S(820), Theme.S(480));
        BackColor = Theme.Background;
        Font = Theme.Ui(9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(videoPanel);

        // Control bar
        bar.Play.Click += (_, _) => { if (running) StopPreview(); else StartPreview(); };
        bar.Mute.Click += (_, _) => { muted = !muted; ApplyVolume(); };
        bar.Volume.ValueChanged += (_, _) => { if (muted && bar.Volume.Value > 0) muted = false; ApplyVolume(); };
        bar.DelayMinus.Click += (_, _) => SetDelay(delayMs - 10);
        bar.DelayPlus.Click += (_, _) => SetDelay(delayMs + 10);
        bar.Settings.Click += (_, _) => ToggleFlyout();
        bar.FullScreen.Click += (_, _) => ToggleFullscreen();

        // Settings flyout: changing anything while live restarts the preview with the new choice
        flyout.Video.SelectedIndexChanged += (_, _) => { if (loading) return; LoadFormats(); RestartIfRunning(); };
        flyout.Format.SelectedIndexChanged += (_, _) => { if (!loading) RestartIfRunning(); };
        flyout.AudioIn.SelectedIndexChanged += (_, _) => { if (!loading) RestartIfRunning(); };
        flyout.AudioOut.SelectedIndexChanged += (_, _) => { if (!loading) RestartIfRunning(); };
        flyout.RefreshButton.Click += (_, _) => { bool was = running; LoadDevices(); if (was) StartPreview(); };
        flyout.VisibleChanged += (_, _) =>
        {
            bar.Settings.Active = flyout.Visible;
            if (!flyout.Visible) { flyoutClosedAt = DateTime.Now; RestartHideTimer(); }
        };

        // Video surface
        videoPanel.Resize += (_, _) => video.Resize(videoPanel.ClientSize);
        videoPanel.MouseMove += (_, _) => OnUserActivity();
        videoPanel.MouseDown += OnVideoMouseDown;

        // Auto-hide and meter
        hideTimer.Tick += (_, _) => TryHideBar();
        meterTimer.Tick += (_, _) =>
        {
            meterLevel = Math.Max(audio.TakePeak(), meterLevel * 0.82f);
            bar.Volume.Level = running ? meterLevel : 0f;
        };

        // Tooltips
        tips.Draw += DrawTooltip;
        tips.SetToolTip(bar.Mute, "Mute (M)");
        tips.SetToolTip(bar.Volume, "Volume (Up / Down)");
        tips.SetToolTip(bar.DelayMinus, "Audio delay -10 ms");
        tips.SetToolTip(bar.DelayPlus, "Audio delay +10 ms");
        tips.SetToolTip(bar.DelayValue, "Delays audio to match the video. Usually 30-60 ms.");
        tips.SetToolTip(bar.Settings, "Devices and format");
        tips.SetToolTip(bar.FullScreen, "Fullscreen (F)");

        // Restore saved settings
        delayMs = Math.Clamp(settings.DelayMs, 0, 500);
        bar.Volume.Value = Math.Clamp(settings.Volume, 0, 100);
        muted = settings.Muted; // after Volume, whose change handler clears mute
        UpdateDelayLabel();
        UpdateMuteGlyph();

        Load += (_, _) =>
        {
            bar.Owner = this;
            flyout.Owner = this;
            LoadDevices();
            UpdateUiState();
            meterTimer.Start();
            if (settings.AutoStart && flyout.Video.SelectedIndex >= 0) StartPreview();
        };
        Move += (_, _) => PositionPanels();
        Resize += (_, _) => PositionPanels();
        FormClosing += (_, _) =>
        {
            SaveSettings();
            hideTimer.Stop();
            meterTimer.Stop();
            audio.Stop();
            video.Stop();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
        Native.CaptionColor(Handle, Theme.Background);
    }

    // ---------------- Devices ----------------

    void LoadDevices()
    {
        if (running) StopPreview();
        loading = true;
        try
        {
            videoDevices = VideoPreview.GetDevices();
            audioInputs = AudioPassthrough.GetInputs();
            audioOutputs = AudioPassthrough.GetOutputs();

            Fill(flyout.Video, videoDevices.Select(d => d.Name), settings.VideoDevice);
            Fill(flyout.AudioIn, audioInputs.Select(d => d.FriendlyName), settings.AudioIn);

            string? defOut = AudioPassthrough.DefaultOutputId();
            string? defOutName = audioOutputs.FirstOrDefault(d => d.ID == defOut)?.FriendlyName;
            Fill(flyout.AudioOut, audioOutputs.Select(d => d.FriendlyName), settings.AudioOut ?? defOutName);

            LoadFormats();
        }
        finally { loading = false; }
        UpdateUiState();
    }

    void LoadFormats()
    {
        bool wasLoading = loading;
        loading = true;
        try
        {
            var cbo = flyout.Format;
            cbo.Items.Clear();
            cbo.Items.Add("Device default");
            cbo.SelectedIndex = 0;
            if (flyout.Video.SelectedIndex < 0) return;

            List<VideoFormat> formats;
            try { formats = VideoPreview.GetFormats(videoDevices[flyout.Video.SelectedIndex]); }
            catch { return; }

            foreach (var f in formats) cbo.Items.Add(f);

            var saved = formats.FirstOrDefault(f => f.ToString() == settings.Format);
            var best = saved ?? formats
                .OrderByDescending(f => f.Width * f.Height)
                .ThenByDescending(f => Math.Round(f.MaxFps))
                .ThenBy(f => f.Subtype == "MJPG" ? 1 : 0)
                .FirstOrDefault();
            if (best != null) cbo.SelectedItem = best;
        }
        finally { loading = wasLoading; }
    }

    // ---------------- Start / stop ----------------

    void StartPreview()
    {
        if (flyout.Video.SelectedIndex < 0)
        {
            lastError = null;
            UpdateUiState();
            return;
        }
        try
        {
            lastError = null;
            activeFormat = flyout.Format.SelectedItem as VideoFormat;
            video.Start(videoDevices[flyout.Video.SelectedIndex], activeFormat, videoPanel);

            if (flyout.AudioIn.SelectedIndex >= 0 && flyout.AudioOut.SelectedIndex >= 0)
                audio.Start(audioInputs[flyout.AudioIn.SelectedIndex], audioOutputs[flyout.AudioOut.SelectedIndex],
                            delayMs, muted ? 0f : bar.Volume.Value / 100f);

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
        UpdateUiState();
    }

    void RestartIfRunning()
    {
        if (!running) return;
        StopPreview();
        StartPreview();
    }

    // ---------------- UI state ----------------

    void UpdateUiState()
    {
        bar.Play.Glyph = running ? Glyphs.Stop : Glyphs.Play;
        bar.Play.Label = running ? "Stop" : "Start";

        if (running)
        {
            string detail = activeFormat != null
                ? $"{activeFormat.Width}x{activeFormat.Height}  {activeFormat.MaxFps:0} fps"
                : "Device default";
            bar.Status.Set("LIVE", detail, Theme.Live);
        }
        else if (lastError != null) bar.Status.Set("Error", "", Theme.Warning);
        else bar.Status.Set("Idle", "", Theme.TextDim);

        bar.Relayout();

        videoPanel.ShowIdle = !running;
        videoPanel.Error = lastError;
        videoPanel.HasDevice = videoDevices.Count > 0;
        videoPanel.Invalidate();

        if (running) RestartHideTimer();
        else { hideTimer.Stop(); ShowBar(); }
        PositionPanels();
    }

    void ApplyVolume()
    {
        audio.Volume = muted ? 0f : bar.Volume.Value / 100f;
        UpdateMuteGlyph();
    }

    void UpdateMuteGlyph() =>
        bar.Mute.Glyph = muted || bar.Volume.Value == 0 ? Glyphs.Mute : Glyphs.Volume;

    void SetDelay(int ms)
    {
        delayMs = Math.Clamp(ms, 0, 500);
        audio.SetDelay(delayMs);
        UpdateDelayLabel();
    }

    void UpdateDelayLabel() => bar.DelayValue.Text = $"{delayMs} ms";

    // ---------------- Floating panels ----------------

    void PositionPanels()
    {
        if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;
        var r = RectangleToScreen(ClientRectangle);
        bar.Location = new Point(r.Left + (r.Width - bar.Width) / 2, r.Bottom - bar.Height - Theme.S(24));

        if (flyout.Visible)
        {
            int x = Math.Max(r.Left + Theme.S(12), bar.Right - flyout.Width);
            int y = bar.Top - flyout.Height - Theme.S(10);
            flyout.Location = new Point(x, y);
        }
    }

    void ShowBar()
    {
        if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;
        PositionPanels();
        if (!bar.Visible) bar.Show();
    }

    void TryHideBar()
    {
        hideTimer.Stop();
        if (!running) return;
        if (flyout.Visible || bar.Bounds.Contains(Cursor.Position)) { hideTimer.Start(); return; }
        bar.Hide();
    }

    void RestartHideTimer()
    {
        hideTimer.Stop();
        hideTimer.Start();
    }

    void OnUserActivity()
    {
        var p = Cursor.Position;
        if (p == lastMouse) return; // ignore repeated move messages with no real movement
        lastMouse = p;
        ShowBar();
        if (running) RestartHideTimer();
    }

    void ToggleFlyout()
    {
        if (flyout.Visible) { flyout.Hide(); return; }
        if ((DateTime.Now - flyoutClosedAt).TotalMilliseconds < 250) return; // just closed by this click
        ShowBar();
        flyout.Show();
        PositionPanels();
        flyout.Activate();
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
        }
        fullscreen = !fullscreen;
        bar.FullScreen.Glyph = fullscreen ? Glyphs.BackToWindow : Glyphs.FullScreen;
        tips.SetToolTip(bar.FullScreen, fullscreen ? "Exit fullscreen (Esc)" : "Fullscreen (F)");
        PositionPanels();
    }

    // ---------------- Input ----------------

    void OnVideoMouseDown(object? sender, MouseEventArgs e)
    {
        OnUserActivity();
        if (flyout.Visible) flyout.Hide();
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
            case Keys.Space: if (running) StopPreview(); else StartPreview(); return true;
            case Keys.F11:
            case Keys.F: ToggleFullscreen(); return true;
            case Keys.Escape when fullscreen: ToggleFullscreen(); return true;
            case Keys.M: muted = !muted; ApplyVolume(); OnUserActivity(); return true;
            case Keys.Up: bar.Volume.Value += 5; ShowBar(); RestartHideTimer(); return true;
            case Keys.Down: bar.Volume.Value -= 5; ShowBar(); RestartHideTimer(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    void DrawTooltip(object? sender, DrawToolTipEventArgs e)
    {
        using (var b = new SolidBrush(Theme.SurfaceRaised)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var p = new Pen(Theme.Border)) e.Graphics.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
        TextRenderer.DrawText(e.Graphics, e.ToolTipText, e.Font, e.Bounds, Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    // ---------------- Settings ----------------

    void SaveSettings()
    {
        settings.VideoDevice = flyout.Video.SelectedItem as string;
        settings.Format = (flyout.Format.SelectedItem as VideoFormat)?.ToString();
        settings.AudioIn = flyout.AudioIn.SelectedItem as string;
        settings.AudioOut = flyout.AudioOut.SelectedItem as string;
        settings.DelayMs = delayMs;
        settings.Volume = bar.Volume.Value;
        settings.Muted = muted;
        settings.AutoStart = running;
        settings.Save();
    }

    static void Fill(ComboBox cbo, IEnumerable<string> items, string? preferred)
    {
        cbo.Items.Clear();
        foreach (var s in items) cbo.Items.Add(s);
        if (cbo.Items.Count == 0) return;
        int idx = preferred == null ? -1 : cbo.Items.IndexOf(preferred);
        cbo.SelectedIndex = idx >= 0 ? idx : 0;
    }
}

public sealed class AppSettings
{
    public string? VideoDevice { get; set; }
    public string? Format { get; set; }
    public string? AudioIn { get; set; }
    public string? AudioOut { get; set; }
    public int DelayMs { get; set; }
    public int Volume { get; set; } = 100;
    public bool Muted { get; set; }
    public bool AutoStart { get; set; }

    static string FilePath => Path.Combine(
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
}
