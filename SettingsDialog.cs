using System.Diagnostics;

namespace CaptureViewer;

/// <summary>Settings window. Edits a copy of the settings; Save returns it in <see cref="Result"/>.</summary>
internal sealed class SettingsDialog : Form
{
    static Color ContentBack => Theme.IsDark ? ColorUtil.Blend(Theme.Background, Theme.Surface, 0.35f) : Theme.Background;

    readonly AppSettings working;
    readonly DeviceCatalog catalog;
    readonly Action<IWin32Window> showAbout;

    readonly List<NavItem> navItems = new();
    readonly List<Panel> pages = new();

    // Devices
    readonly DarkCombo cboVideo = new(), cboFormat = new(), cboAudioIn = new(), cboAudioOut = new();
    // Audio
    readonly DarkCombo cboLatency = new();
    readonly NumberStepper delayStepper = new() { Minimum = 0, Maximum = 500, Step = 10 };
    readonly Slider volumeSlider = new();
    // Display
    readonly ToggleSwitch swOnTop = new(), swAspect = new(), swStartFull = new(), swHideCursor = new();
    // Recording
    readonly PathBox recFolder = new();
    readonly DarkCombo cboContainer = new(), cboEncoder = new(), cboResolution = new(), cboFps = new(), cboQuality = new();
    readonly ToggleSwitch swRecIndicator = new();
    readonly Label ffmpegStatus = new();
    readonly Label downloadStatus = new();
    readonly IconButton btnDownload = new(Glyphs.Download, "Download FFmpeg") { Accent = true };
    CancellationTokenSource? downloadCts;
    // Screenshots
    readonly PathBox shotFolder = new();
    readonly DarkCombo cboShotFormat = new();
    readonly ToggleSwitch swClipboard = new();
    // Hotkeys
    readonly Dictionary<HotkeyAction, HotkeyBox> hotkeyBoxes = new();
    readonly ToggleSwitch swGlobal = new();
    readonly Label hotkeyNote = new();
    // Appearance
    readonly List<ThemeCard> themeCards = new();
    readonly ThemePreview themePreview = new();
    readonly Label themeName = new();
    // Startup
    readonly ToggleSwitch swSplash = new(), swAutoStart = new(), swUpdates = new();
    readonly Action<IWin32Window>? checkUpdates;

    static readonly int[] ResolutionHeights = { 0, 720, 1080, 1440, 2160 };

    bool loading;

    public AppSettings Result => working;

    public SettingsDialog(AppSettings working, DeviceCatalog catalog, Action<IWin32Window> showAbout, int initialPage = 0,
        Action<IWin32Window>? checkUpdates = null)
    {
        this.working = working;
        this.checkUpdates = checkUpdates;
        this.catalog = catalog;
        this.showAbout = showAbout;

        Text = "Settings";
        Icon = AppInfo.LoadIcon();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = ContentBack;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        KeyPreview = true;

        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(Theme.S(900), wa.Width - 40), Math.Min(Theme.S(620), wa.Height - 60));

        BuildLayout();
        LoadValues();
        SelectPage(Math.Clamp(initialPage, 0, pages.Count - 1));
        _ = RefreshFfmpegStatusAsync();

        FormClosing += (_, _) => downloadCts?.Cancel();
    }

    // ================= Layout =================

    void BuildLayout()
    {
        int navW = Theme.S(210);
        int footerH = Theme.S(68);

        var nav = new Panel { Bounds = new Rectangle(0, 0, navW, ClientSize.Height), BackColor = Theme.Surface };
        Controls.Add(nav);
        nav.Controls.Add(new Label
        {
            Text = "Settings", Font = Theme.UiBold(14f), ForeColor = Theme.Text, AutoSize = true,
            Location = new Point(Theme.S(20), Theme.S(20)), BackColor = Theme.Surface
        });

        var navDefs = new (string Glyph, string Text)[]
        {
            (Glyphs.Video, "Devices"), (Glyphs.Audio, "Audio"), (Glyphs.Display, "Display"),
            (Glyphs.Record, "Recording"), (Glyphs.Camera, "Screenshots"), (Glyphs.Keyboard, "Hotkeys"),
            (Glyphs.Palette, "Appearance"), (Glyphs.Power, "Startup")
        };
        int ny = Theme.S(64);
        for (int i = 0; i < navDefs.Length; i++)
        {
            var item = new NavItem(navDefs[i].Glyph, navDefs[i].Text)
            {
                Bounds = new Rectangle(Theme.S(10), ny, navW - Theme.S(20), Theme.S(38))
            };
            int index = i;
            item.Click += (_, _) => SelectPage(index);
            nav.Controls.Add(item);
            navItems.Add(item);
            ny += Theme.S(41);
        }

        var about = new NavItem(Glyphs.Info, "About")
        {
            Bounds = new Rectangle(Theme.S(10), ClientSize.Height - Theme.S(52), navW - Theme.S(20), Theme.S(38))
        };
        about.Click += (_, _) => showAbout(this);
        nav.Controls.Add(about);

        var pageBounds = new Rectangle(navW, 0, ClientSize.Width - navW, ClientSize.Height - footerH);
        pages.Add(BuildDevicesPage(pageBounds));
        pages.Add(BuildAudioPage(pageBounds));
        pages.Add(BuildDisplayPage(pageBounds));
        pages.Add(BuildRecordingPage(pageBounds));
        pages.Add(BuildScreenshotsPage(pageBounds));
        pages.Add(BuildHotkeysPage(pageBounds));
        pages.Add(BuildAppearancePage(pageBounds));
        pages.Add(BuildStartupPage(pageBounds));
        foreach (var p in pages) Controls.Add(p);

        var footer = new Panel
        {
            Bounds = new Rectangle(navW, ClientSize.Height - footerH, ClientSize.Width - navW, footerH),
            BackColor = ContentBack
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        var save = new IconButton(Glyphs.Check, "Save") { Accent = true };
        var cancel = new IconButton(Glyphs.Close, "Cancel");
        int by = (footerH - save.Height) / 2;
        save.Location = new Point(footer.Width - Theme.S(24) - save.Width, by);
        cancel.Location = new Point(save.Left - Theme.S(8) - cancel.Width, by);
        save.Click += (_, _) => { CollectValues(); DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        footer.Controls.Add(save);
        footer.Controls.Add(cancel);
        Controls.Add(footer);
    }

    Panel NewPage(Rectangle bounds)
    {
        var page = new Panel { Bounds = bounds, BackColor = ContentBack, AutoScroll = true, Visible = false };
        page.HandleCreated += (_, _) => Native.DarkControl(page.Handle);
        return page;
    }

    Panel BuildDevicesPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Devices", "Choose your capture card and where its sound plays.");
        b.Combo("VIDEO DEVICE", cboVideo);
        b.Combo("CAPTURE FORMAT", cboFormat);
        b.Combo("AUDIO INPUT  (the capture card's audio)", cboAudioIn);
        b.Combo("AUDIO OUTPUT", cboAudioOut);
        var refresh = new IconButton(Glyphs.Refresh, "Refresh devices");
        refresh.Click += (_, _) => RefreshDevices();
        b.AddControl(refresh);
        cboVideo.SelectedIndexChanged += (_, _) => { if (!loading) LoadFormats(cboVideo.SelectedItem as string, AppSettings.FormatAuto); };
        return page;
    }

    Panel BuildAudioPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Audio", "Tune latency, sync and volume.");
        b.Combo("LATENCY MODE", cboLatency);
        b.Row("Audio sync delay", "Delays the audio so it lines up with the video. Usually 30-60 ms.", delayStepper);
        volumeSlider.Width = Theme.S(180);
        b.Row("Volume", "Playback volume. Recordings always use full volume.", volumeSlider);
        return page;
    }

    Panel BuildDisplayPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Display", "Window and fullscreen behaviour.");
        b.Row("Always on top", "Keep the window above other apps.", swOnTop);
        b.Row("Keep aspect ratio", "Letterbox the picture instead of stretching it to fill the window.", swAspect);
        b.Row("Start in fullscreen", "Open straight into fullscreen.", swStartFull);
        b.Row("Hide cursor in fullscreen", "Hide the mouse pointer after 2 seconds without movement.", swHideCursor);
        return page;
    }

    Panel BuildRecordingPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Recording", "Records with your NVIDIA GPU (NVENC) through FFmpeg, which is included with the app.");

        b.Caption("FFMPEG");
        ffmpegStatus.AutoSize = false;
        ffmpegStatus.ForeColor = Theme.TextDim;
        ffmpegStatus.AutoEllipsis = true;
        b.Text(ffmpegStatus, Theme.S(22));

        var browseFfmpeg = new IconButton(Glyphs.Folder, "Browse...");
        btnDownload.Click += async (_, _) => await DownloadFfmpegAsync();
        browseFfmpeg.Click += (_, _) => BrowseFfmpeg();
        b.Buttons(btnDownload, browseFfmpeg);
        downloadStatus.AutoSize = false;
        downloadStatus.ForeColor = Theme.TextDim;
        downloadStatus.Font = Theme.Ui(8.5f);
        b.Text(downloadStatus, Theme.S(20));

        b.Folder("SAVE RECORDINGS TO", recFolder, "Choose where recordings are saved");

        foreach (var s in new[] { "MKV, then convert to MP4  (recommended)", "MKV only  (safest, can't corrupt)", "MP4  (crash-safe fragmented MP4)" })
            cboContainer.Items.Add(s);
        foreach (var s in new[] { "Auto  (NVIDIA if available)", "NVIDIA NVENC H.264", "NVIDIA NVENC HEVC  (smaller files)", "CPU  (x264)" })
            cboEncoder.Items.Add(s);
        b.ComboPair("FILE FORMAT", cboContainer, "ENCODER", cboEncoder);

        foreach (var s in new[] { "Same as source", "720p", "1080p", "1440p", "2160p  (4K)" }) cboResolution.Items.Add(s);
        foreach (var s in new[] { "60 fps", "30 fps" }) cboFps.Items.Add(s);
        b.ComboPair("RESOLUTION", cboResolution, "FRAME RATE", cboFps);

        foreach (var s in new[] { "High", "Balanced", "Small files" }) cboQuality.Items.Add(s);
        b.ComboPair("QUALITY", cboQuality, null, null);

        b.Row("Show REC indicator", "Show a REC badge with the recording time in the corner.", swRecIndicator);
        b.Note("Recordings use the capture card's audio and your audio sync setting. Muting only affects what you hear.");
        return page;
    }

    Panel BuildScreenshotsPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Screenshots", "Full-resolution stills straight from the capture card.");
        b.Folder("SAVE SCREENSHOTS TO", shotFolder, "Choose where screenshots are saved");
        cboShotFormat.Items.Add("PNG  (lossless)");
        cboShotFormat.Items.Add("JPG  (smaller)");
        b.ComboPair("FORMAT", cboShotFormat, null, null);
        b.Row("Copy to clipboard", "Also copy each screenshot to the clipboard.", swClipboard);
        return page;
    }

    Panel BuildHotkeysPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Hotkeys", "Click a box, then press the keys. Backspace clears, Esc cancels.");

        foreach (var def in Hotkeys.Definitions.Where(d => !d.Global))
        {
            var box = new HotkeyBox();
            hotkeyBoxes[def.Action] = box;
            box.ValueChanged += (_, _) => OnHotkeyChanged(def.Action);
            b.CompactRow(def.Name, box);
        }

        b.Gap(Theme.S(10));
        b.Caption("GLOBAL HOTKEYS");
        b.Row("Work in any app", "Screenshot and record even when Capture Viewer isn't focused.", swGlobal);
        foreach (var def in Hotkeys.Definitions.Where(d => d.Global))
        {
            var box = new HotkeyBox { AllowPlainKeys = false };
            hotkeyBoxes[def.Action] = box;
            box.ValueChanged += (_, _) => OnHotkeyChanged(def.Action);
            b.CompactRow(def.Name, box);
        }

        hotkeyNote.AutoSize = false;
        hotkeyNote.ForeColor = Theme.Warning;
        hotkeyNote.Font = Theme.Ui(8.5f);
        b.Text(hotkeyNote, Theme.S(22));

        var reset = new IconButton(Glyphs.Refresh, "Reset to defaults");
        reset.Click += (_, _) =>
        {
            loading = true;
            foreach (var def in Hotkeys.Definitions) hotkeyBoxes[def.Action].Value = def.Default;
            loading = false;
            hotkeyNote.Text = "";
        };
        b.AddControl(reset);
        return page;
    }

    Panel BuildAppearancePage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Appearance", "Pick a colour theme. The preview shows how it will look.");

        foreach (var palette in ThemePalette.All)
        {
            var card = new ThemeCard(palette);
            card.Click += (_, _) => SelectTheme(palette.Name);
            themeCards.Add(card);
        }
        b.Grid(themeCards.Cast<Control>().ToList(), columns: 4);

        b.Caption("PREVIEW");
        themeName.AutoSize = false;
        themeName.ForeColor = Theme.TextDim;
        b.Full(themePreview, Theme.S(250));
        b.Text(themeName, Theme.S(22));
        return page;
    }

    Panel BuildStartupPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Startup", "What happens when the app opens.");
        b.Row("Show splash screen", "Show the logo screen while devices load.", swSplash);
        b.Row("Start preview automatically", "Begin showing the capture card as soon as the app opens.", swAutoStart);
        b.Row("Check for updates", "Look for a new version each time the app opens.", swUpdates);

        var folder = new IconButton(Glyphs.Folder, "Open settings folder");
        folder.Click += (_, _) => OpenFolder(Path.GetDirectoryName(AppSettings.FilePath)!);
        var logs = new IconButton(Glyphs.Folder, "Open log folder");
        logs.Click += (_, _) => OpenFolder(Log.Folder);
        var update = new IconButton(Glyphs.Refresh, "Check for updates now");
        update.Click += (_, _) => checkUpdates?.Invoke(this);
        b.Gap(Theme.S(8));
        if (checkUpdates != null) b.Buttons(folder, logs, update);
        else b.Buttons(folder, logs);
        b.Note("Logs are kept for 14 days in " + Log.Folder);
        return page;
    }

    void SelectPage(int index)
    {
        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].Visible = i == index;
            navItems[i].Selected = i == index;
        }
    }

    // ================= Behaviour =================

    void SelectTheme(string name)
    {
        var palette = ThemePalette.Find(name);
        foreach (var c in themeCards) c.Selected = c.Palette == palette;
        themePreview.Palette = palette;
        themeName.Text = $"{palette.Name}  -  applied when you click Save";
    }

    void OnHotkeyChanged(HotkeyAction changed)
    {
        if (loading) return;
        var keys = hotkeyBoxes[changed].Value;
        if (keys == Keys.None) { hotkeyNote.Text = ""; return; }

        foreach (var (action, box) in hotkeyBoxes)
        {
            if (action == changed || box.Value != keys) continue;
            box.Value = Keys.None;
            string name = Hotkeys.Definitions.First(d => d.Action == action).Name;
            hotkeyNote.Text = $"{Hotkeys.Format(keys)} was used by \"{name}\", which is now unassigned.";
        }
    }

    async Task RefreshFfmpegStatusAsync()
    {
        var path = FfmpegLocator.Find(working.FfmpegPath);
        btnDownload.Visible = path == null;
        if (path == null)
        {
            ffmpegStatus.Text = "Not found. FFmpeg normally ships with the app; download it here or browse to ffmpeg.exe.";
            ffmpegStatus.ForeColor = Theme.Warning;
            return;
        }
        ffmpegStatus.Text = "Checking " + path + " ...";
        ffmpegStatus.ForeColor = Theme.TextDim;
        var version = await FfmpegLocator.GetVersionAsync(path);
        if (IsDisposed) return;
        if (version == null)
        {
            ffmpegStatus.Text = "Found but it would not run: " + path;
            ffmpegStatus.ForeColor = Theme.Warning;
        }
        else
        {
            ffmpegStatus.Text = FfmpegLocator.IsBundled(path)
                ? $"Ready  -  included with the app (version {version})"
                : $"Ready  -  version {version}  -  {path}";
            ffmpegStatus.ForeColor = Theme.Meter;
        }
    }

    async Task DownloadFfmpegAsync()
    {
        if (downloadCts != null)
        {
            downloadCts.Cancel();
            return;
        }

        downloadCts = new CancellationTokenSource();
        btnDownload.Label = "Cancel download";
        downloadStatus.ForeColor = Theme.TextDim;
        downloadStatus.Text = "Starting download...";
        var progress = new Progress<(long Done, long? Total)>(p =>
        {
            if (IsDisposed) return;
            double mb = p.Done / 1048576.0;
            downloadStatus.Text = p.Total is long t && t > 0
                ? $"Downloading  {mb:0} / {t / 1048576.0:0} MB  ({p.Done * 100 / t}%)"
                : $"Downloading  {mb:0} MB";
        });

        try
        {
            Log.Info("Downloading FFmpeg from " + FfmpegLocator.DownloadUrl);
            string exe = await FfmpegLocator.DownloadAsync(progress, downloadCts.Token);
            Log.Info("FFmpeg downloaded to " + exe);
            working.FfmpegPath = exe;
            if (!IsDisposed) downloadStatus.Text = "Downloaded and ready.";
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed) downloadStatus.Text = "Download cancelled.";
        }
        catch (Exception ex)
        {
            Log.Error("FFmpeg download failed", ex);
            if (!IsDisposed)
            {
                downloadStatus.ForeColor = Theme.Warning;
                downloadStatus.Text = "Download failed: " + ex.Message;
            }
        }
        finally
        {
            downloadCts?.Dispose();
            downloadCts = null;
            if (!IsDisposed) btnDownload.Label = "Download FFmpeg";
        }
        if (!IsDisposed) await RefreshFfmpegStatusAsync();
    }

    void BrowseFfmpeg()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Locate ffmpeg.exe",
            Filter = "ffmpeg.exe|ffmpeg.exe|Programs (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        working.FfmpegPath = dlg.FileName;
        _ = RefreshFfmpegStatusAsync();
    }

    internal static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch { }
    }

    // ================= Values =================

    void LoadValues()
    {
        loading = true;
        try
        {
            Fill(cboVideo, catalog.Video.Select(d => d.Name), catalog.ResolveVideo(working.VideoDevice));
            Fill(cboAudioIn, catalog.Inputs.Select(d => d.FriendlyName), catalog.ResolveAudioIn(working.AudioIn));
            Fill(cboAudioOut, catalog.Outputs.Select(d => d.FriendlyName), catalog.ResolveAudioOut(working.AudioOut));
            LoadFormats(cboVideo.SelectedItem as string, working.Format);

            cboLatency.Items.Clear();
            foreach (var n in AppSettings.LatencyNames) cboLatency.Items.Add(n);
            cboLatency.SelectedIndex = Math.Clamp(working.LatencyMode, 0, cboLatency.Items.Count - 1);
            delayStepper.Value = working.DelayMs;
            volumeSlider.Value = working.Volume;

            swOnTop.Checked = working.AlwaysOnTop;
            swAspect.Checked = working.KeepAspectRatio;
            swStartFull.Checked = working.StartFullscreen;
            swHideCursor.Checked = working.HideCursorInFullscreen;

            recFolder.Path = working.RecordingFolder;
            cboContainer.SelectedIndex = Math.Clamp((int)working.RecordingContainer, 0, cboContainer.Items.Count - 1);
            cboEncoder.SelectedIndex = Math.Clamp((int)working.RecordingEncoder, 0, cboEncoder.Items.Count - 1);
            int resIndex = Array.IndexOf(ResolutionHeights, working.RecordingHeight);
            cboResolution.SelectedIndex = resIndex >= 0 ? resIndex : 2;
            cboFps.SelectedIndex = working.RecordingFps == 30 ? 1 : 0;
            cboQuality.SelectedIndex = Math.Clamp(working.RecordingQuality, 0, 2);
            swRecIndicator.Checked = working.ShowRecordingIndicator;

            shotFolder.Path = working.ScreenshotFolder;
            cboShotFormat.SelectedIndex = working.ScreenshotFormat.Equals("JPG", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            swClipboard.Checked = working.ScreenshotToClipboard;

            foreach (var def in Hotkeys.Definitions) hotkeyBoxes[def.Action].Value = working.GetHotkey(def.Action);
            swGlobal.Checked = working.GlobalHotkeys;

            swSplash.Checked = working.ShowSplash;
            swAutoStart.Checked = working.StartOnLaunch;
            swUpdates.Checked = working.CheckForUpdates;
        }
        finally { loading = false; }
        SelectTheme(working.ThemeName);
    }

    void LoadFormats(string? videoName, string? selected)
    {
        var formats = catalog.Formats(videoName);
        cboFormat.Items.Clear();
        cboFormat.Items.Add("Auto  (best for this display)");
        cboFormat.Items.Add("Device default");
        foreach (var f in formats) cboFormat.Items.Add(f);

        int index = 0;
        if (selected == AppSettings.FormatDefault) index = 1;
        else
        {
            int match = formats.FindIndex(f => f.ToString() == selected);
            if (match >= 0) index = match + 2;
        }
        cboFormat.SelectedIndex = index;
    }

    void RefreshDevices()
    {
        CollectValues();
        catalog.Refresh();
        LoadValues();
    }

    void CollectValues()
    {
        working.VideoDevice = cboVideo.SelectedItem as string;
        working.Format = cboFormat.SelectedIndex switch
        {
            0 => AppSettings.FormatAuto,
            1 => AppSettings.FormatDefault,
            _ => (cboFormat.SelectedItem as VideoFormat)?.ToString() ?? AppSettings.FormatAuto
        };
        working.AudioIn = cboAudioIn.SelectedItem as string;
        working.AudioOut = cboAudioOut.SelectedItem as string;
        working.LatencyMode = Math.Max(0, cboLatency.SelectedIndex);
        working.DelayMs = delayStepper.Value;
        working.Volume = volumeSlider.Value;

        working.AlwaysOnTop = swOnTop.Checked;
        working.KeepAspectRatio = swAspect.Checked;
        working.StartFullscreen = swStartFull.Checked;
        working.HideCursorInFullscreen = swHideCursor.Checked;

        working.RecordingFolder = recFolder.Path;
        working.RecordingContainer = (RecordingContainer)Math.Max(0, cboContainer.SelectedIndex);
        working.RecordingEncoder = (RecordingEncoder)Math.Max(0, cboEncoder.SelectedIndex);
        working.RecordingHeight = ResolutionHeights[Math.Max(0, cboResolution.SelectedIndex)];
        working.RecordingFps = cboFps.SelectedIndex == 1 ? 30 : 60;
        working.RecordingQuality = Math.Max(0, cboQuality.SelectedIndex);
        working.ShowRecordingIndicator = swRecIndicator.Checked;

        working.ScreenshotFolder = shotFolder.Path;
        working.ScreenshotFormat = cboShotFormat.SelectedIndex == 1 ? "JPG" : "PNG";
        working.ScreenshotToClipboard = swClipboard.Checked;

        foreach (var (action, box) in hotkeyBoxes) working.SetHotkey(action, box.Value);
        working.GlobalHotkeys = swGlobal.Checked;

        working.ThemeName = themePreview.Palette.Name;

        working.ShowSplash = swSplash.Checked;
        working.StartOnLaunch = swAutoStart.Checked;
        working.CheckForUpdates = swUpdates.Checked;
    }

    static void Fill(ComboBox cbo, IEnumerable<string> items, string? preferred)
    {
        cbo.Items.Clear();
        foreach (var s in items) cbo.Items.Add(s);
        if (cbo.Items.Count == 0) return;
        int idx = preferred == null ? -1 : cbo.Items.IndexOf(preferred);
        cbo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
        Native.CaptionColor(Handle, Theme.Surface);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ================= Page builder =================

    /// <summary>Stacks titles, captions, dropdowns, rows and other blocks down a page.</summary>
    sealed class PageBuilder
    {
        readonly Panel page;
        readonly int x, width;
        int y;

        public PageBuilder(Panel page)
        {
            this.page = page;
            x = Theme.S(32);
            width = page.Width - Theme.S(64) - SystemInformation.VerticalScrollBarWidth / 2;
            y = Theme.S(24);
        }

        public void Title(string title, string subtitle)
        {
            page.Controls.Add(new Label
            {
                Text = title, Font = Theme.UiBold(16f), ForeColor = Theme.Text, AutoSize = true, Location = new Point(x, y)
            });
            y += Theme.S(36);
            page.Controls.Add(new Label
            {
                Text = subtitle, ForeColor = Theme.TextDim, AutoSize = false,
                Size = new Size(width, Theme.S(22)), Location = new Point(x, y)
            });
            y += Theme.S(34);
        }

        public void Caption(string caption)
        {
            page.Controls.Add(new Label
            {
                Text = caption, Font = Theme.UiBold(8f), ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(x, y)
            });
            y += Theme.S(20);
        }

        public void Combo(string caption, ComboBox combo)
        {
            Caption(caption);
            combo.Location = new Point(x, y);
            combo.Width = width;
            page.Controls.Add(combo);
            y += combo.Height + Theme.S(16);
        }

        public void ComboPair(string caption1, ComboBox combo1, string? caption2, ComboBox? combo2)
        {
            int gap = Theme.S(16);
            int half = (width - gap) / 2;
            page.Controls.Add(new Label
            {
                Text = caption1, Font = Theme.UiBold(8f), ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(x, y)
            });
            if (caption2 != null)
                page.Controls.Add(new Label
                {
                    Text = caption2, Font = Theme.UiBold(8f), ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(x + half + gap, y)
                });
            y += Theme.S(20);
            combo1.Location = new Point(x, y);
            combo1.Width = half;
            page.Controls.Add(combo1);
            if (combo2 != null)
            {
                combo2.Location = new Point(x + half + gap, y);
                combo2.Width = half;
                page.Controls.Add(combo2);
            }
            y += combo1.Height + Theme.S(16);
        }

        public void Row(string title, string description, Control control)
        {
            int rowH = Theme.S(56);
            int textW = width - control.Width - Theme.S(20);
            page.Controls.Add(new Label
            {
                Text = title, Font = Theme.UiBold(10f), ForeColor = Theme.Text, AutoSize = false,
                Size = new Size(textW, Theme.S(22)), Location = new Point(x, y + Theme.S(6))
            });
            page.Controls.Add(new Label
            {
                Text = description, ForeColor = Theme.TextDim, AutoSize = false, AutoEllipsis = true,
                Size = new Size(textW, Theme.S(22)), Location = new Point(x, y + Theme.S(28))
            });
            control.Location = new Point(x + width - control.Width, y + (rowH - control.Height) / 2);
            page.Controls.Add(control);
            Separator(y + rowH + Theme.S(2));
            y += rowH + Theme.S(8);
        }

        public void CompactRow(string title, Control control)
        {
            int rowH = Theme.S(42);
            page.Controls.Add(new Label
            {
                Text = title, ForeColor = Theme.Text, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
                Size = new Size(width - control.Width - Theme.S(20), rowH), Location = new Point(x, y)
            });
            control.Location = new Point(x + width - control.Width, y + (rowH - control.Height) / 2);
            page.Controls.Add(control);
            Separator(y + rowH);
            y += rowH + Theme.S(2);
        }

        void Separator(int lineY) =>
            page.Controls.Add(new Panel { BackColor = Theme.Border, Bounds = new Rectangle(x, lineY, width, 1) });

        public void Folder(string caption, PathBox box, string dialogTitle)
        {
            Caption(caption);
            var browse = new IconButton(Glyphs.Folder, "Browse");
            var open = new IconButton(Glyphs.Link, "Open");
            int buttonsW = browse.Width + open.Width + Theme.S(12);
            box.Bounds = new Rectangle(x, y + (browse.Height - Theme.S(34)) / 2, width - buttonsW, Theme.S(34));
            browse.Location = new Point(box.Right + Theme.S(6), y);
            open.Location = new Point(browse.Right + Theme.S(2), y);

            browse.Click += (_, _) =>
            {
                using var dlg = new FolderBrowserDialog
                {
                    Description = dialogTitle,
                    UseDescriptionForTitle = true,
                    SelectedPath = Directory.Exists(box.Path) ? box.Path : ""
                };
                if (dlg.ShowDialog(page.FindForm()) == DialogResult.OK) box.Path = dlg.SelectedPath;
            };
            open.Click += (_, _) => OpenFolder(box.Path);

            page.Controls.Add(box);
            page.Controls.Add(browse);
            page.Controls.Add(open);
            y += browse.Height + Theme.S(16);
        }

        public void Buttons(params Control[] buttons)
        {
            int bx = x - Theme.S(3);
            int h = 0;
            foreach (var b in buttons)
            {
                b.Location = new Point(bx, y);
                page.Controls.Add(b);
                bx += b.Width + Theme.S(6);
                h = Math.Max(h, b.Height);
            }
            y += h + Theme.S(4);
        }

        public void Text(Label label, int height)
        {
            label.Bounds = new Rectangle(x, y, width, height);
            page.Controls.Add(label);
            y += height + Theme.S(6);
        }

        public void Grid(List<Control> items, int columns)
        {
            int gap = Theme.S(12);
            int w = (width - gap * (columns - 1)) / columns;
            int rowH = 0;
            for (int i = 0; i < items.Count; i++)
            {
                int col = i % columns;
                if (col == 0 && i > 0) { y += rowH + gap; rowH = 0; }
                var c = items[i];
                c.Bounds = new Rectangle(x + col * (w + gap), y, w, c.Height);
                page.Controls.Add(c);
                rowH = Math.Max(rowH, c.Height);
            }
            y += rowH + Theme.S(18);
        }

        public void Full(Control control, int height)
        {
            control.Bounds = new Rectangle(x, y, width, height);
            page.Controls.Add(control);
            y += height + Theme.S(8);
        }

        public void AddControl(Control control)
        {
            control.Location = new Point(x - Theme.S(3), y);
            page.Controls.Add(control);
            y += control.Height + Theme.S(12);
        }

        public void Note(string text)
        {
            page.Controls.Add(new Label
            {
                Text = text, ForeColor = Theme.TextDim, Font = Theme.Ui(8.5f), AutoSize = false,
                Size = new Size(width, Theme.S(40)), Location = new Point(x, y)
            });
            y += Theme.S(44);
        }

        public void Gap(int px) => y += px;
    }
}

/// <summary>Read-only rounded box showing a folder path.</summary>
internal sealed class PathBox : Control
{
    string path = "";

    public PathBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Font = Theme.Ui(9.5f);
    }

    public string Path { get => path; set { path = value ?? ""; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(Theme.SurfaceRaised))
        using (var p = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.S(8)))
        {
            g.FillPath(b, p);
            using var pen = new Pen(Theme.Border);
            g.DrawPath(pen, p);
        }
        TextRenderer.DrawText(g, path.Length > 0 ? path : "Not set", Font,
            new Rectangle(Theme.S(12), 0, Width - Theme.S(24), Height), path.Length > 0 ? Theme.Text : Theme.TextDim,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.PathEllipsis);
    }
}
